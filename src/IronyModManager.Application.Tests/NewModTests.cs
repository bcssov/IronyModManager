using System;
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

// As in v1, new mods are added before the list is shown: at the start, after a game change, with Refresh and after a
// change of the collection (#130). Check is what the desktop sends for the first three, Register for the last one.
public sealed partial class GameWorkspaceProfileTests
{
    private static async Task<WorkspaceSnapshot> Begin(SourceGame game, Action beginCommit = null, CancellationToken token = default)
    {
        var snapshot = await Check(game, beginCommit, token);
        Assert.True(snapshot.Discovery?.Authoritative, snapshot.LockReason + " " + snapshot.LockFolder);
        Assert.True(SpinWait.SpinUntil(() => game.Workspace.Inventory?.Progress.Finished == true, 10000));
        return snapshot;
    }

    private static Task<RegistrationReport> Register(SourceGame game, Action beginCommit = null, CancellationToken token = default) =>
        game.Workspace.RegisterAsync(new(game.Context.WorkspaceId, game.Context.Stamp, "test", game.Scan), null, beginCommit ?? (() => { }), token);

    private static void Never() => throw new InvalidOperationException("Nothing may be written.");

    private static string[] Names(SourceGame game, WorkspaceSnapshot snapshot) =>
        [.. game.Workspace.BrowseInstalled(new(snapshot.WorkspaceId, snapshot.Revision, "test", "", "name", false, 0, 80), default).Rows.Select(r => r.Name)];

    [Theory]
    [InlineData(ModDescriptorType.DescriptorMod)]
    [InlineData(ModDescriptorType.JsonMetadata)]
    public async Task A_mod_added_while_Irony_was_closed_is_in_the_first_list(ModDescriptorType type)
    {
        using var game = new SourceGame(this, type);
        AddUnregistered(game.Data, "old");
        Assert.Equal(["old"], Names(game, await Begin(game)));
        var json = type != ModDescriptorType.DescriptorMod;
        AddUnregistered(game.Data, "fresh");
        var before = Contents(profile.FullName).Where(x => x.StartsWith("data")).ToArray();
        game.Restart();

        var snapshot = await Begin(game);

        Assert.Equal((null, false, null), (snapshot.LockReason, snapshot.InstallRefused, snapshot.InstallNote));
        Assert.Equal((true, 2), (snapshot.Discovery.Authoritative, snapshot.Discovery.Total));
        Assert.Equal(["fresh", "old"], Names(game, snapshot));
        var after = Contents(profile.FullName).Where(x => x.StartsWith("data")).ToArray();
        Assert.Empty(before.Except(after));
        Assert.Equal(json ? [] : [Path.Combine("data", "mod", "fresh.mod")], after.Except(before).Select(x => x.Split('|')[0]));

        // Nothing is new now, so no file is even touched.
        var tree = game.Tree();
        for (var i = 0; i < 2; i++)
        {
            Assert.Equal(["fresh", "old"], Names(game, await Begin(game, json ? null : Never)));
            Assert.Equal(tree, game.Tree());
        }
    }

    [Fact]
    public async Task A_mod_updated_by_Steam_gets_its_new_descriptor()
    {
        using var game = new SourceGame(this, ModDescriptorType.DescriptorMod);
        Copy(game.Workshop, "123", name: "Steam");
        await Begin(game);
        var file = Path.Combine(game.Local, "ugc_123.mod");
        Assert.Contains("version=\"1\"", File.ReadAllText(file));
        Copy(game.Workshop, "123", "2", "Steam");
        game.Restart();

        var snapshot = await Begin(game);

        Assert.Contains("version=\"2\"", File.ReadAllText(file));
        Assert.Equal("2", game.Workspace.BrowseInstalled(new(snapshot.WorkspaceId, snapshot.Revision, "test", "", "name", false, 0, 80), default).Rows.Single().Version);
    }

    // Nothing new also means no folder or lock file of the guard.
    [Fact]
    public async Task The_first_start_without_new_mods_writes_nothing()
    {
        using var game = new SourceGame(this, ModDescriptorType.DescriptorMod);
        var before = Directory.GetFileSystemEntries(profile.FullName, PatchCompatibility.OwnershipDirectory, SearchOption.AllDirectories);
        await Begin(game, Never);
        Assert.Equal(before, Directory.GetFileSystemEntries(profile.FullName, PatchCompatibility.OwnershipDirectory, SearchOption.AllDirectories));
        Assert.Empty(Directory.GetFileSystemEntries(game.Local));
        AddUnregistered(game.Data, "fresh");
        Assert.Equal(["fresh"], Names(game, await Begin(game)));
    }

    // The mods are added, but the list could not be read again. The desktop learns that and refreshes.
    [Theory]
    [InlineData(ModDescriptorType.DescriptorMod)]
    [InlineData(ModDescriptorType.JsonMetadata)]
    public async Task A_failed_read_after_the_installation_asks_for_another_one(ModDescriptorType type)
    {
        using var game = new SourceGame(this, type);
        await Begin(game);
        await game.Healthy();
        AddUnregistered(game.Data, "fresh");
        void Fail() => throw new IOException("fixture");
        game.Workspace.InventoryChanged += Fail;
        try { Assert.Equal(new RegistrationReport("recovery"), await Register(game)); }
        finally { game.Workspace.InventoryChanged -= Fail; }
        Assert.Equal(["fresh"], Names(game, await Begin(game)));
    }

    // Looking at a game, a recheck and a locked game only read.
    [Theory]
    [InlineData("look")]
    [InlineData("recheck")]
    [InlineData("locked")]
    [InlineData("workshop")]
    public async Task Nothing_is_written_without_a_safe_command_for_the_active_game(string mode)
    {
        using var game = new SourceGame(this, ModDescriptorType.DescriptorMod);
        Copy(game.Workshop, "123");
        await Begin(game);
        await game.Healthy();
        AddUnregistered(game.Data, "fresh");
        var safety = game.Get<IGameStateSafetyService>();
        if (mode == "locked") Assert.True(safety.Lock(game.Game, GameStateLockReason.DiscoveryUnavailable, "fixture"));
        if (mode == "workshop") Directory.Move(game.Workshop, game.Workshop + "-gone");
        var files = Contents(game.Data);

        var snapshot = mode is "look" or "recheck" ? await game.Workspace.InspectAsync("test", true, null, default, mode == "recheck") : await Check(game, Never);

        Assert.Equal(mode is "locked" or "workshop", snapshot.LockReason != null);
        Assert.Equal((false, null), (snapshot.InstallRefused, snapshot.InstallNote));
        Assert.Equal(files, Contents(game.Data));
        if (mode == "workshop") Directory.Move(game.Workshop + "-gone", game.Workshop);
    }

    // The unreachable Workshop is found only by the check itself, and it locks the game as every other scan does.
    [Fact]
    public async Task A_workshop_lost_before_a_change_of_the_collection_locks_and_writes_nothing()
    {
        using var game = new SourceGame(this, ModDescriptorType.DescriptorMod);
        Copy(game.Workshop, "123");
        await Begin(game);
        await game.Healthy();
        AddUnregistered(game.Data, "fresh");
        Directory.Move(game.Workshop, game.Workshop + "-gone");

        var report = await Register(game, Never);

        Assert.Equal(("changed", null), (report.Status, report.Note));
        Assert.True(game.Get<IGameStateSafetyService>().IsLocked(game.Game));
        Assert.False(File.Exists(Path.Combine(game.Local, "fresh.mod")));
        Assert.Equal("stale", (await Register(game, Never)).Status);
        Directory.Move(game.Workshop + "-gone", game.Workshop);
    }

    // The start goes on without a lock. The user learns the names and the cause.
    [Theory]
    [InlineData("guard")]
    [InlineData("folder")]
    public async Task Without_write_permission_the_start_goes_on_and_names_the_mods(string where)
    {
        if (!OperatingSystem.IsWindows()) return;
        using var game = new SourceGame(this, ModDescriptorType.DescriptorMod);
        AddUnregistered(game.Data, "old");
        await Begin(game);
        AddUnregistered(game.Data, "one");
        AddUnregistered(game.Data, "two");
        var guard = Path.Combine(game.Local, PatchCompatibility.OwnershipDirectory, "guard.lock");
        WorkspaceSnapshot snapshot;
        using (where == "guard" ? Break(guard, "in-use") : DenyNewFiles(game.Local)) snapshot = await Begin(game);

        Assert.Equal((null, true), (snapshot.LockReason, snapshot.InstallRefused));
        Assert.True(snapshot.InstallNote.Skipped != null, snapshot.InstallNote.ToString());
        Assert.Equal(["old"], Names(game, snapshot));
        Assert.Equal([("one", "access"), ("two", "access")], snapshot.InstallNote.Skipped.Select(s => (s.Name, s.Reason)).Order());
        Assert.Equal(2, snapshot.InstallNote.SkippedCount);

        // The next check adds them.
        snapshot = await Begin(game);
        Assert.Equal((false, null), (snapshot.InstallRefused, snapshot.InstallNote));
        Assert.Equal(["old", "one", "two"], Names(game, snapshot));
    }

    private static IDisposable DenyNewFiles(string folder)
    {
        var rule = new System.Security.AccessControl.FileSystemAccessRule(Environment.UserName,
            System.Security.AccessControl.FileSystemRights.CreateFiles, System.Security.AccessControl.AccessControlType.Deny);
        void Change(Action<System.Security.AccessControl.DirectorySecurity> change)
        {
            var info = new DirectoryInfo(folder);
            var security = info.GetAccessControl();
            change(security);
            info.SetAccessControl(security);
        }
        Change(s => s.AddAccessRule(rule));
        return new Undo(() => Change(s => s.RemoveAccessRule(rule)));
    }

    [Theory]
    [InlineData("archive")]
    [InlineData("busy")]
    [InlineData("occupied")]
    [InlineData("patch")]
    public async Task One_bad_mod_is_named_and_the_others_are_added(string problem)
    {
        using var game = new SourceGame(this, ModDescriptorType.DescriptorMod);
        await Begin(game);
        AddUnregistered(game.Data, "first");
        AddUnregistered(game.Data, "last");
        var archive = Path.Combine(game.Local, "bad.zip");
        if (problem == "archive") File.WriteAllText(archive, "this is no archive");
        // Another program, for example Steam, still writes it.
        else if (problem == "busy")
        {
            if (!OperatingSystem.IsWindows()) return;
            using var file = System.IO.Compression.ZipFile.Open(archive, System.IO.Compression.ZipArchiveMode.Create);
            using var writer = new StreamWriter(file.CreateEntry("descriptor.mod").Open());
            writer.Write("name=\"bad\"\n");
        }
        else AddUnregistered(game.Data, "bad");
        if (problem == "occupied") Directory.CreateDirectory(Path.Combine(game.Local, "bad.mod"));
        if (problem == "patch") File.WriteAllText(Path.Combine(game.Local, "bad.mod"), "name=\"IronyModManager_Order\"\npath=\"mod/IronyModManager_Order\"\n");
        WorkspaceSnapshot snapshot;
        RegistrationReport again;
        using (problem == "busy" ? Break(archive, "in-use") : null)
        {
            snapshot = await Begin(game);
            await game.Healthy();
            // Like v1, a later check says it again while the problem is there.
            again = await Register(game, Never);
        }

        Assert.Null(snapshot.LockReason);
        Assert.False(snapshot.InstallRefused);
        // The next check adds the mod as soon as its cause is gone.
        Assert.Equal(problem == "busy" ? ["bad", "first", "last"] : ["first", "last"], Names(game, await Begin(game)));
        if (problem == "busy") File.SetAttributes(Path.Combine(game.Local, "bad.mod"), FileAttributes.Normal);
        Assert.Equal("unchanged", again.Status);
        foreach (var note in new[] { snapshot.InstallNote, again.Note })
        {
            if (problem is "archive" or "busy")
            {
                Assert.Equal((archive, 1), (Assert.Single(note.Invalid), note.InvalidCount));
                Assert.Null(note.Skipped);
            }
            else
            {
                Assert.Equal("bad", Assert.Single(note.Skipped).Name);
                if (problem == "patch") Assert.Equal("protected", note.Skipped[0].Reason);
                Assert.Null(note.Invalid);
            }
        }
    }

    // A copy that cannot be read for a moment, for example during a Steam update, stays the one in use.
    [Fact]
    public async Task An_unreadable_copy_in_use_is_not_exchanged_for_another_one()
    {
        using var game = new SourceGame(this, ModDescriptorType.DescriptorMod);
        var used = Path.Combine(game.Local, "same.zip");
        void Pack()
        {
            using var file = System.IO.Compression.ZipFile.Open(used, System.IO.Compression.ZipArchiveMode.Create);
            using var writer = new StreamWriter(file.CreateEntry("descriptor.mod").Open());
            writer.Write("name=\"same\"\nversion=\"1\"\n");
        }
        Pack();
        await Begin(game);
        Copy(game.Custom, "same", "2");
        var descriptor = Registered(game, "same");
        File.WriteAllText(used, "still downloading");

        var snapshot = await Begin(game);

        Assert.Equal(used, Assert.Single(snapshot.InstallNote.Invalid));
        Assert.Equal(descriptor, Registered(game, "same"));
        File.Delete(used);
        Pack();
        Assert.Null((await Begin(game)).InstallNote);
        Assert.Equal(descriptor, Registered(game, "same"));
        File.SetAttributes(Path.Combine(game.Local, "same.mod"), FileAttributes.Normal);
    }

    // One copy is used. The start reports the others only when it added something.
    [Fact]
    public async Task Two_folders_for_one_descriptor_are_reported_once()
    {
        using var game = new SourceGame(this, ModDescriptorType.DescriptorMod);
        await Begin(game);
        var used = Copy(game.Local, "same");
        Copy(game.Custom, "same", "2");
        Copy(game.Local, "alone");

        var snapshot = await Begin(game);

        Assert.Equal((used, 1), (Assert.Single(snapshot.InstallNote.Duplicates).Used, snapshot.InstallNote.DuplicateCount));
        Assert.Equal(["alone", "same"], Names(game, snapshot));
        Assert.Null((await Begin(game, Never)).InstallNote);
        await game.Healthy();
        Assert.Null((await Register(game, Never)).Note);
        // The command of the user still names them.
        Assert.Single((await Reload(game)).Note.Duplicates);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task A_cancelled_start_writes_nothing_and_the_next_one_adds_the_mods(bool before)
    {
        using var game = new SourceGame(this, ModDescriptorType.DescriptorMod);
        await Begin(game);
        AddUnregistered(game.Data, "one");
        AddUnregistered(game.Data, "two");
        var files = Contents(game.Data);
        using var stop = new CancellationTokenSource();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => Check(game, () =>
        {
            stop.Cancel();
            if (before) stop.Token.ThrowIfCancellationRequested();
        }, stop.Token));

        Assert.Equal(files, Contents(game.Data));
        Assert.False(game.Get<IGameStateSafetyService>().IsLocked(game.Game));
        Assert.Equal(["one", "two"], Names(game, await Begin(game)));
    }

    // The members keep their places, Undo still works and nothing is saved on the way.
    [Theory]
    [InlineData(ModDescriptorType.DescriptorMod)]
    [InlineData(ModDescriptorType.JsonMetadata)]
    public async Task A_change_of_the_collection_adds_new_mods_and_keeps_the_edits(ModDescriptorType type)
    {
        using var moved = new MovedGame(this, type);
        var game = moved.Game;
        var json = type != ModDescriptorType.DescriptorMod;
        // The folder of one member is gone together with its registration.
        var away = Path.Combine(profile.FullName, "away");
        Directory.Move(Path.Combine(game.Local, "abs"), away);
        if (!json) File.Delete(Path.Combine(game.Local, "abs.mod"));
        game.Workspace.WorkingStatus(profile.FullName, false);
        await Begin(game);
        await game.Healthy();
        Assert.Equal(["rel:available", "abs:missing"], game.Members());
        Assert.Equal("changed", EditMembers(game, "remove", 1));
        var tree = game.Tree();
        var scan = game.Scan;
        Assert.Equal(new RegistrationReport("unchanged"), await Register(game, Never));
        Assert.Equal(tree, game.Tree());
        Assert.Equal((scan, scan), (game.Workspace.Inventory.Scan, game.Page().Scan));

        Directory.Move(away, Path.Combine(game.Local, "abs"));
        var report = await Register(game);

        Assert.Equal(("changed", null), (report.Status, report.Note));
        game.Adopt();
        Assert.Equal(["abs", "rel"], game.Installed().Select(r => r.Name));
        Assert.Equal(json, !File.Exists(Path.Combine(game.Local, "abs.mod")));
        Assert.Equal(["abs:available"], game.Members());
        Assert.True(game.Page().CanUndo);
        Assert.Equal("changed", EditMembers(game, "undo"));
        Assert.Equal(["rel:available", "abs:available"], game.Members());
        Assert.Equal("stale", (await game.Workspace.RegisterAsync(new(game.Context.WorkspaceId, game.Context.Stamp, "test", scan), null, Never, default)).Status);
    }
}
