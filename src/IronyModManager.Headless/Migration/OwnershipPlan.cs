using System;
using IronyModManager.Shared;
using System.IO;
using System.Collections.Generic;
using System.Linq;
using System.Security.Cryptography;
using IronyModManager.IO.Common;
using IronyModManager.Models.Common;
using IronyModManager.Services.Common;
using IronyModManager.Shared.Configuration;
using IronyModManager.Storage.Common;

namespace IronyModManager.Headless.Migration;

internal sealed partial record OwnershipPlan
{
    internal static OwnershipPlan Legacy(MigrationPreview review, string parent, string steamRoot, OwnershipPlan previous = null)
    {
        if (review.Profile.ModCollection.Length == 0)
            return Build(previous?.Transaction ?? SequentialGuidGenerator.Shared.Next(), "v1", review.SnapshotToken, parent, []);
        using var host = new EngineHost(parent, steamRoot, false, new V2ProfileOpen { PreviewOnly = true, ReadOnly = true });
        var service = host.Get<IGameService>();
        var games = review.Profile.GameSettings.ToDictionary(s => s.Type, s =>
        {
            var settings = host.Get<IGameSettings>();
            settings.Type = s.Type;
            settings.UserDirectory = s.UserDirectory;
            settings.CustomModDirectory = s.CustomModDirectory;
            settings.ExecutableLocation = s.ExecutableLocation;
            return settings;
        });
        var catalog = review.Profile.ModCollection.Select(c => c.Game).Distinct().ToDictionary(type => type,
            type => service.ResolveMigrationGame(type, games.GetValueOrDefault(type)));
        var rows = review.Profile.ModCollection.Select((row, i) =>
        {
            var game = catalog[row.Game];
            return new EnrollmentRow(row.Game, CollectionPatch.Legacy(row.Name),
                previous?.Rows[i].Id ?? Convert.ToHexString(RandomNumberGenerator.GetBytes(32)),
                previous?.Rows[i].Owner ?? SequentialGuidGenerator.Shared.Next(), game?.UserDirectory, game?.CustomModDirectory);
        }).ToArray();
        return Build(previous?.Transaction ?? SequentialGuidGenerator.Shared.Next(), "v1", review.SnapshotToken, parent, rows);
    }

    internal static OwnershipPlan Existing(EngineHost host, V2ProfileOpen open, string parent, Guid transaction)
    {
        var catalog = host.Get<IGameService>().GetWorkspaceGames().Games.ToDictionary(e => e.Game.Type, e => e.Game);
        var rows = host.Get<IDatabase>().ModCollection.Select(row =>
        {
            var game = catalog.GetValueOrDefault(row.Game);
            return new EnrollmentRow(row.Game, CollectionPatch.Leaf(row), row.CollectionId, row.OwnershipId,
                game?.UserDirectory, game?.CustomModDirectory);
        }).ToArray();
        return Build(transaction, "schema" + open.Schema, open.Fingerprint, parent, rows);
    }

    internal bool Unchanged(string parent) => Build(Transaction, SourceKind, SourceDigest, parent, Rows).Digest == Digest;

    private static OwnershipPlan Build(Guid transaction, string kind, string source, string parent, EnrollmentRow[] rows)
    {
        var slots = new System.Collections.Generic.List<OwnershipSlot>();
        var roots = new System.Collections.Generic.List<PhysicalRoot>();
        var ownership = new PatchOwnership();
        foreach (var row in rows)
        {
            if (string.IsNullOrWhiteSpace(row.Data) || !Path.IsPathFullyQualified(row.Data) ||
                !PatchOwnership.Exists(PatchCompatibility.Physical(row.Data), true)) continue;
            var data = Path.TrimEndingDirectorySeparator(Path.GetFullPath(row.Data));
            var dataId = PatchCompatibility.RootId(data);
            OwnershipSlot selected = null;
            foreach (var path in new[] { Path.Combine(data, "mod"), row.Custom }.Where(p => !string.IsNullOrWhiteSpace(p)).Distinct())
            {
                if (!Path.IsPathFullyQualified(path) || !PatchOwnership.Exists(PatchCompatibility.Physical(path), true)) continue;
                var directory = Path.TrimEndingDirectorySeparator(Path.GetFullPath(path));
                var root = new PhysicalRoot(data, dataId, directory, PatchCompatibility.RootId(directory));
                if (!roots.Contains(root)) roots.Add(root);
                var slot = new OwnershipSlot(root, row.Leaf, row.Owner, null);
                // Historical names can exceed the filesystem component limit. Never truncate
                // them into a different patch. Only probe a leaf if it could actually exist.
                if (row.Leaf.Length > 255) continue;
                ownership.CheckSlot(slot, true);
                if (PatchOwnership.Exists(Path.Combine(slot.Control, PatchCompatibility.PendingFile), false))
                    throw new InvalidDataException("A previous migration is pending.");
                if (!PatchOwnership.Exists(slot.Patch, true)) continue;
                if (selected != null && selected.Root.Id != root.Id) throw new InvalidDataException("Multiple physical patches.");
                PatchOwnership.CheckName(slot.Patch, PatchCompatibility.EmbeddedFile, true);
                selected = slot with { DirectoryId = PatchCompatibility.DirectoryId(slot.Patch) };
            }
            if (selected != null)
            {
                if (slots.Any(s => s.Root.Id == selected.Root.Id && s.Leaf.Equals(row.Leaf, StringComparison.OrdinalIgnoreCase)))
                    throw new InvalidDataException("Multiple owners of one patch.");
                slots.Add(selected);
            }
        }
        return new(transaction, kind, source, PatchCompatibility.DirectoryId(parent), rows, roots.ToArray(), slots.ToArray());
    }
}
