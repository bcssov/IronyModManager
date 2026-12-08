using System;
using System.Collections.Generic;
using System.IO;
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

public sealed class GameWorkspaceProfileTests
{
    [Fact]
    public void Real_services_restore_and_persist_selection_in_an_isolated_v2_profile()
    {
        var profile = Directory.CreateTempSubdirectory("irony-application-");
        try
        {
            using var container = new Container();
            container.RegisterInstance<IDomainConfiguration>(new FixtureConfiguration(profile.FullName));
            container.RegisterInstance(Mock.Of<ILogger>());
            container.Register<ICache, Cache>(Lifestyle.Singleton);
            container.Register<IDefaultLocalizationResourceProvider, FixtureLocalization>(Lifestyle.Singleton);
            container.Collection.Register<ILocalizationResourceProvider>(typeof(FixtureLocalization));

            Bootstrap.Setup(new DIOptions { Container = container });
            DIContainer.Finish();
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
            using var persisted = JsonDocument.Parse(File.ReadAllText(Assert.Single(Directory.GetFiles(profile.FullName, "irony-v2-*.json"))));
            Assert.Contains(persisted.RootElement.GetProperty("items").EnumerateArray(),
                item => item.TryGetProperty("Value", out var value) && value.ValueKind == JsonValueKind.Object &&
                    value.TryGetProperty("Game", out var game) && game.GetString() == "Fixture Two");
        }
        finally
        {
            profile.Delete(recursive: true);
        }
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
