using System;
using System.IO;
using System.Linq;
using System.Threading;
using IronyModManager.IO.Common;
using IronyModManager.Models.Common;
using IronyModManager.Shared;

namespace IronyModManager.Services;

// What happens on the disk to the patch of a deleted collection. Its owner stays recorded beside the folder, so no other
// collection, merge or import can take it. Every caller holds the lease, except where only the state is read.
internal sealed partial class CollectionPatchWork
{
    // The deletion renames the folder first, so a file that a program uses stops it before anything is lost.
    private static string Aside(OwnershipSlot kept) => Path.Combine(kept.Root.Path, ".irony-stage-" + kept.Owner.ToString("N"));

    /// <summary>Found, missing, earlier when its mod folder is not one of those set now, foreign when another folder has the name, or unknown when the place cannot be read.</summary>
    public string KeptState(IGame game, KeptPatchStore.Entry entry)
    {
        try
        {
            if (string.IsNullOrWhiteSpace(game?.UserDirectory)) return "unknown";
            if (entry.Deleting && Interrupted(game, entry) != null) return "found";
            var places = Named(game, entry.Patch);
            return places.Length == 0 ? OwnRootKnown(game, entry.Root) ? "missing" : "earlier" : Proven(game, entry, places) == null ? "foreign" : "found";
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return "unknown"; }
    }

    private PhysicalRoot[] PhysicalRoots(IGame game)
    {
        var data = PatchCompatibility.RootId(game.UserDirectory);
        return [.. Roots(game).Select(root => new PhysicalRoot(game.UserDirectory, data, root, PatchCompatibility.RootId(root))).DistinctBy(r => r.Id)];
    }

    // The random owner, the exact name and the marker, in one place only. The data folder may have been moved or restored.
    private OwnershipSlot Proven(IGame game, KeptPatchStore.Entry entry, string[] places)
    {
        if (places.Length != 1 || PatchCompatibility.IsLink(new DirectoryInfo(places[0]))) return null;
        var root = PhysicalRoots(game).Single(r => r.Path == Path.GetDirectoryName(places[0]));
        return Owned(entry, root);
    }

    private OwnershipSlot Owned(KeptPatchStore.Entry entry, PhysicalRoot root)
    {
        foreach (var owner in new[] { entry.Owner, entry.Next }.OfType<Guid>())
        {
            var target = new OwnershipSlot(root, entry.Patch, owner, null);
            try
            {
                ownership.VerifyCommitted(target);
                return target;
            }
            catch (PatchCompatibilityException) { }
        }
        return null;
    }

    private OwnershipSlot Interrupted(IGame game, KeptPatchStore.Entry entry) => PhysicalRoots(game)
        .Select(root => Owned(entry, root)).FirstOrDefault(slot => slot != null && !Exists(slot.Patch, true) && Exists(Aside(slot), true));

    /// <summary>The kept folder with its proof, or null. Its content must be free of links and of names that only Irony uses.</summary>
    public OwnershipSlot FindKept(IGame game, KeptPatchStore.Entry entry)
    {
        var kept = Proven(game, entry, Named(game, entry.Patch));
        if (kept != null) CheckTree(kept.Patch, CancellationToken.None);
        return kept;
    }

    /// <summary>Whether the folder that holds the patch of a collection is one that is used now.</summary>
    public bool OwnRootKnown(IGame game, string stored) =>
        string.IsNullOrEmpty(stored) || PhysicalRoots(game).Any(r => r.Id == stored);

    /// <summary>Proves the patch of a collection that is about to be deleted without it.</summary>
    public void CheckKeep(IModCollection row, string source)
    {
        var root = locked.First(r => r.Path == Path.GetDirectoryName(source));
        if (row.OwnershipRoot != root.Id) throw new PatchMismatchException();
        ownership.VerifyCommitted(new OwnershipSlot(root, Path.GetFileName(source), row.OwnershipId, null));
        CheckTree(source, CancellationToken.None);
    }

    public void HandOver(OwnershipSlot kept, Guid owner) => ownership.HandOver(kept, owner, SequentialGuidGenerator.Shared.Next());

    /// <summary>Clears what an interrupted link left beside the folder and returns who owns it now.</summary>
    public Guid SettleOwner(OwnershipSlot kept, Guid next)
    {
        ownership.ForgetUnfinished(kept with { Owner = next });
        return kept.Owner;
    }

    /// <summary>Moves the folder aside. Nothing is lost when this fails.</summary>
    public void SetAside(OwnershipSlot kept)
    {
        ownership.VerifyCommitted(kept);
        CheckTree(kept.Patch, CancellationToken.None);
        if (Exists(Aside(kept), true)) throw new IOException("Occupied staging path.");
        new FileRetry(CancellationToken.None).Run(() => Directory.Move(kept.Patch, Aside(kept)));
    }

    /// <summary>Ends a permanent deletion. It can be repeated until nothing is left.</summary>
    /// <returns>The folder that could not be removed yet, or null.</returns>
    public string EndDeletion(IGame game, KeptPatchStore.Entry entry)
    {
        foreach (var root in PhysicalRoots(game))
        {
            var kept = Owned(entry, root);
            if (kept == null) continue;
            // It was not moved aside, so nothing of it is deleted.
            if (Exists(kept.Patch, true)) return kept.Patch;
            var aside = Aside(kept);
            try
            {
                if (Exists(aside, true))
                {
                    // The marker goes last, so an empty folder is the only one without it.
                    if (Directory.EnumerateFileSystemEntries(aside).Any() &&
                        !PatchOwnership.Matches(Path.Combine(aside, PatchCompatibility.EmbeddedFile), ownership.Marker))
                        throw new PatchCompatibilityException();
                    CheckTree(aside, CancellationToken.None);
                    new FileRetry(CancellationToken.None).Run(() => DeleteFolder(aside));
                }
                ownership.Release(kept, ownership.VerifyCommitted(kept), false);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return aside; }
        }
        return null;
    }

    /// <summary>Removes the record of a folder that does not exist any more.</summary>
    public void ForgetKept(KeptPatchStore.Entry entry)
    {
        foreach (var owner in new[] { entry.Owner, entry.Next }.OfType<Guid>()) Forget(entry.Patch, owner);
    }
}
