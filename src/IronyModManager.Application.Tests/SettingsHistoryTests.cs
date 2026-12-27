using System;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using IronyModManager.IO.Common;
using IronyModManager.Models.Common;
using IronyModManager.Services.Common;
using IronyModManager.Shared;
using IronyModManager.Storage.Common;
using Xunit;

namespace IronyModManager.Application.Tests;

public sealed partial class GameWorkspaceProfileTests
{
    private static GameOutcome Configure(SourceGame game, Func<GameDraft, GameDraft> change)
    {
        var context = game.Context;
        return game.Workspace.ChangeGame(context.Stamp, "test", change(context.Draft), null, () => { });
    }

    private string EditMembers(SourceGame game, string operation, params int[] positions)
    {
        var page = game.Page();
        return game.Workspace.EditCollection(new(Guid.NewGuid(), page.WorkspaceId, page.Stamp, "test", page.Revision, page.Active.Id, page.Active.Id,
            operation, null, positions.Length == 0 ? null : new(game.Scan, [], positions)), null, profile.FullName, () => { }, default).Status;
    }

    // A changed folder locks the game. A recheck reads the new folder and keeps the lock, and changing
    // the folder back does too. Only the check that follows the change unlocks the game.
    private static async Task StaysLocked(SourceGame game)
    {
        for (var i = 0; i < 2; i++)
        {
            var snapshot = await game.Workspace.InspectAsync("test", true, null, default, recheck: true);
            Assert.True(snapshot.Discovery.Authoritative);
            Assert.Equal(nameof(GameStateLockReason.ConfigurationChanged), snapshot.LockReason);
        }
    }

    private static async Task Unlock(SourceGame game) => await Unlocked(game, await Check(game));

    // v1 clears Undo only for another game or another collection.
    [Theory]
    [InlineData("arguments")]
    [InlineData("close")]
    [InlineData("refresh")]
    [InlineData("executable")]
    public async Task A_game_setting_keeps_undo_and_redo(string setting)
    {
        using var moved = new MovedGame(this);
        var game = moved.Game;
        game.Workspace.WorkingStatus(profile.FullName, false);
        await game.Healthy();
        Assert.Equal("changed", EditMembers(game, "remove", 1));
        Assert.Equal("changed", EditMembers(game, "remove", 1));
        Assert.Equal("changed", EditMembers(game, "undo"));

        var exe = Path.Combine(profile.FullName, "game.exe");
        var saved = Configure(game, draft => setting switch
        {
            "arguments" => draft with { Executable = exe, Arguments = "-test" },
            "close" => draft with { CloseAfterLaunch = false },
            "refresh" => draft with { RefreshDescriptors = true },
            _ => draft with { Executable = exe }
        });
        Assert.Equal("changed", saved.Status);
        Assert.False(saved.Rescan);

        var page = game.Page();
        Assert.True(page.CanUndo);
        Assert.True(page.CanRedo);
        Assert.Equal("changed", EditMembers(game, "redo"));
        Assert.Empty(game.Members());
        Assert.Equal("changed", EditMembers(game, "undo"));
        Assert.Equal("changed", EditMembers(game, "undo"));
        Assert.Equal(["rel:available", "abs:available"], game.Members());
        Assert.Equal("saved", game.Workspace.WorkingStatus(profile.FullName, true).State);
        Assert.Equal(["rel", "abs"], moved.Order.ModNames);
    }

    // The user sees why a setting was not saved. Nothing changes until the retry.
    [Theory]
    [InlineData(false, "denied")]
    [InlineData(true, "pending")]
    public async Task A_failed_setting_names_its_problem_and_can_be_repeated(bool edited, string problem)
    {
        if (!OperatingSystem.IsWindows()) return;
        using var moved = new MovedGame(this);
        var game = moved.Game;
        game.Workspace.WorkingStatus(profile.FullName, false);
        await game.Healthy();
        if (edited) Assert.Equal("changed", EditMembers(game, "remove", 1));
        var before = game.Context;
        GameOutcome Save() => Configure(game, draft => draft with { CloseAfterLaunch = !before.Draft.CloseAfterLaunch });
        File.SetAttributes(StoreFile, FileAttributes.ReadOnly);
        try
        {
            for (var i = 0; i < 2; i++)
            {
                var failed = Save();
                Assert.Equal(("failed", problem), (failed.Status, failed.Problem));
                Assert.Equal(before, failed.Context);
            }
        }
        finally
        {
            File.SetAttributes(StoreFile, FileAttributes.Normal);
        }
        var saved = Save();
        Assert.Equal(("changed", null), (saved.Status, saved.Problem));
        Assert.Equal(!before.Draft.CloseAfterLaunch, saved.Context.Draft.CloseAfterLaunch);
        Assert.Equal(edited ? 1 : 2, game.Members().Length);
    }

    // Members of a folder that is no longer used become virtual. They return with the folder.
    [Theory]
    [InlineData("data", false)]
    [InlineData("data", true)]
    [InlineData("custom", false)]
    [InlineData("custom", true)]
    public async Task Changing_a_folder_and_back_keeps_undo_and_redo(string folder, bool working)
    {
        using var game = new SourceGame(this);
        game.Add(game.Local, "local");
        game.Add(game.Custom, "custom");
        var keys = game.Keys();
        game.Collection((keys["data/mod/local"], "data/mod/local"), (keys["custom/custom"], "custom/custom"));
        game.Restart();
        if (working) game.Workspace.WorkingStatus(profile.FullName, false);
        await game.Healthy();
        Assert.Equal(["local:available", "custom:available"], game.Members());
        var kept = folder == "data" ? 1 : 0;
        Assert.Equal("changed", EditMembers(game, "remove", 1));
        Assert.Equal("changed", EditMembers(game, "remove", 1));
        Assert.Equal("changed", EditMembers(game, "undo"));
        var before = game.Context.Draft;

        var other = Directory.CreateDirectory(Path.Combine(profile.FullName, "other")).FullName;
        Directory.CreateDirectory(Path.Combine(other, "mod"));
        var change = Configure(game, draft => folder == "data" ? draft with { Data = other } : draft with { Custom = other });
        Assert.Equal(("changed", true), (change.Status, change.Rescan));
        // The pending edit was saved before the folder changed.
        Assert.Single(game.Storage.GetModCollections().Single().Members);
        Assert.Equal("stale", UndoWithoutScan(game));
        await StaysLocked(game);
        Assert.Equal("blocked", UndoWithoutScan(game));
        await Unlock(game);

        string[] Expected() => game.Members().Select(m => m.Split(':')[1]).ToArray();
        string[] both = kept == 1 ? ["missing", "available"] : ["available", "missing"];
        Assert.Equal((true, true), (game.Page().CanUndo, game.Page().CanRedo));
        Assert.Equal("changed", EditMembers(game, "undo"));
        Assert.Equal(both, Expected());
        Assert.Equal("changed", EditMembers(game, "redo"));
        Assert.Equal("changed", EditMembers(game, "redo"));
        Assert.Empty(game.Members());
        Assert.Equal("changed", EditMembers(game, "undo"));
        Assert.Equal("changed", EditMembers(game, "undo"));
        Assert.Equal(both, Expected());

        Assert.Equal("changed", Configure(game, _ => before).Status);
        await StaysLocked(game);
        await Unlock(game);
        Assert.Equal(["local:available", "custom:available"], game.Members());
        Assert.Equal((false, true), (game.Page().CanUndo, game.Page().CanRedo));
        Assert.Equal("changed", EditMembers(game, "redo"));
        Assert.Equal(["custom:available"], game.Members());
        Assert.Equal("changed", EditMembers(game, "undo"));
        Assert.Equal(["local:available", "custom:available"], game.Members());
        Assert.Equal("saved", game.Workspace.WorkingStatus(profile.FullName, true).State);
        Assert.Equal([keys["data/mod/local"], keys["custom/custom"]], game.Storage.GetModCollections().Single().Mods);
    }

    private string UndoWithoutScan(SourceGame game)
    {
        var context = game.Context;
        var page = game.Workspace.BrowseCollections(new(context.WorkspaceId, context.Stamp, "test", 0, null, null, 0, "", "order", false, 0, 80, []), null, default);
        Assert.True(page.CanUndo);
        return game.Workspace.EditCollection(new(Guid.NewGuid(), page.WorkspaceId, page.Stamp, "test", page.Revision, page.Active.Id, page.Active.Id,
            "undo", null, null), null, profile.FullName, () => { }, default).Status;
    }

    // The patch acceptance also works when the folder changes in the settings instead of on disk.
    [Fact]
    public async Task Pointing_the_data_folder_at_a_moved_copy_keeps_the_patch_and_undo()
    {
        using var moved = new MovedGame(this);
        var game = moved.Game;
        game.Workspace.WorkingStatus(profile.FullName, false);
        await game.Healthy();
        Assert.Equal("changed", EditMembers(game, "remove", 1));
        var before = moved.Order.OwnershipRoot;
        var copy = Path.Combine(profile.FullName, "moved");
        CopyTree(game.Data, copy);

        Assert.Equal("changed", Configure(game, draft => draft with { Data = copy }).Status);
        await Unlock(game);
        moved.Use(copy);
        Assert.NotEqual(before, moved.Order.OwnershipRoot);
        Assert.Equal(PatchCompatibility.RootId(game.Local), moved.Order.OwnershipRoot);
        Assert.Equal("changed", EditMembers(game, "undo"));
        Assert.Equal("changed", EditMembers(game, "redo"));
        Assert.Equal("changed", EditMembers(game, "undo"));
        Assert.Equal("saved", game.Workspace.WorkingStatus(profile.FullName, true).State);
        Assert.Equal(PatchCompatibility.RootId(game.Local), moved.Order.OwnershipRoot);
        Assert.Equal("applied", await moved.Run());
    }

    [Theory]
    [InlineData("opened")]
    [InlineData("skipped")]
    [InlineData("outside")]
    public async Task Another_game_clears_undo(string kind)
    {
        using var moved = new MovedGame(this);
        var game = moved.Game;
        var second = game.Get<IGameType>();
        second.Name = "Second";
        second.Abrv = "second";
        second.UserDirectory = Directory.CreateDirectory(Path.Combine(profile.FullName, "second")).FullName;
        second.WorkshopDirectory = [];
        second.SupportedOperatingSystems = SupportedOperatingSystems.Windows | SupportedOperatingSystems.Linux | SupportedOperatingSystems.OSX;
        Assert.True(game.Storage.RegisterGame(second));
        await game.Healthy();
        Assert.Equal("changed", EditMembers(game, "remove", 1));
        Assert.True(game.Page().CanUndo);

        void Choose(string id, string name)
        {
            if (kind != "outside")
            {
                Assert.Equal("changed", game.Workspace.ChangeGame(game.Context.Stamp, id, null, null, () => { }).Status);
                return;
            }
            // A save that failed halfway can change the active game without a confirmed command.
            var prefs = game.Storage.GetPreferences();
            prefs.Game = name;
            Assert.True(game.Storage.SetPreferences(prefs));
        }
        Choose("second", "Second");
        if (kind != "skipped")
        {
            var context = game.Context;
            Assert.False(game.Workspace.BrowseCollections(new(context.WorkspaceId, context.Stamp, "second", 0, null, null, 0, "", "order", false, 0, 80, []), null, default).CanUndo);
        }
        Choose("test", "Fixture");
        await game.Healthy();
        Assert.Equal((false, false), (game.Page().CanUndo, game.Page().CanRedo));
        Assert.Equal(["abs:available"], game.Members());
    }

    // v1 saves the executable in use together with the launch options.
    [Fact]
    public async Task Launch_options_save_the_detected_executable_without_a_rescan()
    {
        var data = Directory.CreateDirectory(Path.Combine(profile.FullName, "data")).FullName;
        Directory.CreateDirectory(Path.Combine(data, "mod"));
        var exe = Path.Combine(profile.FullName, "game.exe");
        using var container = Open();
        var storage = container.GetInstance<IStorageProvider>();
        IGameType Register(string name, string executable)
        {
            var type = container.GetInstance<IGameType>();
            type.Name = type.Abrv = name;
            type.UserDirectory = data;
            type.ExecutablePath = executable;
            type.ExecutableArgs = "-auto";
            type.WorkshopDirectory = [];
            type.SupportedOperatingSystems = SupportedOperatingSystems.Windows | SupportedOperatingSystems.Linux | SupportedOperatingSystems.OSX;
            Assert.True(storage.RegisterGame(type));
            return type;
        }
        Register("found", exe);
        Register("absent", "");
        var prefs = storage.GetPreferences();
        prefs.Game = "found";
        storage.SetPreferences(prefs);
        var ws = container.GetInstance<GameWorkspace>();
        var context = ws.ReadContext(null).Context;
        var automatic = context.Draft;
        Assert.Equal(("", exe, "-auto"), (automatic.Executable, context.Effective.Executable, context.Effective.Arguments));
        var scan = await ws.InspectAsync("found", true, null, default);
        var query = new InstalledQuery(scan.WorkspaceId, scan.Revision, "found", "", "name", false, 0, 80);

        GameOutcome Save(GameDraft draft)
        {
            var result = ws.ChangeGame(context.Stamp, "found", draft, null, () => { });
            Assert.Equal(("changed", false), (result.Status, result.Rescan));
            Assert.False(ws.GetActiveGame().Locked);
            Assert.True(ws.BrowseInstalled(query, default).Authoritative);
            context = result.Context;
            return result;
        }
        Save(automatic with { Arguments = "-mine" });
        Assert.Equal((exe, "-mine", ""), (context.Draft.Executable, context.Draft.Arguments, context.Draft.Data));
        Assert.Equal((exe, "-mine", data), (context.Effective.Executable, context.Effective.Arguments, context.Effective.Data));
        // An unrelated change keeps both. Clearing the options does not bring the automatic ones back.
        Save(context.Draft with { CloseAfterLaunch = false });
        Save(context.Draft with { Arguments = "" });
        Assert.Equal((exe, ""), (context.Effective.Executable, context.Effective.Arguments));
        // Another executable, then its Reset with own options.
        Save(context.Draft with { Executable = Path.Combine(profile.FullName, "other.exe"), Arguments = "-mine" });
        Save(context.Draft with { Executable = "" });
        Assert.Equal((exe, "-mine"), (context.Draft.Executable, context.Draft.Arguments));
        // Everything automatic again. The data folder in use never changed, also when it is written out.
        Save(automatic);
        Assert.Equal("-auto", context.Effective.Arguments);
        Save(automatic with { Data = data });

        context = ws.ChangeGame(context.Stamp, "absent", null, null, () => { }).Context;
        Assert.Equal("invalid", ws.ChangeGame(context.Stamp, "absent", context.Draft with { Arguments = "-mine" }, null, () => throw new InvalidOperationException()).Status);
    }

    // Without a detected installation the launcher next to the executable names the data folder.
    [Fact]
    public void An_executable_rescans_only_when_its_launcher_changes_the_data_folder()
    {
        string Install(string name, string data)
        {
            Directory.CreateDirectory(Path.Combine(profile.FullName, data, "mod"));
            var folder = Directory.CreateDirectory(Path.Combine(profile.FullName, name)).FullName;
            File.WriteAllText(Path.Combine(folder, "launcher-settings.json"), System.Text.Json.JsonSerializer.Serialize(
                new { gameDataPath = Path.Combine(profile.FullName, data), exePath = "game.exe", exeArgs = Array.Empty<string>() }));
            return Path.Combine(folder, "game.exe");
        }
        var (first, same, other) = (Install("one", "a"), Install("two", "a"), Install("three", "b"));
        using var container = Open();
        var storage = container.GetInstance<IStorageProvider>();
        var type = container.GetInstance<IGameType>();
        type.Name = type.Abrv = "test";
        type.LauncherSettingsFileName = "launcher-settings.json";
        type.WorkshopDirectory = [];
        type.SupportedOperatingSystems = SupportedOperatingSystems.Windows | SupportedOperatingSystems.Linux | SupportedOperatingSystems.OSX;
        Assert.True(storage.RegisterGame(type));
        var prefs = storage.GetPreferences();
        prefs.Game = "test";
        storage.SetPreferences(prefs);
        var ws = container.GetInstance<GameWorkspace>();
        void Save(string exe, bool rescan, string data)
        {
            var context = ws.ReadContext(null).Context;
            var result = ws.ChangeGame(context.Stamp, "test", context.Draft with { Executable = exe }, null, () => { });
            Assert.Equal(("changed", rescan), (result.Status, result.Rescan));
            Assert.Equal(Path.Combine(profile.FullName, data), result.Context.Effective.Data);
        }
        Save(first, true, "a");
        Save(same, false, "a");
        Save(other, true, "b");
    }

    // Irony found no installation, so the launcher settings next to the chosen executable are the only source, as in v1.
    [Fact]
    public void A_chosen_executable_brings_its_launch_options()
    {
        var folder = Directory.CreateDirectory(Path.Combine(profile.FullName, "install")).FullName;
        var used = Directory.CreateDirectory(Path.Combine(profile.FullName, "used")).FullName;
        File.WriteAllText(Path.Combine(folder, "launcher-settings.json"), System.Text.Json.JsonSerializer.Serialize(
            new { gameDataPath = Directory.CreateDirectory(Path.Combine(folder, "data")).FullName, exePath = "game.exe", exeArgs = new[] { "-found" } }));
        var exe = Path.Combine(folder, "game.exe");
        using var container = Open();
        var storage = container.GetInstance<IStorageProvider>();
        var type = container.GetInstance<IGameType>();
        type.Name = type.Abrv = "test";
        type.UserDirectory = used;
        type.LauncherSettingsFileName = "launcher-settings.json";
        type.WorkshopDirectory = [];
        type.SupportedOperatingSystems = SupportedOperatingSystems.Windows | SupportedOperatingSystems.Linux | SupportedOperatingSystems.OSX;
        Assert.True(storage.RegisterGame(type));
        var prefs = storage.GetPreferences();
        prefs.Game = "test";
        storage.SetPreferences(prefs);
        var ws = container.GetInstance<GameWorkspace>();
        (string, string, string) Save(string executable, string arguments, string fill)
        {
            var context = ws.ReadContext(null).Context;
            var result = ws.ChangeGame(context.Stamp, "test", context.Draft with { Executable = executable, Arguments = arguments }, null, () => { }, fill: fill);
            Assert.Contains(result.Status, new[] { "changed", "unchanged" });
            var draft = result.Context.Draft;
            return (draft.Executable, draft.Arguments, draft.Data);
        }

        Assert.Equal((exe, "-found", used), Save(exe, "", "executable"));
        Assert.Equal((exe, "-mine", used), Save(exe, "-mine", "executable"));
        Assert.Equal((exe, "-found", used), Save(exe, "", "arguments"));
        Assert.Equal((exe, "", used), Save(exe, "", null));

        // Resetting the data folder uses the one that the launcher settings of the chosen executable name.
        var context = ws.ReadContext(null).Context;
        var reset = ws.ChangeGame(context.Stamp, "test", context.Draft with { Data = "" }, null, () => { });
        Assert.Equal(("changed", true, Path.Combine(folder, "data")), (reset.Status, reset.Rescan, reset.Context.Effective.Data));

        File.Delete(Path.Combine(folder, "launcher-settings.json"));
        Assert.Equal((exe, "", used), Save(exe, "", "executable"));
    }

    // The settings are saved, but the launcher file that names the new data folder cannot be read back.
    [Theory]
    [InlineData("executable", true)]
    [InlineData("data", true)]
    [InlineData("close", false)]
    public void An_unreadable_launcher_file_after_the_save_locks_a_possible_folder_change(string setting, bool locked)
    {
        if (!OperatingSystem.IsWindows()) return;
        string Install(string name)
        {
            var folder = Directory.CreateDirectory(Path.Combine(profile.FullName, name)).FullName;
            File.WriteAllText(Path.Combine(folder, "launcher-settings.json"), System.Text.Json.JsonSerializer.Serialize(
                new { gameDataPath = Directory.CreateDirectory(Path.Combine(folder, "data")).FullName, exePath = "game.exe", exeArgs = Array.Empty<string>() }));
            return Path.Combine(folder, "game.exe");
        }
        var (first, second) = (Install("one"), Install("two"));
        using var container = Open();
        var storage = container.GetInstance<IStorageProvider>();
        var type = container.GetInstance<IGameType>();
        type.Name = type.Abrv = "test";
        type.LauncherSettingsFileName = "launcher-settings.json";
        type.WorkshopDirectory = [];
        type.SupportedOperatingSystems = SupportedOperatingSystems.Windows;
        Assert.True(storage.RegisterGame(type));
        var settings = container.GetInstance<IGameSettings>();
        settings.Type = "test";
        settings.ExecutableLocation = first;
        if (setting == "data") settings.UserDirectory = profile.FullName;
        Assert.True(storage.SetGameSettings([settings]));
        var prefs = storage.GetPreferences();
        prefs.Game = "test";
        storage.SetPreferences(prefs);
        var ws = container.GetInstance<GameWorkspace>();
        var context = ws.ReadContext(null).Context;
        var draft = setting switch
        {
            "executable" => context.Draft with { Executable = second },
            "data" => context.Draft with { Data = "" },
            _ => context.Draft with { CloseAfterLaunch = false }
        };
        FileStream held = null;
        try
        {
            Assert.ThrowsAny<IOException>(() => ws.ChangeGame(context.Stamp, "test", draft, null, () =>
                held = new(Path.Combine(Path.GetDirectoryName(draft.Executable), "launcher-settings.json"), FileMode.Open, FileAccess.Read, FileShare.None)));
        }
        finally
        {
            held?.Dispose();
        }
        Assert.Equal(draft, ws.ReadContext(null).Context.Draft);
        Assert.Equal(locked, ws.GetActiveGame().Locked);
    }
}
