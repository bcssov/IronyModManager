using System;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using IronyModManager.IO.Common;
using IronyModManager.Models.Common;
using IronyModManager.Services.Common;
using IronyModManager.Shared;
using Xunit;

namespace IronyModManager.Application.Tests;

// The start of the game with missing mods and without a collection, as in v1.
public sealed partial class GameWorkspaceProfileTests
{
    private Task<GameRun> Run(SourceGame game, string mode, Guid? ticket = null, bool showMissing = true, ReportScope scope = null) =>
        game.Workspace.RunAsync(scope ?? Scope(game), null, profile.FullName, mode, ticket, () => { }, _ => { }, default, showMissing);

    // A system program that prints one line stands in for the game.
    private string Executable(SourceGame game)
    {
        var folder = Directory.CreateDirectory(Path.Combine(profile.FullName, "binaries")).FullName;
        var path = Path.Combine(folder, "game.exe");
        if (!File.Exists(path)) File.Copy(Path.Combine(Environment.SystemDirectory, "hostname.exe"), path);
        var selected = game.Game;
        selected.ExecutableLocation = path;
        Assert.True(game.Get<IGameService>().Save(selected));
        return folder;
    }

    [Theory]
    [InlineData("apply")]
    [InlineData("launch")]
    [InlineData("resume")]
    public async Task Without_a_chosen_collection_nothing_is_applied_or_started(string mode)
    {
        if (!OperatingSystem.IsWindows()) return;
        using var game = new SourceGame(this);
        game.Add(game.Local, "local", "Local");
        var folder = Executable(game);
        await game.Healthy();
        var before = Contents(profile.FullName);

        Assert.Equal("stale", (await Run(game, mode)).Status);

        Assert.Equal(before, Contents(profile.FullName));
        Assert.Single(Directory.GetFiles(folder));
    }

    [Fact]
    public async Task A_start_with_missing_mods_names_them_and_waits_for_one_answer()
    {
        if (!OperatingSystem.IsWindows()) return;
        using var game = new SourceGame(this);
        var local = game.Add(game.Local, "local", "Local");
        var folder = Executable(game);
        game.Collection(("irony-mod/local.json", local), ("irony-mod/gone.json", ""), ("irony-mod/away.json", ""));
        await game.Healthy();
        string[] names = ["stored irony-mod/gone.json (irony-mod/gone.json)", "stored irony-mod/away.json (irony-mod/away.json)"];

        var applied = await Run(game, "apply");
        Assert.Equal(("applied", 2), (applied.Status, applied.Skipped));
        Assert.Equal(names, applied.MissingMods);

        var scope = Scope(game);
        var waiting = await Run(game, "launch", scope: scope);
        Assert.Equal(("missing", true, 2), (waiting.Status, waiting.Applied, waiting.Skipped));
        Assert.Equal(names, waiting.MissingMods);
        Assert.Single(Directory.GetFiles(folder));

        // A wrong answer ends the wait. The start needs a new one.
        Assert.Equal("stale", (await Run(game, "resume", waiting.Ticket, scope: scope)).Status);
        Assert.Equal("stale", (await Run(game, "launch", waiting.Ticket, scope: scope)).Status);
        waiting = await Run(game, "launch", scope: scope);
        Assert.Equal("started", (await Run(game, "launch", waiting.Ticket, scope: scope)).Status);
        Assert.True(File.Exists(Path.Combine(folder, "steam_appid.txt")));

        // A desktop that does not know the question starts at once, as before.
        Assert.Equal("started", (await Run(game, "launch", showMissing: false)).Status);
        Ended(folder);
    }

    private static void Ended(string folder) => Assert.True(System.Threading.SpinWait.SpinUntil(() =>
    {
        try { using var file = new FileStream(Path.Combine(folder, "game.exe"), FileMode.Open, FileAccess.ReadWrite, FileShare.None); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return false; }
        return true;
    }, 10000));

    [Fact]
    public async Task A_complete_collection_starts_without_a_question()
    {
        if (!OperatingSystem.IsWindows()) return;
        using var game = new SourceGame(this);
        MapLauncher(game);
        var local = game.Add(game.Local, "local", "Local");
        var folder = Executable(game);
        game.Collection(("irony-mod/local.json", local));
        await game.Healthy();

        var run = await Run(game, "launch");

        Assert.Equal(("started", 0, null), (run.Status, run.Skipped, run.MissingMods));
        Ended(folder);
    }
}
