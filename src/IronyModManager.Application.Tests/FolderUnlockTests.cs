using System;
using System.Collections.Generic;
using System.Data.Common;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using IronyModManager.IO.Common;
using IronyModManager.Models.Common;
using IronyModManager.Services.Common;
using IronyModManager.Shared;
using Xunit;

namespace IronyModManager.Application.Tests;

// A changed data or custom mod folder unlocks the game after one complete check, as in v1.
public sealed partial class GameWorkspaceProfileTests
{
    // The desktop asks for this once after a saved folder change, and once after each start.
    private static Task<WorkspaceSnapshot> Check(SourceGame game, Action beginCommit = null, CancellationToken token = default) =>
        game.Workspace.InspectAsync("test", true, null, token, preparationStamp: game.Context.Stamp, beginCommit: beginCommit ?? (() => { }));

    private string OtherData(string name, params string[] mods)
    {
        var data = Path.Combine(profile.FullName, name);
        Directory.CreateDirectory(Path.Combine(data, "mod"));
        foreach (var mod in mods) AddUnregistered(data, mod);
        return data;
    }

    // Works for games with and without descriptor files. Nothing registers the mod yet.
    private static void AddUnregistered(string data, string leaf)
    {
        var folder = Path.Combine(data, "mod", leaf);
        Directory.CreateDirectory(Path.Combine(folder, ".metadata"));
        Directory.CreateDirectory(Path.Combine(folder, "common"));
        File.WriteAllText(Path.Combine(folder, "common", leaf + ".txt"), leaf);
        File.WriteAllText(Path.Combine(folder, "descriptor.mod"), $"name=\"{leaf}\"\n");
        File.WriteAllText(Path.Combine(folder, ".metadata", "metadata.json"), $$"""{"name":"{{leaf}}","id":"","version":"1.0"}""");
    }

    // Without the empty lock files of the engine. The launcher database holds times, so its rows are compared instead.
    private static string[] Contents(string root) => Directory.EnumerateFiles(root, "*", SearchOption.AllDirectories)
        .Where(p => Path.GetFileName(p) != "guard.lock" && Path.GetExtension(p) != ".sqlite").Order(StringComparer.Ordinal)
        .Select(p => $"{Path.GetRelativePath(root, p)}|{File.GetAttributes(p)}|{Convert.ToHexString(File.ReadAllBytes(p))}").ToArray();

    private static string[] Playset(SourceGame game)
    {
        var type = Type.GetType("Microsoft.Data.Sqlite.SqliteConnection, Microsoft.Data.Sqlite", true);
        using var connection = (DbConnection)Activator.CreateInstance(type, $"Data Source={Path.Combine(game.Data, "launcher-v2.sqlite")};Mode=ReadOnly;Pooling=False");
        connection.Open();
        using var command = connection.CreateCommand();
        command.CommandText = """
            SELECT p.name, p.isActive, pm.position, pm.enabled, m.gameRegistryId, m.dirPath, m.displayName, m.source, m.status
            FROM playsets_mods pm JOIN mods m ON m.id = pm.modId JOIN playsets p ON p.id = pm.playsetId ORDER BY p.name, pm.position, m.dirPath
            """;
        using var rows = command.ExecuteReader();
        var result = new List<string>();
        while (rows.Read()) result.Add(string.Join('|', Enumerable.Range(0, rows.FieldCount).Select(i => rows.GetValue(i))));
        return [.. result];
    }

    private static string[] State(SourceGame game) =>
    [
        .. game.Installed().Select(r => $"{r.Name}|{r.Descriptor}|{r.Source}"), .. game.Members(),
        .. game.Storage.GetModCollections().Select(c => $"{c.Name}|{c.IsSelected}|{string.Join(',', c.Mods)}|{string.Join(',', c.ModNames)}|{c.OwnershipRoot}"),
        $"locked {game.Get<IGameStateSafetyService>().IsLocked(game.Game)}"
    ];

    private static async Task Unlocked(SourceGame game, WorkspaceSnapshot snapshot, bool refused = false)
    {
        Assert.Equal((null, null, refused), (snapshot.LockReason, snapshot.LockFolder, snapshot.InstallRefused));
        Assert.True(snapshot.Discovery.Authoritative);
        await game.Healthy();
    }

    [Theory]
    [InlineData(ModDescriptorType.DescriptorMod)]
    [InlineData(ModDescriptorType.JsonMetadata)]
    public async Task A_restart_changes_nothing_after_a_folder_change(ModDescriptorType type)
    {
        using var moved = new MovedGame(this, type);
        var game = moved.Game;
        await game.Healthy();
        var other = OtherData("other", "abs", "fresh");
        var before = Contents(other);

        Assert.Equal(("changed", true), (Configure(game, d => d with { Data = other }).Status, true));
        Assert.True(game.Get<IGameStateSafetyService>().IsLocked(game.Game));
        await Unlocked(game, await Check(game));
        moved.Use(other);

        var json = type != ModDescriptorType.DescriptorMod;
        Assert.Equal(["abs", "fresh"], game.Installed().Select(r => r.Name));
        Assert.Equal(["rel:missing", "abs:available"], game.Members());
        // Only descriptor files are written, and only the missing ones.
        Assert.Equal(json ? [] : ["mod\\abs.mod", "mod\\fresh.mod"], Contents(other).Except(before).Select(x => x.Split('|')[0].Replace('/', '\\')));
        var state = State(game);
        var files = Contents(other);

        moved.Open();
        await Unlocked(game, await Check(game));
        Assert.Equal(state, State(game));
        Assert.Equal(files, Contents(other));
    }

    [Theory]
    [InlineData(ModDescriptorType.DescriptorMod)]
    [InlineData(ModDescriptorType.JsonMetadata)]
    public async Task Apply_after_a_folder_change_equals_apply_after_a_restart(ModDescriptorType type)
    {
        using var moved = new MovedGame(this, type);
        var game = moved.Game;
        await game.Healthy();
        var other = OtherData("other", "rel", "abs");
        Assert.Equal("changed", Configure(game, d => d with { Data = other }).Status);
        await Unlocked(game, await Check(game));
        moved.Use(other);
        MapLauncher(game);
        Assert.Equal("applied", await moved.Run());
        var applied = Contents(other);
        var playset = Playset(game);
        Assert.NotEmpty(playset);

        moved.Open();
        await Unlocked(game, await Check(game));
        Assert.Equal("applied", await moved.Run());
        Assert.Equal(applied, Contents(other));
        Assert.Equal(playset, Playset(game));
    }

    [Theory]
    [InlineData(GameStateLockReason.DiscoveryUnavailable)]
    [InlineData(GameStateLockReason.ExpectedSourceMissing)]
    [InlineData(GameStateLockReason.WriteAccessFailure)]
    public async Task A_new_folder_replaces_any_earlier_lock(GameStateLockReason reason)
    {
        using var game = new SourceGame(this);
        await game.Healthy();
        Assert.True(game.Get<IGameStateSafetyService>().Lock(game.Game, reason, "fixture"));

        // The folders in use stay the same, so nothing is checked and nothing unlocks.
        Assert.Equal("changed", Configure(game, d => d with { CloseAfterLaunch = !d.CloseAfterLaunch }).Status);
        Assert.Equal(reason.ToString(), (await Check(game)).LockReason);

        Assert.Equal("changed", Configure(game, d => d with { Data = OtherData("other", "one") }).Status);
        await Unlocked(game, await Check(game));
        Assert.Equal("one", Assert.Single(game.Installed()).Name);
    }

    [Fact]
    public async Task A_bad_folder_keeps_its_reason_until_another_folder_is_good()
    {
        using var game = new SourceGame(this);
        game.Add(game.Local, "home");
        await game.Healthy();
        var before = game.Context.Draft;
        var absent = Path.Combine(profile.FullName, "absent");

        Assert.Equal("changed", Configure(game, d => d with { Custom = absent }).Status);
        var bad = await Check(game);
        Assert.Equal((nameof(GameStateLockReason.ExpectedSourceMissing), absent), (bad.LockReason, bad.LockFolder));

        // The folder returns. Neither another check nor a recheck may unlock the game.
        Directory.CreateDirectory(absent);
        Assert.Equal(nameof(GameStateLockReason.ExpectedSourceMissing), (await Check(game)).LockReason);
        Assert.Equal(nameof(GameStateLockReason.ExpectedSourceMissing),
            (await game.Workspace.InspectAsync("test", true, null, default, recheck: true)).LockReason);

        Assert.Equal("changed", Configure(game, d => d with { Custom = "", Data = OtherData("other", "good") }).Status);
        await Unlocked(game, await Check(game));
        Assert.Equal("good", Assert.Single(game.Installed()).Name);

        // Back to the first folder is a change too.
        Assert.Equal("changed", Configure(game, _ => before).Status);
        await Unlocked(game, await Check(game));
        Assert.Equal("home", Assert.Single(game.Installed()).Name);
    }

    [Fact]
    public async Task Only_the_newest_of_two_quick_changes_is_checked()
    {
        using var game = new SourceGame(this);
        await game.Healthy();
        Assert.Equal("changed", Configure(game, d => d with { Data = OtherData("first", "one") }).Status);
        var stale = game.Context.Stamp;
        Assert.Equal("changed", Configure(game, d => d with { Data = OtherData("second", "two") }).Status);

        await Assert.ThrowsAsync<DiscoveryException>(() => game.Workspace.InspectAsync("test", true, null, default,
            preparationStamp: stale, beginCommit: () => { }));
        Assert.True(game.Get<IGameStateSafetyService>().IsLocked(game.Game));
        await Unlocked(game, await Check(game));
        Assert.Equal("two", Assert.Single(game.Installed()).Name);
    }

    [Fact]
    public async Task A_cancelled_check_stays_locked()
    {
        using var game = new SourceGame(this, ModDescriptorType.DescriptorMod);
        await game.Healthy();
        var other = OtherData("other", "one");
        Assert.Equal("changed", Configure(game, d => d with { Data = other }).Status);
        var files = Contents(other);

        await Assert.ThrowsAsync<OperationCanceledException>(() => Check(game, () => throw new OperationCanceledException()));

        Assert.Equal(files, Contents(other));
        Assert.Equal(nameof(GameStateLockReason.ConfigurationChanged), (await Check(game)).LockReason);
        Assert.Equal("changed", Configure(game, d => d with { Data = OtherData("next", "two") }).Status);
        await Unlocked(game, await Check(game));
        Assert.Equal("two", Assert.Single(game.Installed()).Name);
    }

    [Fact]
    public async Task A_source_lost_during_the_check_stays_locked()
    {
        using var game = new SourceGame(this, ModDescriptorType.DescriptorMod);
        await game.Healthy();
        var other = OtherData("other", "one");
        Assert.Equal("changed", Configure(game, d => d with { Data = other }).Status);

        // The first scan is complete. The custom folder goes away just before the descriptors are written.
        var lost = await Check(game, () => Directory.Move(game.Custom, game.Custom + "-gone"));

        Assert.Equal((nameof(GameStateLockReason.ExpectedSourceMissing), game.Custom, false), (lost.LockReason, lost.LockFolder, lost.InstallRefused));
        Assert.False(File.Exists(Path.Combine(other, "mod", "one.mod")));
        Directory.Move(game.Custom + "-gone", game.Custom);
        Assert.Equal(nameof(GameStateLockReason.ExpectedSourceMissing), (await Check(game)).LockReason);
    }

    // The reason and the folder reach the desktop, and only another folder helps.
    [Theory]
    [InlineData(ModDescriptorType.DescriptorMod)]
    [InlineData(ModDescriptorType.JsonMetadata)]
    public async Task An_unreadable_source_is_named_and_a_good_folder_unlocks(ModDescriptorType type)
    {
        using var game = new SourceGame(this, type);
        game.Add(game.Custom, "target");
        await game.Healthy();
        using (Break(Path.Combine(game.Custom, "target"), "denied"))
        {
            var locked = await game.Read();
            Assert.Equal((nameof(GameStateLockReason.DiscoveryUnavailable), Path.Combine(game.Custom, "target")), (locked.LockReason, locked.LockFolder));

            // The unreadable folder is still in use, so a new data folder alone does not help.
            Assert.Equal("changed", Configure(game, d => d with { Data = OtherData("other", "one") }).Status);
            locked = await Check(game);
            Assert.Equal((nameof(GameStateLockReason.DiscoveryUnavailable), Path.Combine(game.Custom, "target")), (locked.LockReason, locked.LockFolder));

            Assert.Equal("changed", Configure(game, d => d with { Custom = "" }).Status);
            await Unlocked(game, await Check(game));
            Assert.Equal("one", Assert.Single(game.Installed()).Name);
        }
    }

    [Fact]
    public async Task A_data_folder_that_refuses_writing_stays_locked()
    {
        using var game = new SourceGame(this, ModDescriptorType.DescriptorMod);
        await game.Healthy();
        var other = OtherData("other", "one");
        var guard = Path.Combine(other, "mod", PatchCompatibility.OwnershipDirectory, "guard.lock");
        Directory.CreateDirectory(Path.GetDirectoryName(guard));
        File.WriteAllText(guard, "");
        using (Break(guard, "in-use"))
        {
            Assert.Equal("changed", Configure(game, d => d with { Data = other }).Status);
            var locked = await Check(game);
            Assert.Equal((nameof(GameStateLockReason.WriteAccessFailure), other), (locked.LockReason, locked.LockFolder));
            Assert.False(File.Exists(Path.Combine(other, "mod", "one.mod")));
        }
    }

    // Irony never moves mods, so leaving a custom folder with files needs an answer first.
    [Theory]
    [InlineData("none", "changed")]
    [InlineData("empty", "changed")]
    [InlineData("deep", "confirm")]
    [InlineData("denied", "confirm")]
    [InlineData("missing", "changed")]
    [InlineData("hidden", "confirm")]
    public async Task Leaving_a_custom_folder_asks_only_when_it_may_hold_files(string kind, string expected)
    {
        using var game = new SourceGame(this, custom: kind != "none");
        await game.Healthy();
        var folders = game.Custom == "" ? "" : Directory.CreateDirectory(Path.Combine(game.Custom, "a", "b")).FullName;
        if (kind == "deep") File.WriteAllText(Path.Combine(folders, "file.txt"), "");
        if (kind == "missing") Directory.Delete(game.Custom, true);
        using var denied = kind == "denied" ? Break(folders, "denied") : kind == "hidden" ? Break(game.Custom, "denied") : null;
        var next = Directory.CreateDirectory(Path.Combine(profile.FullName, "next")).FullName;
        GameOutcome Change(bool ask)
        {
            var context = game.Context;
            return game.Workspace.ChangeGame(context.Stamp, "test", context.Draft with { Custom = next }, null, () => { }, askCustom: ask);
        }

        var before = game.Context;
        var answer = Change(true);
        Assert.Equal(expected, answer.Status);
        if (expected == "confirm")
        {
            Assert.Equal(before.Stamp, game.Context.Stamp);
            Assert.False(game.Get<IGameStateSafetyService>().IsLocked(game.Game));
            Assert.Equal("changed", Change(false).Status);
        }
        Assert.Equal(next, game.Context.Draft.Custom);
    }

    [Theory]
    [InlineData("mod")]
    [InlineData("irony-mod")]
    public async Task A_picked_mod_folder_means_its_data_folder(string leaf)
    {
        using var game = new SourceGame(this);
        await game.Healthy();
        var other = OtherData("other", "one");
        var context = game.Context;
        var result = game.Workspace.ChangeGame(context.Stamp, "test", context.Draft with { Data = Path.Combine(other, leaf) }, null, () => { }, pickedData: true);
        Assert.Equal(("changed", other), (result.Status, result.Context.Draft.Data));
        await Unlocked(game, await Check(game));
        Assert.Equal("one", Assert.Single(game.Installed()).Name);
    }

    // One copy is used, as in v1. A restart changes nothing.
    [Fact]
    public async Task A_duplicate_does_not_stop_the_other_mods_of_a_new_folder()
    {
        using var game = new SourceGame(this, ModDescriptorType.DescriptorMod);
        await game.Healthy();
        var other = OtherData("other", "same", "alone");
        CopyTree(Path.Combine(other, "mod", "same"), Path.Combine(game.Custom, "same"));
        Assert.Equal("changed", Configure(game, d => d with { Data = other }).Status);

        var snapshot = await Check(game);
        await Unlocked(game, snapshot);
        var note = Assert.Single(snapshot.InstallNote.Duplicates);
        Assert.Equal(("same", Path.Combine(other, "mod", "same"), Path.Combine(game.Custom, "same")), (note.Name, note.Used, Assert.Single(note.Ignored)));
        Assert.Equal((null, null, 1), (snapshot.InstallNote.Problem, snapshot.InstallNote.Reason, snapshot.InstallNote.DuplicateCount));
        Assert.Equal(["alone", "same"], game.Installed().Select(r => r.Name));

        var files = Contents(profile.FullName).Where(x => x.Contains(".mod|")).ToArray();
        game.Data = other;
        game.Local = Path.Combine(other, "mod");
        game.Restart();
        await Unlocked(game, await Check(game));
        Assert.Equal(["alone", "same"], game.Installed().Select(r => r.Name));
        Assert.Equal(files, Contents(profile.FullName).Where(x => x.Contains(".mod|")));
    }

    // Irony's own patch keeps its descriptor. The other mod is installed.
    [Fact]
    public async Task A_refused_mod_is_named_and_the_others_are_installed()
    {
        using var game = new SourceGame(this, ModDescriptorType.DescriptorMod);
        await game.Healthy();
        var other = OtherData("other", "taken", "alone");
        var patch = Path.Combine(other, "mod", "taken.mod");
        File.WriteAllText(patch, "name=\"IronyModManager_Order\"\npath=\"mod/IronyModManager_Order\"\n");
        var before = File.ReadAllText(patch);
        Assert.Equal("changed", Configure(game, d => d with { Data = other }).Status);
        var snapshot = await Check(game);
        await Unlocked(game, snapshot);
        Assert.Equal(("taken", "protected"), (snapshot.InstallNote.Problem, snapshot.InstallNote.Reason));
        Assert.Equal(before, File.ReadAllText(patch));
        Assert.True(File.Exists(Path.Combine(other, "mod", "alone.mod")));
    }
}
