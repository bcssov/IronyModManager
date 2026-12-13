using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using IronyModManager.Models.Common;

namespace IronyModManager.Application;

public sealed partial class GameWorkspace
{
    private static bool ValidMembership(CollectionEdit command)
    {
        if (command.Operation is not ("add" or "remove")) return command.Membership == null;
        if (command.Membership is not { InstalledIds: { } ids, Positions: { } positions, Scan: >= 0 } change)
            return false;
        return command.Operation == "add"
            ? change.Scan > 0 && positions.Length == 0 && ids.Length is > 0 and <= 80 &&
              ids.All(ValidId) && ids.Distinct().Count() == ids.Length
            : ids.Length == 0 && positions.Length is > 0 and <= 80 && positions.All(i => i > 0) &&
              positions.Distinct().Count() == positions.Length;
    }

    private CollectionEditResult ChangeMembership(CollectionEdit command, DiscoveryRoot root, IGame game,
        IModCollection source, Action beginCommit, CancellationToken token)
    {
        var change = command.Membership;
        var dataset = installed;
        if (command.CollectionId != library.Active?.Info.Id || library.Root != root ||
            (dataset?.Revision ?? 0) != change.Scan || dataset != null && (!dataset.IsGame(game.Abrv) || dataset.Root != root))
            return new(command, "stale");
        if (safety.IsLocked(game) || dataset is { Authoritative: false } or { LockReason: not null })
            return new(command, "blocked");

        bool Current()
        {
            if (Context(root, out var current).Stamp != command.Stamp || library?.Revision != command.Revision ||
                installed != dataset || current?.Type != game.Type) return false;
            if (dataset == null) return true;
            ApplyRoot(current, root);
            return dataset.Sources == SourceKey(current);
        }
        if (!Current()) return new(command, "stale");
        if (projection?.Id != source.CollectionId || projection.Scan != change.Scan) return new(command, "stale");
        var additions = new List<(IMod Mod, bool Included)>();
        if (change.InstalledIds.Length > 0)
        {
            // The inspected projection resolves descriptor first and falls back to aligned paths.
            // Two distinct installed descriptors can legitimately share one physical directory.
            var wanted = change.InstalledIds.ToHashSet(StringComparer.Ordinal);
            var resolved = new Dictionary<string, IMod>();
            foreach (var mod in dataset.Mods)
            {
                token.ThrowIfCancellationRequested();
                if (string.IsNullOrWhiteSpace(mod.DescriptorFile)) continue;
                var id = DescriptorId(game.Type, mod.DescriptorFile);
                if (wanted.Contains(id) && !resolved.TryAdd(id, mod)) return new(command, "blocked");
            }
            foreach (var id in change.InstalledIds)
            {
                if (!resolved.TryGetValue(id, out var mod)) return new(command, "stale");
                if (!mod.IsValid || mod.IsVirtual || mod.Game != game.Type) return new(command, "blocked");
                additions.Add((mod, projection.Included.Contains(id)));
            }
        }

        var result = collections.ChangeMembership(source, additions, change.Positions, Current, beginCommit, token);
        if (result.Status == "changed")
        {
            projection = null;
            library = BuildLibrary(result.Rows, command.Stamp, root, CancellationToken.None);
        }
        return result.Status is "changed" or "unchanged"
            ? new(command, result.Status, library.Revision, command.ActiveId, command.CollectionId)
            : new(command, result.Status);
    }
}
