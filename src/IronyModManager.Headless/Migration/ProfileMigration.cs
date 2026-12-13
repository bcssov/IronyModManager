using System;
using IronyModManager.Shared;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using IronyModManager.IO.Common;

namespace IronyModManager.Headless.Migration;

internal enum MigrationStatus { Completed, Rejected, Failed }

internal sealed record MigrationRequest(string Source, string Schema, string DestinationParent, string ExpectedToken, bool Confirmed);
internal sealed record MigrationResult(MigrationStatus Status, string Destination, string Code,
    string Message, string SelectedStore, IReadOnlyList<FieldDisposition> Fields);

internal sealed class ProfileMigration
{
    internal const string ProfileDirectoryName = "IronyModManager-v2";
    private readonly LegacyFiles files = new();
    private readonly MigrationPreviewReader reader = new();

    public string PublishedFingerprint { get; private set; }

    public MigrationResult Execute(MigrationRequest request, Personalization choices = null, string protectedSource = null,
        Action beginCommit = null, OwnershipPlan plan = null, string steamRoot = null, Func<OwnershipPlan, bool> confirm = null)
    {
        MigrationPreview preview = null;
        string destination = null;
        string staging = null;
        string stagingId = null;
        string parent = null;
        var phase = "InvalidSelection";
        try
        {
            var fresh = request.Source == null && choices != null;
            if (!request.Confirmed || (!fresh && string.IsNullOrEmpty(request.ExpectedToken)))
            {
                return Result(MigrationStatus.Rejected, "ConfirmationRequired", "Confirm the source snapshot and destination before migration.");
            }

            var sourcePath = fresh ? protectedSource : request.Source;
            var source = sourcePath == null ? null : files.ExplicitRoot(sourcePath);
            parent = files.ExplicitRoot(request.DestinationParent);
            destination = files.Child(parent, ProfileDirectoryName);
            if ((source != null && (IsWithin(source, destination) || IsWithin(destination, source))) ||
                files.Probe(parent, directory: true) != ArtifactStatus.Present)
            {
                return Result(MigrationStatus.Rejected, "UnsafeDestination",
                    "Select an existing, unlinked destination parent and a profile path outside the legacy source.");
            }

            if (files.Probe(destination, directory: true) != ArtifactStatus.Missing)
            {
                return Result(MigrationStatus.Rejected, "DestinationExists", "The v2 profile destination is already occupied or inaccessible.");
            }

            if (new OwnershipTransaction(destination).Pending) return Result(MigrationStatus.Rejected, "RecoveryRequired", "Migration recovery is pending.");
            if (!fresh)
            {
                preview = reader.InspectStore(source, request.Schema);
                if (preview.InvalidIdentity != null)
                {
                    return Result(MigrationStatus.Rejected, "InvalidIdentity", preview.InvalidIdentity.DescribeLegacy());
                }
                if (preview.Profile == null)
                {
                    return Result(MigrationStatus.Rejected, "InvalidSource", "The selected source has no readable legacy snapshot.");
                }
                if (!string.Equals(preview.SnapshotToken, request.ExpectedToken, StringComparison.OrdinalIgnoreCase))
                {
                    return Result(MigrationStatus.Rejected, "SourceChanged", "The selected legacy snapshot changed. Run the preview again.");
                }

                if (OverlapsGameDirectory(destination, preview.Profile))
                {
                    return Result(MigrationStatus.Rejected, "UnsafeDestination",
                        "The v2 profile destination overlaps a configured game or mod directory.");
                }
            }

            if (!fresh)
            {
                if (plan == null)
                {
                    if (confirm == null) return Result(MigrationStatus.Rejected, "ConfirmationRequired", "Review the offline plan.");
                    plan = OwnershipPlan.Legacy(preview, parent, steamRoot);
                    if (!confirm(plan)) return Result(MigrationStatus.Rejected, "ConfirmationRequired", "Confirm the offline plan.");
                }
                if (plan.SourceDigest != preview.SnapshotToken) return Result(MigrationStatus.Rejected, "SourceChanged", "Review the changed snapshot.");
            }
            phase = "StagingFailed";
            var candidate = files.Child(parent, ".irony-v2-migration-" + (plan?.Transaction ?? SequentialGuidGenerator.Shared.Next()).ToString("N"));
            if (files.Probe(candidate, directory: true) != ArtifactStatus.Missing)
            {
                throw new IOException("The temporary staging name is occupied.");
            }
            Directory.CreateDirectory(candidate);
            staging = candidate;
            stagingId = PatchCompatibility.DirectoryId(staging);
            var fingerprint = new StagedProfileStore().WriteAndValidate(staging, preview?.Profile, preview?.MappedPreferences, choices, plan);
            if (choices != null)
            {
                WriteMarker(staging, "onboarding.json", new { format = 1, mode = fresh ? "fresh" : "migrated" });
            }

            if (!fresh)
            {
                WriteMigrationMarker(staging, preview);
                var validatedSource = reader.InspectStore(source, request.Schema);
                if (validatedSource.SnapshotToken != preview.SnapshotToken)
                {
                    return Result(MigrationStatus.Rejected, "SourceChanged", "The selected legacy snapshot changed during staging.");
                }
            }

            phase = "PublicationFailed";
            if (files.Probe(staging, directory: true) != ArtifactStatus.Present ||
                files.Probe(destination, directory: true) != ArtifactStatus.Missing)
            {
                return Result(MigrationStatus.Rejected, "DestinationExists", "The staging or destination path changed before publication.");
            }
            var store = Directory.GetFiles(staging, "irony-v2-*.json").Single();
            void Publish()
            {
                if (PatchCompatibility.DirectoryId(staging) != stagingId || !PatchOwnership.Exists(store, false) ||
                    OwnershipPlan.Hash(File.ReadAllBytes(store)) != fingerprint)
                    throw new InvalidDataException("Staged profile changed.");
                Directory.Move(staging, destination);
            }
            if (plan == null)
            {
                beginCommit?.Invoke();
                Publish();
            }
            else
            {
                new OwnershipTransaction(destination).Execute(plan, store, fingerprint, staging, () =>
                {
                    var current = reader.InspectStore(source, request.Schema);
                    if (current.SnapshotToken != plan.SourceDigest || OwnershipPlan.Legacy(current, parent, steamRoot, plan).Digest != plan.Digest)
                        throw new InvalidDataException("The reviewed migration plan changed.");
                    beginCommit?.Invoke();
                }, Publish);
            }
            PublishedFingerprint = fingerprint;
            staging = null;
            return Result(MigrationStatus.Completed, null, fresh ? "The v2 profile was created." : "The v2 application store was migrated.");
        }
        catch (Exception ex) when (ex is IOException or InvalidDataException or UnauthorizedAccessException or
            ArgumentException or InvalidOperationException or JsonException)
        {
            return Result(phase == "InvalidSelection" ? MigrationStatus.Rejected : MigrationStatus.Failed, phase, ex.Message);
        }
        finally
        {
            if (staging != null && !new OwnershipTransaction(destination).Pending && IsWithin(staging, parent) && files.Probe(staging, directory: true) == ArtifactStatus.Present)
            {
                try
                {
                    if (PatchCompatibility.DirectoryId(staging) == stagingId) Directory.Delete(staging, recursive: true);
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                {
                    Console.Error.WriteLine("The isolated migration staging directory could not be removed.");
                }
            }
        }

        MigrationResult Result(MigrationStatus status, string code, string message) =>
            new(status, destination, code, message, preview?.SelectedStore, preview?.Fields ?? []);
    }

    private bool OverlapsGameDirectory(string destination, LegacyProfile profile)
    {
        foreach (var path in profile.GameSettings.SelectMany(game => new[]
        {
            game.UserDirectory,
            game.CustomModDirectory,
            Path.IsPathFullyQualified(game.ExecutableLocation ?? string.Empty) ? Path.GetDirectoryName(game.ExecutableLocation) : null
        }))
        {
            if (path != null && Path.IsPathFullyQualified(path))
            {
                var gamePath = Path.GetFullPath(path);
                if (IsWithin(destination, gamePath) || IsWithin(gamePath, destination))
                    return true;
            }
        }
        return false;
    }

    private bool IsWithin(string child, string parent)
    {
        var relative = Path.GetRelativePath(parent, child);
        return !Path.IsPathRooted(relative) && relative != ".." &&
            !relative.StartsWith(".." + Path.DirectorySeparatorChar, StringComparison.Ordinal);
    }

    private void WriteMigrationMarker(string staging, MigrationPreview preview)
    {
        WriteMarker(staging, "legacy-migration.json", new
        {
            format = 1,
            scope = "application-store",
            snapshotToken = preview.SnapshotToken,
            sourceSnapshot = Path.GetFileName(preview.SelectedStore)
        });
    }

    private void WriteMarker(string staging, string name, object value)
    {
        using var file = new FileStream(files.Child(staging, name), FileMode.CreateNew, FileAccess.Write, FileShare.None);
        JsonSerializer.Serialize(file, value);
        file.Flush(flushToDisk: true);
    }
}
