using System;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Security.Cryptography;
using System.Text.Json;
using System.Threading.Tasks;
using Xunit;

namespace IronyModManager.Headless.Tests;

public sealed partial class EngineProcessTests
{
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Legacy_preview_preserves_order_and_inspects_real_format_patch_artifacts(bool gzip)
    {
        WriteStore("1.28", "Modern", "2026-01-03T00:00:00Z");
        var modRoot = Directory.CreateDirectory(Path.Combine(root, "mod")).FullName;
        File.WriteAllText(Path.Combine(modRoot, "installed.mod"), "name=Installed");
        File.WriteAllText(Path.Combine(modRoot, "IronyModManager_Modern.mod"), "name=Patch");
        var patch = Directory.CreateDirectory(Path.Combine(modRoot, "IronyModManager_Modern")).FullName;
        var history = Directory.CreateDirectory(Path.Combine(patch, "state_conflict_history", "common", "jobs", "txt")).FullName;
        File.WriteAllText(Path.Combine(history, "old_job.txt"), "preserve this history");
        var generated = Directory.CreateDirectory(Path.Combine(patch, "common", "jobs")).FullName;
        File.WriteAllText(Path.Combine(generated, "patch.txt"), "preserve this patch");
        const string state = """
            {"LoadOrder":["mod/installed.mod","mod/missing.mod"],"AllowedLanguages":["l_english"],"Conflicts":[],
            "ResolvedConflicts":[{}],"IgnoredConflicts":[],"IgnoreConflictPaths":"common/foo","Mode":1,
            "ConflictHistory":[{"Type":"common/jobs/txt","Id":"old_job","Code":null},{"Type":"common/jobs/txt","Id":"missing","Code":null},
            {"Type":"common/jobs/txt","Id":"inline","Code":"inline source"}]}
            """;
        WritePatchState(patch, state, gzip);

        var before = SnapshotTree();
        using var result = ReadSuccessfulResult(await Preview("--mod-root", "Stellaris", modRoot));
        var preview = result.RootElement;
        Assert.Equal("needsReview", preview.GetProperty("status").GetString());
        var profile = preview.GetProperty("profile");
        Assert.Equal("An alias", Assert.Single(profile.GetProperty("modAliases").EnumerateArray()).GetProperty("nameOverride").GetString());
        Assert.Equal("en", profile.GetProperty("preferences").GetProperty("locale").GetString());
        Assert.True(profile.GetProperty("preferences").GetProperty("hasExternalEditorConfiguration").GetBoolean());
        Assert.Equal("Stellaris", Assert.Single(profile.GetProperty("gameSettings").EnumerateArray()).GetProperty("type").GetString());
        Assert.True(profile.GetProperty("appState").GetProperty("useNewDiffViewer").GetBoolean());
        Assert.Equal(800, profile.GetProperty("windowState").GetProperty("width").GetInt32());
        var collection = Assert.Single(preview.GetProperty("collections").EnumerateArray());
        var order = collection.GetProperty("loadOrder").EnumerateArray().ToArray();
        Assert.Equal("mod/installed.mod", order[0].GetProperty("descriptor").GetString());
        Assert.Equal("present", order[0].GetProperty("descriptorStatus").GetString());
        Assert.Equal("mod/missing.mod", order[1].GetProperty("descriptor").GetString());
        Assert.Equal("missing", order[1].GetProperty("descriptorStatus").GetString());
        var patchPreview = collection.GetProperty("patch");
        Assert.Equal("present", Assert.Single(patchPreview.GetProperty("descriptors").EnumerateArray()).GetProperty("status").GetString());
        Assert.Equal("common", Assert.Single(patchPreview.GetProperty("generatedEntries").EnumerateArray()).GetString());
        var patchState = patchPreview.GetProperty("state");
        Assert.Equal(1, patchState.GetProperty("mode").GetInt32());
        Assert.Equal("present", patchState.GetProperty("file").GetProperty("status").GetString());
        Assert.True(patchState.GetProperty("hasIgnoreRules").GetBoolean());
        Assert.Equal(1, patchState.GetProperty("resolved").GetInt32());
        Assert.Equal(3, patchState.GetProperty("historyEntries").GetInt32());
        Assert.Equal(new[] { "present", "missing" }, patchState.GetProperty("historyFiles").EnumerateArray()
            .Select(item => item.GetProperty("status").GetString()));
        Assert.Contains(preview.GetProperty("actions").EnumerateArray(), item => item.GetProperty("action").GetString() == "rebuild");
        Assert.False(Directory.Exists(Profile));
        Assert.Equal(before, SnapshotTree());
    }

    [Fact]
    public async Task Legacy_preview_selects_highest_supported_schema_and_allows_explicit_older_snapshot()
    {
        WriteStore("1.1", "Old", null, older: true);
        WriteStore("1.28", "Current", "2026-01-01T00:00:00Z");
        WriteStore("1.29", "Future", "2027-01-01T00:00:00Z");
        WriteStore("2.0", "Unsupported", "2024-01-01T00:00:00Z");
        using var latest = ReadSuccessfulResult(await Preview());
        Assert.EndsWith("Database_1.28.json", latest.RootElement.GetProperty("selectedStore").GetString());
        Assert.Equal(4, latest.RootElement.GetProperty("stores").GetArrayLength());
        using var older = ReadSuccessfulResult(await Preview("--schema", "1.1"));
        var profile = older.RootElement.GetProperty("profile");
        Assert.Empty(profile.GetProperty("modAliases").EnumerateArray());
        Assert.True(Assert.Single(profile.GetProperty("modCollection").EnumerateArray()).GetProperty("patchModEnabled").GetBoolean());
        Assert.Equal("Old", Assert.Single(older.RootElement.GetProperty("collections").EnumerateArray()).GetProperty("name").GetString());
        Assert.False(Directory.Exists(Profile));

        var unsupported = await Preview("--schema", "1.29");
        Assert.Equal(1, unsupported.ExitCode);
        using var result = JsonDocument.Parse(unsupported.Output);
        Assert.Equal("noSupportedStore", result.RootElement.GetProperty("status").GetString());
        Assert.Equal(JsonValueKind.Null, result.RootElement.GetProperty("profile").ValueKind);
    }

    [Theory]
    [InlineData("older", true)]
    [InlineData("same", false)]
    [InlineData("corrupt", true)]
    [InlineData("missing", true)]
    public async Task Legacy_preview_recovers_main_and_temporary_snapshots(string mainState, bool useTemp)
    {
        var mainPath = Path.Combine(root, "Database_1.28.json");
        if (mainState == "corrupt")
            File.WriteAllText(mainPath, "not json");
        else if (mainState != "missing")
            WriteStore("1.28", "Main", mainState == "same" ? "2026-01-02T00:00:00Z" : "2026-01-01T00:00:00Z");
        WriteStore("1.28", "Temporary", "2026-01-02T00:00:00Z", temporary: true);

        var before = SnapshotTree();
        using var result = ReadSuccessfulResult(await Preview());
        Assert.EndsWith(useTemp ? ".json.tmp" : ".json", result.RootElement.GetProperty("selectedStore").GetString());
        Assert.Equal(useTemp ? "Temporary" : "Main",
            Assert.Single(result.RootElement.GetProperty("collections").EnumerateArray()).GetProperty("name").GetString());
        Assert.Equal(before, SnapshotTree());
    }

    [Fact]
    public async Task Legacy_preview_selects_an_unversioned_standalone_store_without_a_timestamp()
    {
        WriteStore("unversioned", "Original", null, older: true);

        using var result = ReadSuccessfulResult(await Preview());
        var preview = result.RootElement;
        Assert.EndsWith("Database.json", preview.GetProperty("selectedStore").GetString());
        Assert.Empty(preview.GetProperty("issues").EnumerateArray());
        Assert.Equal("Original", Assert.Single(preview.GetProperty("collections").EnumerateArray()).GetProperty("name").GetString());
    }

    [Theory]
    [InlineData(null, null)]
    [InlineData(null, "2026-01-02T00:00:00Z")]
    [InlineData("2026-01-01T00:00:00Z", null)]
    [InlineData("bad timestamp", "2026-01-02T00:00:00Z")]
    public async Task Legacy_preview_flags_ambiguous_recovery_and_previews_the_main_store(string mainDate, string tempDate)
    {
        WriteStore("1.20", "Main", mainDate, older: true);
        WriteStore("1.20", "Temporary", tempDate, temporary: true, older: true);
        var before = SnapshotTree();

        using var result = ReadSuccessfulResult(await Preview());
        var preview = result.RootElement;
        Assert.EndsWith("Database_1.20.json", preview.GetProperty("selectedStore").GetString());
        Assert.Equal("needsReview", preview.GetProperty("status").GetString());
        Assert.Contains(preview.GetProperty("issues").EnumerateArray(),
            item => item.GetProperty("code").GetString() == "RecoveryOrderUnknown");
        Assert.Equal(before, SnapshotTree());
    }

    [Fact]
    public async Task Legacy_preview_can_read_a_temporary_store_without_a_timestamp_when_it_is_the_only_copy()
    {
        WriteStore("1.20", "Temporary", null, temporary: true, older: true);

        using var result = ReadSuccessfulResult(await Preview());
        Assert.EndsWith("Database_1.20.json.tmp", result.RootElement.GetProperty("selectedStore").GetString());
        Assert.Contains(result.RootElement.GetProperty("issues").EnumerateArray(),
            item => item.GetProperty("code").GetString() == "TemporarySnapshotSelected");
    }

    [Theory]
    [InlineData(null, "noSupportedStore")]
    [InlineData("broken", "unreadable")]
    [InlineData("[]", "unreadable")]
    [InlineData("""[{"Type":"System.String","Name":"ModCollection","Value":"wrong"},{"Type":"InternalStorageDateId","Name":"InternalStorageDateId","Value":"2026-01-01T00:00:00Z"}]""", "unreadable")]
    public async Task Legacy_preview_does_not_report_invalid_or_missing_data_as_empty_profile(string contents, string status)
    {
        if (contents != null)
            File.WriteAllText(Path.Combine(root, "Database_1.28.json"), contents);
        var before = SnapshotTree();
        var run = await Preview();
        Assert.Equal(1, run.ExitCode);
        using var result = JsonDocument.Parse(run.Output);
        Assert.Equal(status, result.RootElement.GetProperty("status").GetString());
        Assert.Equal(JsonValueKind.Null, result.RootElement.GetProperty("profile").ValueKind);
        Assert.NotEmpty(result.RootElement.GetProperty("issues").EnumerateArray());
        Assert.Equal(before, SnapshotTree());
        Assert.False(Directory.Exists(Profile));
    }

    [Fact]
    public async Task Legacy_preview_does_not_follow_unapproved_paths_or_promote_patch_recovery_files()
    {
        WriteStore("1.28", "Modern", "2026-01-03T00:00:00Z");
        var approved = Directory.CreateDirectory(Path.Combine(root, "mod")).FullName;
        var patch = Directory.CreateDirectory(Path.Combine(approved, "IronyModManager_Modern")).FullName;
        File.WriteAllText(Path.Combine(patch, "state.json"),
            """{"ConflictHistory":[{"Type":"../outside","Id":"secret","Code":null}]}""");
        File.WriteAllText(Path.Combine(patch, "state.json.bak"), """{"LoadOrder":[]}""");
        var before = SnapshotTree();

        using var uncheckedPreview = ReadSuccessfulResult(await Preview());
        var uncheckedCollection = Assert.Single(uncheckedPreview.RootElement.GetProperty("collections").EnumerateArray());
        Assert.All(uncheckedCollection.GetProperty("loadOrder").EnumerateArray(),
            item => Assert.Equal("unchecked", item.GetProperty("descriptorStatus").GetString()));
        using var checkedPreview = ReadSuccessfulResult(await Preview("--mod-root", "Stellaris", approved));
        var collection = Assert.Single(checkedPreview.RootElement.GetProperty("collections").EnumerateArray());
        var patchPreview = collection.GetProperty("patch");
        Assert.Equal("unreadable", patchPreview.GetProperty("state").GetProperty("file").GetProperty("status").GetString());
        Assert.Single(patchPreview.GetProperty("otherSnapshots").EnumerateArray());
        Assert.Equal("review", patchPreview.GetProperty("action").GetString());
        Assert.Equal(before, SnapshotTree());
    }

    [Fact]
    public async Task Legacy_preview_composes_a_single_reader_for_the_archived_v1_schemas()
    {
        var corpus = Path.Combine(AppContext.BaseDirectory, "Fixtures", "LegacyMigration");
        var paths = Directory.GetFiles(corpus, "Database*.json");
        Assert.Equal(29, paths.Length);
        foreach (var path in paths)
        {
            var name = Path.GetFileNameWithoutExtension(path);
            var schema = name == "Database" ? "unversioned" : name["Database_".Length..];
            using var result = ReadSuccessfulResult(await RunCommand(HostDirectory, ["migration-preview", corpus, "--schema", schema]));
            var preview = result.RootElement;
            var candidate = Assert.Single(preview.GetProperty("stores").EnumerateArray(),
                item => item.GetProperty("schema").GetString() == schema);
            Assert.True(candidate.GetProperty("supported").GetBoolean());

            Assert.Equal(path, preview.GetProperty("selectedStore").GetString());
            using var snapshot = JsonDocument.Parse(File.ReadAllText(path));
            var sourceCollections = snapshot.RootElement.EnumerateArray()
                .Single(item => item.GetProperty("Name").GetString() == "ModCollection").GetProperty("Value");
            var planned = preview.GetProperty("collections").EnumerateArray().ToArray();
            Assert.Equal(sourceCollections.GetArrayLength(), planned.Length);
            for (var i = 0; i < planned.Length; i++)
            {
                var orderedDescriptors = sourceCollections[i].GetProperty("Mods").EnumerateArray().Select(mod => mod.GetString());
                Assert.Equal(orderedDescriptors, planned[i].GetProperty("loadOrder").EnumerateArray()
                    .Select(mod => mod.GetProperty("descriptor").GetString()));
            }
        }
        Assert.False(Directory.Exists(Profile));
    }

    private Task<ProcessResult> Preview(params string[] args) =>
        RunCommand(HostDirectory, ["migration-preview", root, .. args]);

    private void WriteStore(string schema, string name, string date, bool temporary = false, bool older = false)
    {
        var collectionType = older ? "IronyModManager.Models.Common.IModCollection" : "IronyModManager.Models.ModCollection";
        var entries = new[]
        {
            new { Type = $"IEnumerable<{collectionType}>", Name = "ModCollection",
                Value = (object)new[] { new { Name = name, Game = "Stellaris", Mods = new[] { "mod/installed.mod", "mod/missing.mod" } } } },
            new { Type = "IEnumerable<IronyModManager.Storage.ModAlias>", Name = "ModAliases",
                Value = (object)new[] { new { Game = "Stellaris", DescriptorFile = "mod/installed.mod", NameOverride = "An alias" } } },
            new { Type = "IEnumerable<IronyModManager.Models.GameSettings>", Name = "GameSettings",
                Value = (object)new[] { new { Type = "Stellaris", UserDirectory = "stored-path-should-not-be-opened" } } },
            new { Type = "IronyModManager.Models.Preferences", Name = "Preferences",
                Value = (object)new { Locale = "en", ExternalEditorParameters = "redacted in the preview" } },
            new { Type = "IronyModManager.Models.AppState", Name = "AppState", Value = (object)new { CollectionJumpOnPositionChange = true } },
            new { Type = "IronyModManager.Models.WindowState", Name = "WindowState", Value = (object)new { Width = 800 } },
            new { Type = "InternalStorageDateId", Name = "InternalStorageDateId", Value = (object)date }
        };

        var fileName = schema == "unversioned" ? "Database.json" : $"Database_{schema}.json";
        File.WriteAllText(Path.Combine(root, fileName + (temporary ? ".tmp" : "")),
            JsonSerializer.Serialize(entries.Where(item => (!older || item.Name != "ModAliases") &&
                (date != null || item.Name != "InternalStorageDateId"))));
    }

    private void WritePatchState(string folder, string contents, bool gzip)
    {
        if (!gzip)
        {
            File.WriteAllText(Path.Combine(folder, "state.json"), contents);
            return;
        }

        using var file = File.Create(Path.Combine(folder, "state.irony"));
        using var stream = new GZipStream(file, CompressionLevel.Fastest);
        using var text = new StreamWriter(stream);
        text.Write(contents);
    }

    private string[] SnapshotTree() =>
        Directory.EnumerateFiles(root, "*", SearchOption.AllDirectories)
            .Select(file => Path.GetRelativePath(root, file) + ":" + Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(file))))
            .Order(StringComparer.Ordinal).ToArray();
}
