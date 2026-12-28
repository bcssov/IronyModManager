using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using IronyModManager.Models.Common;
using IronyModManager.Services.Common;

namespace IronyModManager.Application;

public sealed partial class GameWorkspace
{
    private IWorkingCollections working;
    private string catalogProfile;

    public SaveProgress WorkingStatus(string profile, bool flush)
    {
        lock (selectionLock)
        {
            working ??= collections.WorkingCollections(profile, false);
            catalogProfile = profile;
            if (flush) working.Flush();
            return working.Status;
        }
    }

    public bool Drain()
    {
        lock (selectionLock) return working?.Flush() != false;
    }

    private static bool ValidMembership(CollectionEdit command)
    {
        if (command.Operation == "removeVirtual")
            return command.Membership is { Scan: > 0, InstalledIds.Length: 0, Positions: [> 0] };
        if (command.Operation is "deselectAll" or "importOrder")
            return command.Membership is { Scan: > 0, InstalledIds.Length: 0, Positions.Length: 0 };
        if (command.Operation is not ("add" or "remove" or "uncheck")) return command.Membership == null;
        if (command.Membership is not { InstalledIds: { } ids, Positions: { } positions, Scan: >= 0 } change)
            return false;
        return command.Operation is "add" or "uncheck"
            ? change.Scan > 0 && positions.Length == 0 && ids.Length is > 0 and <= 80 &&
              ids.All(ValidId) && ids.Distinct().Count() == ids.Length
            : ids.Length == 0 && positions.Length is > 0 and <= 80 && positions.All(i => i > 0) &&
              positions.Distinct().Count() == positions.Length;
    }

    private CollectionEditResult ChangeMembership(CollectionEdit command, DiscoveryRoot root, IGame game,
        IModCollection source, Action beginCommit, CancellationToken token)
    {
        var change = command.Membership;
        var scan = change?.Scan ?? command.SortScan ?? (command.FilterId != null ? installed?.Revision : null);
        var dataset = installed;
        if (command.CollectionId != library.Active?.Info.Id || library.Root != root ||
            scan != null && ((dataset?.Revision ?? 0) != scan || dataset != null && (!dataset.IsGame(game.Abrv) || dataset.Root != root)))
            return new(command, "stale");
        if (safety.IsLocked(game) || scan != null && dataset is { LockReason: not null })
            return new(command, "blocked", Reason: "locked");
        if (scan != null && dataset is { Authoritative: false }) return new(command, "blocked", Reason: "unchecked");

        bool Current()
        {
            if (Context(root, out var current).Stamp != command.Stamp || library?.Revision != command.Revision ||
                scan != null && installed != dataset || current?.Type != game.Type) return false;
            if (scan == null || dataset == null) return true;
            ApplyRoot(current, root);
            return dataset.Sources == SourceKey(current);
        }
        if (!Current()) return new(command, "stale");
        if (projection?.Id != source.CollectionId || scan != null && projection.Scan != scan) return new(command, "stale");
        if (command.Operation == "removeVirtual")
        {
            if (projection.Inspection != command.Inspection) return new(command, "stale");
            var position = change.Positions[0];
            if (position > projection.Rows.Length) return new(command, "stale");
            // Resolve builds canonical rows before filtering. Never expand to equivalent siblings.
            var row = projection.Rows[position - 1];
            if (row.Position != position || row.Availability != "missing" || !row.Mod.IsVirtual || row.Id != null)
                return new(command, "blocked", Reason: "mod");
        }
        var additions = new List<(IMod Mod, bool Included)>();
        var positions = change?.Positions ?? command.Move?.Positions ?? [];
        List<StoredMember> restore = null;
        if (command.Operation == "importOrder")
        {
            var plan = clipboardPlan;
            if (plan == null || plan.Ticket != command.ImportTicket || !PlanCurrent(plan) ||
                projection.Inspection != command.Inspection || !plan.Applicable) return new(command, "stale");
            clipboardPlan = null;
            ApplyRoot(game, root);
            if (dataset.Plan?.MatchesCatalog(game, dataset.Mods, token) != true) return new(command, "stale");
            restore = plan.Next;
        }
        else if (command.Operation is "undo" or "redo")
        {
            restore = history.Preview(command.Operation == "undo", source.Members);
            if (restore == null) return new(command, "stale");
        }
        else if (command.Operation == "deselectAll")
        {
            // The complete projection resolves nonvirtual occurrences, including invalid descriptors.
            positions = projection.Rows.Where(row =>
            {
                token.ThrowIfCancellationRequested();
                return row.Id != null;
            }).Select(row => row.Position).ToArray();
        }
        else if (command.FilterId is Guid filter)
        {
            var matches = dataset?.Reviewed(filter, command.Revision, token);
            if (matches == null || scan == null) return new(command, "stale");
            var bulk = command.Operation == "toggleAll";
            if (bulk && matches.Any(m => m.Id == null)) return new(command, "blocked", Reason: "ambiguous");
            if (!bulk)
            {
                var byId = matches.Where(m => m.Id != null).ToDictionary(m => m.Id);
                if (change.InstalledIds.Any(id => !byId.ContainsKey(id))) return new(command, "stale");
                matches = change.InstalledIds.Select(id => byId[id]).ToArray();
            }
            if (matches.Any(m => m.Mod.Game != game.Type)) return new(command, "blocked", Reason: "mod");
            var remove = bulk ? matches.All(m => projection.Included.Contains(m.Id)) : command.Operation == "uncheck";
            if (remove)
            {
                var ids = matches.Select(m => m.Id).ToHashSet();
                positions = projection.Rows.Where(r => ids.Contains(r.Id)).Select(r => r.Position).ToArray();
                if (positions.Length == 0) return new(command, "stale");
            }
            else additions.AddRange(matches.Select(m => (m.Mod, projection.Included.Contains(m.Id))));
        }
        else if (change?.InstalledIds.Length > 0)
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
                if (wanted.Contains(id) && !resolved.TryAdd(id, mod)) return new(command, "blocked", Reason: "ambiguous");
            }
            foreach (var id in change.InstalledIds)
            {
                if (!resolved.TryGetValue(id, out var mod)) return new(command, "stale");
                if (!mod.IsValid || mod.IsVirtual || mod.Game != game.Type)
                    return new(command, "blocked", Reason: "mod", Detail: mod.Name);
                additions.Add((mod, projection.Included.Contains(id)));
            }
        }

        var result = collections.ChangeMembership(source, additions, positions,
            Current, beginCommit, token, command.Move?.Destination,
            command.SortScan != null ? projection.Rows.Select(row => row.Mod.Name).ToArray() : null, command.Operation == "sortDesc",
            restore, command.FilterId != null || command.Operation == "deselectAll", working,
            working == null ? null : library.Entries.Select(e => e.Model).ToArray());
        if (result.Status == "changed")
        {
            history.Committed(source.CollectionId, command.Operation, source.Members, result.Rows.Single(c => c.CollectionId == source.CollectionId).Members);
            projection = null;
            library = BuildLibrary(result.Rows, command.Stamp, root, CancellationToken.None);
        }
        return result.Status is "changed" or "unchanged"
            ? new(command, result.Status, library.Revision, command.ActiveId, command.CollectionId)
            : new(command, result.Status, Reason: result.Reason, Detail: result.Detail);
    }
}
