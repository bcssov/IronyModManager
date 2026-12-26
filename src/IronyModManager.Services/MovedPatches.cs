using System;
using System.IO;
using System.Linq;
using IronyModManager.Models.Common;
using IronyModManager.Services.Common;

namespace IronyModManager.Services;

public partial class ModCollectionService
{
    /// <inheritdoc />
    public virtual bool AcceptMovedPatches(IGame game, string profile, GameStateLockInfo revalidationLock = null)
    {
        try { return AcceptLocked(game, profile, revalidationLock); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return false; }
    }

    // The lock has its own method for the reason given in EditStoredCollections.
    private bool AcceptLocked(IGame game, string profile, GameStateLockInfo revalidationLock)
    {
        lock (serviceLock)
        {
            if (GameService.GetSelected()?.Type != game.Type || (revalidationLock == null
                ? gameStateSafetyService?.IsLocked(game) != false
                : gameStateSafetyService?.IsCurrentRevalidation(game, revalidationLock) != true)) return false;
            var all = StorageProvider.GetModCollections().ToList();
            // A row without a stored binding never had a verified v2 patch. A later folder grants it nothing.
            var rows = all.Where(c => c.Game == game.Type && !string.IsNullOrEmpty(c.OwnershipRoot)).ToArray();
            var work = new CollectionPatchWork(profile);
            if (rows.Length == 0 || work.Pending || work.Relocated(game, rows).Length == 0) return false;

            using var lease = work.Lock(game);
            if (work.Pending) return false;
            var changed = false;
            foreach (var (row, root) in work.Relocated(game, rows))
            {
                var leaf = CollectionPatch.Leaf(row);
                if (!ExclusivePatch(game, row.CollectionId, leaf, Path.Combine(root.Path, leaf)) || !work.Belongs(row, root)) continue;
                row.OwnershipRoot = root.Id;
                changed = true;
            }
            return changed && StorageProvider.SetModCollections(all);
        }
    }
}
