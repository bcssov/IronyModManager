using System;
using System.Linq;
using System.Text.Json.Serialization;
using System.Threading;
using IronyModManager.Services.Common;

namespace IronyModManager.Application;

public sealed record CollectionEdit(
    [property: JsonRequired] Guid Attempt,
    [property: JsonRequired] Guid WorkspaceId,
    [property: JsonRequired] string Stamp,
    [property: JsonRequired] string GameId,
    [property: JsonRequired] Guid Revision,
    [property: JsonRequired] string ActiveId,
    [property: JsonRequired] string CollectionId,
    [property: JsonRequired] string Operation,
    [property: JsonRequired] string Name,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] MembershipChange Membership = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] OrderMove Move = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] long? SortScan = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] Guid? FilterId = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] Guid? Inspection = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] Guid? ImportTicket = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string Kept = null)
{
    public bool Matches(CollectionEdit other) => this with { Membership = null, Move = null } == other with { Membership = null, Move = null } &&
        (Move == null ? other.Move == null : other.Move != null && Move.Destination == other.Move.Destination &&
            Move.Positions.SequenceEqual(other.Move.Positions)) &&
        (Membership == null ? other.Membership == null : other.Membership != null &&
            Membership.Scan == other.Membership.Scan && other.Membership.InstalledIds != null && other.Membership.Positions != null &&
            Membership.InstalledIds.SequenceEqual(other.Membership.InstalledIds) && Membership.Positions.SequenceEqual(other.Membership.Positions));
}

public sealed record OrderMove([property: JsonRequired] int[] Positions, [property: JsonRequired] int Destination);

public sealed record MembershipChange(
    [property: JsonRequired] long Scan,
    [property: JsonRequired] string[] InstalledIds,
    [property: JsonRequired] int[] Positions);

public sealed record CollectionEditResult(CollectionEdit Command, string Status, Guid? Revision = null,
    string ActiveId = null, string TargetId = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string Reason = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string Detail = null);

public sealed partial class GameWorkspace
{
    private readonly CollectionHistory history = new();
    private bool recoveryRequired;

    public void RecoverCollectionWork(string profile)
    {
        lock (selectionLock) collections.RecoverCollectionWork(profile);
    }

    public CollectionEditResult EditCollection(CollectionEdit command, DiscoveryRoot root, string profile,
        Action beginCommit, CancellationToken token)
    {
        lock (selectionLock)
        {
            if (reconciling) return new(command, "stale");
            var result = EditCore(command, root, profile, beginCommit, token);
            if (!recoveryRequired) return result;
            return new(command, result.Status == "changed" ? "cleanup" : "recovery", Detail: result.Detail);
        }
    }

    public bool RecoveryRequired => recoveryRequired;

    public static void ValidateEdit(CollectionEdit command)
    {
        if (command.Attempt == Guid.Empty || command.WorkspaceId == Guid.Empty || command.Revision == Guid.Empty ||
            !ValidId(command.Stamp) || command.GameId is not { Length: > 0 and <= 64 } ||
            command.ActiveId != null && !ValidId(command.ActiveId) ||
            command.CollectionId != null && !ValidId(command.CollectionId) ||
            command.Operation is not ("create" or "rename" or "duplicate" or "delete" or "deleteKeep" or "linkKept" or "add" or "remove" or "move" or "sortAsc" or "sortDesc" or "undo" or "redo" or "toggleAll" or "uncheck" or "deselectAll" or "removeVirtual" or "importOrder" or "patchOn" or "patchOff" or "patchDelete") ||
            (command.Operation == "linkKept" ? !ValidId(command.Kept) : command.Kept != null) ||
            (command.Operation == "importOrder" ? command.ImportTicket == null || command.ImportTicket == Guid.Empty : command.ImportTicket != null) ||
            (command.Operation is "removeVirtual" or "importOrder" ? command.Inspection == null || command.Inspection == Guid.Empty || command.ActiveId != command.CollectionId : command.Inspection != null) ||
            (command.Operation == "toggleAll" || command.Operation == "uncheck" ? command.FilterId is null || command.FilterId == Guid.Empty : command.FilterId != null && (command.Operation != "add" || command.FilterId == Guid.Empty)) ||
            (command.Operation is "undo" or "redo" or "toggleAll" or "uncheck" or "deselectAll" or "patchOn" or "patchOff" or "patchDelete" or "linkKept" && command.CollectionId != command.ActiveId) ||
            !ValidMembership(command) ||
            (command.Operation is "sortAsc" or "sortDesc" ? command.SortScan is not > 0 ||
                command.ActiveId == null || command.ActiveId != command.CollectionId : command.SortScan != null) ||
            (command.Operation == "move" ? command.Move is not { Positions: { Length: > 0 and <= 80 } positions, Destination: > 0 } ||
                command.ActiveId == null || command.ActiveId != command.CollectionId ||
                positions.Any(p => p < 1) || positions.Distinct().Count() != positions.Length : command.Move != null) ||
            command.Operation != "create" && command.CollectionId == null ||
            (command.Operation is "create" or "rename") != (command.Name != null) || command.Name?.Length > 256)
            throw new DiscoveryException("invalid", "Invalid collection edit.");
    }

    private CollectionEditResult EditCore(CollectionEdit command, DiscoveryRoot root, string profile,
        Action beginCommit, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        ValidateEdit(command);
        if (recoveryRequired) return new(command, "recovery");
        var context = Context(root, out var game);
        if (game == null || workspaceId != command.WorkspaceId || game.Abrv != command.GameId ||
            context.Stamp != command.Stamp || library?.Stamp != command.Stamp ||
            library.Revision != command.Revision || library.Active?.Info.Id != command.ActiveId)
            return new(command, "stale");

        var entries = library.Entries;
        var index = Array.FindIndex(entries, e => e.Info.Id == command.CollectionId);
        if (command.CollectionId != null && index < 0) return new(command, "stale");
        var source = index < 0 ? null : entries[index].Model;
        if (command.Operation is "toggleAll" or "undo" or "redo" || command.Membership != null || command.Move != null || command.SortScan != null) return ChangeMembership(command, root, game, source, beginCommit, token);
        if (!Drain()) return new(command, "failed");
        var name = command.Name?.Trim();
        if (name != null && (name.Length == 0 || name.Any(char.IsControl))) return new(command, "invalidName");
        if (command.Operation == "rename" && name == source.Name)
            return new(command, "unchanged", library.Revision, command.ActiveId, command.CollectionId);
        if (command.Operation is "patchOn" or "patchOff" && source.PatchModEnabled == (command.Operation == "patchOn"))
            return new(command, "unchanged", library.Revision, command.ActiveId, command.CollectionId);
        var names = entries.Select(e => e.Model.Name.Trim()).ToHashSet(StringComparer.OrdinalIgnoreCase);
        if (command.Operation == "duplicate")
        {
            var suffix = 1;
            do name = $"{source.Name.Trim()} ({suffix++})"; while (names.Contains(name));
        }
        else if (name != null && entries.Any(e => (command.Operation != "rename" || e.Model != source) &&
            string.Equals(e.Model.Name.Trim(), name, StringComparison.OrdinalIgnoreCase))) return new(command, "collision");

        var returned = command.Operation is "duplicate" or "delete" or "deleteKeep" or "patchDelete" ? LinkPatch(game, profile, root, source) : null;
        bool Current() => Context(root, out _).Stamp == command.Stamp && library?.Revision == command.Revision;
        var result = command.Operation == "linkKept"
            ? collections.LinkKeptPatch(game, profile, command.CollectionId, command.Kept, context.OverrideDirectory != null, Current, beginCommit)
            : collections.EditStoredCollections(game,
            entries.Select(e => (e.Info.Id, e.Model.Name, e.Info.Selected)).ToArray(), index,
            command.Operation, name, profile, context.OverrideDirectory != null,
            Current, beginCommit, token);
        recoveryRequired = result.RecoveryRequired;
        patchAnswer = null;
        keptCount = null;
        if (returned != null && result.Status is "mismatch" or "unavailable") result = new("mismatch", Reason: returned.Reason, Detail: returned.Detail, RecoveryRequired: result.RecoveryRequired);
        if (command.Operation == "linkKept" && result.Status == "failed")
        {
            var stored = result.Rows?.FirstOrDefault(row => row.CollectionId == command.CollectionId);
            foreach (var entry in library.Entries.Where(e => stored != null && e.Info.Id == command.CollectionId))
                (entry.Model.OwnershipRoot, entry.Model.PatchDirectoryName) = (stored.OwnershipRoot, stored.PatchDirectoryName);
            return new(command, result.Status, Reason: result.Reason, Detail: result.Detail);
        }
        if (result.Rows == null) return new(command, result.Status, Reason: result.Reason, Detail: result.Detail);

        projection = null;
        // Undo holds only the mods and their order. A change of the patch leaves both as they are.
        var patch = command.Operation is "patchOn" or "patchOff" or "patchDelete" or "linkKept";
        if (!patch) history.Clear();
        library = BuildLibrary(result.Rows, command.Stamp, root, CancellationToken.None);
        var target = command.Operation switch
        {
            "delete" or "deleteKeep" => library.Active?.Info.Id,
            "rename" or "patchOn" or "patchOff" or "patchDelete" or "linkKept" => command.CollectionId,
            _ => result.CreatedId
        };
        if (command.Operation is "create" or "rename" or "duplicate") OfferKept(game, profile, root, target);
        else if (keptOffer?.Collection == command.CollectionId) keptOffer = null;
        return new(command, result.Status, library.Revision, library.Active?.Info.Id, target, result.Reason, result.Detail);
    }
}
