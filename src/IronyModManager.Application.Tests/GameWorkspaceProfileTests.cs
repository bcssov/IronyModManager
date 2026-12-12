using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading.Tasks;
using IronyModManager.DI;
using IronyModManager.Localization.ResourceProviders;
using IronyModManager.Models.Common;
using IronyModManager.Services.Common;
using IronyModManager.Shared;
using IronyModManager.Shared.Cache;
using IronyModManager.Shared.Configuration;
using IronyModManager.Storage.Common;
using Moq;
using SimpleInjector;
using Xunit;

namespace IronyModManager.Application.Tests;

public sealed class GameWorkspaceProfileTests : IDisposable
{
    private readonly DirectoryInfo profile = Directory.CreateTempSubdirectory("irony-application-");

    private string StoreFile => Assert.Single(Directory.GetFiles(profile.FullName, "irony-v2-*.json"));

    public void Dispose() => profile.Delete(recursive: true);

    [Fact]
    public void Real_services_restore_and_persist_selection_in_an_isolated_v2_profile()
    {
        using var container = Open();
        var storage = container.GetInstance<IStorageProvider>();
        RegisterGame(container, storage, "Fixture One", "one", profile.FullName);
        RegisterGame(container, storage, "Fixture Two", "two", profile.FullName);

        var preferences = container.GetInstance<IPreferencesService>();
        var saved = preferences.Get();
        saved.Game = "Fixture One";
        Assert.True(preferences.Save(saved));

        var workspace = container.GetInstance<GameWorkspace>();
        Assert.Equal("one", workspace.GetActiveGame().GameId);

        var result = workspace.SelectGame("TWO");

        Assert.Equal(GameSelectionStatus.Changed, result.Status);
        Assert.Equal(new ActiveGameContext("two", "Fixture Two", true, false), result.ActiveGame);
        Assert.Equal("Fixture Two", preferences.Get().Game);
        Assert.Equal(result.ActiveGame, container.GetInstance<GameWorkspace>().GetActiveGame());
        using var persisted = JsonDocument.Parse(File.ReadAllText(StoreFile));
        Assert.Contains(persisted.RootElement.GetProperty("items").EnumerateArray(),
            item => item.TryGetProperty("Value", out var value) && value.ValueKind == JsonValueKind.Object &&
                value.TryGetProperty("Game", out var game) && game.GetString() == "Fixture Two");
    }

    [Fact]
    public void Rejected_replacements_never_enter_a_later_snapshot_and_identical_retries_persist()
    {
        using (var container = Open())
        {
            var storage = container.GetInstance<IStorageProvider>();
            var preferences = storage.GetPreferences();
            var game = container.GetInstance<IGameSettings>();
            game.Type = "Stellaris";
            var collection = container.GetInstance<IModCollection>();
            collection.Game = game.Type;
            var alias = container.GetInstance<IModAlias>();
            alias.Game = game.Type;
            alias.DescriptorFile = "mod/example.mod";
            var app = storage.GetAppState();
            var window = storage.GetWindowState();

            void Edit(string value, int width)
            {
                preferences.Locale = value;
                game.LaunchArguments = value;
                collection.Name = value;
                alias.NameOverride = value;
                app.CollectionModsSearchTerm = value;
                window.Width = width;
            }

            Func<bool>[] saves =
            [
                () => storage.SetPreferences(preferences),
                () => storage.SetGameSettings([game]),
                () => storage.SetModCollections([collection]),
                () => storage.SetModAliases([alias]),
                () => storage.SetAppState(app),
                () => storage.SetWindowState(window)
            ];

            Edit("en", 800);
            foreach (var save in saves)
                Assert.True(save());

            var path = StoreFile;
            var original = File.ReadAllBytes(path);
            Edit("hr", 900);
            Edit("de", 1000);
            Assert.Equal(original, File.ReadAllBytes(path));
            AssertSnapshot(storage, "en", 800);

            // A directory in place of the file prevents replacement even under an
            // elevated test runner. Equality must still work while writes are blocked.
            File.Move(path, path + ".saved");
            Directory.CreateDirectory(path);
            try
            {
                foreach (var save in saves)
                {
                    AssertWriteFailure(() => save());
                    AssertWriteFailure(() => save());
                    AssertSnapshot(storage, "en", 800);
                }
                Edit("en", 800);
                foreach (var save in saves)
                    Assert.True(save());
            }
            finally
            {
                Directory.Delete(path);
                File.Move(path + ".saved", path);
            }

            Assert.Equal(original, File.ReadAllBytes(path));
            Assert.Empty(Directory.GetFiles(profile.FullName, "*.tmp"));
            Edit("de", 1000);
            Assert.True(storage.SetWindowState(window));
            AssertSnapshot(storage, "en", 1000);
            // Verify the unrelated write on disk before retrying in this same host.
            using var persisted = JsonDocument.Parse(File.ReadAllText(path));
            var items = persisted.RootElement.GetProperty("items").EnumerateArray()
                .ToDictionary(item => item.GetProperty("Name").GetString(), item => item.GetProperty("Value"));
            Assert.Equal("en", items["Preferences"].GetProperty("Locale").GetString());
            Assert.Equal("en", items["GameSettings"][0].GetProperty("LaunchArguments").GetString());
            Assert.Equal("en", items["ModCollection"][0].GetProperty("Name").GetString());
            Assert.Equal("en", items["ModAliases"][0].GetProperty("NameOverride").GetString());
            Assert.Equal("en", items["AppState"].GetProperty("CollectionModsSearchTerm").GetString());
            Assert.Equal(1000, items["WindowState"].GetProperty("Width").GetInt32());

            foreach (var save in saves)
                Assert.True(save());
            AssertSnapshot(storage, "de", 1000);
        }

        using var reopened = Open();
        AssertSnapshot(reopened.GetInstance<IStorageProvider>(), "de", 1000);
    }

    [Fact]
    public void Nested_ids_and_preference_lists_are_detached_in_both_directions()
    {
        using (var container = Open())
        {
            var storage = container.GetInstance<IStorageProvider>();
            var collection = container.GetInstance<IModCollection>();
            collection.Name = "Example";
            collection.Game = "Stellaris";
            var source = container.GetInstance<IModCollectionSourceInfo>();
            source.SteamId = 42;
            collection.ModIds = [source, null];
            collection.Mods = ["a.mod", "b.mod"];
            var preferences = storage.GetPreferences();
            preferences.ConflictSolverLanguages = ["l_english"];
            Assert.True(storage.SetPreferences(preferences));
            Assert.True(storage.SetModCollections([collection]));

            source.SteamId = 43;
            preferences.ConflictSolverLanguages.Clear();
            var draft = storage.GetModCollections().Single();
            Assert.Equal(42, draft.ModIds.First().SteamId);
            Assert.Null(draft.ModIds.Last());
            draft.ModIds.First().SteamId = 44;
            var languages = storage.GetPreferences().ConflictSolverLanguages;
            Assert.Equal("l_english", Assert.Single(languages));
            languages.Clear();
            Assert.Equal("l_english", Assert.Single(storage.GetPreferences().ConflictSolverLanguages));
            Assert.Equal(42, storage.GetModCollections().Single().ModIds.First().SteamId);
            Assert.True(storage.SetModCollections([draft]));
            Assert.Equal(44, storage.GetModCollections().Single().ModIds.First().SteamId);
            draft.ModIds.First().ParadoxId = 99;
            Assert.True(storage.SetModCollections([draft]));
            Assert.Equal(99, storage.GetModCollections().Single().ModIds.First().ParadoxId);
            draft.ModIds = draft.ModIds.Reverse().ToArray();
            Assert.True(storage.SetModCollections([draft]));
            var bytes = File.ReadAllBytes(StoreFile);
            Assert.True(storage.SetModCollections(storage.GetModCollections()));
            Assert.Equal(bytes, File.ReadAllBytes(StoreFile));
        }

        using var reopened = Open();
        var restored = reopened.GetInstance<IStorageProvider>();
        var ids = restored.GetModCollections().Single().ModIds;
        Assert.Null(ids.First());
        Assert.Equal(44, ids.Last().SteamId);
        Assert.Equal(99, ids.Last().ParadoxId);
        Assert.Equal("l_english", Assert.Single(restored.GetPreferences().ConflictSolverLanguages));
    }

    [Fact]
    public void Selection_failure_keeps_the_first_commit_and_retries_the_active_game_preference()
    {
        using (var container = Open())
        {
            var storage = container.GetInstance<IStorageProvider>();
            RegisterGame(container, storage, "Fixture One", "one", profile.FullName);
            RegisterGame(container, storage, "Fixture Two", "two", profile.FullName);
            var preferences = storage.GetPreferences();
            preferences.Game = "Fixture One";
            Assert.True(storage.SetPreferences(preferences));

            var workspace = container.GetInstance<GameWorkspace>();
            var database = container.GetInstance<IDatabase>();
            var path = StoreFile;
            void BlockSecondWrite(object sender, System.ComponentModel.PropertyChangingEventArgs args)
            {
                if (args.PropertyName == nameof(IDatabase.Preferences))
                {
                    File.Move(path, path + ".saved");
                    Directory.CreateDirectory(path);
                }
            }

            database.PropertyChanging += BlockSecondWrite;
            try
            {
                AssertWriteFailure(() => workspace.SelectGame("two"));
            }
            finally
            {
                database.PropertyChanging -= BlockSecondWrite;
                if (Directory.Exists(path))
                    Directory.Delete(path);
                if (File.Exists(path + ".saved"))
                    File.Move(path + ".saved", path);
            }

            Assert.Equal("one", workspace.GetActiveGame().GameId);
            Assert.Equal("Fixture Two", Assert.Single(storage.GetGameSettings()).Type);
        }

        using (var container = Open())
        {
            var storage = container.GetInstance<IStorageProvider>();
            Assert.Equal("Fixture One", storage.GetPreferences().Game);
            Assert.Equal("Fixture Two", Assert.Single(storage.GetGameSettings()).Type);
            RegisterGame(container, storage, "Fixture One", "one", profile.FullName);
            RegisterGame(container, storage, "Fixture Two", "two", profile.FullName);
            Assert.Equal(GameSelectionStatus.Changed, container.GetInstance<GameWorkspace>().SelectGame("two").Status);
        }

        using var reopened = Open();
        Assert.Equal("Fixture Two", reopened.GetInstance<IStorageProvider>().GetPreferences().Game);
    }

    private static void AssertSnapshot(IStorageProvider storage, string value, int width)
    {
        Assert.Equal(value, storage.GetPreferences().Locale);
        Assert.Equal(value, storage.GetGameSettings().Single().LaunchArguments);
        Assert.Equal(value, storage.GetModCollections().Single().Name);
        Assert.Equal(value, storage.GetModAliases().Single().NameOverride);
        Assert.Equal(value, storage.GetAppState().CollectionModsSearchTerm);
        Assert.Equal(width, storage.GetWindowState().Width);
    }

    private static void AssertWriteFailure(Action save)
    {
        var failure = Record.Exception(save);
        Assert.True(failure is IOException or UnauthorizedAccessException, failure?.ToString() ?? "Write unexpectedly succeeded.");
    }

    [Fact]
    public async Task Workspace_inspection_preserves_selection_settings_load_order_descriptors_and_profile_bytes()
    {
        var data = Directory.CreateDirectory(Path.Combine(profile.FullName, "data")).FullName;
        var mod = Directory.CreateDirectory(Path.Combine(data, "mod")).FullName;
        var custom = Directory.CreateDirectory(Path.Combine(data, "custom")).FullName;
        var exe = Path.Combine(data, "fixture.exe");
        File.WriteAllText(exe, "fixture");
        File.WriteAllText(Path.Combine(mod, "one.mod"), "name=\"One\"\npath=\"mod/one\"");
        File.WriteAllText(Path.Combine(data, "dlc_load.json"), "{\"enabled_mods\":[\"mod/one.mod\"]}");
        using (var setup = Open())
        {
            var storage = setup.GetInstance<IStorageProvider>();
            var preferences = storage.GetPreferences();
            preferences.Game = "Fixture One";
            Assert.True(storage.SetPreferences(preferences));
            var settings = setup.GetInstance<IGameSettings>();
            settings.Type = "Fixture Two";
            settings.UserDirectory = data;
            settings.CustomModDirectory = custom;
            settings.ExecutableLocation = exe;
            settings.LaunchArguments = "--fixture";
            Assert.True(storage.SetGameSettings([settings]));
            var collection = setup.GetInstance<IModCollection>();
            collection.Name = "Ordered";
            collection.Game = "Fixture One";
            collection.Mods = ["b.mod", "a.mod"];
            Assert.True(storage.SetModCollections([collection]));
        }

        string[] Files() => Directory.GetFiles(data, "*", SearchOption.AllDirectories).Append(StoreFile)
            .Order().Select(file => file + Convert.ToBase64String(File.ReadAllBytes(file))).ToArray();
        var before = Files();
        var timestamp = File.GetLastWriteTimeUtc(StoreFile);
        using var container = Open();
        var store = container.GetInstance<IStorageProvider>();
        RegisterGame(container, store, "Fixture One", "one", data);
        RegisterGame(container, store, "Fixture Two", "two", data);
        var workspace = container.GetInstance<GameWorkspace>();
        var context = await workspace.InspectAsync(null, false, null, default);
        Assert.Equal("one", context.ActiveGameId);
        Assert.Null(context.GameId);
        var snapshot = await workspace.InspectAsync("TWO", false, null, default);
        Assert.Equal("two", snapshot.GameId);
        Assert.Equal("one", snapshot.ActiveGameId);
        Assert.True(snapshot.Configuration.HasSettings);
        Assert.True(snapshot.Configuration.HasArguments);
        Assert.Equal("available", snapshot.Configuration.Executable);
        Assert.Equal("available", snapshot.Configuration.Installation);
        Assert.Equal("available", snapshot.Configuration.Sources.Custom);
        Assert.Null(snapshot.Discovery);
        var refreshed = await workspace.InspectAsync("two", true, null, default);
        Assert.True(refreshed.Discovery.Authoritative);
        Assert.Equal("One", Assert.Single(refreshed.Discovery.Preview));
        var query = new InstalledQuery(refreshed.WorkspaceId, refreshed.Revision, "two", "", "name", false, 0, 80);
        var installed = Assert.Single(workspace.BrowseInstalled(query, default).Rows);
        Assert.Equal("mod/one.mod", installed.Descriptor);
        Assert.Equal("Local", installed.Source);
        Assert.Equal(installed.Id, Assert.Single(workspace.BrowseInstalled(query with { Sort = "version" }, default).Rows).Id);
        Assert.Equal(context.WorkspaceId, refreshed.WorkspaceId);
        Assert.True(context.Revision < snapshot.Revision && snapshot.Revision < refreshed.Revision);
        var overridden = await workspace.InspectAsync("two", false, new("two", data), default);
        Assert.True(overridden.Configuration.DataOverride);
        Assert.Equal("unset", overridden.Configuration.Sources.Custom);
        Assert.Equal(custom, workspace.GetGames().Single(g => g.Abrv == "two").CustomModDirectory);
        Assert.Equal("one", workspace.GetActiveGame().GameId);
        Assert.Equal("Fixture One", store.GetPreferences().Game);
        Assert.Equal(new[] { "b.mod", "a.mod" }, Assert.Single(store.GetModCollections()).Mods);
        Assert.Equal(before, Files());
        Assert.Equal(timestamp, File.GetLastWriteTimeUtc(StoreFile));
    }

    [Fact]
    public async Task Source_recovery_updates_metadata_without_unlocking_or_initializing_any_directory()
    {
        using var container = Open();
        var storage = container.GetInstance<IStorageProvider>();
        RegisterGame(container, storage, "Fixture", "test", profile.FullName);
        var preferences = storage.GetPreferences();
        preferences.Game = "Unknown legacy identity";
        Assert.True(storage.SetPreferences(preferences));
        var settings = container.GetInstance<IGameSettings>();
        settings.Type = "Fixture";
        settings.ExecutableLocation = Path.Combine(profile.FullName, "gone", "game.exe");
        settings.UserDirectory = Path.Combine(profile.FullName, "missing");
        Assert.True(storage.SetGameSettings([settings]));
        var workspace = container.GetInstance<GameWorkspace>();
        var metadata = await workspace.InspectAsync("test", false, null, default);
        Assert.Null(metadata.ActiveGameId);
        Assert.Equal("unknown", metadata.Selection);
        Assert.Equal("missing", metadata.Configuration.Installation);
        Assert.Equal("missing", metadata.Configuration.Sources.Data);
        Assert.Null(metadata.LockReason);
        var lost = await workspace.InspectAsync("test", true, null, default);
        Assert.False(lost.Discovery.Authoritative);
        Assert.Equal("ExpectedSourceMissing", lost.LockReason);
        Assert.False(Directory.Exists(settings.UserDirectory));
        Directory.CreateDirectory(Path.Combine(settings.UserDirectory, "mod"));
        var restored = await workspace.InspectAsync("test", true, null, default);
        Assert.Equal("available", restored.Configuration.Sources.Descriptors);
        Assert.Equal(lost.LockReason, restored.LockReason);
        Assert.False(restored.Discovery.Authoritative);
        File.WriteAllText(Path.Combine(settings.UserDirectory, "mod", "recovered.mod"), "name=\"Recovered\"\npath=\"mod/one\"\n");
        var guarded = await workspace.InspectAsync("test", true, null, default, recheck: true);
        Assert.True(guarded.Discovery.Authoritative);
        Assert.Equal("Recovered", Assert.Single(guarded.Discovery.Preview));
        Assert.Equal(lost.LockReason, guarded.LockReason);
        Assert.Equal(preferences.Game, storage.GetPreferences().Game);
    }

    [Fact]
    public void Steam_launch_is_preserved_only_as_an_unchanged_legacy_override()
    {
        using var container = Open();
        var storage = container.GetInstance<IStorageProvider>();
        RegisterGame(container, storage, "Fixture One", "one", profile.FullName, 123);
        var prefs = storage.GetPreferences();
        prefs.Game = "Fixture One";
        storage.SetPreferences(prefs);
        var settings = container.GetInstance<IGameSettings>();
        settings.Type = prefs.Game;
        settings.ExecutableLocation = "steam://run/123";
        Assert.True(storage.SetGameSettings([settings]));

        var ws = container.GetInstance<GameWorkspace>();
        var context = ws.ReadContext(null).Context;
        Assert.Equal(settings.ExecutableLocation, context.Draft.Executable);
        var edit = context.Draft with { RefreshDescriptors = true };
        var saved = ws.ChangeGame(context.Stamp, "one", edit, null, () => { });
        Assert.Equal("changed", saved.Status);
        Assert.Equal(settings.ExecutableLocation, Assert.Single(storage.GetGameSettings()).ExecutableLocation);
        var reset = ws.ChangeGame(saved.Context.Stamp, "one", edit with { Executable = "" }, null, () => { });
        Assert.Equal("changed", reset.Status);
        Assert.Equal("", reset.Context.Effective.Executable);
        var bytes = File.ReadAllBytes(StoreFile);
        var rejected = ws.ChangeGame(reset.Context.Stamp, "one", edit, null, () => throw new InvalidOperationException());
        Assert.Equal("invalid", rejected.Status);
        Assert.Equal(bytes, File.ReadAllBytes(StoreFile));
    }

    [Fact]
    public async Task Game_commands_commit_independent_intents_and_retire_only_affected_scans()
    {
        var data = Directory.CreateDirectory(Path.Combine(profile.FullName, "data")).FullName;
        Directory.CreateDirectory(Path.Combine(data, "mod"));
        using (var container = Open())
        {
            var storage = container.GetInstance<IStorageProvider>();
            RegisterGame(container, storage, "Fixture One", "one", data);
            RegisterGame(container, storage, "Fixture Two", "two", Path.Combine(data, "missing"));
            var prefs = storage.GetPreferences();
            prefs.Game = "Old unknown";
            storage.SetPreferences(prefs);
            var ws = container.GetInstance<GameWorkspace>();
            var context = ws.ReadContext(null).Context;
            Assert.Equal("unknown", context.Selection);
            var bytes = File.ReadAllBytes(StoreFile);
            void Never() => throw new InvalidOperationException();
            Assert.Equal("invalid", ws.ChangeGame(context.Stamp, "bad", null, null, Never).Status);
            Assert.Throws<OperationCanceledException>(() => ws.ChangeGame(context.Stamp, "one", null, null, () => throw new OperationCanceledException()));
            Assert.Equal(bytes, File.ReadAllBytes(StoreFile));
            await ws.InspectAsync("one", false, null, default);
            using var late = new System.Threading.CancellationTokenSource();
            var first = ws.ChangeGame(context.Stamp, "one", null, null, late.Cancel);
            Assert.True(late.IsCancellationRequested);
            Assert.Equal(data, ws.ReadContext(null, Path.Combine(data, "mod"), first.Context.Stamp, true).Candidate.Data);
            Assert.Equal("invalid", ws.ReadContext(null, data, first.Context.Stamp).Status);
            Assert.Equal("invalid", ws.ChangeGame(first.Context.Stamp, "one",
                first.Context.Draft with { Executable = "steam://run/9999" }, null, Never).Status);
            Assert.Equal("changed", first.Status);
            Assert.Empty(storage.GetGameSettings());
            Assert.Equal("unchanged", ws.ChangeGame(first.Context.Stamp, "one", null, null, Never).Status);
            Assert.Equal("stale", ws.ChangeGame(context.Stamp, "two", null, null, Never).Status);
            Assert.Equal(data, first.Context.Effective.Data);
            var draft = first.Context.Draft;
            Assert.Equal("", draft.Custom);
            Assert.Equal("invalid", ws.ChangeGame(first.Context.Stamp, "one", draft with { Data = "relative" }, null, Never).Status);
            var scan = await ws.InspectAsync("one", true, null, default);
            var q = new InstalledQuery(scan.WorkspaceId, scan.Revision, "one", "", "name", false, 0, 80);
            Assert.True(ws.BrowseInstalled(q, default).Authoritative);
            var updated = draft with { CloseAfterLaunch = false };
            var saved = ws.ChangeGame(first.Context.Stamp, "one", updated, null, () => { });
            Assert.Equal("changed", saved.Status);
            Assert.True(ws.BrowseInstalled(q, default).Authoritative);
            Assert.Equal("unchanged", ws.ChangeGame(saved.Context.Stamp, "one", updated, null, Never).Status);
            var changed = ws.ChangeGame(saved.Context.Stamp, "one", updated with { Custom = Path.Combine(data, "absent") }, null, () => { });
            Assert.Equal("changed", changed.Status);
            Assert.Throws<DiscoveryException>(() => ws.BrowseInstalled(q, default));
            Assert.False(Directory.Exists(changed.Context.Draft.Custom));
            var unavailable = await ws.InspectAsync("two", true, null, default);
            Assert.NotNull(unavailable.LockReason);
            var selected = ws.ChangeGame(changed.Context.Stamp, "two", null, null, () => { });
            Assert.Equal("two", selected.Context.ActiveGameId);
            Assert.True(ws.GetActiveGame().Locked);
            Assert.Equal("stale", ws.ChangeGame(changed.Context.Stamp, "one", draft, null, Never).Status);
        }
        using var reopened = Open();
        var store = reopened.GetInstance<IStorageProvider>();
        Assert.Equal("Fixture Two", store.GetPreferences().Game);
        var persisted = Assert.Single(store.GetGameSettings());
        Assert.Equal("Fixture One", persisted.Type);
        Assert.False(persisted.CloseAppAfterGameLaunch);
        Assert.Equal(Path.Combine(data, "absent"), persisted.CustomModDirectory);
    }

    [Fact]
    public void Guarded_setters_recover_from_repeated_replacement_failures_without_replay()
    {
        using var container = Open();
        var store = container.GetInstance<IStorageProvider>();
        RegisterGame(container, store, "Fixture", "test", profile.FullName);
        var prefs = store.GetPreferences();
        prefs.Game = "Unregistered";
        store.SetPreferences(prefs);
        var ws = container.GetInstance<GameWorkspace>();
        GameOutcome Submit(GameContext context, GameDraft draft) => ws.ChangeGame(context.Stamp, "test", draft, null, () => { });
        var current = ws.ReadContext(null).Context;
        foreach (var draft in new GameDraft[] { null, new("", "", "", "", false, true) })
        {
            var path = StoreFile;
            File.Move(path, path + ".saved");
            Directory.CreateDirectory(path);
            try
            {
                Assert.Equal("failed", Submit(current, draft).Status);
                Assert.Equal("failed", Submit(current, draft).Status);
            }
            finally
            {
                Directory.Delete(path);
                File.Move(path + ".saved", path);
            }
            Assert.Empty(store.GetGameSettings());
            Assert.Equal(current, ws.ReadContext(null).Context);
            var result = Submit(current, draft);
            Assert.Equal("changed", result.Status);
            current = result.Context;
        }
        Assert.True(Assert.Single(store.GetGameSettings()).RefreshDescriptors);
    }

    private Container Open()
    {
        var container = new Container();
        container.RegisterInstance<IDomainConfiguration>(new FixtureConfiguration(profile.FullName));
        container.RegisterInstance(Mock.Of<ILogger>());
        container.Register<ICache, Cache>(Lifestyle.Singleton);
        var resources = new FixtureLocalization();
        container.RegisterInstance<IDefaultLocalizationResourceProvider>(resources);
        container.Collection.Register<ILocalizationResourceProvider>(new[] { resources });

        Bootstrap.Setup(new DIOptions { Container = container });
        DIContainer.Finish();
        return container;
    }

    private static void RegisterGame(Container container, IStorageProvider storage, string name, string id, string profile, int steamAppId = 0)
    {
        var game = container.GetInstance<IGameType>();
        game.Name = name;
        game.Abrv = id;
        game.SteamAppId = steamAppId;
        game.UserDirectory = profile;
        game.WorkshopDirectory = [];
        game.SupportedOperatingSystems = SupportedOperatingSystems.Windows | SupportedOperatingSystems.Linux | SupportedOperatingSystems.OSX;
        Assert.True(storage.RegisterGame(game));
    }

    private sealed class FixtureConfiguration(string root) : IDomainConfiguration
    {
        private readonly DomainConfigurationOptions options = new() { App = { StoragePath = root, V2ProfilePath = root } };

        public DomainConfigurationOptions GetOptions() => options;
    }

    public sealed class FixtureLocalization : BaseLocalizationResourceProvider, IDefaultLocalizationResourceProvider
    {
        public override string RootPath => Path.Combine(AppContext.BaseDirectory, "Localization");

        public IEnumerable<string> GetAvailableLocales() => ["en"];
    }
}
