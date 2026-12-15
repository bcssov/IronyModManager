using System;
using System.IO;
using System.Linq;
using System.Collections.Generic;
using System.Security.Cryptography;
using System.Text.Json;
using IronyModManager.DI;
using IronyModManager.Models.Common;
using IronyModManager.Storage.Common;

namespace IronyModManager.Storage;

// One active edit stream per exclusively opened profile. References are absolute
// occurrences in the durable base. Only new or restored slots need literals.
internal sealed class CollectionCheckpoint(string profile, IStorageProvider store, object writer,
    Action<IEnumerable<IModCollection>, IEnumerable<IModAlias>> publishWorking) : ICollectionCheckpoint
{
    private sealed record Source(long? SteamId, long? ParadoxId);
    [method: System.Text.Json.Serialization.JsonConstructor]
    private sealed record Slot(MemberFields Fields, string Descriptor, string Name, string Path, Source Source)
    {
        public Slot(StoredMember row) : this(row.Fields, row.Descriptor, row.Name, row.Path,
            row.Source == null ? null : new Source(row.Source.SteamId, row.Source.ParadoxId)) { }

        public StoredMember Restore()
        {
            var row = new StoredMember { Fields = Fields, Descriptor = Descriptor, Name = Name, Path = Path };
            if (Source != null)
            {
                row.Source = DIResolver.Get<IModCollectionSourceInfo>();
                row.Source.SteamId = Source.SteamId;
                row.Source.ParadoxId = Source.ParadoxId;
            }
            return row;
        }
    }

    private sealed record Alias(string Game, string DescriptorFile, string NameOverride)
    {
        public IModAlias Restore()
        {
            var value = DIResolver.Get<IModAlias>();
            value.Game = Game;
            value.DescriptorFile = DescriptorFile;
            value.NameOverride = NameOverride;
            return value;
        }
    }

    private Alias[] Snapshot(IEnumerable<IModAlias> values) =>
        values.Select(a => new Alias(a.Game, a.DescriptorFile, a.NameOverride)).ToArray();

    private sealed record Change(int Version, string Profile, string Game, string Collection, Guid Owner,
        long Revision, Guid Epoch, string Before, string After, int[] Order, Slot[] Added, string AliasBase = null, Alias[] Aliases = null);

    private readonly string path = Path.Combine(profile, "working-collection.bin");
    private readonly string physical = Path.Combine(profile, "collection-work.json");
    private byte[] published;
    private Slot[] baseline;
    private string binding;
    private string before, aliasBase;
    private bool withRow;
    private Guid epoch;

    private string Digest<T>(T value) => Convert.ToHexString(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(value)));

    private (string Binding, Slot[] Slots, Guid Epoch, string Aliases) Inspect(IModCollection row)
    {
        var file = Directory.EnumerateFiles(profile, "irony-v2-*.json").Single();
        if (new FileInfo(file).LinkTarget != null || File.Exists(physical)) throw new InvalidDataException();
        using var stream = File.OpenRead(file);
        using var document = JsonDocument.Parse(stream);
        var root = document.RootElement;
        if (root.GetProperty("schema").GetInt32() != 4 || root.GetProperty("identity").GetString() != "irony-v2")
            throw new InvalidDataException();
        var generation = root.TryGetProperty("collectionEpoch", out var id) ? id.GetGuid() : Guid.Empty;
        var item = root.GetProperty("items").EnumerateArray().SingleOrDefault(x => x.GetProperty("Name").GetString() == "ModAliases");
        var aliases = Digest(item.ValueKind == JsonValueKind.Undefined ? [] : item.GetProperty("Value").Deserialize<Alias[]>() ?? []);
        if (row == null)
            return (Digest(new { Path = Path.GetFullPath(profile), Receipt = root.GetProperty("migrationReceipt") }), [], generation, aliases);
        var stored = root.GetProperty("items").EnumerateArray().Single(x => x.GetProperty("Name").GetString() == "ModCollection")
            .GetProperty("Value").EnumerateArray().Single(x => x.GetProperty("CollectionId").GetString() == row.CollectionId &&
                x.GetProperty("Game").GetString() == row.Game);
        if (!stored.GetProperty("IsSelected").GetBoolean() || stored.GetProperty("OwnershipId").GetGuid() != row.OwnershipId)
            throw new InvalidDataException();
        var key = Digest(new { Path = Path.GetFullPath(profile), Receipt = root.GetProperty("migrationReceipt"),
            row.Game, row.CollectionId, row.OwnershipId, row.PatchDirectoryName, row.OwnershipRoot, row.Name });
        return (key, stored.GetProperty("Members").Deserialize<Slot[]>() ?? throw new InvalidDataException(),
            generation, aliases);
    }

    public void Stage(IModCollection row, long revision, IModAlias[] aliases = null)
    {
        if (baseline == null || withRow != (row != null))
        {
            lock (writer) (binding, baseline, epoch, aliasBase) = Inspect(row);
            withRow = row != null;
            before = Digest(baseline);
        }
        var indices = new Dictionary<Slot, int>();
        for (var i = 0; i < baseline.Length; i++) indices.TryAdd(baseline[i], i);
        var literals = new List<Slot>();
        var next = row?.Members.Select(m => new Slot(m)).ToArray() ?? [];
        var order = next.Select(slot =>
        {
            if (indices.TryGetValue(slot, out var index)) return index;
            literals.Add(slot);
            return -literals.Count;
        }).ToArray();
        var bytes = JsonSerializer.SerializeToUtf8Bytes(new Change(aliases == null ? 1 : 2, binding,
            row?.Game, row?.CollectionId, row?.OwnershipId ?? Guid.Empty, revision, epoch, before, Digest(next),
            order, literals.ToArray(), aliases == null ? null : aliasBase, aliases == null ? null : Snapshot(aliases)));
        var tmp = path + "." + Path.GetRandomFileName();
        var created = false;
        try
        {
            using (var output = new FileStream(tmp, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                created = true;
                output.Write(SHA256.HashData(bytes));
                output.Write(bytes);
                output.Flush(true);
            }
            if (published != null) Verify();
            File.Move(tmp, path, published != null);
            created = false;
        }
        finally
        {
            if (created && new FileInfo(tmp).LinkTarget == null) File.Delete(tmp);
        }
        published = SHA256.HashData(bytes);
    }

    private byte[] Verify()
    {
        if (new FileInfo(path).LinkTarget != null) throw new InvalidDataException();
        var bytes = File.ReadAllBytes(path);
        if (bytes.Length <= 32 || !SHA256.HashData(bytes.AsSpan(32)).AsSpan().SequenceEqual(bytes.AsSpan(0, 32)) ||
            published != null && !published.AsSpan().SequenceEqual(bytes.AsSpan(0, 32))) throw new InvalidDataException();
        return bytes;
    }

    public void Recover()
    {
        if (!Directory.EnumerateFileSystemEntries(profile, "working-collection.bin").Any()) return;
        try { Publish(); }
        catch (Exception ex) { throw new IOException("Unresolved working collection checkpoint.", ex); }
    }

    public void Publish()
    {
        lock (writer)
        {
            var bytes = Verify();
            published = bytes[..32];
            var change = JsonSerializer.Deserialize<Change>(bytes.AsSpan(32));
            if (change == null || change.Version is not (1 or 2) || (change.Version == 2) != (change.Aliases != null) || change.Revision <= 0) throw new InvalidDataException();
            var all = store.GetModCollections().ToArray();
            var row = change.Version == 2 && change.Collection == null ? null : all.Single(x => x.Game == change.Game && x.IsSelected);
            var (key, slots, current, aliases) = Inspect(row);
            if (key != change.Profile || row != null && (row.CollectionId != change.Collection || row.OwnershipId != change.Owner ||
                !slots.SequenceEqual(row.Members.Select(m => new Slot(m))))) throw new InvalidDataException();
            var digest = Digest(slots);
            var expected = change.Aliases == null ? aliases : Digest(change.Aliases);
            if (change.Aliases != null && aliases != Digest(Snapshot(store.GetModAliases()))) throw new InvalidDataException();
            if (digest != change.After || aliases != expected)
            {
                if (current != change.Epoch || digest != change.Before || change.Aliases != null && aliases != change.AliasBase) throw new InvalidDataException();
                var next = change.Order.Select(i => i < 0 ? change.Added[~i] : slots[i]).ToArray();
                if (Digest(next) != change.After) throw new InvalidDataException();
                if (row != null) row.Members = next.Select(slot => slot.Restore()).ToList();
                if (change.Aliases != null)
                    publishWorking(row == null ? null : all, change.Aliases.Select(a => a.Restore()).ToList());
                else if (!store.SetModCollections(all)) throw new IOException();
                var verified = Inspect(row);
                if (verified.Binding != key || verified.Aliases != expected || Digest(verified.Slots) != change.After) throw new InvalidDataException();
            }
            Verify();
            File.Delete(path);
            baseline = null;
            published = null;
        }
    }
}
