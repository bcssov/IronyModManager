using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using IronyModManager.IO.Common;
using IronyModManager.Models.Common;
using IronyModManager.Services.Common;
using IronyModManager.Shared;

namespace IronyModManager.Services;

public partial class ModCollectionService
{
    /// <inheritdoc />
    public virtual ReturnedPatch[] LinkReturnedPatches(IGame game, string profile, string id = null, GameStateLockInfo revalidationLock = null)
    {
        var returned = new List<IModCollection>();
        try { return LinkLocked(game, profile, id, revalidationLock, returned); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // A record that was already written stays. It names this collection, so the next time continues from there.
            var (reason, detail) = ex.Cause();
            return [.. returned.Select(row => new ReturnedPatch(row.CollectionId, row.Name, null, reason ?? "unchecked", detail))];
        }
    }

    // The lock has its own method for the reason given in EditStoredCollections.
    private ReturnedPatch[] LinkLocked(IGame game, string profile, string id, GameStateLockInfo revalidationLock, List<IModCollection> returned)
    {
        lock (serviceLock)
        {
            if (GameService.GetSelected()?.Type != game.Type) return [];
            var all = StorageProvider.GetModCollections().ToList();
            var work = new CollectionPatchWork(profile);
            returned.AddRange(all.Where(c => c.Game == game.Type && string.IsNullOrEmpty(c.OwnershipRoot) &&
                (id == null || c.CollectionId == id)).ToArray().Where(c => work.Named(game, c.PatchDirectoryName).Length > 0));
            if (returned.Count == 0) return [];

            var answers = returned.Select(row => Check(row, out _, out _)).ToArray();
            if (answers.All(a => a.Reason != null)) return answers;
            using var lease = work.Lock(game);
            for (var i = 0; i < answers.Length; i++)
            {
                if (answers[i].Reason != null) continue;
                // Everything again, right before the write.
                answers[i] = Check(returned[i], out var target, out var directory);
                if (answers[i].Reason != null) continue;
                work.Link(target, directory);
                returned[i].OwnershipRoot = target.Root.Id;
                answers[i] = answers[i] with { Root = target.Root.Id };
            }
            if (answers.Any(a => a.Root != null) && !StorageProvider.SetModCollections(all)) throw new IOException("Collections not saved.");
            return answers;

            // One folder that cannot be read does not stop the others.
            ReturnedPatch Check(IModCollection row, out OwnershipSlot target, out string directory)
            {
                try { return Inspect(row, out target, out directory); }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                {
                    target = null;
                    directory = null;
                    var (reason, detail) = ex.Cause();
                    return new(row.CollectionId, row.Name, null, reason ?? "unchecked", detail);
                }
            }

            ReturnedPatch Inspect(IModCollection row, out OwnershipSlot target, out string directory)
            {
                target = null;
                directory = null;
                ReturnedPatch Answer(string reason, string detail = null) => new(row.CollectionId, row.Name, null, reason, detail);
                if (revalidationLock == null ? gameStateSafetyService?.IsLocked(game) != false
                    : gameStateSafetyService?.IsCurrentRevalidation(game, revalidationLock) != true) return Answer("locked");
                if (work.Pending) return Answer("pending");
                var found = work.Named(game, row.PatchDirectoryName);
                if (found.Length == 0) return Answer("gone");
                if (work.Refusal(game, row, found, out target, out directory) is var (reason, detail)) return Answer(reason, detail);
                return IsExclusivePatch(game, row.CollectionId, row.PatchDirectoryName, found[0], out var shared) ? Answer(null) : Answer("shared", shared);
            }
        }
    }
}
