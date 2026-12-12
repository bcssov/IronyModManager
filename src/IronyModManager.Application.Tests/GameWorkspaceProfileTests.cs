using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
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

    private static void RegisterGame(Container container, IStorageProvider storage, string name, string id, string profile)
    {
        var game = container.GetInstance<IGameType>();
        game.Name = name;
        game.Abrv = id;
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
