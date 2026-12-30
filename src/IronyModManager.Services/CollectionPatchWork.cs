using System;
using IronyModManager.Shared;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading;
using IronyModManager.Models.Common;
using IronyModManager.IO.Common;

namespace IronyModManager.Services;

// One outstanding directory effect under the profile lock. The atomic profile is the commit record.
internal sealed partial class CollectionPatchWork(string profile)
{
    private sealed record Plan(Guid Token, string Game, string Root, string Key, string Id, bool Delete,
        // Keep names the deletion of a patch whose collection stays. The collection then loses its binding.
        Guid Owner, string RootId, Guid OwnerTransaction, string DirectoryId, bool Keep = false);
    private readonly PatchOwnership ownership = new();
    private PhysicalRoot[] locked = [];
    private OwnershipSlot slot;
    public string NewBinding => plan?.Delete == false ? plan.RootId : null;

    public IDisposable Lock(IGame game, bool optional = false) => Lock(game, optional, false);

    // As in v1, a custom folder is only read as long as it holds no patch that changes. Lock again before such a change.
    public IDisposable LockForRun(IGame game) => Lock(game, false, false, true);

    // Only a merge interrupted before direct source discovery still owns artifacts under irony-mod.
    private IDisposable Lock(IGame game, bool optional, bool registrations, bool readCustom = false)
    {
        if (optional && (string.IsNullOrEmpty(game.UserDirectory) || !Directory.Exists(game.UserDirectory))) return null;
        var dataId = PatchCompatibility.RootId(game.UserDirectory);
        locked = Roots(game).Select(r => new PhysicalRoot(game.UserDirectory, dataId, r, PatchCompatibility.RootId(r))).ToArray();
        if (registrations)
        {
            var registry = Path.Combine(game.UserDirectory,Shared.Constants.JsonModDirectory);
            locked = [.. locked, new PhysicalRoot(game.UserDirectory,dataId,registry,PatchCompatibility.RootId(registry))];
        }
        // Workshop-only games have no mod root. The game data must stay leased even so.
        if (locked.Length == 0 && !game.HasDescriptorFiles)
            return new PatchCompatibility().Acquire(new PatchTarget(Path.Combine(game.UserDirectory, Shared.Constants.ModDirectory), null,
                OptionalRoot: true, GameData: game.UserDirectory));
        var custom = readCustom && !string.IsNullOrWhiteSpace(game.CustomModDirectory) ? locked[^1].Path : null;
        return ownership.Acquire(locked, reading: custom);
    }
    private readonly string journal = Path.Combine(profile, "collection-work.json");
    private Plan plan;
    private bool published;
    private bool stagedCopy;
    private string Live => Path.Combine(plan.Root, plan.Key);
    private string Stage => Path.Combine(plan.Root, ".irony-stage-" + plan.Token.ToString("N"));
    private string Proof => ".irony-copy-" + plan.Token.ToString("N");
    public bool Pending => Exists(journal, false);
    public bool Prepared => plan != null;
    public bool Admitted { get; private set; }

    private bool Exists(string path, bool directory)
    {
        try
        {
            var flags = File.GetAttributes(path);
            if (flags.HasFlag(FileAttributes.Directory) != directory ||
                PatchCompatibility.IsLink(directory ? new DirectoryInfo(path) : new FileInfo(path)))
                throw new IOException("Unexpected patch artifact.");
            return true;
        }
        catch (FileNotFoundException) { return false; }
    }

    private IEnumerable<string> Roots(IGame game)
    {
        string Root(string path)
        {
            if (string.IsNullOrWhiteSpace(path) || !Path.IsPathFullyQualified(path))
                throw new IOException("The patch root is unknown.");
            var directory = new DirectoryInfo(path);
            // A link is followed once. The leases and every identity belong to its real location.
            for (var current = new DirectoryInfo(PatchCompatibility.Physical(directory.FullName)); current != null; current = current.Parent)
                if (!Exists(current.FullName, true)) throw new IOException("Patch root not accessible.");
            // Directory.Exists alone cannot distinguish a missing child from an inaccessible parent.
            using var entries = directory.EnumerateFileSystemInfos().GetEnumerator();
            entries.MoveNext();
            return Path.TrimEndingDirectorySeparator(directory.FullName);
        }

        var user = Root(game.UserDirectory);
        var standard = Path.Combine(user, "mod");
        if (Exists(PatchCompatibility.Physical(standard), true)) yield return Root(standard);
        if (!string.IsNullOrWhiteSpace(game.CustomModDirectory)) yield return Root(game.CustomModDirectory);
    }

    public string Find(IGame game, string key)
    {
        if (!CollectionPatch.Valid(key) || key.Length == CollectionPatch.Prefix.Length || key.EndsWith('.'))
            throw new IOException("Ambiguous physical name.");
        string result = null;
        foreach (var root in Roots(game).DistinctBy(PatchCompatibility.RootId))
        {
            var candidate = Path.Combine(root, key);
            if (!Exists(candidate, true)) continue;
            if (result != null) throw new IOException("Multiple patch locations.");
            result = candidate;
        }
        return result;
    }

    // Finds collections whose patch exists in one configured root, but not in the folder their profile row names.
    // The data folder was then moved, or restored from a copy. Nothing is written here.
    public (IModCollection Row, PhysicalRoot Root)[] Relocated(IGame game, IEnumerable<IModCollection> rows)
    {
        var dataId = PatchCompatibility.RootId(game.UserDirectory);
        var roots = Roots(game).Select(r => new PhysicalRoot(game.UserDirectory, dataId, r, PatchCompatibility.RootId(r)))
            .DistinctBy(r => r.Id).ToArray();
        var moved = new List<(IModCollection, PhysicalRoot)>();
        foreach (var row in rows)
        {
            var leaf = CollectionPatch.Leaf(row);
            if (!CollectionPatch.Valid(leaf) || leaf.Length == CollectionPatch.Prefix.Length || leaf.EndsWith('.')) continue;
            try
            {
                var found = roots.Where(r => Exists(Path.Combine(r.Path, leaf), true)).Take(2).ToArray();
                if (found.Length == 1 && found[0].Id != row.OwnershipRoot) moved.Add((row, found[0]));
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { } // Keeps its stored identity.
        }
        return [.. moved];
    }

    // The random owner ID, the exact folder name and the marker prove whose patch this is. A name alone never does.
    public bool Belongs(IModCollection row, PhysicalRoot root)
    {
        try
        {
            ownership.VerifyCommitted(new OwnershipSlot(root, CollectionPatch.Leaf(row), row.OwnershipId, null));
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return false; }
    }

    // Every place where a folder with this name exists now. A link counts too. Nothing is followed or written.
    public string[] Named(IGame game, string leaf)
    {
        if (!CollectionPatch.Valid(leaf) || leaf.Length == CollectionPatch.Prefix.Length || leaf.EndsWith('.')) return [];
        return Roots(game).DistinctBy(PatchCompatibility.RootId).Select(root => Path.Combine(root, leaf)).Where(path =>
        {
            try { return File.GetAttributes(path).HasFlag(FileAttributes.Directory); }
            catch (Exception ex) when (ex is FileNotFoundException or DirectoryNotFoundException) { return false; }
        }).ToArray();
    }

    /// <summary>The merged mod lies where merges are written, but the patch does not. One operation covers one folder.</summary>
    public bool Apart(IGame game, string patch, string merged) => Roots(game).Last() is { } output &&
        PatchCompatibility.RootId(output) != PatchCompatibility.RootId(Path.GetDirectoryName(patch)) &&
        Directory.Exists(Path.Combine(output, merged));

    // Why a folder without an owner is not linked with the collection that stores its name. Null when nothing is against it.
    public (string Reason, string Detail)? Refusal(IGame game, IModCollection row, string[] found, out OwnershipSlot target, out string directory)
    {
        target = null;
        directory = null;
        var path = found[0];
        var leaf = row.PatchDirectoryName;
        if (found.Length > 1) return ("places", leaf);
        if (PatchCompatibility.IsLink(new DirectoryInfo(path))) return ("links", path);
        var root = Path.GetDirectoryName(path);
        if (Directory.EnumerateFileSystemEntries(PatchCompatibility.Physical(root)).Select(Path.GetFileName)
                .FirstOrDefault(name => name != leaf && name.Equals(leaf, StringComparison.OrdinalIgnoreCase)) is { } other)
            return ("name", other);
        directory = PatchCompatibility.DirectoryId(path);
        var own = Path.TrimEndingDirectorySeparator(Path.GetFullPath(profile));
        if (own.Equals(path, StringComparison.OrdinalIgnoreCase) ||
            own.StartsWith(path + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase) ||
            Untouchable(path, CancellationToken.None)) return ("links", path);
        target = new OwnershipSlot(new PhysicalRoot(game.UserDirectory, PatchCompatibility.RootId(game.UserDirectory), root,
            PatchCompatibility.RootId(root)), leaf, row.OwnershipId, null);
        if (!PatchOwnership.Matches(target.Marker, ownership.Marker)) return ("marker", path);
        try
        {
            ownership.CheckSlot(target, false);
            if (PatchOwnership.Exists(target.Slot, true) && PatchOwnership.Exists(target.OwnerPath, false)) ownership.VerifyCommitted(target);
        }
        catch (PatchCompatibilityException) { return ("owner", path); }
        return null;
    }

    // The caller holds the lease and checked everything right before this. The profile is saved after it.
    public void Link(OwnershipSlot target, string directory)
    {
        if (PatchCompatibility.DirectoryId(target.Patch) != directory) throw new IOException("Patch directory was replaced.");
        ownership.Adopt(target, SequentialGuidGenerator.Shared.Next());
    }

    // The collection is deleted and its folder was already gone. Its own record goes too, no other.
    // Returns what could not be removed.
    public string Forget(string leaf, Guid owner)
    {
        string left = null;
        foreach (var root in locked.DistinctBy(r => r.Id))
        {
            var target = new OwnershipSlot(root, leaf, owner, null);
            try { new FileRetry(CancellationToken.None).Run(() => ownership.Forget(target)); }
            catch (PatchCompatibilityException) { } // Not proven to be the record of this collection.
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { left ??= target.Slot; }
        }
        return left;
    }

    // A deleted patch folder is only certain when the folder that would hold it can be read.
    // Unreadable roots already failed when the lock was taken.
    public bool RootReadable(IGame game, string stored, out bool known)
    {
        known = locked.Any(r => r.Id == stored);
        return known || locked.Any(r =>
            r.Path == Path.Combine(Path.TrimEndingDirectorySeparator(Path.GetFullPath(game.UserDirectory)), Shared.Constants.ModDirectory));
    }

    public void Prepare(IGame game, IModCollection model, Guid newOwner, string source, string destinationKey, string id, CancellationToken token, bool keep = false)
    {
        var root = Path.GetDirectoryName(source);
        var binding = locked.First(r => r.Path == root);
        if (model.OwnershipRoot != binding.Id) throw new PatchMismatchException();
        var original = new OwnershipSlot(binding, Path.GetFileName(source), model.OwnershipId, null);
        var previous = ownership.VerifyCommitted(original);
        var transaction = SequentialGuidGenerator.Shared.Next();
        slot = destinationKey == null ? original : new OwnershipSlot(binding, destinationKey, newOwner, null);
        if (destinationKey != null) ownership.CheckSlot(slot, true);
        var pending = new Plan(transaction, game.Type, root, slot.Leaf, id, destinationKey == null,
            slot.Owner, binding.Id, destinationKey == null ? previous : transaction, null, keep);
        if (Exists(Path.Combine(root, ".irony-stage-" + pending.Token.ToString("N")), true)) throw new IOException("Occupied staging path.");
        if (Path.GetFullPath(profile).StartsWith(Path.TrimEndingDirectorySeparator(source) + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase) ||
            string.Equals(Path.TrimEndingDirectorySeparator(Path.GetFullPath(profile)), source, StringComparison.OrdinalIgnoreCase))
            throw new IOException("Patch overlaps the profile.");
        var created = false;
        var temp = journal + "." + pending.Token.ToString("N");
        try
        {
            // Bind the empty staging directory before writing any payload. A crash
            // before journal publication can leave only an inert empty directory.
            var directory = source;
            if (!pending.Delete)
            {
                directory = Path.Combine(root, ".irony-stage-" + transaction.ToString("N"));
                Directory.CreateDirectory(directory);
            }
            pending = pending with { DirectoryId = PatchCompatibility.DirectoryId(directory) };
            using (var stream = new FileStream(temp, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                created = true;
                JsonSerializer.Serialize(stream, pending);
                stream.Flush(true);
            }
            File.Move(temp, journal);
        }
        finally { if (created) File.Delete(temp); }
        plan = pending;
        if (!plan.Delete)
        {
            stagedCopy = true;
            VerifyDirectory(Stage);
            if (Exists(Live, true)) throw new IOException("Occupied copy destination.");
            ownership.Reserve(slot, plan.Token);
            Copy(source, Stage, source, token);
            using var proof = new FileStream(Path.Combine(Stage, Proof), FileMode.CreateNew);
        }
        else CheckTree(source, token);
    }

    private void CheckTree(string root, CancellationToken token)
    {
        if (Untouchable(root, token)) throw new IOException("Linked or protected patch content.");
    }

    // Links and names that only Irony uses.
    private bool Untouchable(string root, CancellationToken token, bool top = true)
    {
        foreach (var item in new DirectoryInfo(root).EnumerateFileSystemInfos())
        {
            token.ThrowIfCancellationRequested();
            if (PatchCompatibility.IsLink(item) || PatchCompatibility.IsReserved(item.Name) &&
                !(top && item is FileInfo && (item.Name == PatchCompatibility.EmbeddedFile || Prepared && item.Name == Proof)) ||
                item is DirectoryInfo && Untouchable(item.FullName, token, false)) return true;
        }
        return false;
    }

    private Dictionary<string,string> replacements;
    public void CopyMergedPatch(string source,string destination,Dictionary<string,string> names,CancellationToken token)
    {
        replacements = names;
        Copy(source,destination,source,token);
    }

    private void Copy(string source, string target, string original, CancellationToken token)
    {
        foreach (var entry in new DirectoryInfo(source).EnumerateFileSystemInfos())
        {
            token.ThrowIfCancellationRequested();
            if (PatchCompatibility.IsLink(entry)) throw new IOException("Linked patch content.");
            if (PatchCompatibility.IsReserved(entry.Name) && !(source == original && entry.Name == PatchCompatibility.EmbeddedFile))
                throw new IOException("Reserved patch entry.");
            if (replacements != null && source == original && entry.Name == PatchCompatibility.EmbeddedFile) continue;
            var output = Path.Combine(target, entry.Name);
            if (entry is DirectoryInfo)
            {
                Directory.CreateDirectory(output);
                Copy(entry.FullName, output, original, token);
                continue;
            }
            using var input = File.OpenRead(entry.FullName);
            using var file = new FileStream(output, FileMode.CreateNew, FileAccess.Write);
            if (source == original && entry.Name is "state.json" or "state.irony" or "state.irony.bak" or "state.irony.tmp" && input.Length != 0)
            {
                var gzip = entry.Name != "state.json";
                using var unpack = gzip ? new GZipStream(input, CompressionMode.Decompress, true) : null;
                if (JsonNode.Parse((Stream)unpack ?? input) is not JsonObject state) throw new InvalidDataException();
                Rebind(state, original, token);
                using var pack = gzip ? new GZipStream(file, CompressionMode.Compress, true) : null;
                JsonSerializer.Serialize((Stream)pack ?? file, state);
            }
            else input.CopyToAsync(file,token).GetAwaiter().GetResult();
            file.Flush(true);
        }
    }

    private void Rebind(JsonNode node, string original, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        if (replacements != null)
        {
            if (node is JsonObject fields)
            {
                foreach (var pair in fields.ToArray())
                {
                    if (pair.Value is JsonValue field && field.TryGetValue<string>(out var value) && replacements.TryGetValue(value,out var to))
                        fields[pair.Key] = to;
                    else Rebind(pair.Value,original,token);
                }
            }
            else if (node is JsonArray items)
            {
                for (int i=0;i<items.Count;i++)
                    if (items[i] is JsonValue field && field.TryGetValue<string>(out var value) && replacements.TryGetValue(value,out var to))
                        items[i] = to;
                    else Rebind(items[i],original,token);
            }
            return;
        }
        var old = Path.GetFileName(original);
        if (node is JsonObject obj)
        {
            if ((string)obj["ModName"] == old)
            {
                obj["ModName"] = plan.Key;
                if (obj["ModPath"] != null) obj["ModPath"] = Live.Replace('\\', '/');
            }
            if (obj["LoadOrder"] is JsonArray order)
                for (var i = 0; i < order.Count; i++)
                    if (order[i] is JsonValue value && value.TryGetValue<string>(out var name) && name == old) order[i] = plan.Key;
            foreach (var pair in obj) Rebind(pair.Value, original, token);
        }
        else if (node is JsonArray array)
            foreach (var child in array) Rebind(child, original, token);
    }

    // The owner, the marker and the content are proven again right before a deletion.
    public void CheckDeletion()
    {
        ownership.VerifyCommitted(slot);
        CheckTree(Live, CancellationToken.None);
    }

    // The marker goes last. A deletion that stops halfway can still prove what it left behind.
    private void DeleteStage() => DeleteFolder(Stage);

    private void DeleteFolder(string folder)
    {
        foreach (var item in new DirectoryInfo(folder).EnumerateFileSystemInfos().Where(e => e.Name != PatchCompatibility.EmbeddedFile).ToArray())
        {
            if (item is DirectoryInfo) DiskOperations.DeleteDirectory(item.FullName, true);
            else DiskOperations.DeleteFile(item.FullName);
        }
        DiskOperations.DeleteDirectory(folder, true);
    }

    // What a deletion could not remove.
    public string Remaining => Prepared && plan.Delete && Directory.Exists(Stage) ? Stage : null;

    public void Publish()
    {
        Admitted = true;
        if (!Prepared) return;
        VerifyDirectory(plan.Delete ? Live : Stage);
        if (plan.Delete) Directory.Move(Live, Stage);
        else Directory.Move(Stage, Live);
        published = true;
        VerifyDirectory(plan.Delete ? Stage : Live);
    }

    private void VerifyDirectory(string path)
    {
        if (string.IsNullOrEmpty(plan.DirectoryId) || PatchCompatibility.DirectoryId(path) != plan.DirectoryId)
            throw new IOException("Patch directory was replaced.");
    }

    public void Recover(IGame game, IEnumerable<IModCollection> rows, Func<string, string, string, bool> exclusive)
    {
        using var header = JsonDocument.Parse(File.ReadAllBytes(journal));
        using var held = Lock(game, false, !game.HasDescriptorFiles &&
            header.RootElement.TryGetProperty("Merge",out var merge) && merge.ValueKind==JsonValueKind.Object &&
            merge.TryGetProperty("Registry",out var registry) && registry.ValueKind==JsonValueKind.String &&
            Exists(PatchCompatibility.Physical(Path.Combine(game.UserDirectory,Shared.Constants.JsonModDirectory)),true));
        if (header.RootElement.TryGetProperty("ImportToken", out _))
        {
            RecoverImport(header.RootElement.Deserialize<ImportPlan>(), game, rows, exclusive);
            return;
        }
        plan = JsonSerializer.Deserialize<Plan>(File.ReadAllBytes(journal)) ?? throw new InvalidDataException();
        if (plan.Token == Guid.Empty || plan.Game != game.Type || !Roots(game).Contains(plan.Root) ||
            !CollectionPatch.Valid(plan.Key) || plan.Key.Length == CollectionPatch.Prefix.Length || plan.Key.EndsWith('.') ||
            !exclusive(plan.Id, plan.Key, Live) || plan.Id is not { Length: 64 } || !plan.Id.All(char.IsAsciiHexDigitUpper))
            throw new IOException("Cannot verify collection recovery.");
        var binding = locked.FirstOrDefault(r => r.Path == plan.Root && r.Id == plan.RootId);
        if (binding == null || plan.Owner == Guid.Empty || plan.OwnerTransaction == Guid.Empty) throw new IOException("Ownership proof missing.");
        slot = new OwnershipSlot(binding, plan.Key, plan.Owner, null);
        ownership.CheckSlot(slot, false);
        var owners = rows.Where(c => c.CollectionId == plan.Id ||
            string.Equals(c.PatchDirectoryName, plan.Key, StringComparison.OrdinalIgnoreCase)).ToArray();
        if (owners.Length > 1 || owners.Any(c => c.CollectionId != plan.Id || c.PatchDirectoryName != plan.Key || c.OwnershipId != plan.Owner ||
            c.OwnershipRoot != plan.RootId && !(plan.Keep && c.OwnershipRoot == null)))
            throw new IOException("Changed patch ownership.");
        using var store = JsonDocument.Parse(File.ReadAllBytes(Directory.GetFiles(profile, "irony-v2-*.json").Single()));
        var committed = store.RootElement.TryGetProperty("collectionCommit", out var receipt) &&
            receipt.GetString() == Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(journal)));
        if (committed != (plan.Keep ? owners is [{ OwnershipRoot: null }] : plan.Delete ? owners.Length == 0 : owners.Length == 1) ||
            plan.Keep && (!plan.Delete || owners.Length != 1))
            throw new IOException("Collection receipt and ownership disagree.");
        var staged = Exists(Stage, true);
        var live = Exists(Live, true);
        if (live && staged || committed && live == plan.Delete || !committed && plan.Delete && !live && !staged)
            throw new IOException("Uncertain patch location.");
        if (live || staged) VerifyDirectory(live ? Live : Stage);
        var emptied = staged && plan.Delete && committed && !Directory.EnumerateFileSystemEntries(Stage).Any();
        if ((live || staged && plan.Delete) && !emptied && !PatchOwnership.Matches(Path.Combine(live ? Live : Stage, PatchCompatibility.EmbeddedFile), ownership.Marker))
            throw new IOException("Patch marker missing.");
        var released = !live && (!staged || !plan.Delete) && plan.Delete == committed && !PatchOwnership.Exists(slot.Slot, true);
        if (!released && !PatchOwnership.Matches(slot.OwnerPath, ownership.Record(slot, plan.OwnerTransaction, false)) &&
            (plan.Delete || !PatchOwnership.Matches(slot.OwnerPath, ownership.Record(slot, plan.Token, true))))
            throw new IOException("Ownership record changed.");
        published = plan.Delete ? staged : live;
        stagedCopy = !plan.Delete && (staged || live);
        if (!Finish(committed)) throw new IOException("Patch recovery pending.");
    }

    public bool Finish(bool committed)
    {
        if (!Prepared) return true;
        try
        {
            if (published || stagedCopy) VerifyDirectory(published != plan.Delete ? Live : Stage);
            if (published && !committed)
            {
                if (plan.Delete) Directory.Move(Stage, Live);
                else
                {
                    if (!Exists(Path.Combine(Live, Proof), false)) return false;
                    Directory.Move(Live, Stage);
                }
            }
            if (!plan.Delete && committed)
            {
                ownership.Commit(slot, plan.Token);
                File.Delete(Path.Combine(Live, Proof));
            }
            if ((plan.Delete ? published && committed : stagedCopy && !committed) && Exists(Stage, true))
            {
                CheckTree(Stage, CancellationToken.None);
                VerifyDirectory(Stage);
                // V1 also removes files that are marked as read-only.
                new FileRetry(CancellationToken.None).Run(DeleteStage);
            }
            if (plan.Delete == committed) ownership.Release(slot, plan.OwnerTransaction, !plan.Delete);
            File.Delete(journal);
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return false; }
    }
}
