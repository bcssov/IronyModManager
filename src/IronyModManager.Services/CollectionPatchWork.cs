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
        Guid Owner, string RootId, Guid OwnerTransaction, string DirectoryId);
    private readonly PatchOwnership ownership = new();
    private PhysicalRoot[] locked = [];
    private OwnershipSlot slot;
    public string NewBinding => plan?.Delete == false ? plan.RootId : null;

    public IDisposable Lock(IGame game, bool optional = false) => Lock(game, optional, false);

    // Only a merge interrupted before direct source discovery still owns artifacts under irony-mod.
    private IDisposable Lock(IGame game, bool optional, bool registrations)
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
        return ownership.Acquire(locked);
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

    public void Prepare(IGame game, IModCollection model, Guid newOwner, string source, string destinationKey, string id, CancellationToken token)
    {
        var root = Path.GetDirectoryName(source);
        var binding = locked.First(r => r.Path == root);
        if (model.OwnershipRoot != binding.Id) throw new IOException("Unverified patch location.");
        var original = new OwnershipSlot(binding, Path.GetFileName(source), model.OwnershipId, null);
        var previous = ownership.VerifyCommitted(original);
        var transaction = SequentialGuidGenerator.Shared.Next();
        slot = destinationKey == null ? original : new OwnershipSlot(binding, destinationKey, newOwner, null);
        if (destinationKey != null) ownership.CheckSlot(slot, true);
        var pending = new Plan(transaction, game.Type, root, slot.Leaf, id, destinationKey == null,
            slot.Owner, binding.Id, destinationKey == null ? previous : transaction, null);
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

    private void CheckTree(string root, CancellationToken token, bool top = true)
    {
        foreach (var item in new DirectoryInfo(root).EnumerateFileSystemInfos())
        {
            token.ThrowIfCancellationRequested();
            if (PatchCompatibility.IsLink(item)) throw new IOException("Linked patch content.");
            if (PatchCompatibility.IsReserved(item.Name) &&
                !(top && item is FileInfo && (item.Name == PatchCompatibility.EmbeddedFile || item.Name == Proof)))
                throw new IOException("Protected child.");
            if (item is DirectoryInfo) CheckTree(item.FullName, token, false);
        }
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
        if (owners.Length > 1 || owners.Any(c => c.CollectionId != plan.Id || c.PatchDirectoryName != plan.Key || c.OwnershipId != plan.Owner || c.OwnershipRoot != plan.RootId))
            throw new IOException("Changed patch ownership.");
        using var store = JsonDocument.Parse(File.ReadAllBytes(Directory.GetFiles(profile, "irony-v2-*.json").Single()));
        var committed = store.RootElement.TryGetProperty("collectionCommit", out var receipt) &&
            receipt.GetString() == Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(journal)));
        if (committed != (plan.Delete ? owners.Length == 0 : owners.Length == 1))
            throw new IOException("Collection receipt and ownership disagree.");
        var staged = Exists(Stage, true);
        var live = Exists(Live, true);
        if (live && staged || committed && live == plan.Delete || !committed && plan.Delete && !live && !staged)
            throw new IOException("Uncertain patch location.");
        if (live || staged) VerifyDirectory(live ? Live : Stage);
        if ((live || staged && plan.Delete) && !PatchOwnership.Matches(Path.Combine(live ? Live : Stage, PatchCompatibility.EmbeddedFile), ownership.Marker))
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
                Directory.Delete(Stage, true);
            }
            if (plan.Delete == committed) ownership.Release(slot, plan.OwnerTransaction, !plan.Delete);
            File.Delete(journal);
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return false; }
    }
}
