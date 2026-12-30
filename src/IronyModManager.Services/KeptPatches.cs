using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using IronyModManager.DI;
using IronyModManager.IO.Common;
using IronyModManager.IO.Common.Mods;
using IronyModManager.IO.Common.Readers;
using IronyModManager.Models.Common;
using IronyModManager.Services.Common;
using IronyModManager.Shared;
using NaturalSort.Extension;

namespace IronyModManager.Services;

// The history of deleted collections. The user keeps a patch, links it with another collection or deletes it for good.
public partial class ModCollectionService
{
    /// <inheritdoc />
    public virtual KeptPatch[] GetKeptPatches(string profile)
    {
        lock (serviceLock)
        {
            var entries = Kept(profile, StorageProvider.GetModCollections());
            if (entries.Length == 0) return [];
            var work = new CollectionPatchWork(profile);
            var games = GameService.GetWorkspaceGames().Games.Select(g => g.Game).ToArray();
            return [.. entries.OrderByDescending(e => e.Deleted).Select(entry =>
            {
                var game = games.FirstOrDefault(g => g.Type == entry.Game);
                return Describe(entry, game, work.KeptState(game, entry), work);
            })];
        }
    }

    /// <inheritdoc />
    public virtual int CountKeptPatches(string profile)
    {
        try { return Kept(profile, StorageProvider.GetModCollections()).Length; }
        // It stays in the menu, so that the user learns about it there.
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException) { return -1; }
    }

    /// <inheritdoc />
    public virtual KeptPatch[] FindKeptPatches(IGame game, string profile, string id)
    {
        lock (serviceLock)
        {
            try
            {
                if (GameService.GetSelected()?.Type != game.Type || gameStateSafetyService?.IsLocked(game) != false) return [];
                var rows = StorageProvider.GetModCollections().ToArray();
                var row = rows.SingleOrDefault(r => r.Game == game.Type && r.CollectionId == id);
                var work = new CollectionPatchWork(profile);
                if (row == null || work.Pending) return [];
                var entries = Kept(profile, rows).Where(e => !e.Deleting && Named(e, row)).ToArray();
                if (entries.Length == 0 || !Bare(work, game, row)) return [];
                return [.. entries.Where(e => work.KeptState(game, e) == "found").OrderByDescending(e => e.Deleted)
                    .Select(e => Describe(e, game, "found"))];
            }
            // Without an answer there is no question. The patch stays in the history.
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException) { return []; }
        }
    }

    /// <inheritdoc />
    public virtual CollectionEditOutcome LinkKeptPatch(IGame game, string profile, string id, string kept, bool diagnosticRoot,
        Func<bool> isCurrent, Action beginCommit)
    {
        var writing = false;
        try { return Locked(); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException)
        {
            // Part of it may be saved, so the open collection learns what the profile says now.
            return Failure(ex, writing) with { Rows = writing ? [.. StorageProvider.GetModCollections().Where(c => c.Game == game.Type)] : null };
        }

        // The lock has its own method for the reason given in EditStoredCollections.
        CollectionEditOutcome Locked()
        {
            lock (serviceLock) return Execute();
        }

        CollectionEditOutcome Execute()
        {
            if (GameService.GetSelected()?.Type != game.Type) return new("stale");
            var all = StorageProvider.GetModCollections().ToList();
            var row = all.SingleOrDefault(r => r.Game == game.Type && r.CollectionId == id);
            if (row == null) return new("stale");
            if (gameStateSafetyService?.IsLocked(game) != false) return new("blocked", Reason: "locked");
            var work = new CollectionPatchWork(profile);
            if (diagnosticRoot || work.Pending) return new("unavailable");
            var store = new KeptPatchStore(profile);
            var entry = Kept(profile, all).FirstOrDefault(e => e.Id == kept && e.Game == game.Type && !e.Deleting);
            if (entry == null || !Named(entry, row)) return new("blocked", Reason: "gone");
            using var lease = work.Lock(game);
            if (!Bare(work, game, row)) return new("blocked", Reason: "own");
            var state = work.KeptState(game, entry);
            if (state != "found") return new("blocked", Reason: state == "missing" ? "gone" : state);
            var found = work.FindKept(game, entry);
            if (found == null) return new("blocked", Reason: "foreign");
            if (!IsExclusivePatch(game, string.Empty, entry.Patch, found.Patch, out var shared)) return new("blocked", Reason: "shared", Detail: shared);
            if (!isCurrent()) return new("stale");

            beginCommit();
            writing = true;
            // The folder of the old patch of this collection is gone. Its record goes first, and the collection stays valid without it.
            if (!string.IsNullOrEmpty(row.OwnershipRoot))
            {
                row.OwnershipRoot = null;
                if (!StorageProvider.SetModCollections(all)) throw new IOException("Collections not saved.");
            }
            if (work.Forget(CollectionPatch.Leaf(row), row.OwnershipId) != null) throw new IOException("The old record stayed.");
            // From here on the patch belongs to the collection or to the history. The profile decides which one.
            store.Put(entry with { Owner = found.Owner, Next = row.OwnershipId });
            work.HandOver(found, row.OwnershipId);
            row.PatchDirectoryName = entry.Patch;
            row.OwnershipRoot = found.Root.Id;
            if (!StorageProvider.SetModCollections(all)) throw new IOException("Collections not saved.");
            try { store.Remove(entry); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException) { DIResolver.Get<ILogger>().Error(ex); } // It has no effect any more.
            ForgetSolverState(row.Name);
            return new("changed", Sorted(all, game));
        }
    }

    /// <inheritdoc />
    public virtual CollectionEditOutcome DeleteKeptPatch(string profile, string kept, string state, Action beginCommit)
    {
        var writing = false;
        try { return Locked(); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException) { return Failure(ex, writing); }

        CollectionEditOutcome Locked()
        {
            lock (serviceLock) return Execute();
        }

        CollectionEditOutcome Execute()
        {
            var work = new CollectionPatchWork(profile);
            if (work.Pending) return new("unavailable");
            var entry = Kept(profile, StorageProvider.GetModCollections()).FirstOrDefault(e => e.Id == kept);
            if (entry == null) return new("blocked", Reason: "gone");
            var game = GameService.GetWorkspaceGames().Games.Select(g => g.Game).FirstOrDefault(g => g.Type == entry.Game);
            // The user agreed to what the list said about the folder.
            if (work.KeptState(game, entry) != state) return new("stale");
            var store = new KeptPatchStore(profile);
            if (state is "unknown" or "foreign" or "earlier")
            {
                // Nothing on the disk is touched.
                beginCommit();
                writing = true;
                store.Remove(entry);
                return new("changed");
            }
            if (gameStateSafetyService?.IsLocked(game) != false) return new("blocked", Reason: "locked");
            using var lease = work.Lock(game);
            if (work.KeptState(game, entry) != state) return new("stale");
            // Null after an interrupted deletion that already moved the folder aside.
            var found = work.FindKept(game, entry);
            if (found != null && !IsExclusivePatch(game, string.Empty, entry.Patch, found.Patch, out var shared))
                return new("blocked", Reason: "shared", Detail: shared);

            beginCommit();
            if (found != null)
            {
                entry = entry with { Owner = work.SettleOwner(found, entry.Next ?? found.Owner), Root = found.Root.Id, Place = found.Patch, Next = null, Deleting = true };
                store.Put(entry);
                try { work.SetAside(found); }
                catch
                {
                    store.Put(entry with { Deleting = false });
                    throw;
                }
            }
            writing = true;
            return Finish(game, store, work, entry);
        }
    }

    private CollectionEditOutcome Finish(IGame game, KeptPatchStore store, CollectionPatchWork work, KeptPatchStore.Entry entry)
    {
        // What a program still uses is tried again at the next scan or start, and from the list.
        if (work.EndDeletion(game, entry) is { } rest) return new("changed", Reason: "rest", Detail: rest);
        work.ForgetKept(entry);
        store.Remove(entry);
        return Unregister(game, entry.Patch, null) is { } file ? new("changed", Reason: "left", Detail: file) : new("changed");
    }

    /// <inheritdoc />
    public virtual void SettleKeptPatches(IGame game, string profile)
    {
        lock (serviceLock)
        {
            try
            {
                var store = new KeptPatchStore(profile);
                var entries = store.Read();
                if (entries.Length == 0) return;
                var rows = StorageProvider.GetModCollections().ToArray();
                // A stopped deletion of a collection, or a finished link.
                foreach (var entry in entries.Where(e => e.Used(rows))) store.Remove(entry);
                var work = new CollectionPatchWork(profile);
                if (game == null || work.Pending || gameStateSafetyService?.IsLocked(game) != false) return;
                foreach (var entry in entries.Where(e => e.Game == game.Type && !e.Used(rows)))
                {
                    try { Settle(entry); }
                    catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException) { DIResolver.Get<ILogger>().Error(ex); }
                }

                void Settle(KeptPatchStore.Entry entry)
                {
                    if (work.KeptState(game, entry) != "found")
                    {
                        // The user already agreed to this deletion, and the folder is gone.
                        if (!entry.Deleting || work.KeptState(game, entry) != "missing") return;
                        using var ending = work.Lock(game);
                        if (work.KeptState(game, entry) == "missing") Finish(game, store, work, entry);
                        return;
                    }
                    var places = work.Named(game, entry.Patch);
                    if (entry.Next == null && !entry.Deleting && !Registered(game, entry.Patch, places[0])) return;
                    using var lease = work.Lock(game);
                    if (entry.Deleting && places.Length == 0)
                    {
                        Finish(game, store, work, entry);
                        return;
                    }
                    if (work.FindKept(game, entry) is not { } found) return;
                    // The folder was not moved aside yet, so the deletion did not begin.
                    if (entry.Next != null || entry.Deleting)
                        store.Put(entry with { Owner = work.SettleOwner(found, entry.Next ?? found.Owner), Next = null, Deleting = false });
                    Unregister(game, entry.Patch, found.Patch);
                }
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException) { DIResolver.Get<ILogger>().Error(ex); }
        }
    }

    private static CollectionEditOutcome Failure(Exception ex, bool writing)
    {
        var (reason, detail) = ex.Cause();
        return new(writing ? "failed" : ex is PatchMismatchException ? "mismatch" : "unavailable", Reason: reason, Detail: detail);
    }

    // A row that names the folder uses the patch, whatever the history says.
    private static KeptPatchStore.Entry[] Kept(string profile, IEnumerable<IModCollection> rows)
    {
        var entries = new KeptPatchStore(profile).Read();
        if (entries.Length == 0) return entries;
        var known = rows.ToArray();
        return [.. entries.Where(e => !e.Used(known))];
    }

    // V1 compares the names of collections without upper and lower case.
    private static bool Named(KeptPatchStore.Entry entry, IModCollection row) =>
        entry.Name.Trim().Equals(row.Name.Trim(), StringComparison.OrdinalIgnoreCase);

    // A folder that Irony does not delete is named, so that the user can find it without Irony.
    private static KeptPatch Describe(KeptPatchStore.Entry entry, IGame game, string state, CollectionPatchWork work = null) =>
        new(entry.Id, entry.Name, game?.Abrv ?? entry.Game, entry.Deleted, state, state switch
        {
            "foreign" => work?.Named(game, entry.Patch).FirstOrDefault() ?? entry.Place,
            "earlier" or "unknown" => entry.Place,
            _ => null
        });

    // A patch in a mod folder that is not used now still belongs to the collection.
    private static bool Bare(CollectionPatchWork work, IGame game, IModCollection row) =>
        work.Named(game, CollectionPatch.Leaf(row)).Length == 0 && work.OwnRootKnown(game, row.OwnershipRoot);

    private static IModCollection[] Sorted(IEnumerable<IModCollection> all, IGame game) =>
        [.. all.Where(c => c.Game == game.Type).OrderBy(c => c.Name, StringComparer.OrdinalIgnoreCase.WithNaturalSort())];

    private void KeepPatch(string profile, IModCollection row, string place) => new KeptPatchStore(profile).Put(
        new(row.Game, row.Name, CollectionPatch.Leaf(row), row.OwnershipId, row.OwnershipRoot, place, DateTime.UtcNow));

    private static void ForgetSolverState(string name)
    {
        var patches = DIResolver.Get<IModPatchCollectionService>();
        // It looks for the collection by its name, so a deletion calls this while the collection still exists.
        try { patches.InvalidatePatchModState(name); }
        catch (InvalidDataException) { } // Two collections of v1 can have one name.
        patches.ResetPatchStateCache();
    }

    // The file that makes the game and its launcher see the patch. Apply writes it again when a collection uses the patch.
    private string Registration(IGame game, string leaf, string folder) => game.HasDescriptorFiles
        ? Path.GetFullPath(Path.Combine(game.UserDirectory, GeneratePatchModDescriptor([], game, leaf).DescriptorFile))
        : folder == null ? null : Path.Combine(folder, Shared.Constants.DescriptorJsonMetadata);

    private bool Registered(IGame game, string leaf, string folder) =>
        Registration(game, leaf, folder) is { } file && PatchOwnership.Exists(file, false);

    // Returns the file that could not be proven or removed.
    private string Unregister(IGame game, string leaf, string folder)
    {
        var file = Registration(game, leaf, folder);
        try
        {
            if (file == null || !PatchOwnership.Exists(file, false)) return null;
            var proof = game.HasDescriptorFiles ? ReadPatchRegistration(game, leaf, file, folder == null, out var attributes)
                : ReadPatchDescriptor(file, out _, out attributes);
            new FileRetry(default).Run(() => DescriptorPin.Remove(file, proof, attributes));
            return null;
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            DIResolver.Get<ILogger>().Error(ex);
            return file;
        }
    }
}
