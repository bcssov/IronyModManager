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

// Apply and the DLC manager lock the game for the same failures as v1.
public sealed partial class GameWorkspaceProfileTests
{
    private Task<GameRun> Apply(SourceGame game) =>
        game.Workspace.RunAsync(Scope(game), null, profile.FullName, "apply", null, () => { }, _ => { }, default);

    private static string Launcher(ModDescriptorType type) => type switch
    {
        ModDescriptorType.DescriptorMod => "dlc_load.json",
        ModDescriptorType.JsonMetadata => "content_load.json",
        _ => "playsets.json"
    };

    [Theory]
    [InlineData(ModDescriptorType.DescriptorMod)]
    [InlineData(ModDescriptorType.JsonMetadata)]
    [InlineData(ModDescriptorType.JsonMetadataV2)]
    public async Task A_refused_write_in_apply_locks_the_game(ModDescriptorType type)
    {
        if (!OperatingSystem.IsWindows()) return;
        using var game = new SourceGame(this, type);
        AddUnregistered(game.Data, "one");
        MapLauncher(game);
        game.Collection();
        await Begin(game);
        await game.Healthy();
        var before = Contents(game.Data);
        using (DenyNewFiles(game.Data))
        {
            var run = await Apply(game);
            Assert.True(run.Locked && run.Refresh, run.Status);
            Assert.NotEqual("applied", run.Status);
        }

        Assert.Equal(before, Contents(game.Data));
        var snapshot = await game.Read();
        Assert.Equal((nameof(GameStateLockReason.WriteAccessFailure), game.Data), (snapshot.LockReason, snapshot.LockFolder));
        Assert.Equal("stale", (await Apply(game)).Status);
        // As after every other lock, a restart that can write is free again.
        game.Restart();
        Assert.Null((await game.Read()).LockReason);
    }

    // V1 waits 2.5 seconds for a program that holds a file, then it locks the game.
    [Theory]
    [InlineData(ModDescriptorType.DescriptorMod, true)]
    [InlineData(ModDescriptorType.JsonMetadata, true)]
    [InlineData(ModDescriptorType.JsonMetadataV2, true)]
    [InlineData(ModDescriptorType.JsonMetadata, false)]
    public async Task A_launcher_file_that_stays_in_use_locks_and_a_short_use_does_not(ModDescriptorType type, bool stays)
    {
        if (!OperatingSystem.IsWindows()) return;
        using var game = new SourceGame(this, type);
        AddUnregistered(game.Data, "one");
        MapLauncher(game);
        game.Collection();
        await Begin(game);
        await ApplyOrder(game);
        var file = Path.Combine(game.Data, Launcher(type));
        var before = File.ReadAllBytes(file);

        var held = new FileStream(file, FileMode.Open, FileAccess.ReadWrite, FileShare.None);
        var release = stays ? Task.CompletedTask : Task.Run(async () =>
        {
            await Task.Delay(600);
            held.Dispose();
        });
        var run = await Apply(game);
        await release;
        held.Dispose();

        Assert.Equal((stays ? "failed" : "applied", stays), (run.Status, run.Locked));
        Assert.Equal(stays ? nameof(GameStateLockReason.WriteAccessFailure) : null, (await game.Read()).LockReason);
        Assert.Equal(before, File.ReadAllBytes(file));
    }

    // V1 waits for the files of the patch in the same way (ModWriter.WriteDescriptorAsync).
    [Theory]
    [InlineData(false, false)]
    [InlineData(false, true)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public async Task A_patch_file_that_stays_in_use_locks_and_a_short_use_does_not(bool inside, bool stays)
    {
        if (!OperatingSystem.IsWindows()) return;
        using var moved = new MovedGame(this);
        var game = moved.Game;
        var row = moved.Order;
        row.PatchModEnabled = true;
        Assert.True(game.Storage.SetModCollections([row]));
        game.Restart();
        await ApplyOrder(game);
        var file = inside ? Path.Combine(moved.Patch, "descriptor.mod") : Path.Combine(game.Local, row.PatchDirectoryName + ".mod");
        File.SetAttributes(file, FileAttributes.Normal);
        File.AppendAllText(file, "\n");
        await game.Healthy();
        var before = File.ReadAllBytes(file);

        FileStream held = null;
        void Hold()
        {
            held = new FileStream(file, FileMode.Open, FileAccess.ReadWrite, FileShare.None);
            if (!stays) _ = Task.Run(async () => { await Task.Delay(600); held.Dispose(); });
        }
        // A registration that is in use before Apply counts as a changed list. Here it is taken when the write begins.
        if (inside) Hold();
        GameRun run;
        try
        {
            run = await game.Workspace.RunAsync(Scope(game), null, profile.FullName, "apply", null,
                () => { if (!inside) Hold(); }, _ => { }, default);
        }
        finally { held?.Dispose(); }

        Assert.Equal((stays ? "failed" : "applied", stays), (run.Status, run.Locked));
        Assert.Equal(stays, before.SequenceEqual(File.ReadAllBytes(file)));
        Assert.Equal(stays ? nameof(GameStateLockReason.WriteAccessFailure) : null, (await game.Read()).LockReason);
    }

    [Theory]
    [InlineData(FileShare.None)]
    [InlineData(FileShare.Read)]
    public async Task A_launcher_database_in_use_does_not_lock(FileShare share)
    {
        if (!OperatingSystem.IsWindows()) return;
        using var game = new SourceGame(this);
        var local = game.Add(game.Local, "local", "Local");
        MapLauncher(game);
        game.Collection();
        await Begin(game);
        await ApplyOrder(game);
        game.Collection(("irony-mod/local.json", local));
        await game.Healthy();
        using (new FileStream(Path.Combine(game.Data, "launcher-v2.sqlite"), FileMode.Open, FileAccess.Read, share))
        {
            var run = await Apply(game);
            // The second case is found only when the file is replaced.
            Assert.Equal(("failed", false), (run.Status, run.Locked));
        }
        Assert.Null((await game.Read()).LockReason);
        await ApplyOrder(game);
    }

    [Theory]
    [InlineData("denied")]
    [InlineData("held")]
    [InlineData("short")]
    public async Task A_refused_write_of_the_DLC_list_locks_the_game(string problem)
    {
        if (!OperatingSystem.IsWindows()) return;
        using var game = new SourceGame(this);
        AddDlc(game);
        game.Collection();
        await game.Healthy();
        await ApplyOrder(game);
        var file = Path.Combine(game.Data, "content_load.json");
        var before = File.ReadAllBytes(file);
        DlcResult Dlc(Guid? ticket = null, bool[] enabled = null, Action commit = null) => game.Workspace.Dlc(
            new(game.Context.WorkspaceId, "test", game.Scan, ticket, enabled), null, profile.FullName, commit ?? (() => { }), default);
        var review = Dlc();
        Assert.Equal("ready", review.Status);

        // The file is free while the dialog is read and taken when the new list is written.
        FileStream held = null;
        var denied = problem == "denied" ? DenyNewFiles(game.Data) : null;
        DlcResult result;
        try
        {
            result = Dlc(review.Ticket, [false], () =>
            {
                if (problem == "denied") return;
                held = new FileStream(file, FileMode.Open, FileAccess.ReadWrite, FileShare.None);
                if (problem == "short") _ = Task.Run(async () => { await Task.Delay(600); held.Dispose(); });
            });
        }
        finally
        {
            held?.Dispose();
            denied?.Dispose();
        }

        var locks = problem != "short";
        Assert.Equal((locks ? "unconfirmed" : "saved", locks), (result.Status, result.Locked));
        Assert.Equal(locks, before.SequenceEqual(File.ReadAllBytes(file)));
        Assert.Equal(locks ? nameof(GameStateLockReason.WriteAccessFailure) : null, (await game.Read()).LockReason);
        Assert.Empty(Directory.GetDirectories(game.Data, ".irony-dlc-*"));
        if (locks) Assert.Equal("stale", Dlc().Status);
    }
}
