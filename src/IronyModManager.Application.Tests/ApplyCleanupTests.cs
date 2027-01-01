using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using IronyModManager.Services.Common;
using IronyModManager.Shared;
using IronyModManager.Tests.Common;
using Moq;
using Xunit;

namespace IronyModManager.Application.Tests;

// Apply works in a private folder. What happens to that folder never decides about the result.
public sealed partial class GameWorkspaceProfileTests
{
    private const string OldStage = ".irony-order-0123456789abcdef0123456789abcdef";

    private static string[] Stages(SourceGame game) => [.. Directory.GetFileSystemEntries(game.Data, ".irony-order-*").Select(Path.GetFileName)];

    private static int Logged(SourceGame game) => Mock.Get(game.Get<ILogger>()).Invocations.Count(i => i.Method.Name == nameof(ILogger.Error));

    // Irony can still read the file, but nobody can delete it.
    private static FileStream Keep(string file) => new(file, FileMode.OpenOrCreate, FileAccess.Read, FileShare.ReadWrite);

    private Task<GameRun> ApplyAndKeep(SourceGame game, string file, List<FileStream> held) =>
        game.Workspace.RunAsync(Scope(game), null, profile.FullName, "apply", null, () => { }, phase =>
        {
            if (phase == "install") held.Add(Keep(Path.Combine(game.Data, Stages(game).Single(), file)));
        }, default);

    [Fact]
    public async Task A_failed_cleanup_after_a_complete_apply_stays_applied()
    {
        if (!OperatingSystem.IsWindows()) return;
        using var game = new SourceGame(this);
        var local = game.Add(game.Local, "local", "Local");
        MapLauncher(game);
        game.Collection(("irony-mod/local.json", local));
        await ApplyOrder(game);
        await game.Healthy();
        var before = File.ReadAllBytes(Path.Combine(game.Data, "content_load.json"));
        var held = new List<FileStream>();
        var logged = Logged(game);
        var run = await ApplyAndKeep(game, "content_load.json", held);
        Assert.Equal(("applied", true, false), (run.Status, run.Applied, run.Locked));
        Assert.Equal(logged + 1, Logged(game));
        Assert.Null((await game.Read()).LockReason);
        Assert.Equal(before, File.ReadAllBytes(Path.Combine(game.Data, "content_load.json")));
        // Everything else is gone, and the rest follows at the next Apply that can delete it.
        var stage = Path.Combine(game.Data, Assert.Single(Stages(game)));
        Assert.Equal(["content_load.json"], Directory.GetFileSystemEntries(stage).Select(Path.GetFileName));
        await ApplyOrder(game);
        Assert.Equal([Path.GetFileName(stage)], Stages(game));
        Assert.Single(held).Dispose();
        await ApplyOrder(game);
        Assert.Empty(Stages(game));
    }

    [Theory]
    [InlineData("launcher-v2.sqlite", false)]
    [InlineData("content_load.json", true)]
    public async Task A_failed_cleanup_never_replaces_the_first_error(string first, bool locks)
    {
        if (!OperatingSystem.IsWindows()) return;
        using var game = new SourceGame(this);
        var local = game.Add(game.Local, "local", "Local");
        MapLauncher(game);
        game.Collection();
        await ApplyOrder(game);
        game.Collection(("irony-mod/local.json", local));
        // The launcher changed its list, so every file is written again.
        File.WriteAllText(Path.Combine(game.Data, "content_load.json"), "{\"enabledMods\":[{\"path\":\"C:/gone\"}]}");
        await game.Healthy();
        var held = new List<FileStream>();
        // This format does not write playsets.json, so only the cleanup meets it. The real file can be read, but not replaced.
        // Only a launcher file that is not the database locks the game.
        using (Keep(Path.Combine(game.Data, first)))
        {
            var run = await ApplyAndKeep(game, "playsets.json", held);
            Assert.Equal((false, locks), (run.Applied, run.Locked));
        }
        Assert.Equal(locks ? "WriteAccessFailure" : null, (await game.Read()).LockReason);
        Assert.Single(held).Dispose();
        if (locks) game.Restart();
        await ApplyOrder(game);
        Assert.Empty(Stages(game));
    }

    [Theory]
    [InlineData(OldStage, null, true)]
    [InlineData(OldStage, "launcher-v2.sqlite-wal", true)]
    [InlineData(OldStage, "playsets.json", true)]
    [InlineData(OldStage, "notes.txt", false)]
    [InlineData(OldStage, "DLC_LOAD.json", false)]
    [InlineData(OldStage, "game_data.json/", false)]
    [InlineData(".irony-order-0123456789ABCDEF0123456789abcdef", null, false)]
    [InlineData(".Irony-order-0123456789abcdef0123456789abcdef", null, false)]
    [InlineData(".irony-order-0123456789abcdef0123456789abcde", null, false)]
    [InlineData(".irony-order-0123456789abcdef0123456789abcdef0", null, false)]
    [InlineData(".irony-order-01234567-89ab-cdef-0123-456789abcdef", null, false)]
    [InlineData("mod/" + OldStage, null, false)]
    public async Task Only_a_proven_old_folder_is_removed(string name, string extra, bool removed)
    {
        using var game = new SourceGame(this);
        MapLauncher(game);
        game.Collection();
        await game.Healthy();
        var old = Directory.CreateDirectory(Path.Combine(game.Data, name)).FullName;
        foreach (var file in new[] { "content_load.json", "launcher-v2.sqlite" }) File.WriteAllText(Path.Combine(old, file), file);
        if (extra?.EndsWith('/') == true) Directory.CreateDirectory(Path.Combine(old, extra));
        else if (extra != null) File.WriteAllText(Path.Combine(old, extra), extra);
        var before = Contents(old);
        await ApplyOrder(game);
        Assert.Equal(!removed, Directory.Exists(old));
        if (!removed) Assert.Equal(before, Contents(old));
    }

    [Fact]
    public async Task A_link_is_never_an_old_folder()
    {
        using var game = new SourceGame(this);
        MapLauncher(game);
        game.Collection();
        await game.Healthy();
        var target = Directory.CreateDirectory(Path.Combine(profile.FullName, "elsewhere")).FullName;
        var file = Path.Combine(target, "content_load.json");
        File.WriteAllText(file, "mine");
        var folder = Path.Combine(game.Data, OldStage);
        Link(folder, target);
        await ApplyOrder(game);
        Assert.Equal("mine", File.ReadAllText(file));
        Assert.True(Directory.Exists(folder));
        Directory.Delete(folder);
        // The same inside a real folder.
        Directory.CreateDirectory(folder);
        Link(Path.Combine(folder, "content_load.json"), target);
        await ApplyOrder(game);
        Assert.Equal("mine", File.ReadAllText(file));
        Assert.True(Directory.Exists(folder));
        Directory.Delete(Path.Combine(folder, "content_load.json"));
    }

    // Irony reads a copy of the launcher database here. The real one must be free when Apply replaces it.
    [Theory]
    [InlineData("database")]
    [InlineData("beta")]
    public async Task An_import_of_the_active_mods_leaves_the_launcher_database_free_for_apply(string format)
    {
        using var game = new SourceGame(this);
        var local = game.Add(game.Local, "local", "Local");
        MapLauncher(game);
        game.Collection(("irony-mod/local.json", local));
        await ApplyOrder(game);
        using var still = new StoppedFinalizers();
        for (var round = 0; round < 5; round++)
        {
            await game.Healthy();
            game.Page();
            Assert.Equal("preview", game.Workspace.ReviewFile(Scope(game), null, profile.FullName, format, null, "Theirs " + round, null, default).Status);
            Assert.Equal("changed", (await game.Workspace.ApplyFile(Scope(game), null, profile.FullName, () => { }, _ => { }, default)).Status);
            foreach (var file in new[] { "launcher-v2.sqlite", "launcher-v2_openbeta.sqlite" })
                using (new FileStream(Path.Combine(game.Data, file), FileMode.Open, FileAccess.ReadWrite, FileShare.None)) { }
            await ApplyOrder(game);
            Assert.Empty(Stages(game));
        }
    }
}
