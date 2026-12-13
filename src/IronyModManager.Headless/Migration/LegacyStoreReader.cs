using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text.Json;

namespace IronyModManager.Headless.Migration;

internal sealed class LegacyStoreReader(LegacyFiles files)
{
    private const string DateId = "InternalStorageDateId";
    private readonly JsonSerializerOptions projectionOptions = new()
    {
        PropertyNameCaseInsensitive = true,
        RespectNullableAnnotations = true
    };

    public IReadOnlyList<StoreCandidate> Discover(string root)
    {
        var prefix = "Database_";
        var snapshots = Directory.EnumerateFileSystemEntries(root, "Database*.json*", SearchOption.TopDirectoryOnly)
            .Select(Path.GetFileName)
            .Where(name => name.EndsWith(".json", StringComparison.OrdinalIgnoreCase) ||
                name.EndsWith(".json.tmp", StringComparison.OrdinalIgnoreCase))
            .Select(name => (Name: name, Stem: name[..name.LastIndexOf(".json", StringComparison.OrdinalIgnoreCase)]))
            .Where(item => item.Stem.Equals("Database", StringComparison.OrdinalIgnoreCase) ||
                item.Stem.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
            .GroupBy(item => item.Stem, StringComparer.OrdinalIgnoreCase);
        return snapshots.Select(group =>
        {
            var unversioned = group.Key.Equals("Database", StringComparison.OrdinalIgnoreCase);
            var schema = unversioned ? "unversioned" : group.Key[prefix.Length..];
            var supported = unversioned || Version.TryParse(schema, out var version) && schema == version.ToString() &&
                version is { Major: 1, Minor: >= 1 and <= 28, Build: -1 };
            return new StoreCandidate(schema, supported,
                group.Where(item => item.Name.EndsWith(".json", StringComparison.OrdinalIgnoreCase))
                    .Select(item => files.Child(root, item.Name)).Order(StringComparer.Ordinal).FirstOrDefault(),
                group.Where(item => item.Name.EndsWith(".tmp", StringComparison.OrdinalIgnoreCase))
                    .Select(item => files.Child(root, item.Name)).Order(StringComparer.Ordinal).FirstOrDefault());
        }).OrderByDescending(item => Version.TryParse(item.Schema, out var version) ? version : new Version())
            .ThenBy(item => item.Schema, StringComparer.Ordinal).ToArray();
    }

    public Snapshot Read(StoreCandidate store, List<PreviewIssue> issues)
    {
        Snapshot main, temporary;
        string mainHash, temporaryHash;
        try
        {
            main = ReadSnapshot(store.Main, issues, out mainHash);
            temporary = ReadSnapshot(store.Temporary, issues, out temporaryHash);
        }
        catch (IncompatibleSnapshotException)
        {
            issues.Add(new("IncompatibleSnapshot", store.Main ?? store.Temporary, "This snapshot belongs to Irony v2."));
            return null;
        }
        // Bind review to both candidates, even when changing the losing one
        // does not change which file wins recovery arbitration.
        var candidates = System.Text.Json.JsonSerializer.Serialize(new { store.Main, mainHash, store.Temporary, temporaryHash });
        if (main != null) main = main with { Candidates = candidates };
        if (temporary != null) temporary = temporary with { Candidates = candidates };
        if (temporary == null)
        {
            return main;
        }

        if (main == null)
        {
            issues.Add(new("TemporarySnapshotSelected", temporary.Path, "The temporary store is the only readable snapshot."));
            return temporary;
        }

        if (main.Date == null || temporary.Date == null)
        {
            issues.Add(new("RecoveryOrderUnknown", temporary.Path,
                "The main store is previewed because the two readable snapshots lack comparable recovery timestamps."));
            return main;
        }

        if (temporary.Date > main.Date)
        {
            issues.Add(new("TemporarySnapshotSelected", temporary.Path, "The temporary store is the newer snapshot."));
            return temporary;
        }
        return main;
    }

    private Snapshot ReadSnapshot(string path, List<PreviewIssue> issues, out string contentHash)
    {
        contentHash = null;
        if (path == null)
        {
            return null;
        }
        try
        {
            using var document = files.ReadJson(path, out contentHash, legacyStore: true);
            var items = new Dictionary<string, (string Type, JsonElement Value)>(StringComparer.Ordinal);
            foreach (var item in document.RootElement.EnumerateArray())
            {
                var name = item.GetProperty("Name").GetString();
                var type = item.GetProperty("Type").GetString();
                if (string.IsNullOrWhiteSpace(name) || string.IsNullOrWhiteSpace(type) ||
                    !items.TryAdd(name, (type, item.GetProperty("Value"))))
                {
                    throw new InvalidDataException("A legacy store entry is missing its identity or is duplicated.");
                }
            }

            DateTimeOffset? date = null;
            if (items.Remove(DateId, out var dateItem))
            {
                if (dateItem.Type == DateId && dateItem.Value.ValueKind == JsonValueKind.String &&
                    DateTimeOffset.TryParse(dateItem.Value.GetString(), CultureInfo.InvariantCulture,
                        DateTimeStyles.AssumeUniversal, out var parsed))
                {
                    date = parsed;
                }
                else
                {
                    issues.Add(new("InvalidRecoveryTimestamp", path, "The store’s recovery timestamp could not be read."));
                }
            }

            var profile = Project(items);
            return new Snapshot(path, date, contentHash, profile);
        }
        catch (IncompatibleSnapshotException) { throw; }
        catch (Exception ex) when (ex is IOException or InvalidDataException or UnauthorizedAccessException or JsonException or
            InvalidOperationException or KeyNotFoundException)
        {
            issues.Add(new("InvalidSnapshot", path, "The store could not be read as a supported v1 snapshot."));
            return null;
        }
    }

    private LegacyProfile Project(Dictionary<string, (string Type, JsonElement Value)> items)
    {
        var fields = new Dictionary<string, string[]>(StringComparer.Ordinal);
        var consumed = new HashSet<string>(StringComparer.Ordinal);

        T Read<T>(string name, params string[] acceptedTypes) where T : class
        {
            if (!items.TryGetValue(name, out var item))
            {
                return null;
            }

            if (!acceptedTypes.Contains(item.Type, StringComparer.Ordinal))
            {
                throw new InvalidDataException("A known store entry uses an unsupported type.");
            }

            consumed.Add(name);
            fields.Add(name, item.Value.ValueKind switch
            {
                JsonValueKind.Object => item.Value.EnumerateObject().Select(field => field.Name).ToArray(),
                JsonValueKind.Array => item.Value.EnumerateArray().Where(row => row.ValueKind != JsonValueKind.Null)
                    .SelectMany(row => row.EnumerateObject())
                    .Select(field => field.Name).Distinct(StringComparer.Ordinal).ToArray(),
                _ => []
            });
            return item.Value.Deserialize<T>(projectionOptions);
        }

        var collections = Read<LegacyCollection[]>("ModCollection",
            "IEnumerable<IronyModManager.Models.ModCollection>", "IEnumerable<IronyModManager.Models.Common.IModCollection>") ?? [];
        if (collections.Length > 0)
        {
            collections = collections.Zip(items["ModCollection"].Value.EnumerateArray(),
                (collection, value) => collection == null ? null : collection with { PersistedFields = value.EnumerateObject().Select(field => field.Name).ToArray() }).ToArray();
        }

        var aliases = Read<LegacyAlias[]>("ModAliases", "IEnumerable<IronyModManager.Storage.ModAlias>",
            "IEnumerable<IronyModManager.Storage.Common.IModAlias>") ?? [];
        var games = Read<LegacyGame[]>("GameSettings", "IEnumerable<IronyModManager.Models.GameSettings>",
            "IEnumerable<IronyModManager.Models.Common.IGameSettings>") ?? [];
        var prefs = Read<LegacyPreferences>("Preferences", "IronyModManager.Models.Preferences");
        if (prefs != null)
        {
            var value = items["Preferences"].Value;
            prefs = prefs with { HasExternalEditorConfiguration =
                HasText(value, "ExternalEditorLocation") || HasText(value, "ExternalEditorParameters") };
        }

        if (games.Length > 0)
        {
            games = games.Zip(items["GameSettings"].Value.EnumerateArray(),
                (game, value) => game == null ? null : game with { LaunchArguments = ReadText(value, "LaunchArguments"), HasLaunchArguments = HasText(value, "LaunchArguments") }).ToArray();
        }

        var appState = Read<LegacyAppState>("AppState", "IronyModManager.Models.AppState");
        var windowState = Read<LegacyWindowState>("WindowState", "IronyModManager.Models.WindowState");
        if (!consumed.Any(key => items[key].Value.ValueKind != JsonValueKind.Null))
        {
            throw new InvalidDataException("The legacy store contains no readable profile entries.");
        }

        return new(collections, aliases, games, prefs, appState, windowState, fields,
            items.Keys.Where(key => !consumed.Contains(key)).Order(StringComparer.Ordinal).ToArray());
    }

    private bool HasText(JsonElement value, string name) =>
        !string.IsNullOrWhiteSpace(ReadText(value, name));

    private string ReadText(JsonElement value, string name) =>
        value.TryGetProperty(name, out var property) ? property.GetString() : null;

    internal sealed record Snapshot(string Path, DateTimeOffset? Date, string ContentHash, LegacyProfile Profile, string Candidates = null);
}
