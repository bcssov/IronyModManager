using System;
using System.Collections.Generic;
using System.Linq;
using IronyModManager.Models.Common;
using IronyModManager.Services.Common;

namespace IronyModManager.Application;

// A patch folder that comes back, for example from a backup, belongs to its collection again.
public sealed partial class GameWorkspace
{
    private volatile ReturnedPatch[] patchNotes = [];
    private HashSet<ReturnedPatch> knownRefusals = [];

    /// <summary>The latest linked and refused folders. Notifications can be merged, so each one carries all of them.</summary>
    public ReturnedPatch[] PatchNotes => patchNotes;

    private void Tell(IEnumerable<ReturnedPatch> patches)
    {
        var notes = patches.Select(p => p with { Note = Guid.NewGuid() }).ToArray();
        if (notes.Length == 0) return;
        patchNotes = [.. patchNotes.Concat(notes).TakeLast(16)];
        InventoryChanged?.Invoke();
    }

    // Before an action that needs the patch of one collection. Returns the refusal, so that the action can name it.
    private ReturnedPatch LinkPatch(IGame game, string profile, DiscoveryRoot root, IModCollection row)
    {
        if (row == null || !string.IsNullOrEmpty(row.OwnershipRoot) || root != null || recoveryRequired || !Drain()) return null;
        return Adopt(collections.LinkReturnedPatches(game, profile, row.CollectionId)).FirstOrDefault();
    }

    // After a scan. The same refusal is told once, not after every Refresh.
    private void LinkPatches(IGame game, GameStateLockInfo check)
    {
        var refused = Adopt(collections.LinkReturnedPatches(game, catalogProfile, null, check));
        Tell(refused.Where(p => !knownRefusals.Contains(p)));
        knownRefusals = [.. refused];
    }

    // The open rows learn their owner in place. Members, revision and Undo stay as they are.
    private ReturnedPatch[] Adopt(ReturnedPatch[] returned)
    {
        foreach (var patch in returned.Where(p => p.Root != null))
        {
            foreach (var entry in library?.Entries.Where(e => e.Info.Id == patch.Id) ?? []) entry.Model.OwnershipRoot = patch.Root;
            patchAnswer = null;
        }
        Tell(returned.Where(p => p.Root != null));
        return [.. returned.Where(p => p.Root == null && p.Reason != "gone")];
    }
}
