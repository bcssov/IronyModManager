using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Xunit;

namespace IronyModManager.Headless.Tests;

public sealed class ProfileMigrationTests : EngineProcess
{
    [Fact]
    public async Task Executes_and_reopens_each_profile_in_the_anonymized_v1_corpus()
    {
        var corpus = Path.Combine(AppContext.BaseDirectory, "Fixtures", "LegacyMigration");
        var paths = Directory.GetFiles(corpus, "Database*.json");
        Assert.Equal(29, paths.Length);
        var sourceHashes = paths.Select(HashFile).ToArray();
        // Each profile migrates in its own user account, so they do not wait for each other.
        var parallel = new ParallelOptions { MaxDegreeOfParallelism = OperatingSystem.IsWindows() ? 8 : 1 };
        await Parallel.ForEachAsync(paths, parallel, async (path, _) =>
        {
            var name = Path.GetFileNameWithoutExtension(path);
            var schema = name == "Database" ? "unversioned" : name["Database_".Length..];
            var parent = Directory.CreateDirectory(Path.Combine(root, schema)).FullName;
            var token = await MigrationToken(corpus, schema);
            var run = await Migrate(corpus, parent, schema, token, home: NewHome());
            using var result = ReadSuccessfulResult(run);
            Assert.Equal("completed", result.RootElement.GetProperty("status").GetString());

            await OpenPublishedProfile(parent);
            var final = Path.Combine(parent, "IronyModManager-v2");
            using var source = JsonDocument.Parse(File.ReadAllText(path));
            using var store = ReadPublishedStore(final);
            var original = ItemsByName(source.RootElement);
            var migrated = ItemsByName(store.RootElement.GetProperty("items"));
            CompareAppliedCollections(original["ModCollection"], migrated["ModCollection"]);
            CompareAppliedAliases(original.GetValueOrDefault("ModAliases"), migrated.GetValueOrDefault("ModAliases"));
            CompareAppliedSettings(original, migrated);

            using var marker = JsonDocument.Parse(File.ReadAllText(Path.Combine(final, "legacy-migration.json")));
            Assert.Equal(token, marker.RootElement.GetProperty("snapshotToken").GetString());
            Assert.Equal("application-store", marker.RootElement.GetProperty("scope").GetString());
            Assert.Equal(final, Assert.Single(Directory.GetDirectories(parent)));
        });
        Assert.Equal(sourceHashes, paths.Select(HashFile));
    }

    [Fact]
    public async Task Migrates_recovered_temporary_data_and_preserves_disabled_patch_metadata_and_unavailable_mods()
    {
        var source = NewDirectory("source");
        var parent = NewDirectory("destination");
        var gameProfile = NewDirectory("game-profile");
        var patch = Directory.CreateDirectory(Path.Combine(gameProfile, "mod", "IronyModManager_Recovery")).FullName;
        var patchState = Path.Combine(patch, "state.irony");
        File.WriteAllText(patchState, "independent game-side artifact");
        var launcher = Path.Combine(gameProfile, "launcher-v2.sqlite");
        File.WriteAllText(launcher, "independent launcher artifact");
        var main = Path.Combine(source, "Database_1.28.json");
        var temp = main + ".tmp";
        WriteExecutionFixture(main, "Older", "2026-01-01T00:00:00Z");
        WriteExecutionFixture(temp, "Recovery", "2026-02-01T00:00:00Z", gameProfile);
        var before = SnapshotTree();

        var token = await MigrationToken(source, "1.28");
        using var result = ReadSuccessfulResult(await Migrate(source, parent, "1.28", token));
        var preview = result.RootElement;
        Assert.Equal("completed", preview.GetProperty("status").GetString());
        Assert.Equal(temp, preview.GetProperty("selectedStore").GetString());
        var dispositions = preview.GetProperty("fields").EnumerateArray().ToArray();
        Assert.Contains(dispositions, item => item.GetProperty("field").GetString() == "Theme" &&
            item.GetProperty("action").GetString() == "exclude");
        Assert.Contains(dispositions, item => item.GetProperty("field").GetString() == "ExternalEditorParameters" &&
            item.GetProperty("action").GetString() == "defer");

        await OpenPublishedProfile(parent);
        using var document = ReadPublishedStore(Path.Combine(parent, "IronyModManager-v2"));
        var items = ItemsByName(document.RootElement.GetProperty("items"));
        var collection = Assert.Single(items["ModCollection"].EnumerateArray());
        Assert.Equal("Recovery", collection.GetProperty("Name").GetString());
        Assert.False(collection.GetProperty("PatchModEnabled").GetBoolean());
        Assert.Equal("preserved-merge", collection.GetProperty("MergedFolderName").GetString());
        Assert.Equal(new[] { "mod/unavailable.mod", "mod/second.mod" }, Column(collection, 1, "Descriptor").Select(e => e.GetString()));
        Assert.Equal("Example alias", Assert.Single(items["ModAliases"].EnumerateArray()).GetProperty("NameOverride").GetString());
        var game = Assert.Single(items["GameSettings"].EnumerateArray());
        Assert.Equal(gameProfile, game.GetProperty("UserDirectory").GetString());
        Assert.Equal("-example", game.GetProperty("LaunchArguments").GetString());
        Assert.Equal("en", items["Preferences"].GetProperty("Locale").GetString());
        Assert.NotEqual("Retired Theme", OptionalString(items["Preferences"], "Theme"));
        Assert.Null(OptionalString(items["Preferences"], "ExternalEditorParameters"));
        var after = SnapshotTree();
        Assert.All(before, original => Assert.Contains(original, after));

        var persisted = HashFile(Assert.Single(Directory.GetFiles(Path.Combine(parent, "IronyModManager-v2"), "irony-v2-*.json")));
        using var repeat = ReadMigrationResult(await Migrate(source, parent, "1.28", token), "destinationExists");
        Assert.Equal(persisted, HashFile(Assert.Single(Directory.GetFiles(Path.Combine(parent, "IronyModManager-v2"), "irony-v2-*.json"))));
    }

    [Fact]
    public async Task Migration_rejects_sources_changed_since_preview_and_rejects_missing_confirmation()
    {
        var source = NewDirectory("source");
        var parent = NewDirectory("destination");
        var path = Path.Combine(source, "Database_1.28.json");
        WriteExecutionFixture(path, "Before", "2026-01-01T00:00:00Z");
        var token = await MigrationToken(source, "1.28");
        using var unconfirmed = ReadMigrationResult(await Migrate(source, parent, "1.28", token, confirmed: false), "confirmationRequired");
        WriteExecutionFixture(path, "After", "2026-01-01T00:00:00Z");
        var changedHash = HashFile(path);
        using var changed = ReadMigrationResult(await Migrate(source, parent, "1.28", token), "sourceChanged");
        Assert.Empty(Directory.GetFileSystemEntries(parent));
        Assert.Equal(changedHash, HashFile(path));
        var newToken = await MigrationToken(source, "1.28");
        using var retry = ReadSuccessfulResult(await Migrate(source, parent, "1.28", newToken));
        Assert.Equal("completed", retry.RootElement.GetProperty("status").GetString());
    }

    [Fact]
    public async Task Migration_rejects_corrupted_or_unsupported_inputs_and_unsafe_paths()
    {
        var source = NewDirectory("source");
        var parent = NewDirectory("destination");
        var path = Path.Combine(source, "Database_1.28.json");
        File.WriteAllText(path, "not json");
        using var corrupted = ReadMigrationResult(await Migrate(source, parent, "1.28", "old"), "invalidSource");
        using var unsupported = ReadMigrationResult(await Migrate(source, parent, "1.29", "old"), "invalidSource");
        using var nested = ReadMigrationResult(await Migrate(source, NewDirectory(Path.Combine("source", "nested")), "1.28", "old"), "unsafeDestination");
        using var relative = ReadMigrationResult(await Migrate("source", parent, "1.28", "old"), "invalidSelection");
        Assert.Empty(Directory.GetFileSystemEntries(parent));
        Assert.Equal("not json", File.ReadAllText(path));

        WriteExecutionFixture(path, "Game profile overlap", "2026-01-01T00:00:00Z", parent);
        var token = await MigrationToken(source, "1.28");
        using var overlapsGame = ReadMigrationResult(await Migrate(source, parent, "1.28", token), "unsafeDestination");
        Assert.Empty(Directory.GetFileSystemEntries(parent));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Migration_refuses_a_steam_folder_that_does_not_exist(bool absolute)
    {
        var source = NewDirectory("source");
        var parent = NewDirectory("destination");
        WriteExecutionFixture(Path.Combine(source, "Database_1.28.json"), "Original", "2026-01-01T00:00:00Z");
        var token = await MigrationToken(source, "1.28");
        var steam = absolute ? Path.Combine(root, "missing-steam") : "missing-steam";

        var run = await RunCommand(HostDirectory, ["migrate-profile", source, "--schema", "1.28", "--profile-root", parent,
            "--expect", token, "--confirm", "--steam-root", steam]);

        Assert.Equal(1, run.ExitCode);
        Assert.Contains("missing-steam", run.Error);
        Assert.DoesNotContain("\"review\":", run.Error);
        Assert.Empty(Directory.GetFileSystemEntries(parent));
    }

    [Fact]
    public async Task Migration_revalidates_the_legacy_source_after_staging()
    {
        var source = NewDirectory("source");
        var parent = NewDirectory("destination");
        var path = Path.Combine(source, "Database_1.28.json");
        WriteExecutionFixture(path, "Before staging", "2026-01-01T00:00:00Z");
        var token = await MigrationToken(source, "1.28");

        using var result = ReadMigrationResult(await Migrate(source, parent, "1.28", token,
            whileRunning: async (process, cancellation) =>
            {
                await WaitForStage(process, parent, cancellation);
                WriteExecutionFixture(path, "Changed during staging", "2026-01-01T00:00:00Z");
            }), "sourceChanged");
        Assert.Empty(Directory.GetFileSystemEntries(parent));
        using var retry = ReadSuccessfulResult(await Migrate(source, parent, "1.28", await MigrationToken(source, "1.28")));
        Assert.Equal("completed", retry.RootElement.GetProperty("status").GetString());
    }

    [Fact]
    public async Task Migration_can_retry_after_the_child_is_terminated_in_staging()
    {
        var source = NewDirectory("source");
        var parent = NewDirectory("destination");
        var path = Path.Combine(source, "Database_1.28.json");
        WriteExecutionFixture(path, "Test", "2026-01-01T00:00:00Z");
        var hash = HashFile(path);
        var token = await MigrationToken(source, "1.28");

        var interrupted = await Migrate(source, parent, "1.28", token,
            whileRunning: async (process, cancellation) =>
            {
                await WaitForStage(process, parent, cancellation);
                process.Kill(entireProcessTree: true);
            });
        Assert.NotEqual(0, interrupted.ExitCode);
        Assert.False(Directory.Exists(Path.Combine(parent, "IronyModManager-v2")));
        Assert.Single(Directory.GetDirectories(parent, ".irony-v2-migration-*"));
        Assert.Equal(hash, HashFile(path));

        using var retry = ReadSuccessfulResult(await Migrate(source, parent, "1.28", token));
        Assert.Equal("completed", retry.RootElement.GetProperty("status").GetString());
        await OpenPublishedProfile(parent);
        Assert.Equal(hash, HashFile(path));
    }

    [Fact]
    public async Task Migration_refuses_to_publish_if_the_destination_appears_during_staging()
    {
        var source = NewDirectory("source");
        var parent = NewDirectory("destination");
        var path = Path.Combine(source, "Database_1.28.json");
        WriteExecutionFixture(path, "Test", "2026-01-01T00:00:00Z");
        var token = await MigrationToken(source, "1.28");
        var final = Path.Combine(parent, "IronyModManager-v2");
        var marker = Path.Combine(final, "existing.txt");

        using var refused = ReadMigrationResult(await Migrate(source, parent, "1.28", token,
            whileRunning: async (process, cancellation) =>
            {
                await WaitForStage(process, parent, cancellation);
                Directory.CreateDirectory(final);
                File.WriteAllText(marker, "keep this destination");
            }), "destinationExists");
        Assert.Equal("keep this destination", File.ReadAllText(marker));
        Assert.Equal(marker, Assert.Single(Directory.GetFiles(final)));
        Assert.Empty(Directory.GetDirectories(parent, ".irony-v2-migration-*"));

        File.Delete(marker);
        Directory.Delete(final);
        using var retry = ReadSuccessfulResult(await Migrate(source, parent, "1.28", token));
        Assert.Equal("completed", retry.RootElement.GetProperty("status").GetString());
    }

    private async Task WaitForStage(Process process, string parent, CancellationToken cancellation)
    {
        while (!Directory.GetDirectories(parent, ".irony-v2-migration-*").Any())
        {
            Assert.False(process.HasExited, "The process exited before starting migration staging.");
            await Task.Delay(5, cancellation);
        }
    }

    private JsonElement[] ArrayItems(JsonElement value) =>
        value.ValueKind == JsonValueKind.Array ? value.EnumerateArray().ToArray() : [];

    private void CompareAppliedCollections(JsonElement source, JsonElement actual)
    {
        var expected = ArrayItems(source);
        var stored = ArrayItems(actual);
        Assert.Equal(expected.Length, stored.Length);
        for (var index = 0; index < expected.Length; index++)
        {
            var original = expected[index];
            var migrated = stored[index];
            foreach (var key in new[] { "Name", "Game", "MergedFolderName" })
                Assert.Equal(OptionalString(original, key), OptionalString(migrated, key));
            Assert.False(migrated.TryGetProperty("Mods", out _));
            foreach (var (key, bit, field) in new[] { ("Mods", 1, "Descriptor"), ("ModNames", 2, "Name"), ("ModPaths", 4, "Path") })
                Assert.Equal(Strings(original, key), Column(migrated, bit, field).Select(e => e.GetString()));
            Assert.Equal(original.TryGetProperty("IsSelected", out var selected) && selected.GetBoolean(),
                migrated.GetProperty("IsSelected").GetBoolean());
            Assert.Equal(!original.TryGetProperty("PatchModEnabled", out var patch) || patch.GetBoolean(),
                migrated.GetProperty("PatchModEnabled").GetBoolean());

            var expectedIds = original.TryGetProperty("ModIds", out var originalIds) ? ArrayItems(originalIds) : [];
            var actualIds = Column(migrated, 8, "Source");
            Assert.Equal(expectedIds.Select(ReadSourceIds), actualIds.Select(ReadSourceIds));
        }
    }

    private (long? SteamId, long? ParadoxId) ReadSourceIds(JsonElement item)
    {
        long? OptionalId(string key) => item.ValueKind == JsonValueKind.Object && item.TryGetProperty(key, out var value) &&
            value.ValueKind != JsonValueKind.Null ? value.GetInt64() : null;
        return (OptionalId("SteamId"), OptionalId("ParadoxId"));
    }

    private void CompareAppliedAliases(JsonElement source, JsonElement migrated)
    {
        var aliases = ArrayItems(source).Select(item => (OptionalString(item, "Game"), OptionalString(item, "DescriptorFile"),
            OptionalString(item, "NameOverride")));
        var applied = ArrayItems(migrated).Select(item => (OptionalString(item, "Game"), OptionalString(item, "DescriptorFile"),
            OptionalString(item, "NameOverride")));
        Assert.Equal(aliases, applied);
    }

    private void CompareAppliedSettings(Dictionary<string, JsonElement> source, Dictionary<string, JsonElement> migrated)
    {
        var expectedGames = ArrayItems(source.GetValueOrDefault("GameSettings"));
        var actualGames = ArrayItems(migrated.GetValueOrDefault("GameSettings"));
        Assert.Equal(expectedGames.Length, actualGames.Length);
        for (var i = 0; i < expectedGames.Length; i++)
        {
            foreach (var key in new[] { "Type", "UserDirectory", "CustomModDirectory", "ExecutableLocation", "LaunchArguments" })
                Assert.Equal(OptionalString(expectedGames[i], key), OptionalString(actualGames[i], key));
            Assert.Equal(OptionalBoolean(expectedGames[i], "CloseAppAfterGameLaunch"),
                OptionalBoolean(actualGames[i], "CloseAppAfterGameLaunch"));
            Assert.Equal(OptionalBoolean(expectedGames[i], "RefreshDescriptors") ?? false,
                OptionalBoolean(actualGames[i], "RefreshDescriptors") ?? false);
        }
        if (source.TryGetValue("Preferences", out var expected) && expected.ValueKind == JsonValueKind.Object)
        {
            var actual = migrated.GetValueOrDefault("Preferences");
            foreach (var key in new[] { "Game", "Locale", "MergedCollectionNameTemplate", "MergeCollectionModNameTemplate" })
                Assert.Equal(OptionalString(expected, key), OptionalString(actual, key));
            Assert.Equal(Strings(expected, "ConflictSolverLanguages"), Strings(actual, "ConflictSolverLanguages"));
            Assert.Equal(OptionalBoolean(expected, "ConflictSolverLanguagesSet") ?? false,
                OptionalBoolean(actual, "ConflictSolverLanguagesSet") ?? false);
        }
    }
}

public sealed class ProfileAppearanceMigrationTests : EngineProcess
{
    [Theory]
    [InlineData("Light", "de-DE", "light", "de", "mapped", "mapped")]
    [InlineData("FluentLight", "en", "light", "en", "mapped", "mapped")]
    [InlineData("MaterialLight", "zh-CN", "light", "zh", "mapped", "mapped")]
    [InlineData("Dark", "fr", "dark", "fr", "mapped", "mapped")]
    [InlineData("FluentDark", "hr", "dark", "hr", "mapped", "mapped")]
    [InlineData("MaterialDark", "ru", "dark", "ru", "mapped", "mapped")]
    [InlineData("Retired Theme", "ja-JP", null, null, "unsupported", "unsupported")]
    [InlineData(null, null, null, null, "missing", "missing")]
    public async Task Preview_and_execution_map_appearance_and_application_locale_consistently(
        string theme, string locale, string appearance, string mappedLocale, string appearanceStatus, string localeStatus)
    {
        var source = NewDirectory("preferences-source");
        var destination = NewDirectory("preferences-destination");
        var path = Path.Combine(source, "Database_1.28.json");
        WriteExecutionFixture(path, "Preferences", "2026-01-01T00:00:00Z", theme: theme, locale: locale);
        var original = HashFile(path);

        using var preview = ReadSuccessfulResult(await RunCommand(HostDirectory, ["migration-preview", source, "--schema", "1.28"]));
        var projected = preview.RootElement.GetProperty("mappedPreferences");
        Assert.Equal(appearance, OptionalString(projected, "appearance"));
        Assert.Equal(appearanceStatus, projected.GetProperty("appearanceStatus").GetString());
        Assert.Equal(mappedLocale, OptionalString(projected, "locale"));
        Assert.Equal(localeStatus, projected.GetProperty("localeStatus").GetString());
        var token = preview.RootElement.GetProperty("snapshotToken").GetString();
        using var result = ReadSuccessfulResult(await Migrate(source, destination, "1.28", token));
        await OpenPublishedProfile(destination);
        using var output = ReadPublishedStore(Path.Combine(destination, "IronyModManager-v2"));
        var preferences = ItemsByName(output.RootElement.GetProperty("items"))["Preferences"];
        Assert.Equal(mappedLocale, OptionalString(preferences, "Locale"));
        Assert.Equal(appearance, OptionalString(preferences, "Appearance"));
        Assert.Null(OptionalString(preferences, "Theme"));
        Assert.Equal(["l_french"], Strings(preferences, "ConflictSolverLanguages"));
        Assert.True(preferences.GetProperty("ConflictSolverLanguagesSet").GetBoolean());
        Assert.Equal(original, HashFile(path));
        await using var ipc = StartIpc(profileParent: destination);
        await InitializeIpc(ipc);
        Assert.Equal(mappedLocale ?? "en", (await ReadIpcLocale(ipc)).GetProperty("locale").GetString());
        await StopIpc(ipc);
    }
}
