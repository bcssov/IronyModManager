using System;
using IronyModManager.Shared;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using IronyModManager.IO.Common;
using System.Linq;
using IronyModManager.Application;
using IronyModManager.Shared.Configuration;
using IronyModManager.Storage.Common;

namespace IronyModManager.Headless.Migration;

internal sealed record OnboardingPlan(string Kind, string CatalogRevision, string[] Locales,
    string Token = null, int Collections = 0, int Mods = 0, int Games = 0, int Aliases = 0,
    MappedPreferences Preferences = null, bool Review = false, IdentityProblem InvalidIdentity = null,
    string Destination = "absent", string Coordination = null, int Patches = 0);

internal sealed class OnboardingProfile(string destination, ApplicationCatalog catalog, string steam = null) : IDisposable
{
    private readonly LegacyFiles files = new();
    private readonly string source = ResolveLegacyPath();

    private readonly MigrationCoordination coordination = new();
    private MigrationUserGate admission;
    private OwnershipPlan plan;
    private string fingerprint;
    private OnboardingPlan inspected;

    public bool CanClose => inspected?.Kind == "coordination";

    public OnboardingPlan Inspect() => InspectAsync(false, CancellationToken.None).GetAwaiter().GetResult();

    public async Task<OnboardingPlan> InspectAsync(bool close, CancellationToken token, Action beginCommit = null)
    {
        if (close && inspected?.Kind != "coordination") throw new InvalidOperationException();
        Dispose();
        inspected = null;
        fingerprint = null;
        var info = new OnboardingPlan("coordination", catalog.Revision, catalog.GetLocales());
        try
        {
            var transaction = new OwnershipTransaction(destination);
            if (!transaction.Pending && files.Probe(destination, true) != ArtifactStatus.Missing)
            {
                var current = InspectDestination();
                if (current.Kind != "upgrade") return inspected = current;
            }
            else if (!transaction.Pending && (source == null || files.Probe(source, true) == ArtifactStatus.Missing))
                return inspected = InspectDestination();

            try { admission = MigrationUserGate.AcquireExclusive(); }
            catch (IOException ex) when (MigrationUserGate.IsContended(ex))
            {
                fingerprint = null;
                return inspected = info with { Coordination = await coordination.InspectAsync(close, token) };
            }
            token.ThrowIfCancellationRequested();
            if (transaction.Pending)
            {
                beginCommit?.Invoke();
                if (files.Probe(destination, true) == ArtifactStatus.Present)
                {
                    var path = Path.Combine(destination, "profile.lock");
                    if (new FileInfo(path).LinkTarget != null) throw new IOException();
                    using var held = new FileStream(path, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None);
                    transaction.Recover();
                }
                else transaction.Recover();
            }
            fingerprint = null;
            var result = InspectDestination();
            if (plan == null) Dispose();
            return inspected = result;
        }
        catch (OperationCanceledException)
        {
            Dispose();
            throw;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException or System.Text.Json.JsonException)
        {
            Dispose();
            fingerprint = null;
            return inspected = info with { Kind = "blocked", Destination = "recovery" };
        }
    }

    public void Dispose()
    {
        plan = null;
        admission?.Dispose();
        admission = null;
    }

    private OnboardingPlan InspectDestination()
    {
        var info = new OnboardingPlan("existing", catalog.Revision, catalog.GetLocales());
        var profile = files.Probe(destination, directory: true);
        if (profile == ArtifactStatus.Unreadable)
            return info with { Kind = "blocked", Destination = "occupied" };
        if (profile == ArtifactStatus.Present)
        {
            try
            {
                var open = new V2ProfileOpen { ReadOnly = true };
                using var probe = new EngineHost(destination, steam, runPostStartup: false, existing: open);
                fingerprint = open.Fingerprint;
                if (open.UpgradeRequired && admission != null)
                    plan = OwnershipPlan.Existing(probe, open, Path.GetDirectoryName(destination), SequentialGuidGenerator.Shared.Next());
                return info with { Kind = open.UpgradeRequired ? "upgrade" : "existing", Token = plan?.Digest, Patches = plan?.Slots.Length ?? 0, Destination = "valid", Collections = probe.Get<IDatabase>().ModCollection.Count() };
            }
            catch (ProfileIdentityException ex)
            {
                return info with { Kind = "blocked", Destination = "invalidIdentity", InvalidIdentity = ex.Problem };
            }
            catch (ProfileAccessException ex)
            {
                if (ex.State == "unreadable")
                    new EngineLogger().Error(ex, "IPC engine operation failed: profile could not be read.");
                return info with { Kind = "blocked", Destination = ex.State };
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException)
            {
                return info with { Kind = "blocked", Destination = "unreadable" };
            }
        }

        if (source == null || files.Probe(source, directory: true) == ArtifactStatus.Missing)
            return info with { Kind = "fresh" };

        var preview = new MigrationPreviewReader().InspectStore(source, null);
        if (preview.InvalidIdentity != null)
            return info with { Kind = "unavailableLegacy", InvalidIdentity = preview.InvalidIdentity };
        if (preview.Profile == null)
            return info with { Kind = preview.Stores.Count == 0 && preview.Status == PreviewStatus.NoSupportedStore ? "fresh" : "unavailableLegacy" };

        if (admission == null) throw new InvalidDataException();
        plan = OwnershipPlan.Legacy(preview, Path.GetDirectoryName(destination), steam);
        return info with
        {
            Kind = "legacy",
            Token = plan.Digest,
            Patches = plan.Slots.Length,
            Collections = preview.Collections.Count,
            Mods = preview.Collections.Sum(collection => collection.LoadOrder.Count),
            Games = preview.Profile.GameSettings.Length,
            Aliases = preview.Profile.ModAliases.Length,
            Preferences = preview.MappedPreferences,
            Review = preview.Status == PreviewStatus.NeedsReview || preview.Issues.Count > 0
        };
    }

    public EngineHost Open(string steamRoot, string upgradeToken = null)
    {
        if (fingerprint == null)
        {
            if (inspected?.Destination == "invalidIdentity")
                throw new ProfileIdentityException(inspected.InvalidIdentity);
            throw new ProfileAccessException(inspected?.Destination ?? "changed");
        }

        if (inspected?.Kind != "upgrade")
        {
            if (upgradeToken != null) throw new ProfileAccessException("changed");
            return new EngineHost(destination, steamRoot, existing: new V2ProfileOpen(), expectedFingerprint: fingerprint);
        }
        if (plan == null || admission == null || upgradeToken != plan.Digest)
            throw new ProfileAccessException("changed");
        try
        {
            var opening = new V2ProfileOpen
            {
                Receipt = plan.Receipt, Enrollment = plan.Identities,
                CommitUpgrade = (path, content, publish) =>
                    new OwnershipTransaction(destination).Execute(plan, path,
                        OwnershipPlan.Hash(System.Text.Encoding.UTF8.GetBytes(content)), null, () =>
                        {
                            if (!plan.Unchanged(Path.GetDirectoryName(destination))) throw new ProfileAccessException("changed");
                        }, publish)
            };
            return new EngineHost(destination, steamRoot, existing: opening, expectedFingerprint: fingerprint,
                validateUpgrade: host =>
                {
                    if (OwnershipPlan.Existing(host, opening, Path.GetDirectoryName(destination), plan.Transaction).Digest != plan.Digest)
                        throw new ProfileAccessException("changed");
                });
        }
        finally { Dispose(); }
    }

    public string Complete(string mode, string expected, string revision, Personalization choices, Action beginCommit)
    {
        if (inspected?.Kind == "coordination") return "SourceChanged";
        if (catalog.Revision != revision)
            return "CatalogMismatch";
        if (catalog.FindLocale(choices.Locale) == null || choices.Appearance is not ("light" or "dark" or "system"))
            return "InvalidPreferences";
        if (mode is not ("fresh" or "migrate") || mode == "migrate" && (source == null || string.IsNullOrEmpty(expected)))
            return "InvalidSelection";

        if (mode == "migrate" && inspected?.InvalidIdentity != null) return "InvalidIdentity";
        if (mode == "migrate" && fingerprint != null) return "DestinationExists";
        if (mode == "migrate" && (admission == null || plan == null || inspected?.Kind != "legacy" || expected != plan.Digest))
            return "SourceChanged";
        var migration = new ProfileMigration();
        var result = migration.Execute(new(mode == "migrate" ? source : null,
            null, Path.GetDirectoryName(destination), mode == "migrate" ? plan.SourceDigest : expected, true), choices,
            protectedSource: source, beginCommit: beginCommit, plan: mode == "migrate" ? plan : null, steamRoot: steam);
        Dispose();
        // A duplicate refusal must not invalidate an earlier successful handoff.
        if (result.Status == MigrationStatus.Completed)
            fingerprint = migration.PublishedFingerprint;
        return result.Status == MigrationStatus.Completed ? "Completed" : result.Code;
    }

    private static string ResolveLegacyPath()
    {
        var configured = Environment.GetEnvironmentVariable("IRONY_LEGACY_PROFILE_ROOT");
        if (!string.IsNullOrWhiteSpace(configured))
            return new LegacyFiles().ExplicitRoot(configured);
        if (OperatingSystem.IsWindows())
        {
            var appData = Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData);
            return string.IsNullOrEmpty(appData) ? null : Path.Combine(appData, "Mario", "IronyModManager");
        }
        var home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        return OperatingSystem.IsLinux() && !string.IsNullOrEmpty(home)
            ? Path.Combine(home, ".config", "Mario", "IronyModManager")
            : null;
    }
}
