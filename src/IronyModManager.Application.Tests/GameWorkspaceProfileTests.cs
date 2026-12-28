using IronyModManager.IO.Common;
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

public sealed partial class GameWorkspaceProfileTests : IDisposable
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

    [Fact]
    public async Task Collection_windows_preserve_occurrences_aliases_and_profile_across_scans()
    {
        var data = Directory.CreateDirectory(Path.Combine(profile.FullName, "data")).FullName;
        var mod = Directory.CreateDirectory(Path.Combine(data, "mod")).FullName;
        File.WriteAllText(Path.Combine(mod, "one.mod"), "name=\"One\"\npath=\"mod/one\"");
        using var container = Open();
        var storage = container.GetInstance<IStorageProvider>();
        RegisterGame(container, storage, "Fixture One", "one", data);
        RegisterGame(container, storage, "Fixture Two", "two", data);
        var prefs = storage.GetPreferences();
        prefs.Game = "Fixture One";
        prefs.Locale = "en";
        storage.SetPreferences(prefs);
        IModCollection Create(string game, string name, bool selected)
        {
            var c = container.GetInstance<IModCollection>();
            c.Game = game;
            c.Name = name;
            c.IsSelected = selected;
            c.Mods = [];
            return c;
        }
        var active = Create("Fixture One", "Alpha", true);
        var refs = Enumerable.Range(1, 551).Select(i => $"mod/{i}.mod").ToArray();
        refs[0] = "MOD/ONE.MOD";
        refs[550] = "mod/one.mod";
        active.Mods = refs;
        active.ModNames = refs.Select((_, i) => $"Member {i + 1}").ToArray();
        active.PatchModEnabled = true;
        var alias = container.GetInstance<IModAlias>();
        alias.Game = active.Game;
        alias.DescriptorFile = refs[520];
        alias.NameOverride = "Faraway";
        Assert.True(storage.SetModAliases([alias]));
        Assert.True(storage.SetModCollections([active, Create(active.Game, "Beta", false), Create("Fixture Two", "Alpha", true)]));
        var before = File.ReadAllBytes(StoreFile);
        var ws = container.GetInstance<GameWorkspace>();
        var context = ws.ReadContext(null).Context;
        var query = new CollectionQuery(context.WorkspaceId, context.Stamp, "one", 0, null, null, -1, "", "order", false, 0, 80, []);
        CollectionPage Read(CollectionQuery q) => ws.BrowseCollections(q, null, default);
        var start = Read(query);
        Assert.Equal(2, start.Count);
        Assert.True(start.Active.PatchEnabled);
        Assert.Equal("unknown", start.Rows[0].Availability);
        Assert.Empty(Read(query with { CollectionId = start.Choices.Single(c => c.Name == "Beta").Id }).Rows);
        var scan = await ws.InspectAsync("one", true, null, default);
        var row = Assert.Single(ws.BrowseInstalled(new(scan.WorkspaceId, scan.Revision, "one", "", "name", false, 0, 80), default).Rows);
        query = query with { Scan = scan.Revision, Revision = start.Revision, InstalledIds = [row.Id] };
        var timer = System.Diagnostics.Stopwatch.StartNew();
        var allocated = GC.GetAllocatedBytesForCurrentThread();
        var first = Read(query);
        var cost = GC.GetAllocatedBytesForCurrentThread() - allocated;
        var elapsed = timer.Elapsed.TotalMilliseconds;
        Assert.Equal(row.Id, Assert.Single(first.Included));
        Assert.Equal(row.Id, first.Rows[0].InstalledId);
        Assert.Equal("missing", first.Rows[1].Availability);
        var all = Enumerable.Range(0, 7).SelectMany(i => Read(query with { Offset = i * 80 }).Rows).ToArray();
        Assert.Equal(refs, all.Select(r => r.Descriptor));
        Assert.Equal(Enumerable.Range(1, 551), all.Select(r => r.Position));
        Assert.Equal(row.Id, all[^1].InstalledId);
        // This fixture deliberately omits game/provider startup. Register the search syntax only.
        RegisterSearch(container);
        timer.Restart();
        var result = Read(query with { Search = "Faraway" });
        var search = timer.Elapsed.TotalMilliseconds;
        Assert.Equal(521, Assert.Single(result.Rows).Position);
            var find = query with { Search = "Faraway", Find = true };
            var located = ws.BrowseCollections(find, null, default, complete: true);
            Assert.Equal(refs, located.Rows.Select(r => r.Descriptor));
            Assert.Equal(521, Assert.Single(located.Rows, r => r.Match).Position);
            Assert.Equal(551, Read(find with { Search = "no-such-name" }).Filtered);
            Assert.Equal(521, Assert.Single(Read(find with { Offset = 480 }).Rows, r => r.Match).Position);
        Assert.Equal(row.Id, Assert.Single(result.Included));
        timer.Restart();
        var sorted = Read(query with { Sort = "name", Descending = true });
        var sort = timer.Elapsed.TotalMilliseconds;
        timer.Restart();
        var size = JsonSerializer.SerializeToUtf8Bytes(sorted).Length;
        Console.WriteLine($"551 members: correlation {elapsed:F2}ms {cost} bytes allocated, search {search:F2}ms, sort {sort:F2}ms, serialization {timer.Elapsed.TotalMilliseconds:F2}ms {size} bytes");
        Assert.True(size < 1024 * 1024);
        var sortedPositions = Enumerable.Range(0, 7).SelectMany(i =>
            Read(query with { Sort = "name", Descending = true, Offset = i * 80 }).Rows).Select(r => r.Position).ToArray();
        Assert.Equal(Enumerable.Range(1, 551), sortedPositions.Order());
        Assert.True(Array.IndexOf(sortedPositions, 1) < Array.IndexOf(sortedPositions, 551));
        Assert.Equal(refs[0], Read(query).Rows[0].Descriptor);
        Assert.Throws<DiscoveryException>(() => Read(query with { Offset = 551 }));
        Assert.Throws<DiscoveryException>(() => Read(query with { Revision = Guid.NewGuid() }));
        Assert.Throws<DiscoveryException>(() => Read(query with { GameId = "two" }));
        Assert.Throws<DiscoveryException>(() => Read(query with { CollectionId = new string('A', 64) }));
        Assert.Throws<OperationCanceledException>(() => ws.BrowseCollections(query, null, new System.Threading.CancellationToken(true)));
        await ws.InspectAsync("one", true, null, default);
        Assert.Throws<DiscoveryException>(() => Read(query));
        Assert.Equal(before, File.ReadAllBytes(StoreFile));
    }

    [Fact]
    public void Ambiguous_members_never_set_installed_selection_or_pick_a_first_match()
    {
        using var container = Open();
        var service = container.GetInstance<IModService>();
        var collection = container.GetInstance<IModCollection>();
        collection.Game = "Fixture";
        collection.Mods = ["mod/A.mod", "mod/old.mod", "mod/no.mod"];
        collection.ModPaths = ["", "c:/mods/one", "c:/mods/same"];
        IMod Mod(string descriptor, string path)
        {
            var m = container.GetInstance<IMod>();
            m.DescriptorFile = descriptor;
            m.FullPath = path;
            return m;
        }
        var renamed = Mod("mod/new.mod", "C:/mods/one");
        var rows = service.InspectMembers([Mod("mod/a.mod", "c:/mods/same"), Mod("mod/A.mod", "c:/mods/same"), renamed], collection, default);
        Assert.True(rows[0].Ambiguous);
        Assert.True(rows[0].Mod.IsVirtual);
        Assert.Same(renamed, rows[1].Mod);
        Assert.False(renamed.IsSelected);
        Assert.True(rows[2].Ambiguous);

        // The legacy edit path takes the first match and marks installed models selected.
        var first = Mod("mod/a.mod", "c:/mods/same");
        var legacy = service.ResolveCollectionMods([first, Mod("mod/A.mod", "c:/mods/same"), renamed], collection).ToArray();
        Assert.Same(first, legacy[0]);
        Assert.Same(rows[1].Mod, legacy[1]);
        Assert.Same(first, legacy[2]);
        Assert.True(renamed.IsSelected);
    }

    [Theory]
    [InlineData(0, "empty")]
    [InlineData(1, "unset")]
    [InlineData(82, "ambiguous")]
    public void Collection_catalog_preserves_absent_or_conflicting_selection(int count, string expected)
    {
        using var container = Open();
        var storage = container.GetInstance<IStorageProvider>();
        RegisterGame(container, storage, "Fixture", "test", profile.FullName);
        var prefs = storage.GetPreferences();
        prefs.Game = "Fixture";
        storage.SetPreferences(prefs);
        var models = Enumerable.Range(0, count).Select(i =>
        {
            var c = container.GetInstance<IModCollection>();
            c.Game = "Fixture";
            c.Name = i switch { 0 => "Same", 1 => "same", _ => new string('漢', 300) + i };
            c.IsSelected = count > 1 && i < 2;
            c.Mods = Enumerable.Repeat(new string('界', 700), 80).ToArray();
            c.ModNames = Enumerable.Repeat(new string('模', 400), 80).ToArray();
            return c;
        }).ToArray();
        if (count > 0) Assert.True(storage.SetModCollections(models));
        var bytes = File.ReadAllBytes(StoreFile);
        var workspace = container.GetInstance<GameWorkspace>();
        var context = workspace.ReadContext(null).Context;
        var query = new CollectionQuery(context.WorkspaceId, context.Stamp, "test", 0, null, null, 0, "", "order", false, 0, 80, []);
        var first = workspace.BrowseCollections(query, null, default);
        Assert.Equal(expected, first.Selection);
        Assert.Null(first.Active);
        Assert.Null(first.Inspected);
        Assert.Equal(count, first.Count);
        if (count > 80)
        {
            var last = workspace.BrowseCollections(query with { CatalogOffset = 80 }, null, default);
            var all = first.Choices.Concat(last.Choices).ToList();
            Assert.Equal(82, all.Select(c => c.Id).Distinct().Count());
            Assert.Equal(2, all.Count(c => c.Collision));
            var selected = workspace.BrowseCollections(query with { CollectionId = all[0].Id }, null, default);
            Assert.Equal(80, selected.Rows.Length);
            Assert.All(selected.Rows, r => Assert.True(r.Descriptor.Length <= 512));
            Assert.True(JsonSerializer.SerializeToUtf8Bytes(selected).Length < 1024 * 1024);
        }
        Assert.Equal(bytes, File.ReadAllBytes(StoreFile));
    }

    [Fact]
    public void Old_descriptor_only_collections_and_misaligned_optional_lists_keep_the_original_slots()
    {
        using var container = Open();
        var service = container.GetInstance<IModService>();
        var c = container.GetInstance<IModCollection>();
        c.Game = "Fixture";
        c.Mods = ["mod/old.mod", null, "mod/missing.mod", "mod/old.mod"];
        var one = container.GetInstance<IMod>();
        one.DescriptorFile = "mod/renamed.mod";
        one.FullPath = "shared";
        var legacy = service.InspectMembers([one], c, default);
        Assert.Equal(4, legacy.Count);
        Assert.All(legacy, item => Assert.True(item.Mod.IsVirtual));
        Assert.Equal("", legacy[1].Mod.DescriptorFile);
        var id = container.GetInstance<IModCollectionSourceInfo>();
        id.SteamId = 987654;
        c.ModPaths = ["shared"];
        c.ModNames = ["wrong"];
        c.ModIds = [id];
        var partial = service.InspectMembers([one], c, default);
        Assert.All(partial, item => Assert.True(item.Mod.IsVirtual));
        Assert.Equal("mod/old.mod", partial[0].Mod.Name);
        Assert.Null(partial[0].Mod.RemoteId);
        c.ModIds = [null, null, id, null];
        var aligned = service.InspectMembers([one], c, default);
        Assert.Equal(987654, aligned[2].Mod.RemoteId);
        Assert.Null(aligned[3].Mod.RemoteId);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Launcher_change_retires_pages_and_cached_members_even_for_the_same_game(bool membersFirst)
    {
        var root = profile.FullName;
        string Source(string name)
        {
            var dir = Directory.CreateDirectory(Path.Combine(root, name, "mod")).FullName;
            File.WriteAllText(Path.Combine(Directory.CreateDirectory(Path.Combine(dir, name)).FullName, "fixture.txt"), "fixture");
            File.WriteAllText(Path.Combine(dir, name + ".mod"), $"name=\"{name}\"\npath=\"mod/{name}\"");
            return Path.GetDirectoryName(dir);
        }
        var a = Source("Alpha");
        var b = Source("Beta");
        void Launcher(string data) => File.WriteAllText(Path.Combine(root, "launcher-settings.json"),
            JsonSerializer.Serialize(new { gameDataPath = data, exePath = "game.exe", exeArgs = Array.Empty<string>() }));
        Launcher(a);
        using var container = Open();
        var storage = container.GetInstance<IStorageProvider>();
        var type = container.GetInstance<IGameType>();
        type.Name = "Fixture";
        type.Abrv = "test";
        type.LauncherSettingsFileName = "launcher-settings.json";
        type.WorkshopDirectory = [];
        type.SupportedOperatingSystems = SupportedOperatingSystems.Windows | SupportedOperatingSystems.Linux | SupportedOperatingSystems.OSX;
        Assert.True(storage.RegisterGame(type));
        var settings = container.GetInstance<IGameSettings>();
        settings.Type = type.Name;
        settings.ExecutableLocation = Path.Combine(root, "game.exe");
        Assert.True(storage.SetGameSettings([settings]));
        var prefs = storage.GetPreferences();
        prefs.Game = type.Name;
        Assert.True(storage.SetPreferences(prefs));
        var collection = container.GetInstance<IModCollection>();
        collection.Game = type.Name;
        collection.Name = "Both";
        collection.Mods = ["mod/Alpha.mod", "mod/Beta.mod"];
        collection.IsSelected = true;
        Assert.True(storage.SetModCollections([collection]));
        var bytes = File.ReadAllBytes(StoreFile);
        var ws = container.GetInstance<GameWorkspace>();
        var start = ws.ReadContext(null).Context;
        Assert.Equal(a, start.Effective.Data);
        // Legacy discovery and game listing are still available in the same RPC session.
        var catalogQuery = new CollectionQuery(start.WorkspaceId, start.Stamp, "test", 0, null, null, 0, "", "order", false, 0, 80, []);
        var warmed = ws.BrowseCollections(catalogQuery, null, default);
        var retained = new CollectionSelection(start.WorkspaceId, start.Stamp, "test", warmed.Revision,
            warmed.Active.Id, warmed.Active.Id);
        Assert.Equal("Alpha", Assert.Single((await ws.DiscoverModsAsync("test", null, default)).Mods).Name);
        Assert.Equal("unchanged", ws.SelectCollection(retained, null, () => throw new InvalidOperationException()).Status);
        Launcher(b);
        if (membersFirst)
            Assert.Equal("Beta", Assert.Single((await ws.DiscoverModsAsync("test", null, default)).Mods).Name);
        else
            Assert.Equal(b, Assert.Single(ws.GetGames()).UserDirectory);
        Launcher(a);
        Assert.Equal("stale", ws.SelectCollection(retained, null, () => throw new InvalidOperationException()).Status);
        var scan = await ws.InspectAsync("test", true, null, default);
        var q = new InstalledQuery(scan.WorkspaceId, scan.Revision, "test", "", "name", false, 0, 80);
        Assert.Equal("Alpha", Assert.Single(ws.BrowseInstalled(q, default).Rows).Name);
        var launchOnly = ws.ChangeGame(start.Stamp, "test", start.Draft with { Arguments = "-test" }, null, () => { });
        Assert.Equal("changed", launchOnly.Status);
        Assert.False(launchOnly.Rescan);
        Assert.Equal("Alpha", Assert.Single(ws.BrowseInstalled(q, default).Rows).Name);
        bytes = File.ReadAllBytes(StoreFile);
        start = launchOnly.Context;
        var observed = ws.BrowseCollections(new(scan.WorkspaceId, start.Stamp, "test", scan.Revision, null, null,
            0, "", "order", false, 0, 80, []), null, default);
        var intent = new CollectionSelection(scan.WorkspaceId, start.Stamp, "test", observed.Revision,
            observed.Active.Id, observed.Active.Id);
        await ws.InspectAsync("test", false, null, default);
        Assert.Equal("unchanged", ws.SelectCollection(intent, null, () => throw new InvalidOperationException()).Status);
        Launcher(b);
        await ws.InspectAsync("test", false, null, default);
        Launcher(a);
        Assert.Equal("stale", ws.SelectCollection(intent, null, () => throw new InvalidOperationException()).Status);
        Launcher(b);
        var next = ws.ReadContext(null).Context;
        Assert.Equal(b, next.Effective.Data);
        Assert.NotEqual(start.Stamp, next.Stamp);
        var request = new CollectionQuery(scan.WorkspaceId, next.Stamp, "test", scan.Revision, null, null, 0, "", "order", false, 0, 80, []);
        Assert.Throws<DiscoveryException>(() => ws.BrowseCollections(request with { Stamp = start.Stamp }, null, default));
        void OldMembers() => ws.BrowseCollections(request, null, default);
        void OldInstalled() => ws.BrowseInstalled(q, default);
        var firstFailure = Assert.Throws<DiscoveryException>(membersFirst ? OldMembers : OldInstalled);
        Assert.Equal("expired", firstFailure.Code);
        Assert.Throws<DiscoveryException>(membersFirst ? OldInstalled : OldMembers);
        Directory.Move(b, b + "-offline");
        var missing = await ws.InspectAsync("test", true, null, default);
        Assert.False(missing.Discovery.Cached);
        Assert.Empty(missing.Discovery.Preview);
        Assert.NotNull(missing.LockReason);
        Directory.Move(b + "-offline", b);
        var recovered = await ws.InspectAsync("test", true, null, default, true);
        Assert.True(recovered.Discovery.Authoritative);
        Assert.Equal(missing.LockReason, recovered.LockReason);
        Assert.Equal("Beta", Assert.Single(ws.BrowseInstalled(q with { Revision = recovered.Revision }, default).Rows).Name);
        var rows = ws.BrowseCollections(request with { Scan = recovered.Revision }, null, default).Rows;
        Assert.Equal("missing", rows[0].Availability);
        Assert.Equal("available", rows[1].Availability);
        Assert.Equal(bytes, File.ReadAllBytes(StoreFile));
    }

    [Fact]
    public void Collection_search_preserves_service_predicates_and_unknown_achievements()
    {
        using var container = Open();
        RegisterSearch(container);
        var storage = container.GetInstance<IStorageProvider>();
        var prefs = storage.GetPreferences();
        prefs.Locale = "en";
        storage.SetPreferences(prefs);
        var service = container.GetInstance<IModService>();
        var collection = container.GetInstance<IModCollection>();
        collection.Game = "Fixture";
        collection.Mods = ["mod/one.mod", "mod/two.mod", "mod/lost.mod", "mod/one.mod", "mod/new.mod"];
        var source = container.GetInstance<IModCollectionSourceInfo>();
        source.SteamId = 987654321;
        collection.ModIds = [null, null, source, null, null];
        IMod Entry(string name, AchievementStatus status)
        {
            var mod = container.GetInstance<IMod>();
            mod.DescriptorFile = $"mod/{name}.mod";
            mod.Name = name;
            mod.Version = "4.6";
            mod.IsValid = true;
            mod.AchievementStatus = status;
            return mod;
        }
        var installed = new[] { Entry("one", AchievementStatus.Compatible), Entry("two", AchievementStatus.NotCompatible),
            Entry("new", AchievementStatus.NotEvaluated) };
        var inspected = service.InspectMembers(installed, collection, default).Select(m => m.Mod).ToArray();
        void Check(string query, params int[] positions)
        {
            var result = service.FilterMembers(inspected, query, m => m.AchievementStatus).ToArray();
            Assert.Equal(positions.Select(i => inspected[i - 1].DescriptorFile), result.Select(m => m.DescriptorFile));
            foreach (var m in installed) m.IsSelected = true;
            var legacy = service.FilterMods(inspected, query).ToArray();
            Assert.Equal(legacy, result);
            foreach (var m in installed) m.IsSelected = false;
        }
        Check("selected:--no", 1, 2, 3, 4, 5);
        Check("selected:--yes");
        Check("one||two && source:local", 1, 2, 4);
        Check("987654321 && source:steam", 3);
        Check("achievements:yes", 1, 4);
        Check("achievements:no", 2);
        // The legacy predicate excludes an unavailable member with no version here.
        Check("version:4.6", 1, 2, 4, 5);
    }

    private void RegisterSearch(Container container)
    {
        var registry = container.GetInstance<IronyModManager.Parser.Common.Mod.Search.ILocalizationRegistry>();
        registry.RegisterTranslation("en", LocalizationResources.FilterOperators.ValueSeparator, ":");
        registry.RegisterTranslation("en", LocalizationResources.FilterOperators.StatementSeparator, "&&");
        registry.RegisterTranslation("en", LocalizationResources.FilterOperators.OrStatementSeparator, "||");
        registry.RegisterTranslation("en", LocalizationResources.FilterOperators.Negate, "--");
        foreach (var key in new[] { LocalizationResources.FilterCommands.Yes, LocalizationResources.FilterCommands.No,
            LocalizationResources.FilterCommands.True, LocalizationResources.FilterCommands.False,
            LocalizationResources.FilterCommands.Selected, LocalizationResources.FilterCommands.Achievements,
            LocalizationResources.FilterCommands.Source, LocalizationResources.FilterCommands.Version,
            LocalizationResources.FilterCommands.Steam, LocalizationResources.FilterCommands.Local })
            registry.RegisterTranslation("en", key, key.Split('.').Last().ToLowerInvariant());
    }

    [Fact]
    public async Task Interactive_windows_defer_and_cache_achievement_reads_but_filters_visit_all()
    {
        using var container = Open();
        RegisterSearch(container);
        var real = container.GetInstance<IModService>();
        var store = container.GetInstance<IStorageProvider>();
        var prefs = store.GetPreferences();
        prefs.Game = "Fixture";
        prefs.Locale = "en";
        store.SetPreferences(prefs);
        RegisterGame(container, store, "Fixture", "test", profile.FullName);
        var services = new Mock<IModService>();
        var items = Enumerable.Range(0, 1000).Select(i =>
        {
            var mod = container.GetInstance<IMod>();
            mod.Name = $"Mod {i:D4}";
            mod.DescriptorFile = $"mod/{i}.mod";
            return mod;
        }).ToArray();
        services.Setup(m => m.InspectSources(It.IsAny<IGame>())).Returns(new DiscoverySources("available", "available", "available", "available"));
        services.Setup(m => m.RefreshInstalledModsReadOnlyAsync(It.IsAny<IGame>())).ReturnsAsync(new InstalledModsResult { Mods = items, IsAuthoritative = true });
        services.Setup(m => m.FilterInstalledMods(It.IsAny<IEnumerable<IMod>>(), It.IsAny<string>(), It.IsAny<Func<IMod, AchievementStatus>>()))
            .Returns<IEnumerable<IMod>, string, Func<IMod, AchievementStatus>>(real.FilterInstalledMods);
        using var stop = new System.Threading.CancellationTokenSource();
        var reads = 0;
        var path = Path.Combine(profile.FullName, "probe");
        File.WriteAllText(path, "probe");
        services.Setup(m => m.InspectAchievements(It.IsAny<IGame>(), It.IsAny<IMod>())).Returns<IGame, IMod>((_, item) =>
        {
            using var file = File.OpenRead(path);
            if (++reads == 5) stop.Cancel();
            return item == items.Last() ? AchievementStatus.Compatible : AchievementStatus.NotCompatible;
        });
        var ws = new GameWorkspace(container.GetInstance<IGameService>(), services.Object, Mock.Of<IGameStateSafetyService>(), Mock.Of<IModCollectionService>());
        var scan = await ws.InspectAsync("test", true, null, default);
        var query = new InstalledQuery(scan.WorkspaceId, scan.Revision, "test", "", "name", false, 0, 80, "browse");
        var timer = System.Diagnostics.Stopwatch.StartNew();
        Assert.Equal(80, ws.BrowseInstalled(query, default).Rows.Length);
        Console.WriteLine($"Membership viewport 1000 {timer.Elapsed.TotalMilliseconds:F3} ms, reads {reads}");
        Assert.Equal(0, reads);
        var evaluate = query with { Mode = "evaluate", Limit = 4 };
        ws.BrowseInstalled(evaluate, default);
        ws.BrowseInstalled(evaluate, default);
        Assert.Equal(4, reads);
        Assert.ThrowsAny<OperationCanceledException>(() => ws.BrowseInstalled(evaluate with { Offset = 4 }, stop.Token));
        Assert.Equal(5, reads);
        Assert.Equal("mod/999.mod", Assert.Single(ws.BrowseInstalled(query with { Search = "achievements:yes" }, default).Rows).Descriptor);
        Assert.Equal(1000, reads);
    }

    [Theory]
    [InlineData("filter")]
    [InlineData("sort")]
    [InlineData("files")]
    [InlineData("recognition")]
    public async Task Cancellation_inside_collection_work_allows_the_next_read(string phase)
    {
        using var container = Open();
        RegisterSearch(container);
        var real = container.GetInstance<IModService>();
        var store = container.GetInstance<IStorageProvider>();
        var prefs = store.GetPreferences();
        prefs.Game = "Fixture";
        prefs.Locale = "en";
        store.SetPreferences(prefs);
        RegisterGame(container, store, "Fixture", "test", profile.FullName);
        var services = new Mock<IModService>();
        var catalog = new Mock<IModCollectionService>();
        var model = container.GetInstance<IModCollection>();
        model.Game = "Fixture";
        model.Name = "Large";
        model.IsSelected = phase == "recognition";
        model.Mods = Enumerable.Repeat("mod/a.mod", 10000).ToArray();
        catalog.Setup(c => c.GetAll()).Returns([model]);
        using var cancellation = new System.Threading.CancellationTokenSource();
        var timer = new System.Diagnostics.Stopwatch();
        var visits = 0;
        void Signal()
        {
            timer.Restart();
            cancellation.Cancel();
        }
        var mod = new Mock<IMod>();
        mod.SetupGet(m => m.DescriptorFile).Returns("mod/a.mod");
        mod.SetupGet(m => m.IsValid).Returns(true);
        mod.SetupGet(m => m.AchievementStatus).Returns(AchievementStatus.NotEvaluated);
        mod.SetupGet(m => m.Name).Returns(() =>
        {
            if (++visits == 100 && phase != "files") Signal();
            return "Archive";
        });
        var item = mod.Object;
        services.Setup(m => m.InspectSources(It.IsAny<IGame>())).Returns(new DiscoverySources("available", "available", "available", "available"));
        services.Setup(m => m.RefreshInstalledModsReadOnlyAsync(It.IsAny<IGame>())).ReturnsAsync(new InstalledModsResult { Mods = [item], IsAuthoritative = true });
        services.Setup(m => m.InspectMembers(It.IsAny<IEnumerable<IMod>>(), model, It.IsAny<System.Threading.CancellationToken>()))
            .Returns(Enumerable.Repeat(new CollectionMember(item, false), 10000).ToArray());
        services.Setup(m => m.FilterMembers(It.IsAny<IEnumerable<IMod>>(), It.IsAny<string>(), It.IsAny<Func<IMod, AchievementStatus>>()))
            .Returns<IEnumerable<IMod>, string, Func<IMod, AchievementStatus>>(real.FilterMembers);
        var file = Path.Combine(profile.FullName, "fixture.txt");
        File.WriteAllText(file, "fixture");
        services.Setup(m => m.InspectAchievements(It.IsAny<IGame>(), item)).Returns(() =>
        {
            using var stream = File.OpenRead(file);
            Signal();
            Assert.True(stream.ReadByte() >= 0);
            return AchievementStatus.Compatible;
        });
        var ws = new GameWorkspace(container.GetInstance<IGameService>(), services.Object, Mock.Of<IGameStateSafetyService>(), catalog.Object);
        var context = ws.ReadContext(null).Context;
        var scan = await ws.InspectAsync("test", true, null, default);
        var query = new CollectionQuery(scan.WorkspaceId, context.Stamp, "test", scan.Revision, null, null, 0,
            "", "order", false, 0, 80, []);
        if (phase == "recognition")
        {
            Assert.ThrowsAny<OperationCanceledException>(() => ws.BrowseCollections(query, null, cancellation.Token));
            Assert.Equal(100, visits);
            Assert.Equal("asc", ws.BrowseCollections(query, null, default).NameOrder);
            return;
        }
        var first = ws.BrowseCollections(query, null, default);
        var id = Assert.Single(first.Choices).Id;
        var selected = query with { CollectionId = id };
        var work = selected with { Search = phase == "filter" ? "Archive" : phase == "files" ? "achievements:yes" : "",
            Sort = phase == "sort" ? "name" : "order" };
        Assert.ThrowsAny<OperationCanceledException>(() => ws.BrowseCollections(work, null, cancellation.Token));
        var stopped = timer.Elapsed.TotalMilliseconds;
        var count = visits;
        Assert.Equal(80, ws.BrowseCollections(selected, null, default).Rows.Length);
        Console.WriteLine($"{phase} visits={count}, cancel to exit {stopped:F2}ms, through next read {timer.Elapsed.TotalMilliseconds:F2}ms");
        Assert.True(count <= 100);
        Assert.Null(ws.BrowseCollections(query, null, default).Inspected);
        ws.BrowseCollections(selected, null, default);
        services.Verify(m => m.InspectMembers(It.IsAny<IEnumerable<IMod>>(), model, It.IsAny<System.Threading.CancellationToken>()), Times.Exactly(2));
    }

    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    [InlineData(2)]
    public void Stored_selection_commits_only_flags_and_rejects_stale_intent(int selected)
    {
        using (var container = Open())
        {
            var storage = container.GetInstance<IStorageProvider>();
            RegisterGame(container, storage, "Fixture", "test", profile.FullName);
            var prefs = storage.GetPreferences();
            prefs.Game = "Fixture";
            storage.SetPreferences(prefs);
            var models = Enumerable.Range(0, 4).Select(i =>
            {
                var c = container.GetInstance<IModCollection>();
                c.Game = i == 3 ? "Other" : "Fixture";
                c.Name = i == 0 ? "A" : i == 1 ? "a" : "B";
                c.IsSelected = i < selected || i == 3;
                c.PatchModEnabled = i != 2;
                c.MergedFolderName = "patch-" + i;
                c.Mods = Enumerable.Repeat("mod/virtual.mod", 551).ToArray();
                var source = container.GetInstance<IModCollectionSourceInfo>();
                source.SteamId = 123;
                c.ModIds = [null, source];
                c.ModNames = [null, "Historical"];
                c.ModPaths = ["old"];
                return c;
            }).ToArray();
            Assert.True(storage.SetModCollections(models));
            var ws = container.GetInstance<GameWorkspace>();
            var context = ws.ReadContext(null).Context;
            var query = new CollectionQuery(context.WorkspaceId, context.Stamp, "test", 0, null, null, 0, "", "order", false, 0, 80, []);
            CollectionPage Read() => ws.BrowseCollections(query, null, default);
            var first = Read();
            var target = first.Choices.Single(c => c.Name == "B").Id;
            var command = new CollectionSelection(first.WorkspaceId, first.Stamp, first.GameId, first.Revision, first.Active?.Id, target);
            var path = StoreFile;
            var bytes = File.ReadAllBytes(path);
            void Never() => throw new InvalidOperationException();
            foreach (var stale in new[] { command with { Revision = Guid.NewGuid() }, command with { GameId = "other" },
                command with { WorkspaceId = Guid.NewGuid() }, command with { Stamp = new string('A', 64) }, command with { ActiveId = target } })
                Assert.Equal("stale", ws.SelectCollection(stale, null, Never).Status);
            Assert.Equal("unknown", ws.SelectCollection(command with { CollectionId = new string('B', 64) }, null, Never).Status);
            Assert.Throws<OperationCanceledException>(() => ws.SelectCollection(command, null, () => throw new OperationCanceledException()));
            Assert.Equal(bytes, File.ReadAllBytes(path));
            File.Move(path, path + ".saved");
            Directory.CreateDirectory(path);
            try
            {
                for (var i = 0; i < 2; i++)
                {
                    Assert.Equal("failed", ws.SelectCollection(command, null, () => { }).Status);
                    Assert.Equal(selected, storage.GetModCollections().Count(c => c.Game == "Fixture" && c.IsSelected));
                }
            }
            finally
            {
                Directory.Delete(path);
                File.Move(path + ".saved", path);
            }

            var safety = container.GetInstance<IGameStateSafetyService>();
            var game = container.GetInstance<IGameService>().GetSelected();
            safety.Lock(game, GameStateLockReason.ConfigurationChanged, "fixture");
            var restricted = Read();
            Assert.Equal(first.Revision, restricted.Revision);
            Assert.NotNull(restricted.LockReason);
            using var late = new System.Threading.CancellationTokenSource();
            var timer = new System.Diagnostics.Stopwatch();
            var allocated = GC.GetAllocatedBytesForCurrentThread();
            timer.Start();
            var admission = TimeSpan.Zero;
            var changed = ws.SelectCollection(command, null, () => { admission = timer.Elapsed; late.Cancel(); });
            timer.Stop();
            Console.WriteLine($"Selection {selected}: {timer.Elapsed.TotalMilliseconds:F2} ms, admitted tail {(timer.Elapsed - admission).TotalMilliseconds:F2} ms, {GC.GetAllocatedBytesForCurrentThread() - allocated} bytes");
            Assert.True(late.IsCancellationRequested);
            Assert.Equal("changed", changed.Status);
            var next = Read();
            Assert.Equal(restricted.LockReason, next.LockReason);
            Assert.Equal(target, next.Active.Id);
            Assert.Equal(changed.Revision, next.Revision);
            Assert.NotEqual(first.Revision, next.Revision);
            var saved = File.ReadAllBytes(path);
            var again = command with { Revision = next.Revision, ActiveId = target };
            allocated = GC.GetAllocatedBytesForCurrentThread();
            timer.Restart();
            var same = ws.SelectCollection(again, null, Never);
            timer.Stop();
            Console.WriteLine($"Unchanged {selected}: {timer.Elapsed.TotalMilliseconds:F2} ms, {GC.GetAllocatedBytesForCurrentThread() - allocated} bytes");
            Assert.Equal("unchanged", same.Status);
            Assert.Equal(saved, File.ReadAllBytes(path));
            Assert.Equal("changed", ws.SelectCollection(again with { CollectionId = next.Choices[0].Id }, null, () => { }).Status);
            Assert.Equal("stale", ws.SelectCollection(command, null, Never).Status);
            Assert.Equal("changed", ws.SelectCollection(command with { Revision = Read().Revision, ActiveId = Read().Active.Id }, null, () => { }).Status);
        }
        using var reopened = Open();
        var rows = reopened.GetInstance<IStorageProvider>().GetModCollections().ToArray();
        Assert.Equal(new[] { "A", "a", "B", "B" }, rows.Select(c => c.Name));
        Assert.Equal(new[] { false, false, true, true }, rows.Select(c => c.IsSelected));
        Assert.False(rows[2].PatchModEnabled);
        Assert.Equal("patch-2", rows[2].MergedFolderName);
        Assert.All(rows, c =>
        {
            Assert.Equal(Enumerable.Repeat("mod/virtual.mod", 551), c.Mods);
            Assert.Null(c.ModIds.First());
            Assert.Equal(123, c.ModIds.Last().SteamId);
            Assert.Equal(new[] { null, "Historical" }, c.ModNames);
            Assert.Equal(new[] { "old" }, c.ModPaths);
        });
    }

    [Fact]
    public void Stored_selection_rejects_foreign_ids_and_both_game_transition_paths()
    {
        using var container = Open();
        var storage = container.GetInstance<IStorageProvider>();
        RegisterGame(container, storage, "First", "one", profile.FullName);
        RegisterGame(container, storage, "Second", "two", profile.FullName);
        var prefs = storage.GetPreferences();
        prefs.Game = "First";
        storage.SetPreferences(prefs);
        var rows = new[] { "First", "Second" }.Select(game =>
        {
            var c = container.GetInstance<IModCollection>();
            c.Game = game;
            c.Name = "Shared name";
            c.Mods = [];
            return c;
        }).ToArray();
        storage.SetModCollections(rows);
        var ws = container.GetInstance<GameWorkspace>();
        CollectionSelection Intent()
        {
            var context = ws.ReadContext(null).Context;
            var page = ws.BrowseCollections(new(context.WorkspaceId, context.Stamp, context.ActiveGameId,
                0, null, null, 0, "", "order", false, 0, 80, []), null, default);
            return new(page.WorkspaceId, page.Stamp, page.GameId, page.Revision, null, Assert.Single(page.Choices).Id);
        }

        void Never() => throw new InvalidOperationException();
        // Warm both stored configurations so A-B-A returns to an identical effective draft.
        Assert.Equal(GameSelectionStatus.Changed, ws.SelectGame("two").Status);
        Assert.Equal(GameSelectionStatus.Changed, ws.SelectGame("one").Status);
        var original = Intent();
        Assert.Equal(GameSelectionStatus.Changed, ws.SelectGame("two").Status);
        Assert.Equal(GameSelectionStatus.Changed, ws.SelectGame("one").Status);
        Assert.Equal("stale", ws.SelectCollection(original, null, Never).Status);
        var current = Intent();
        Assert.Equal("changed", ws.ChangeGame(current.Stamp, "two", null, null, () => { }).Status);
        var other = Intent();
        Assert.NotEqual(current.CollectionId, other.CollectionId);
        var bytes = File.ReadAllBytes(StoreFile);
        Assert.Equal("unknown", ws.SelectCollection(other with { CollectionId = current.CollectionId }, null, Never).Status);
        Assert.Equal(bytes, File.ReadAllBytes(StoreFile));
        Assert.Equal("changed", ws.ChangeGame(other.Stamp, "one", null, null, () => { }).Status);
        Assert.Equal("stale", ws.SelectCollection(current, null, Never).Status);
        Assert.All(storage.GetModCollections(), c => Assert.False(c.IsSelected));
    }

    private static void OwnFixture(IModCollection row, string data, string mod, string patch, Guid transaction, bool pending = false)
    {
        var root = new PhysicalRoot(data, PatchCompatibility.DirectoryId(data), mod, PatchCompatibility.DirectoryId(mod));
        var authority = new PatchOwnership();
        using var lease = authority.Acquire([root]);
        var slot = new OwnershipSlot(root, row.PatchDirectoryName, row.OwnershipId, null);
        authority.Reserve(slot, transaction);
        PatchOwnership.Create(Path.Combine(patch, PatchCompatibility.EmbeddedFile), authority.Marker);
        if (!pending) authority.Commit(slot, transaction);
        row.OwnershipRoot = root.Id;
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void Lifecycle_edits_are_guarded_detached_and_restore_after_restart(bool physical)
    {
        var root = profile.FullName;
        var mod = Directory.CreateDirectory(Path.Combine(root, "mod")).FullName;
        const string leaf = "IronyModManager_Original";
        var patch = Path.Combine(mod, leaf);
        var other = Directory.CreateDirectory(Path.Combine(mod, "IronyModManager_Renamed")).FullName;
        File.WriteAllText(Path.Combine(other, "keep"), "untouched");
        if (physical)
        {
            Directory.CreateDirectory(patch);
            File.WriteAllText(Path.Combine(patch, "state.json"), """{"Conflicts":[{"ModName":"IronyModManager_Original","Code":"IronyModManager_Original"}]}""");
        }
        string savedId;
        using (var container = Open())
        {
            var storage = container.GetInstance<IStorageProvider>();
            RegisterGame(container, storage, "Fixture", "test", root);
            var prefs = storage.GetPreferences();
            prefs.Game = "Fixture";
            storage.SetPreferences(prefs);
            var rows = Enumerable.Range(0, 5).Select(i =>
            {
                var row = container.GetInstance<IModCollection>();
                row.Game = i == 4 ? "Other" : "Fixture";
                row.Name = i == 0 ? "Original" : i == 1 ? "B" : i == 2 ? "b" : "Other";
                if (i == 0) row.PatchDirectoryName = leaf;
                if (i == 0 && physical) OwnFixture(row, root, mod, patch, Guid.NewGuid());
                row.IsSelected = i == 1 || i == 4;
                row.Mods = Enumerable.Repeat("mod/offline.mod", 551).ToList();
                row.ModNames = [null, "Two"];
                var source = container.GetInstance<IModCollectionSourceInfo>();
                source.SteamId = 42;
                row.ModIds = [null, source];
                row.ModPaths = ["historic"];
                row.PatchModEnabled = false;
                row.MergedFolderName = "merged";
                return row;
            }).ToArray();
            Assert.True(storage.SetModCollections(rows));
            var ws = container.GetInstance<GameWorkspace>();
            var context = ws.ReadContext(null).Context;
            var query = new CollectionQuery(context.WorkspaceId, context.Stamp, "test", 0, null, null, 0, "", "order", false, 0, 80, []);
            CollectionPage Read() => ws.BrowseCollections(query, null, default);
            CollectionEdit Intent(string op, string id, string name = null)
            {
                var page = Read();
                return new(Guid.NewGuid(), context.WorkspaceId, context.Stamp, "test", page.Revision, page.Active?.Id, id, op, name);
            }
            CollectionEditResult Edit(CollectionEdit request, Action admit = null)
            {
                var timer = System.Diagnostics.Stopwatch.StartNew();
                var start = GC.GetAllocatedBytesForCurrentThread();
                var answer = ws.EditCollection(request, null, root, admit ?? (() => { }), default);
                var allocated = GC.GetAllocatedBytesForCurrentThread() - start;
                timer.Stop();
                Console.WriteLine($"CRUD {physical} {request.Operation} {answer.Status} {timer.Elapsed.TotalMilliseconds:F2}ms {allocated} bytes");
                return answer;
            }

            var original = rows[0].CollectionId;
            var active = rows[1].CollectionId;
            var bytes = File.ReadAllBytes(StoreFile);
            var rename = Intent("rename", original, "Renamed");
            Assert.Equal("collision", Edit(rename with { Name = " b " }).Status);
            Assert.Equal("invalidName", Edit(rename with { Name = "   " }).Status);
            Assert.Equal("stale", Edit(rename with { WorkspaceId = Guid.NewGuid() }).Status);
            Assert.Equal("stale", Edit(rename with { CollectionId = rows[4].CollectionId }).Status);
            Assert.Throws<OperationCanceledException>(() => Edit(rename, () => throw new OperationCanceledException()));
            Assert.Equal(bytes, File.ReadAllBytes(StoreFile));
            Assert.Equal(active, Edit(rename).ActiveId);
            Assert.Equal("stale", Edit(rename).Status);
            Assert.Equal(leaf, storage.GetModCollections().First().PatchDirectoryName);
            Assert.Equal("unchanged", Edit(Intent("rename", original, "Renamed")).Status);

            var duplicate = Intent("duplicate", original);
            Assert.Throws<OperationCanceledException>(() => Edit(duplicate, () => throw new OperationCanceledException()));
            var path = StoreFile;
            var previous = File.ReadAllBytes(path);
            File.Move(path, path + ".saved");
            Directory.CreateDirectory(path);
            try
            {
                Assert.Equal("failed", Edit(duplicate).Status);
                Assert.Equal("failed", Edit(Intent("delete", original)).Status);
            }
            finally
            {
                Directory.Delete(path);
                File.Move(path + ".saved", path);
            }
            Assert.Equal(previous, File.ReadAllBytes(path));
            Assert.Equal(physical, Directory.Exists(patch));
            Assert.Equal(physical ? 2 : 1, Directory.GetDirectories(mod).Count(p => Path.GetFileName(p) != PatchCompatibility.OwnershipDirectory));
            Assert.False(File.Exists(Path.Combine(root, "collection-work.json")));
            var copied = Edit(duplicate);
            Assert.Equal("changed", copied.Status);
            Assert.Equal("stale", Edit(duplicate).Status);
            var copy = storage.GetModCollections().Single(c => c.CollectionId == copied.TargetId);
            Assert.Equal("Renamed (1)", copy.Name);
            Assert.True(copy.IsSelected && copy.PatchModEnabled);
            Assert.Null(copy.MergedFolderName);
            Assert.Equal(551, copy.Mods.Count());
            Assert.Equal(new[] { null, "Two" }, copy.ModNames);
            Assert.Equal(["historic"], copy.ModPaths);
            Assert.Null(copy.ModIds.First());
            Assert.Equal(42, copy.ModIds.Last().SteamId);
            Assert.NotEqual(original, copy.CollectionId);
            if (physical)
            {
                using var state = JsonDocument.Parse(File.ReadAllText(Path.Combine(mod, copy.PatchDirectoryName, "state.json")));
                var definition = state.RootElement.GetProperty("Conflicts")[0];
                Assert.Equal(copy.PatchDirectoryName, definition.GetProperty("ModName").GetString());
                Assert.Equal(leaf, definition.GetProperty("Code").GetString());
                Assert.Contains(leaf, File.ReadAllText(Path.Combine(patch, "state.json")));
            }
            Assert.Equal(copy.CollectionId, Edit(Intent("delete", original)).ActiveId);
            Assert.False(Directory.Exists(patch));
            var game = container.GetInstance<IGameService>().GetSelected();
            var safety = container.GetInstance<IGameStateSafetyService>();
            safety.Lock(game, GameStateLockReason.ConfigurationChanged, "fixture");
            if (physical)
            {
                var refused = Edit(Intent("delete", copy.CollectionId));
                Assert.Equal(("blocked", "locked"), (refused.Status, refused.Reason));
            }
            var create = Intent("create", copy.CollectionId, "  Clean  ");
            using var late = new System.Threading.CancellationTokenSource();
            var added = Edit(create, late.Cancel);
            Assert.True(late.IsCancellationRequested);
            Assert.Equal("changed", added.Status);
            Assert.Equal("Clean", Read().Active.Name);
            Assert.Equal(0, Read().Active.Count);
            Assert.Equal("stale", Edit(create).Status);
            Assert.Null(Edit(Intent("delete", added.TargetId)).ActiveId);
            Assert.Null(Read().Active);
            Assert.Equal("changed", Edit(Intent("rename", copy.CollectionId, "Final")).Status);
            Assert.True(safety.IsLocked(game));
            savedId = copy.CollectionId;
        }
        using var reopened = Open();
        var persisted = reopened.GetInstance<IStorageProvider>().GetModCollections().ToArray();
        var kept = persisted.Single(c => c.CollectionId == savedId);
        Assert.Equal("Final", kept.Name);
        Assert.Equal(physical, Directory.Exists(Path.Combine(mod, kept.PatchDirectoryName)));
        Assert.True(persisted.Single(c => c.Game == "Other").IsSelected);
        Assert.Equal("untouched", File.ReadAllText(Path.Combine(other, "keep")));
        Assert.Equal(42, kept.ModIds.Last().SteamId);
    }

    [Theory]
    [InlineData(true, false)]
    [InlineData(true, true)]
    [InlineData(false, false)]
    public void Physical_ownership_checks_all_games_before_delete(bool shared, bool custom)
    {
        using var container = Open();
        var storage = container.GetInstance<IStorageProvider>();
        var data = profile.CreateSubdirectory("data");
        var mod = data.CreateSubdirectory("mod");
        var other = profile.CreateSubdirectory("second");
        RegisterGame(container, storage, "Fixture", "test", data.FullName);
        RegisterGame(container, storage, "Another", "other", shared && !custom ? data.FullName : other.FullName);
        if (custom)
        {
            var setting = container.GetInstance<IGameSettings>();
            setting.Type = "Another";
            setting.CustomModDirectory = mod.FullName;
            setting.UserDirectory = other.FullName;
            storage.SetGameSettings([setting]);
        }
        var prefs = storage.GetPreferences();
        prefs.Game = "Fixture";
        storage.SetPreferences(prefs);
        const string key = "IronyModManager_Frontier";
        var sentinel = Path.Combine(mod.CreateSubdirectory(key).FullName, "keep");
        File.WriteAllText(sentinel, "protected");
        var rows = new[] { "Fixture", "Another" }.Select(game =>
        {
            var row = container.GetInstance<IModCollection>();
            row.Game = game;
            row.Name = "Frontier";
            row.PatchDirectoryName = key;
            if (game == "Fixture") OwnFixture(row, data.FullName, mod.FullName, Path.GetDirectoryName(sentinel), Guid.NewGuid());
            return row;
        }).ToArray();
        storage.SetModCollections(rows);
        var before = File.ReadAllBytes(StoreFile);
        var ws = container.GetInstance<GameWorkspace>();
        var context = ws.ReadContext(null).Context;
        var query = new CollectionQuery(context.WorkspaceId, context.Stamp, "test", 0, null, null, 0, "", "order", false, 0, 80, []);
        var page = ws.BrowseCollections(query, null, default);
        var request = new CollectionEdit(Guid.NewGuid(), context.WorkspaceId, context.Stamp, "test", page.Revision,
            null, page.Choices.Single().Id, "delete", null);
        var result = ws.EditCollection(request, null, profile.FullName, () => Assert.False(shared), default);
        Assert.Equal(shared ? "blocked" : "changed", result.Status);
        Assert.Equal(shared ? ("shared", "Frontier") : default, (result.Reason, result.Detail));
        Assert.Equal(shared, File.Exists(sentinel));
        if (shared) Assert.Equal(before, File.ReadAllBytes(StoreFile));
        else Assert.Equal("empty", ws.BrowseCollections(query, null, default).Selection);
        Assert.Contains(storage.GetModCollections(), row => row.Game == "Another");
    }

    [Theory]
    [InlineData(true, false)]
    [InlineData(true, true)]
    [InlineData(false, false)]
    [InlineData(false, true)]
    public void Recovery_checks_the_atomic_receipt_and_is_repeatable(bool delete, bool committed)
    {
        using var container = Open();
        var storage = container.GetInstance<IStorageProvider>();
        var data = profile.CreateSubdirectory("data");
        var mod = data.CreateSubdirectory("mod");
        RegisterGame(container, storage, "Fixture", "test", data.FullName);
        var prefs = storage.GetPreferences();
        prefs.Game = "Fixture";
        storage.SetPreferences(prefs);
        var row = container.GetInstance<IModCollection>();
        row.Game = "Fixture";
        row.Name = "Original";
        row.PatchDirectoryName = "IronyModManager_Original";
        var token = Guid.NewGuid();
        var marker = Path.Combine(profile.FullName, "collection-work.json");
        var live = Path.Combine(mod.FullName, row.PatchDirectoryName);
        var stage = Path.Combine(mod.FullName, ".irony-stage-" + token.ToString("N"));
        var atCrash = delete ? stage : live;
        Directory.CreateDirectory(atCrash);
        OwnFixture(row, data.FullName, mod.FullName, atCrash, token, !delete);
        storage.SetModCollections(delete ? [row] : []);
        File.WriteAllText(Path.Combine(atCrash, "payload"), "original data");
        var proof = Path.Combine(live, ".irony-copy-" + token.ToString("N"));
        if (!delete) File.WriteAllText(proof, "");
        var record = JsonSerializer.Serialize(new { Token = token, row.Game, Root = mod.FullName,
            Key = row.PatchDirectoryName, Id = row.CollectionId, Delete = delete, Owner = row.OwnershipId, RootId = row.OwnershipRoot, OwnerTransaction = token, DirectoryId = PatchCompatibility.DirectoryId(atCrash) });
        File.WriteAllText(marker, record);
        var ws = container.GetInstance<GameWorkspace>();
        if (committed)
        {
            storage.SetModCollections(delete ? [] : [row]);
            File.WriteAllText(marker, record + " ");
            Assert.Throws<IOException>(() => ws.RecoverCollectionWork(profile.FullName));
            Assert.True(Directory.Exists(atCrash));
            File.WriteAllText(marker, record);
        }
        var bytes = File.ReadAllBytes(StoreFile);
        var originalDirectory = atCrash + "-original";
        Directory.Move(atCrash, originalDirectory);
        Directory.CreateDirectory(atCrash);
        foreach (var item in Directory.GetFiles(originalDirectory))
            File.Copy(item, Path.Combine(atCrash, Path.GetFileName(item)));
        var foreign = Path.Combine(atCrash, "foreign.txt");
        File.WriteAllText(foreign, "keep");
        Assert.Throws<IOException>(() => ws.RecoverCollectionWork(profile.FullName));
        Assert.Equal("keep", File.ReadAllText(foreign));
        Assert.Equal(record, File.ReadAllText(marker));
        Directory.Move(atCrash, atCrash + "-clone");
        Directory.Move(originalDirectory, atCrash);
        ws.RecoverCollectionWork(profile.FullName);
        ws.RecoverCollectionWork(profile.FullName);
        Assert.Equal(bytes, File.ReadAllBytes(StoreFile));
        Assert.False(File.Exists(marker));
        Assert.False(File.Exists(proof));
        Assert.False(Directory.Exists(stage));
        Assert.Equal(delete != committed, Directory.Exists(live));
        if (Directory.Exists(live)) Assert.Equal("original data", File.ReadAllText(Path.Combine(live, "payload")));
    }

    [Fact]
    public void Mod_targets_separate_copy_text_from_live_objects_and_keep_remote_precision()
    {
        using var container = Open();
        var service = container.GetInstance<IModService>();
        var game = container.GetInstance<IGame>();
        game.UserDirectory = profile.FullName;
        var mod = container.GetInstance<IMod>();
        mod.IsValid = true;
        mod.Source = ModSource.Steam;
        mod.FullPath = Path.Combine(Directory.CreateDirectory(Path.Combine(profile.FullName, "mod")).FullName, "sample.zip");
        File.WriteAllText(mod.FullPath, "data");
        foreach (var id in new long?[] { null, 0, -1 })
        {
            mod.RemoteId = id;
            var local = service.ResolveTargets(game, mod, false, true);
            Assert.Null(local.Web);
            Assert.Null(local.Steam);
            Assert.Null(local.Copy);
            Assert.Equal("file", local.Kind);
        }
        mod.RemoteId = 9007199254740993;
        var steam = service.ResolveTargets(game, mod, false, true);
        Assert.Equal("https://steamcommunity.com/sharedfiles/filedetails/?id=9007199254740993", steam.Web);
        Assert.Equal("steam://openurl/" + steam.Web, steam.Steam);
        Assert.Equal(mod.FullPath, steam.Copy);
        mod.Source = ModSource.Paradox;
        var paradox = service.ResolveTargets(game, mod, false, false);
        Assert.Equal("https://mods.paradoxplaza.com/mods/9007199254740993/Any", paradox.Web);
        Assert.Null(paradox.Steam);
        Assert.Null(paradox.Open);
        Assert.Null(paradox.Copy);
        mod.IsVirtual = true;
        Assert.Null(service.ResolveTargets(game, mod, true, true).Open);
        mod.IsVirtual = false;
        File.Delete(mod.FullPath);
        Assert.Null(service.ResolveTargets(game, mod, true, true).Open);
        Assert.Equal(mod.FullPath, service.ResolveTargets(game, mod, true, true).Copy);
        mod.FullPath = profile.FullName;
        Assert.Null(service.ResolveTargets(game, mod, true, true).Open);
    }

    [Fact]
    public async Task Membership_is_atomic_bound_to_the_scan_and_preserves_owned_profile_data()
    {
        var data = Directory.CreateDirectory(Path.Combine(profile.FullName, "data")).FullName;
        var mod = Directory.CreateDirectory(Path.Combine(data, "mod")).FullName;
        for (var i = 0; i < 551; i++)
        {
            var key = $"m{i:D3}";
            Directory.CreateDirectory(Path.Combine(mod, key));
            File.WriteAllText(Path.Combine(mod, key + ".mod"), $"name=\"{key}\"\npath=\"mod/{key}\"");
        }
        string saved;
        using (var container = Open())
        {
            var storage = container.GetInstance<IStorageProvider>();
            RegisterGame(container, storage, "Fixture", "test", data);
            var prefs = storage.GetPreferences();
            prefs.Game = "Fixture";
            prefs.Locale = "en";
            storage.SetPreferences(prefs);
            var active = container.GetInstance<IModCollection>();
            active.Name = "A";
            active.Game = "Fixture";
            active.IsSelected = true;
            active.Mods = Enumerable.Range(0, 551).Select(i => i is 0 or 550 ? "mod/m000.mod" : $"mod/gone{i}.mod").ToArray();
            active.ModNames = Enumerable.Range(0, 551).Select(i => $"Saved {i}").ToArray();
            active.ModPaths = Enumerable.Repeat<string>(null, 551).ToArray();
            active.ModIds = Enumerable.Repeat<IModCollectionSourceInfo>(null, 551).ToArray();
            var patch = Directory.CreateDirectory(Path.Combine(mod, active.PatchDirectoryName)).FullName;
            OwnFixture(active, data, mod, patch, Guid.NewGuid());
            File.WriteAllText(Path.Combine(patch, "keep"), "payload");
            var inactive = container.GetInstance<IModCollection>();
            inactive.Game = "Fixture";
            inactive.Name = "B";
            storage.SetModCollections([active, inactive]);
            string Receipt() => JsonDocument.Parse(File.ReadAllBytes(StoreFile)).RootElement.GetProperty("migrationReceipt").GetRawText();
            var receipt = Receipt();
            var ws = container.GetInstance<GameWorkspace>();
            var context = ws.ReadContext(null).Context;
            var scan = await ws.InspectAsync("test", true, null, default);
            var installed = ws.BrowseInstalled(new(scan.WorkspaceId, scan.Revision, "test", "", "name", false, 0, 80), default);
            Assert.Equal(551, installed.Total);
            var ids = installed.Rows.Select(r => r.Id).ToArray();
            var query = new CollectionQuery(scan.WorkspaceId, context.Stamp, "test", scan.Revision, null, null, 0, "", "order", false, 0, 80, ids);
            CollectionPage Read() => ws.BrowseCollections(query, null, default);
            var page = Read();
            var lookup = new ModTargetQuery(scan.WorkspaceId, context.Stamp, "test", scan.Revision, page.Revision, ids[0], null, null);
            var prior = File.ReadAllBytes(StoreFile);
            var targets = ws.ResolveTargets(lookup, null, default).Targets;
            Assert.Equal(Path.Combine(mod, "m000"), targets.Open);
            Assert.Null(targets.Copy);
            var member = lookup with { InstalledId = null, CollectionId = active.CollectionId, Position = 551 };
            Assert.Equal(targets.Open, ws.ResolveTargets(member, null, default).Targets.Copy);
            Assert.Null(ws.ResolveTargets(member with { Position = 2 }, null, default).Targets.Open);
            Assert.Throws<DiscoveryException>(() => ws.ResolveTargets(member with { Position = 552 }, null, default));
            Assert.Throws<DiscoveryException>(() => ws.ResolveTargets(lookup with { Scan = scan.Revision + 1 }, null, default));
            Assert.Throws<OperationCanceledException>(() => ws.ResolveTargets(lookup, null, new System.Threading.CancellationToken(true)));
            var targetTimer = System.Diagnostics.Stopwatch.StartNew();
            var beforeTargets = GC.GetAllocatedBytesForCurrentThread();
            for (var visit = 0; visit < 100; visit++) ws.ResolveTargets(lookup, null, default);
            Console.WriteLine($"Task34 100 installed targets {targetTimer.Elapsed.TotalMilliseconds:F3} ms {GC.GetAllocatedBytesForCurrentThread() - beforeTargets} bytes");
            Assert.Equal(prior, File.ReadAllBytes(StoreFile));
            CollectionEdit Intent(string[] add, params int[] remove) => new(Guid.NewGuid(), scan.WorkspaceId, context.Stamp,
                "test", page.Revision, active.CollectionId, active.CollectionId, add.Length == 0 ? "remove" : "add",
                null, new(query.Scan, add, remove));
            int writes = 0;
            container.GetInstance<IDatabase>().PropertyChanging += (_, args) =>
            {
                if (args.PropertyName == nameof(IDatabase.ModCollection)) writes++;
            };
            CollectionEditResult Edit(CollectionEdit request, Action admit = null)
            {
                var old = writes;
                var start = GC.GetAllocatedBytesForCurrentThread();
                var timer = System.Diagnostics.Stopwatch.StartNew();
                var result = ws.EditCollection(request, null, profile.FullName, admit ?? (() => { }), default);
                var cost = GC.GetAllocatedBytesForCurrentThread() - start;
                Console.WriteLine($"Membership {request.Operation} {request.Move?.Positions.Length ?? request.Membership?.Positions.Length + request.Membership?.InstalledIds.Length ?? 0} {result.Status}: {timer.Elapsed.TotalMilliseconds:F3} ms, {cost} bytes, writes {writes-old}");
                Assert.Equal(result.Status == "changed" ? 1 : 0, writes - old);
                return result;
            }
            var before = File.ReadAllBytes(StoreFile);
            CollectionEdit Move(int destination, params int[] positions) =>
                Intent([]) with { Operation = "move", Membership = null, Move = new(positions, destination) };
            var original = active.Members.ToList();
            var expected = original.ToList();
            void Shift(int start, params int[] positions)
            {
                var block = positions.Order().Select(p => expected[p - 1]).ToList();
                foreach (var p in positions.OrderDescending()) expected.RemoveAt(p - 1);
                expected.InsertRange(start - 1, block);
                Assert.Equal("changed", Edit(Move(start, positions)).Status);
                page = Read();
                Assert.True(expected.SequenceEqual(storage.GetModCollections().First().Members, StoredMember.ContentComparer));
            }
            CollectionEdit History(string operation) => Intent([]) with { Operation = operation, Membership = null };
            InstalledPage Filter(string text = "") => ws.BrowseInstalled(new(scan.WorkspaceId, query.Scan, "test", text, "name", false, 0, 80, "browse", page.Revision), default);
            CollectionEdit All(InstalledPage result) => History("toggleAll") with { FilterId = result.FilterId };
            var abaMove = Move(2, 1);
            var priorMember = Intent([], 1);
            Assert.Equal("unchanged", Edit(Move(2, 3, 2), () => Assert.Fail()).Status);
            Assert.Equal("stale", Edit(Move(551, 1, 2)).Status);
            Assert.Equal("stale", Edit(Move(1, 552)).Status);
            Assert.Equal("stale", Edit(abaMove with { WorkspaceId = Guid.NewGuid() }).Status);
            Assert.Throws<OperationCanceledException>(() => Edit(abaMove, () => throw new OperationCanceledException()));
            Assert.Equal(before, File.ReadAllBytes(StoreFile));
            Assert.False(page.CanUndo);
            RegisterSearch(container);
            Assert.Equal(1, Filter("selected:yes").Filtered);
            Assert.Equal(550, Filter("selected:no").Filtered);
            var mixed = Filter();
            Assert.Equal("mixed", mixed.Header);
            var staleFilter = All(mixed);
            Assert.Equal("empty", Filter("unknown-name").Header);
            Assert.Equal("stale", Edit(staleFilter).Status);
            Assert.Equal("changed", Edit(All(Filter())).Status);
            page = Read();
            Assert.True(page.CanUndo);
            Assert.Equal(1101, page.Active.Count);
            var allMembers = storage.GetModCollections().First().Members;
            Assert.Equal("all", Filter().Header);
            Assert.Equal("changed", Edit(All(Filter())).Status);
            page = Read();
            Assert.Equal(549, page.Active.Count);
            Assert.Equal("none", Filter().Header);
            Assert.Equal("empty", Filter("selected:yes").Header);
            var flags = System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic;
            var history = typeof(GameWorkspace).GetField("history", flags)!.GetValue(ws)!;
            var past = (System.Collections.IEnumerable)history.GetType().GetField("past", flags)!.GetValue(history)!;
            var slots = past.Cast<object>().SelectMany(delta => new[] { "Before", "After" }
                .Select(side => ((StoredMember[])delta.GetType().GetProperty(side)!.GetValue(delta)!).Length)).ToArray();
            Assert.Equal(4, slots.Length);
            Console.WriteLine($"Membership history two header actions: {string.Join(",", slots)} slots, {slots.Sum() * IntPtr.Size} bytes in references");
            Assert.Throws<OperationCanceledException>(() => Edit(History("undo"), () => throw new OperationCanceledException()));
            Assert.Equal("changed", Edit(History("undo")).Status);
            page = Read();
            Assert.True(page.CanRedo);
            Assert.True(allMembers.SequenceEqual(storage.GetModCollections().First().Members, StoredMember.ContentComparer));
            Assert.Equal("changed", Edit(History("undo")).Status);
            page = Read();
            Assert.True(original.SequenceEqual(storage.GetModCollections().First().Members, StoredMember.ContentComparer));
            Assert.Equal("unchanged", Edit(Intent([ids[0]])).Status);
            Assert.True(Read().CanRedo);
            Assert.Equal("changed", Edit(History("redo")).Status);
            page = Read();
            Assert.Equal("changed", Edit(History("undo")).Status);
            page = Read();
            Assert.Equal(receipt, Receipt());
            if (OperatingSystem.IsWindows())
            {
                var unchangedStore = File.ReadAllBytes(StoreFile);
                var reviewed = page;
                using (File.OpenRead(StoreFile))
                {
                    Assert.Equal("failed", ws.EditCollection(Move(2, 1), null, profile.FullName, () => { }, default).Status);
                }
                Assert.Equal(unchangedStore, File.ReadAllBytes(StoreFile));
                page = Read();
                Assert.Equal((reviewed.Revision, reviewed.CanUndo, reviewed.CanRedo), (page.Revision, page.CanUndo, page.CanRedo));
                Assert.Empty(Directory.GetFiles(profile.FullName, "*.tmp"));

                using var reader = File.OpenRead(StoreFile);
                Task release = Task.CompletedTask;
                var contested = Edit(Move(2, 1), () =>
                {
                    release = Task.Delay(35).ContinueWith(_ => reader.Dispose(), TaskScheduler.Default);
                });
                await release;
                Assert.Equal("changed", contested.Status);
                page = Read();
                Assert.Equal("changed", Edit(History("undo")).Status);
                page = Read();
                Assert.True(original.SequenceEqual(storage.GetModCollections().First().Members, StoredMember.ContentComparer));
            }
            Shift(2, 1);
            Assert.False(page.CanRedo);
            Assert.Equal("stale", Edit(priorMember).Status);
            Shift(1, 2);
            Assert.Equal("stale", Edit(abaMove).Status);
            Shift(551, 1);
            Shift(1, 551);
            Shift(4, 2, 3);
            Shift(2, 4, 5);
            Shift(3, 4, 2);
            Assert.Equal(new[] { "Saved 0", "Saved 2", "Saved 1", "Saved 3" }, expected.Take(4).Select(m => m.Name));
            Shift(2, 3);
            Assert.True(original.SequenceEqual(expected, StoredMember.ContentComparer));
            before = File.ReadAllBytes(StoreFile);
            var first = Intent([ids[1]]);
            Assert.Equal("stale", Edit(first with { CollectionId = inactive.CollectionId }).Status);
            Assert.Equal("stale", Edit(first with { WorkspaceId = Guid.NewGuid() }).Status);
            Assert.Equal("stale", Edit(Intent([ids[1], new string('F', 64)])).Status);
            Assert.Equal("stale", Edit(Intent([], 2, 552)).Status);
            Assert.Throws<OperationCanceledException>(() => Edit(first, () => throw new OperationCanceledException()));
            scan = await ws.InspectAsync("test", true, null, default);
            query = query with { Scan = scan.Revision };
            page = Read();
            Assert.Equal("stale", Edit(first).Status);
            Assert.Equal(before, File.ReadAllBytes(StoreFile));
            CollectionEdit ClearHeader() => Intent([]) with { Operation = "deselectAll" };
            var retry = Intent([ids[1]]);
            var file = StoreFile;
            File.Move(file, file + ".backup");
            Directory.CreateDirectory(file);
            try
            {
                Assert.Equal("failed", ws.EditCollection(ClearHeader(), null, profile.FullName, () => { }, default).Status);
                Assert.Equal("failed", ws.EditCollection(History("undo"), null, profile.FullName, () => { }, default).Status);
                Assert.False(Read().CanRedo);
                Assert.Equal("failed", ws.EditCollection(Move(2, 1), null, profile.FullName, () => { }, default).Status);
                Assert.Equal("failed", ws.EditCollection(retry, null, profile.FullName, () => { }, default).Status);
            }
            finally
            {
                Directory.Delete(file);
                File.Move(file + ".backup", file);
            }
            prefs.Locale = "hr";
            storage.SetPreferences(prefs);
            Assert.Equal(551, storage.GetModCollections().First().Members.Count);
            using var late = new System.Threading.CancellationTokenSource();
            var oldMove = Move(2, 1);
            Assert.Equal("changed", Edit(retry, late.Cancel).Status);
            Assert.Equal("stale", Edit(oldMove).Status);
            Assert.Equal("stale", Edit(retry).Status);
            page = Read();
            Assert.Contains(ids[1], page.Included);
            before = File.ReadAllBytes(StoreFile);
            Assert.Equal("unchanged", Edit(Intent([ids[1]])).Status);
            Assert.Equal(before, File.ReadAllBytes(StoreFile));
            Assert.Equal("changed", Edit(Intent([ids[3], ids[2], ids[1]])).Status);
            page = Read();
            Assert.Equal(new[] { "mod/m001.mod", "mod/m003.mod", "mod/m002.mod" }, storage.GetModCollections().First().Mods.TakeLast(3));
            Assert.Equal("changed", Edit(Intent([], 551)).Status);
            page = Read();
            Assert.Contains(ids[0], page.Included);
            Assert.Equal("changed", Edit(Intent([], 4, 2)).Status);
            page = Read();
            var row = storage.GetModCollections().First();
            Assert.Equal("Saved 2", row.Members[1].Name);
            Assert.Equal("m002", row.Members.Last().Name);
            Assert.Equal(active.OwnershipId, row.OwnershipId);
            Assert.Equal(active.OwnershipRoot, row.OwnershipRoot);
            Assert.Equal(active.PatchDirectoryName, row.PatchDirectoryName);
            Assert.Equal(active.CollectionId, row.CollectionId);
            Assert.Equal(receipt, Receipt());
            var stale = Intent([], 1);
            var staleHeader = ClearHeader();
            var staleMove = Move(2, 1);
            foreach (var target in new[] { inactive.CollectionId, active.CollectionId })
            {
                Assert.Equal("changed", ws.SelectCollection(new(page.WorkspaceId, page.Stamp, "test", page.Revision, page.Active.Id, target), null, () => { }).Status);
                page = Read();
            }
            Assert.Equal("stale", Edit(stale).Status);
            Assert.Equal("stale", Edit(staleHeader).Status);
            Assert.Equal("stale", Edit(staleMove).Status);
            using var afterAdmission = new System.Threading.CancellationTokenSource();
            Assert.Equal("changed", Edit(Move(2, 1), afterAdmission.Cancel).Status);
            page = Read();
            row = storage.GetModCollections().First();
            Assert.Equal(receipt, Receipt());
            Assert.Equal(active.OwnershipRoot, row.OwnershipRoot);
            Assert.Equal(active.OwnershipId, row.OwnershipId);
            Assert.Equal(active.CollectionId, row.CollectionId);
            Assert.Equal(active.PatchDirectoryName, row.PatchDirectoryName);
            CollectionEdit Sort(string operation) => Intent([]) with
            {
                Operation = operation, Membership = null, SortScan = query.Scan
            };
            var sort = Sort("sortAsc");
            Assert.Equal("stale", Edit(sort with { SortScan = query.Scan + 1 }).Status);
            Assert.Equal("changed", Edit(sort).Status);
            page = Read();
            Assert.Equal("asc", page.NameOrder);
            before = File.ReadAllBytes(StoreFile);
            Assert.Equal("unchanged", Edit(Sort("sortAsc"), () => Assert.Fail()).Status);
            var anchor = ws.BrowseCollections(query with { Revision = page.Revision, Sort = "name", Descending = true, Anchor = 1 }, null, default);
            Assert.True(anchor.Offset > 0);
            Assert.Contains(anchor.Rows, m => m.Position == 1);
            Assert.Equal(before, File.ReadAllBytes(StoreFile));
            Assert.Equal("changed", Edit(Sort("sortDesc")).Status);
            page = Read();
            Assert.Equal("desc", page.NameOrder);
            row = storage.GetModCollections().First();
            Assert.Equal(receipt, Receipt());
            Assert.Equal(active.OwnershipId, row.OwnershipId);
            before = File.ReadAllBytes(StoreFile);
            var game = container.GetInstance<IGameService>().GetSelected();
            var safety = container.GetInstance<IGameStateSafetyService>();
            safety.Lock(game, GameStateLockReason.ConfigurationChanged, "fixture");
            Assert.Equal(("blocked", "locked"), (Edit(ClearHeader()).Status, Edit(ClearHeader()).Reason));
            Assert.Equal("blocked", Edit(Sort("sortAsc")).Status);
            Assert.Equal("blocked", Edit(Intent([], 1)).Status);
            Assert.Equal("blocked", Edit(Move(2, 1)).Status);
            Assert.Equal("expired", Assert.Throws<DiscoveryException>(() => Read()).Code);
            var locked = await ws.InspectAsync("test", true, null, default);
            Assert.False(ws.BrowseCollections(query with { Scan = locked.Revision }, null, default).CanDeselectAll);
            Assert.True(safety.IsLocked(game));
            Assert.Equal(before, File.ReadAllBytes(StoreFile));
            Assert.Equal("payload", File.ReadAllText(Path.Combine(patch, "keep")));
            Assert.False(File.Exists(Path.Combine(profile.FullName, "collection-work.json")));
            saved = JsonSerializer.Serialize(row.Members);
        }
        using var reopened = Open();
        Assert.Equal(saved, JsonSerializer.Serialize(reopened.GetInstance<IStorageProvider>().GetModCollections().First().Members));
    }

    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    [InlineData(551)]
    public async Task DeselectAll_uses_the_reviewed_scan_and_preserves_every_unresolved_slot(int count)
    {
        var data = Directory.CreateDirectory(Path.Combine(profile.FullName, "header")).FullName;
        var mod = Directory.CreateDirectory(Path.Combine(data, "mod")).FullName;
        Directory.CreateDirectory(Path.Combine(mod, "real"));
        File.WriteAllText(Path.Combine(mod, "real.mod"), "name=\"Real\"\npath=\"mod/real\"");
        File.WriteAllText(Path.Combine(mod, "invalid.mod"), "name=\"Invalid\"\npath=\"mod/not-present\"");
        string expected;
        using (var container = Open())
        {
            var storage = container.GetInstance<IStorageProvider>();
            RegisterGame(container, storage, "Fixture", "test", data);
            var prefs = storage.GetPreferences();
            prefs.Game = "Fixture";
            prefs.Locale = "en";
            storage.SetPreferences(prefs);
            var collection = container.GetInstance<IModCollection>();
            collection.Name = "Header";
            collection.Game = "Fixture";
            collection.IsSelected = true;
            var mixed = count > 1;
            collection.Mods = Enumerable.Range(0, count).Select(i => i switch
            {
                1 or 82 => "mod/absent.mod",
                90 => "mod/invalid.mod",
                _ => "mod/real.mod"
            }).ToArray();
            collection.ModNames = Enumerable.Range(0, count + (mixed ? 1 : 0)).Select(i => i == 82 ? null : $"Slot {i}").ToArray();
            collection.ModPaths = mixed ? ["path", null] : [];
            collection.ModIds = mixed ? [null, null] : [];
            var patch = Directory.CreateDirectory(Path.Combine(mod, collection.PatchDirectoryName)).FullName;
            OwnFixture(collection, data, mod, patch, Guid.NewGuid());
            File.WriteAllText(Path.Combine(patch, "keep"), "payload");
            storage.SetModCollections([collection]);
            var original = storage.GetModCollections().Single().Members;
            var remaining = mixed ? new[] { original[1], original[82], original[^1] } : Array.Empty<StoredMember>();
            string Receipt() => JsonDocument.Parse(File.ReadAllBytes(StoreFile)).RootElement.GetProperty("migrationReceipt").GetRawText();
            var receipt = Receipt();
            var ws = container.GetInstance<GameWorkspace>();
            var context = ws.ReadContext(null).Context;
            var scan = await ws.InspectAsync("test", true, null, default);
            var query = new CollectionQuery(scan.WorkspaceId, context.Stamp, "test", scan.Revision, null, null, 0, "", "order", false, 0, 1, []);
            CollectionPage Read() => ws.BrowseCollections(query, null, default);
            var page = Read();
            Assert.Equal(count > 0, page.CanDeselectAll);
            if (mixed)
            {
                Assert.Equal("invalid", Assert.Single(ws.BrowseCollections(query with { Offset = 90 }, null, default).Rows).Availability);
                RegisterSearch(container);
                var filtered = ws.BrowseCollections(query with { Search = "no-such-name" }, null, default);
                Assert.Empty(filtered.Rows);
                Assert.True(filtered.CanDeselectAll);
            }
            CollectionEdit Intent(string op = "deselectAll") => new(Guid.NewGuid(), page.WorkspaceId, page.Stamp,
                "test", page.Revision, collection.CollectionId, collection.CollectionId, op, null,
                op == "deselectAll" ? new(query.Scan, [], []) : null);
            var writes = 0;
            container.GetInstance<IDatabase>().PropertyChanging += (_, e) =>
            {
                if (e.PropertyName == nameof(IDatabase.ModCollection)) writes++;
            };
            void Apply(CollectionEdit edit, string status)
            {
                var old = writes;
                var start = GC.GetAllocatedBytesForCurrentThread();
                var timer = System.Diagnostics.Stopwatch.StartNew();
                var answer = ws.EditCollection(edit, null, profile.FullName, () => { }, default);
                var cost = GC.GetAllocatedBytesForCurrentThread() - start;
                Console.WriteLine($"Header {count} {edit.Operation} {status} {timer.Elapsed.TotalMilliseconds:F3} ms {cost} bytes {writes - old} writes");
                Assert.Equal(status, answer.Status);
                Assert.Equal(status == "changed" ? 1 : 0, writes - old);
                page = Read();
            }
            var before = File.ReadAllBytes(StoreFile);
            var clear = Intent();
            Apply(clear with { Membership = new(query.Scan + 1, [], []) }, "stale");
            if (count > 0)
            {
                Assert.Throws<OperationCanceledException>(() => ws.EditCollection(clear, null, profile.FullName,
                    () => throw new OperationCanceledException(), default));
                Assert.Equal(before, File.ReadAllBytes(StoreFile));
                Assert.False(Read().CanUndo);
                Apply(clear, "changed");
                Assert.True(page.CanUndo);
                Assert.True(remaining.SequenceEqual(storage.GetModCollections().Single().Members, StoredMember.ContentComparer));
                Apply(clear, "stale");
                before = File.ReadAllBytes(StoreFile);
            }
            Assert.False(page.CanDeselectAll);
            Apply(Intent(), "unchanged");
            Assert.Equal(before, File.ReadAllBytes(StoreFile));
            if (count > 0)
            {
                Apply(Intent("undo"), "changed");
                Assert.False(page.CanUndo);
                Assert.True(page.CanRedo);
                Assert.True(original.SequenceEqual(storage.GetModCollections().Single().Members, StoredMember.ContentComparer));
                Apply(Intent("redo"), "changed");
            }
            else Assert.False(page.CanUndo);
            var stored = storage.GetModCollections().Single();
            Assert.True(remaining.SequenceEqual(stored.Members, StoredMember.ContentComparer));
            Assert.Equal(collection.CollectionId, stored.CollectionId);
            Assert.Equal(collection.OwnershipId, stored.OwnershipId);
            Assert.Equal(collection.OwnershipRoot, stored.OwnershipRoot);
            Assert.Equal(collection.PatchDirectoryName, stored.PatchDirectoryName);
            Assert.Equal("payload", File.ReadAllText(Path.Combine(patch, "keep")));
            Assert.Equal(receipt, Receipt());
            expected = JsonSerializer.Serialize(stored.Members);
        }
        using var reopened = Open();
        Assert.Equal(expected, JsonSerializer.Serialize(reopened.GetInstance<IStorageProvider>().GetModCollections().Single().Members));
    }

    [Fact]
    public void Membership_sparse_custom_allows_direct_descending_when_ascending_would_split_metadata()
    {
        using var container = Open();
        var storage = container.GetInstance<IStorageProvider>();
        RegisterGame(container, storage, "Fixture", "test", profile.FullName);
        var prefs = storage.GetPreferences();
        prefs.Game = "Fixture";
        storage.SetPreferences(prefs);
        var row = container.GetInstance<IModCollection>();
        row.Name = "A";
        row.Game = "Fixture";
        row.IsSelected = true;
        row.Mods = ["c", "d", "a", "b"];
        row.ModNames = ["C", "D"];
        row.ModPaths = ["p", null, "q", "r"];
        row.ModIds = [null, null];
        storage.SetModCollections([row]);
        var service = container.GetInstance<IModCollectionService>();
        var before = File.ReadAllBytes(StoreFile);
        var writes = 0;
        var names = new[] { "C", "D", "A", "B" };
        Assert.Equal("metadataGap", service.ChangeMembership(row, [], [], () => true, () => writes++, default, null, names).Status);
        Assert.Equal(before, File.ReadAllBytes(StoreFile));
        Assert.Equal("changed", service.ChangeMembership(row, [], [], () => true, () => writes++, default, null, names, true).Status);
        Assert.Equal(1, writes);
        var stored = storage.GetModCollections().Single();
        Assert.True(new[] { 1, 0, 3, 2 }.Select(i => row.Members[i]).SequenceEqual(stored.Members, StoredMember.ContentComparer));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void Membership_preserves_sparse_prefixes_tail_and_remote_metadata(bool shortColumns)
    {
        using var container = Open();
        var storage = container.GetInstance<IStorageProvider>();
        RegisterGame(container, storage, "Fixture", "test", profile.FullName);
        var prefs = storage.GetPreferences();
        prefs.Game = "Fixture";
        storage.SetPreferences(prefs);
        var row = container.GetInstance<IModCollection>();
        row.Name = "A";
        row.Game = "Fixture";
        row.IsSelected = true;
        row.Mods = ["a", "a"];
        row.ModNames = shortColumns ? [null] : ["First", "Second", "tail"];
        row.ModPaths = shortColumns ? ["p"] : ["one", null, "unattached"];
        row.ModIds = shortColumns ? [null] : [null, null];
        storage.SetModCollections([row]);
        var mod = container.GetInstance<IMod>();
        mod.Name = "Third";
        mod.Game = "Fixture";
        mod.IsValid = true;
        mod.DescriptorFile = "three";
        mod.FullPath = "path";
        mod.Source = ModSource.Steam;
        mod.RemoteId = 938;
        var service = container.GetInstance<IModCollectionService>();
        var bytes = File.ReadAllBytes(StoreFile);
        var order = service.ChangeMembership(row, [], [2], () => true, () => { }, default, 1);
        Assert.Equal(shortColumns ? "metadataGap" : "changed", order.Status);
        if (!shortColumns)
        {
            var moved = Assert.Single(order.Rows);
            Assert.Equal("Second", moved.Members[0].Name);
            Assert.Equal("tail", moved.Members[2].Name);
            Assert.Equal("changed", service.ChangeMembership(moved, [], [1], () => true, () => { }, default, 2).Status);
        }
        else Assert.Equal(bytes, File.ReadAllBytes(StoreFile));
        var next = service.ChangeMembership(row, [(mod, false)], [], () => true, () => { }, default);
        Assert.Equal("changed", next.Status);
        var updated = Assert.Single(next.Rows);
        Assert.True(row.Members.Take(2).SequenceEqual(updated.Members.Take(2), StoredMember.ContentComparer));
        Assert.Equal("three", updated.Members[2].Descriptor);
        if (shortColumns)
        {
            Assert.Equal(MemberFields.Descriptor, updated.Members[2].Fields);
            Assert.Null(Assert.Single(updated.ModNames));
            Assert.Null(Assert.Single(updated.ModIds));
        }
        else
        {
            Assert.Equal(938, updated.Members[2].Source.SteamId);
            Assert.Null(updated.Members[2].Source.ParadoxId);
            Assert.Equal("Third", updated.Members[2].Name);
            Assert.Equal("path", updated.Members[2].Path);
            Assert.True(StoredMember.ContentComparer.Equals(row.Members[2], updated.Members[3]));
        }
        Assert.Equal("stale", service.ChangeMembership(row, [], [1], () => true, () => Assert.Fail(), default).Status);
        Assert.Equal("changed", service.ChangeMembership(updated, [], [2, 3], () => true, () => { }, default).Status);
        var stored = storage.GetModCollections().Single();
        Assert.True(row.Members.Where((_, i) => i != 1).SequenceEqual(stored.Members, StoredMember.ContentComparer));
    }

    [Fact]
    public async Task Working_snapshots_coalesce_and_preserve_preferences()
    {
        const int count = 551;
        var data = Directory.CreateDirectory(Path.Combine(profile.FullName, "header")).FullName;
        var mod = Directory.CreateDirectory(Path.Combine(data, "mod")).FullName;
        Directory.CreateDirectory(Path.Combine(mod, "real"));
        File.WriteAllText(Path.Combine(mod, "real.mod"), "name=\"Real\"\npath=\"mod/real\"");
        File.WriteAllText(Path.Combine(mod, "invalid.mod"), "name=\"Invalid\"\npath=\"mod/not-present\"");
        using (var container = Open())
        {
            var storage = container.GetInstance<IStorageProvider>();
            RegisterGame(container, storage, "Fixture", "test", data);
            var prefs = storage.GetPreferences();
            prefs.Game = "Fixture";
            prefs.Locale = "en";
            storage.SetPreferences(prefs);
            var collection = container.GetInstance<IModCollection>();
            collection.Name = "Header";
            collection.Game = "Fixture";
            collection.IsSelected = true;
            var mixed = count > 1;
            collection.Mods = Enumerable.Range(0, count).Select(i => i switch
            {
                1 or 82 => "mod/absent.mod",
                90 => "mod/invalid.mod",
                _ => "mod/real.mod"
            }).ToArray();
            collection.ModNames = Enumerable.Range(0, count + (mixed ? 1 : 0)).Select(i => i == 82 ? null : $"Slot {i}").ToArray();
            collection.ModPaths = mixed ? ["path", null] : [];
            collection.ModIds = mixed ? [null, null] : [];
            var patch = Directory.CreateDirectory(Path.Combine(mod, collection.PatchDirectoryName)).FullName;
            OwnFixture(collection, data, mod, patch, Guid.NewGuid());
            File.WriteAllText(Path.Combine(patch, "keep"), "payload");
            storage.SetModCollections([collection]);
            var original = storage.GetModCollections().Single().Members;
            var ws = container.GetInstance<GameWorkspace>();
            var context = ws.ReadContext(null).Context;
            var scan = await ws.InspectAsync("test", true, null, default);
            var query = new CollectionQuery(scan.WorkspaceId, context.Stamp, "test", scan.Revision, null, null, 0, "", "order", false, 0, 1, []);
            CollectionPage Read() => ws.BrowseCollections(query, null, default);
            Assert.Equal("saved", ws.WorkingStatus(profile.FullName, false).State);
            var writes = 0;
            container.GetInstance<IDatabase>().PropertyChanging += (_, e) =>
            {
                if (e.PropertyName == nameof(IDatabase.ModCollection)) writes++;
            };
            var timer = System.Diagnostics.Stopwatch.StartNew();
            var journal = Path.Combine(profile.FullName, "working-collection.bin");
            var checkpoints = 0;
            using var observer = new FileSystemWatcher(profile.FullName);
            observer.Renamed += (_, e) => { if (e.FullPath == journal) System.Threading.Interlocked.Increment(ref checkpoints); };
            observer.EnableRaisingEvents = true;
            var retained = GC.GetTotalMemory(true);
            var allocation = GC.GetAllocatedBytesForCurrentThread();
            timer.Restart();
            for (var i = 0; i < 101; i++)
            {
                var page = Read();
                var edit = new CollectionEdit(Guid.NewGuid(), page.WorkspaceId, page.Stamp, "test",
                    page.Revision, collection.CollectionId, collection.CollectionId, "move", null, Move: new([1], 2));
                Assert.Equal("changed", ws.EditCollection(edit, null, profile.FullName, () => { }, default).Status);
            }
            Console.WriteLine($"101 moves {timer.ElapsedMilliseconds}ms caller allocation {GC.GetAllocatedBytesForCurrentThread() - allocation}, retained delta {GC.GetTotalMemory(true) - retained}");
            var latest = System.Threading.SpinWait.SpinUntil(() => ws.WorkingStatus(profile.FullName, false).Checkpoint == 101, 5000);
            Console.WriteLine($"checkpoint {latest} at {timer.ElapsedMilliseconds}ms, observed {checkpoints} journal publishes, last bytes {(new FileInfo(journal) is { Exists: true } file ? file.Length : 0)}");
            prefs.Locale = "fr";
            storage.SetPreferences(prefs);
            timer.Restart();
            var result = ws.WorkingStatus(profile.FullName, true);
            Console.WriteLine($"flush {timer.Elapsed.TotalMilliseconds:F2}ms, profile writes {writes}");
            Assert.Equal("saved", result.State);
            Assert.Equal(101, result.Persisted);
            Assert.InRange(writes, 1, 3);
            Assert.False(File.Exists(Path.Combine(profile.FullName, "working-collection.bin")));
        }
        using var reopened = Open();
        var persisted = reopened.GetInstance<IStorageProvider>();
        Assert.Equal("fr", persisted.GetPreferences().Locale);
        Assert.Equal("Slot 1", persisted.GetModCollections().Single().Members[0].Name);
    }

    [Fact]
    public async Task Catalog_revalidates_content_and_preserves_a_missing_source()
    {
        var data = Directory.CreateDirectory(Path.Combine(profile.FullName, "data")).FullName;
        var mod = Directory.CreateDirectory(Path.Combine(data, "mod")).FullName;
        Directory.CreateDirectory(Path.Combine(mod, "real"));
        var descriptor = Path.Combine(mod, "real.mod");
        File.WriteAllText(descriptor, "name=\"Old\"\npath=\"mod/real\"");
        var timestamp = File.GetLastWriteTimeUtc(descriptor);
        using var container = Open();
        var storage = container.GetInstance<IStorageProvider>();
        RegisterGame(container, storage, "Fixture", "test", data);
        var prefs = storage.GetPreferences();
        prefs.Game = "Fixture";
        storage.SetPreferences(prefs);
        var game = container.GetInstance<IGameService>().GetSelected();
        var service = container.GetInstance<IModService>();
        Task<InstalledModsResult> Read(bool preview = false) => service.InspectCatalogAsync(game, profile.FullName, preview, default);
        var prior = File.ReadAllBytes(StoreFile);
        Assert.True((await Read(true)).IsAuthoritative);
        var cache = Directory.GetFiles(Path.Combine(profile.FullName, "installed-cache")).Single();
        var first = File.ReadAllBytes(cache);
        Assert.Equal("Old", (await Read()).Mods.Single().Name);
        Assert.Equal(first, File.ReadAllBytes(cache));
        File.WriteAllText(descriptor, "name=\"New\"\npath=\"mod/real\"");
        File.SetLastWriteTimeUtc(descriptor, timestamp);
        var warm = await Read(true);
        Assert.False(warm.FromCache);
        Assert.True(warm.IsAuthoritative);
        Assert.Equal("New", warm.Mods.Single().Name);
        Assert.Equal("New", (await Read()).Mods.Single().Name);
        File.WriteAllText(cache, "corrupt");
        Assert.True((await Read(true)).IsAuthoritative);
        var known = File.ReadAllBytes(cache);
        Directory.Move(mod, Path.Combine(data, "offline"));
        var missing = await Read();
        Assert.False(missing.IsAuthoritative);
        Assert.True(missing.FromCache);
        Assert.Equal("New", missing.Mods.Single().Name);
        Assert.Equal(known, File.ReadAllBytes(cache));
        Assert.Equal(prior, File.ReadAllBytes(StoreFile));
    }

    [Fact]
    public async Task Catalog_archive_batch_survives_warm_sync()
    {
        var data = Directory.CreateDirectory(Path.Combine(profile.FullName, "data")).FullName;
        var mod = Directory.CreateDirectory(Path.Combine(data, "mod")).FullName;
        for (var i = 0; i < 551; i++)
        {
            using var archive = System.IO.Compression.ZipFile.Open(Path.Combine(mod, $"{i}.zip"), System.IO.Compression.ZipArchiveMode.Create);
            archive.CreateEntry("common/test.txt");
            File.WriteAllText(Path.Combine(mod, $"{i}.mod"), $"name=\"Archive {i}\"\narchive=\"mod/{i}.zip\"");
        }
        using var container = Open();
        var storage = container.GetInstance<IStorageProvider>();
        RegisterGame(container, storage, "Fixture", "test", data);
        var prefs = storage.GetPreferences();
        prefs.Game = "Fixture";
        storage.SetPreferences(prefs);
        var game = container.GetInstance<IGameService>().GetSelected();
        var service = container.GetInstance<IModService>();
        var memory = GC.GetTotalMemory(true);
        foreach (var phase in new[] { "cold", "warm", "verify" })
        {
            var allocated = GC.GetTotalAllocatedBytes(true);
            var timer = System.Diagnostics.Stopwatch.StartNew();
            var result = await service.InspectCatalogAsync(game, profile.FullName, phase != "verify", default);
            timer.Stop();
            Console.WriteLine($"{phase} {timer.Elapsed.TotalMilliseconds:F2}ms allocated {GC.GetTotalAllocatedBytes(true)-allocated} retained delta {GC.GetTotalMemory(true)-memory}");
            Assert.Equal(551, result.Mods.Count());
            Assert.False(result.FromCache);
            Assert.True(result.IsAuthoritative);
            CensusProgress progress = null;
            var count = 0;
            await result.Census.RunAsync(row =>
            {
                Assert.Equal("verified", row.State);
                count += row.References.Count;
            }, value => progress = value, default);
            Assert.Equal(551, count);
            Assert.Equal(551, progress.Archives);
            Assert.Equal(551, progress.Names);
            Assert.Equal(phase == "cold", progress.Written > 0);
        }
    }

    [Fact]
    public async Task Verified_inventory_fans_out_and_reclassifies_without_another_walk()
    {
        var data = Directory.CreateDirectory(Path.Combine(profile.FullName, "data")).FullName;
        var mod = Directory.CreateDirectory(Path.Combine(data, "mod")).FullName;
        var nested = Directory.CreateDirectory(Path.Combine(mod, "real", "gfx", "deep")).FullName;
        var payload = Path.Combine(nested, "file.txt");
        File.WriteAllText(payload, "a");
        foreach (var name in new[] { "one", "two" })
            File.WriteAllText(Path.Combine(mod, name + ".mod"), $"name=\"{name}\"\npath=\"mod/real\"");

        using var container = Open();
        var storage = container.GetInstance<IStorageProvider>();
        RegisterGame(container, storage, "Fixture", "test", data);
        var prefs = storage.GetPreferences();
        prefs.Game = "Fixture";
        storage.SetPreferences(prefs);
        var game = container.GetInstance<IGameService>().GetSelected();
        var service = container.GetInstance<IModService>();
        var prior = File.ReadAllBytes(StoreFile);
        game.ChecksumFolders = ["common"];
        async Task<ISourceCensus> Scan() =>
            (await service.InspectCatalogAsync(game, profile.FullName, false, default)).Census;

        async Task<CensusProgress> Check(ISourceCensus census, AchievementStatus expected, int listings)
        {
            CensusProgress last = null;
            SourceObservation observed = null;
            await census.RunAsync(item => observed = item, info => last = info, default);
            Assert.Equal(2, observed.References.Count);
            Assert.Equal(expected, observed.Status);
            Assert.True(last.Finished);
            Assert.False(last.Degraded);
            Assert.Equal(listings, last.Listings);
            return last;
        }

        var first = await Scan();
        await Check(first, AchievementStatus.Compatible, 1);
        game.ChecksumFolders = ["COMMON", "common"];
        Assert.Same(first, first.WithRules(game));
        game.ChecksumFolders = ["gfx", "common"];
        var next = first.WithRules(game);
        Assert.NotEqual(first.Rules, next.Rules);
        await Check(next, AchievementStatus.NotCompatible, 0);
        game.ChecksumFolders = ["COMMON", "GFX", "gfx"];
        Assert.Same(next, next.WithRules(game));
        game.ChecksumFolders = ["common"];
        await Check(next.WithRules(game), AchievementStatus.Compatible, 0);
        File.WriteAllText(payload, "b");
        Assert.Equal(0, (await Check(await Scan(), AchievementStatus.Compatible, 1)).Written);
        var extra = Directory.CreateDirectory(Path.Combine(mod, "real", "common_extra")).FullName;
        File.Move(payload, Path.Combine(extra, "a.txt"));
        var changed = await Check(await Scan(), AchievementStatus.NotCompatible, 1);
        Assert.Equal((1, 1), (changed.Added, changed.Removed));
        File.Delete(Path.Combine(extra, "a.txt"));
        await Check(await Scan(), AchievementStatus.AttemptedEvaluation, 1);
        Assert.Equal(prior, File.ReadAllBytes(StoreFile));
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
