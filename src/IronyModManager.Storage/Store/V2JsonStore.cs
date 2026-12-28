using System;
using IronyModManager.Shared;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using IronyModManager.Models.Common;
using IronyModManager.Shared.Configuration;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

namespace IronyModManager.Storage.Store;

internal sealed class V2JsonStore(string profilePath, JsonConverter[] converters, V2ProfileOpen existing = null)
{
    private static readonly CollectionContracts Contracts = new();

    private sealed class CollectionContracts : Newtonsoft.Json.Serialization.DefaultContractResolver
    {
        protected override IList<Newtonsoft.Json.Serialization.JsonProperty> CreateProperties(Type type, MemberSerialization serialization)
        {
            var properties = base.CreateProperties(type, serialization);
            return typeof(IModCollection).IsAssignableFrom(type)
                ? properties.Where(p => p.PropertyName is not ("Mods" or "ModNames" or "ModPaths" or "ModIds")).ToList()
                : properties;
        }
    }

    private const string Identity = "irony-v2";
    private const int LegacySchema = 2;
    private const int CollectionSchema = 4;
    // Survives unrelated Jot writes. A later return to identical content
    // must not authorize recovery from an earlier working generation.
    private Guid collectionEpoch;
    private object committedRows, committedAliases;
    private MigrationReceipt receipt = existing?.Receipt;

    private static JObject Receipt(MigrationReceipt value) => JObject.FromObject(value, JsonSerializer.Create(
        new JsonSerializerSettings { ContractResolver = new Newtonsoft.Json.Serialization.CamelCasePropertyNamesContractResolver() }));

    private static MigrationReceipt ReadReceipt(JObject document)
    {
        static bool Digest(string value) => value is { Length: 64 } && value.All(char.IsAsciiHexDigitUpper);
        if (document["migrationReceipt"] is not JObject data || data.Count != 5 ||
            data["ownershipEpoch"]?.Type != JTokenType.Integer || (int)data["ownershipEpoch"] != 1 ||
            !Guid.TryParseExact((string)data["transactionId"], "D", out var transaction) || transaction == Guid.Empty ||
            data["sourceKind"]?.Type != JTokenType.String || (string)data["sourceKind"] is not ("fresh" or "v1" or "schema2" or "schema3") ||
            !Digest((string)data["planDigest"]) ||
            ((string)data["sourceKind"] == "fresh" ? data["sourceDigest"]?.Type != JTokenType.Null : !Digest((string)data["sourceDigest"])))
            throw new InvalidDataException("This is not a supported Irony v2 store. Invalid ownership receipt.");
        return data.ToObject<MigrationReceipt>();
    }

    public IDictionary<string, object> GetData(string id)
    {
        try
        {
            return ReadStore(id);
        }
        catch when (existing != null)
        {
            existing.ReadFailed = true;
            throw;
        }
    }

    private IDictionary<string, object> ReadStore(string id)
    {
        if (existing?.PreviewOnly == true) return new Dictionary<string, object>();
        var path = GetPath(id);
        if (!File.Exists(path))
        {
            if (existing != null && !existing.AllowCreate)
            {
                existing.Missing = true;
                throw new InvalidDataException("A v2 store is required.");
            }
            SetData(id, []);
            return new Dictionary<string, object>();
        }

        using var stream = File.OpenRead(path);
        if (existing != null)
        {
            existing.Fingerprint = Convert.ToHexString(SHA256.HashData(stream));
            stream.Position = 0;
        }
        using var reader = new StreamReader(stream);
        using var json = new JsonTextReader(reader) { DateParseHandling = DateParseHandling.None };
        var document = JObject.Load(json, new JsonLoadSettings { DuplicatePropertyNameHandling = DuplicatePropertyNameHandling.Error });
        if (json.Read()) throw new InvalidDataException("Unexpected trailing data.");
        if (document.Value<string>("identity") != Identity ||
            document["schema"]?.Type != JTokenType.Integer || document.Value<int>("schema") is not (LegacySchema or 3 or CollectionSchema) ||
            document["items"] is not JArray items)
        {
            throw new InvalidDataException("This is not a supported Irony v2 store.");
        }

        var schema = document.Value<int>("schema");
        var upgrade = schema != CollectionSchema;
        if (existing != null) existing.Schema = schema;
        if (!upgrade)
        {
            receipt = ReadReceipt(document);
            if (existing != null) existing.Receipt = receipt;
        }
        else if (document["migrationReceipt"] != null || File.Exists(Path.Combine(profilePath, "collection-work.json")))
            throw new InvalidDataException("Resolve prior collection work before enrollment.");
        new CollectionSchemaMigration().Prepare(items, schema == LegacySchema, upgrade, existing?.Enrollment);
        // Unreadable shortcuts mean the default keys. They must not keep the profile closed.
        foreach (var preferences in items.OfType<JObject>().Where(i => i["Name"] is JValue { Value: "Preferences" })
            .Select(i => i["Value"]).OfType<JObject>())
        {
            if (preferences[nameof(IPreferences.Shortcuts)] is { Type: not (JTokenType.String or JTokenType.Null) })
                preferences.Remove(nameof(IPreferences.Shortcuts));
        }
        var serializer = JsonSerializer.Create(new JsonSerializerSettings { Converters = converters });
        var loaded = items.ToObject<List<StoreItem>>(serializer)!;
        Validate(loaded);
        collectionEpoch = document["collectionEpoch"] == null ? Guid.Empty : Guid.ParseExact((string)document["collectionEpoch"], "D");
        committedAliases = loaded.FirstOrDefault(i => i.Name == "ModAliases")?.Value;
        committedRows = loaded.FirstOrDefault(i => i.Name == "ModCollection")?.Value;
        if (existing != null) existing.UpgradeRequired = upgrade;
        if (upgrade && existing?.ReadOnly != true)
        {
            if (existing?.CommitUpgrade == null || existing.Enrollment == null || receipt?.SourceDigest != existing.Fingerprint ||
                receipt.SourceKind != "schema" + schema) throw new InvalidDataException("Explicit enrollment required.");
            document["migrationReceipt"] = Receipt(receipt);
            ReadReceipt(document);
            document["schema"] = CollectionSchema;
            var expected = existing.Fingerprint;
            var content = document.ToString(Newtonsoft.Json.Formatting.None);
            existing.PublishMigration = () => existing.CommitUpgrade(path, content, () => Publish(path, content, expected));
        }
        return loaded
            .Where(item => item.Type != Constants.StoreDateId)
            .ToDictionary(item => item.Name, item => item.Value);
    }

    public void SetData(string id, IReadOnlyList<StoreItem> items)
    {
        var path = GetPath(id);
        if (existing?.ReadOnly == true)
            throw new InvalidOperationException("Profile inspection is read-only.");
        Validate(items);
        // The journal exists only during a physical collection edit under the profile lock.
        // Bind the receipt to the same replacement as the collection set.
        var journal = Path.Combine(profilePath, "collection-work.json");
        receipt ??= new MigrationReceipt(1, SequentialGuidGenerator.Shared.Next(), "fresh", null, Convert.ToHexString(SHA256.HashData("[]"u8)));
        var rows = items.FirstOrDefault(i => i.Name == "ModCollection")?.Value;
        var aliases = items.FirstOrDefault(i => i.Name == "ModAliases")?.Value;
        var epoch = ReferenceEquals(committedRows, rows) && ReferenceEquals(committedAliases, aliases) ? collectionEpoch : SequentialGuidGenerator.Shared.Next();
        var document = new
        {
            collectionEpoch = epoch,
            identity = Identity, schema = CollectionSchema, migrationReceipt = Receipt(receipt), items,
            collectionCommit = File.Exists(journal) ? Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(journal))) : null
        };
        Publish(path, JsonConvert.SerializeObject(document, new JsonSerializerSettings { TypeNameHandling = TypeNameHandling.None, ContractResolver = Contracts }));
        committedAliases = aliases;
        committedRows = rows;
        collectionEpoch = epoch;
    }

    private void Publish(string path, string content, string expected = null)
    {
        var created = false;
        var temporaryPath = $"{path}.{Guid.NewGuid():N}.tmp";
        try
        {
            using (var stream = new FileStream(temporaryPath, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                created = true;
                using var writer = new StreamWriter(stream);
                writer.Write(content);
                writer.Flush();
                stream.Flush(flushToDisk: true);
            }

            if (expected != null)
            {
                var staged = File.ReadAllText(temporaryPath);
                if (staged != content) throw new IOException("Migration staging mismatch.");
                using var input = new JsonTextReader(new StringReader(staged)) { DateParseHandling = DateParseHandling.None };
                var entries = (JArray)JObject.Load(input)["items"]!;
                new CollectionSchemaMigration().Prepare(entries, false);
                Validate(entries.ToObject<List<StoreItem>>(JsonSerializer.Create(new JsonSerializerSettings { Converters = converters }))!);
                using var original = File.OpenRead(path);
                if (Convert.ToHexString(SHA256.HashData(original)) != expected) throw new IOException("Profile changed during upgrade.");
                original.Close();
                File.Replace(temporaryPath, path, path + "." + Guid.NewGuid().ToString("N") + ".schema" + existing.Schema + ".bak");
            }
            else
            {
                // A Windows reader without FileShare.Delete can briefly prevent replacement
                // (ERROR_ACCESS_DENIED or ERROR_SHARING_VIOLATION). Keep the same flushed
                // file and the profile lock. Never reissue the edit or replay a migration.
                byte[] originalDigest = null;
                byte[] stagedDigest = null;
                for (var delay = 10; ; delay *= 2)
                {
                    try
                    {
                        File.Move(temporaryPath, path, overwrite: true);
                        break;
                    }
                    catch (Exception ex) when (OperatingSystem.IsWindows() && delay <= 80 &&
                        ex is IOException or UnauthorizedAccessException &&
                        ex.HResult is unchecked((int)0x80070005) or unchecked((int)0x80070020))
                    {
                        // Pin both files against writes and deletion throughout the wait.
                        // Refuse an absent, replaced or unreadable preimage. Never clean
                        // up a staged path whose contents can no longer be verified.
                        created = false;
                        using var staged = File.OpenRead(temporaryPath);
                        stagedDigest ??= SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(content));
                        if (new FileInfo(temporaryPath).LinkTarget != null ||
                            !SHA256.HashData(staged).SequenceEqual(stagedDigest)) throw;
                        created = true;

                        using var original = File.OpenRead(path);
                        var current = new FileInfo(path);
                        if (current.LinkTarget != null || current.IsReadOnly) throw;
                        var digest = SHA256.HashData(original);
                        originalDigest ??= digest;
                        if (!digest.SequenceEqual(originalDigest)) throw;
                        System.Threading.Thread.Sleep(delay);
                    }
                }
            }
        }
        catch
        {
            if (created) File.Delete(temporaryPath);
            throw;
        }
    }

    private void Validate(IEnumerable<StoreItem> items)
    {
        var owners = new HashSet<Guid>();
        var ids = new HashSet<(string Game, string Id)>();
        foreach (var row in items.Select(i => i.Value).OfType<IEnumerable<IModCollection>>().SelectMany(rows => rows))
        {
            if (row?.CollectionId is not { Length: 64 } ||
                !row.CollectionId.All(char.IsAsciiHexDigitUpper) || !ids.Add((row.Game, row.CollectionId)) ||
                row.OwnershipId == Guid.Empty || !owners.Add(row.OwnershipId) || !CollectionPatch.Valid(row.PatchDirectoryName))
                throw new InvalidDataException("Invalid stored collection identity.");
            var remaining = (MemberFields)15;
            foreach (var slot in row.Members)
            {
                if (slot == null || slot.Fields == 0 || (remaining & slot.Fields) != slot.Fields ||
                    slot.Descriptor != null && !slot.Fields.HasFlag(MemberFields.Descriptor) ||
                    slot.Source != null && !slot.Fields.HasFlag(MemberFields.Source) ||
                    slot.Name != null && !slot.Fields.HasFlag(MemberFields.Name) ||
                    slot.Path != null && !slot.Fields.HasFlag(MemberFields.Path))
                    throw new InvalidDataException("Inconsistent member slot.");
                remaining = slot.Fields;
            }
        }
    }

    private string GetPath(string id)
    {
        if (string.IsNullOrEmpty(id) || id.Any(ch => !char.IsAsciiLetterOrDigit(ch) && ch is not ('.' or '-' or '_')))
        {
            throw new ArgumentException("Invalid v2 store identifier.", nameof(id));
        }

        var path = Path.Combine(profilePath, $"{Identity}-{id}.json");
        if (new FileInfo(path).LinkTarget != null)
        {
            throw new IOException("The v2 store file must not be a link.");
        }

        return path;
    }
}
