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

// A custom mod folder that can only be read (#131).
public sealed partial class GameWorkspaceProfileTests
{
    // Irony only reads a custom folder here, so it needs no permission to write into it (#131).
    [Theory]
    [InlineData(ModDescriptorType.DescriptorMod)]
    [InlineData(ModDescriptorType.JsonMetadata)]
    public async Task New_mods_of_a_custom_folder_that_can_only_be_read_are_added(ModDescriptorType type)
    {
        if (!OperatingSystem.IsWindows()) return;
        using var game = new SourceGame(this, type);
        if (type == ModDescriptorType.JsonMetadata) game.Add(game.Custom, "own", "own");
        else File.WriteAllText(Path.Combine(Directory.CreateDirectory(Path.Combine(game.Custom, "own")).FullName, "descriptor.mod"), "name=\"own\"\n");
        AddUnregistered(game.Data, "one");
        MapLauncher(game);
        game.Collection();
        using (ReadOnly(game.Custom))
        {
            var snapshot = await Begin(game);
            Assert.Equal((null, false, null), (snapshot.LockReason, snapshot.InstallRefused, snapshot.InstallNote));
            Assert.Equal(["one", "own"], Names(game, snapshot));
            // No trace of an attempt. Without a patch in it, the folder does not stop Apply either.
            await ApplyOrder(game);
            Assert.Empty(Directory.GetDirectories(game.Custom, ".*"));
        }
        Assert.Null((await game.Read()).LockReason);
    }

    // A patch that is switched off is only taken out of the game data. Nothing is written into its own folder.
    [Fact]
    public async Task A_patch_in_a_folder_that_can_only_be_read_can_be_switched_off()
    {
        if (!OperatingSystem.IsWindows()) return;
        using var game = new SourceGame(this, ModDescriptorType.DescriptorMod);
        AddUnregistered(game.Data, "one");
        MapLauncher(game);
        game.Collection();
        var row = game.Storage.GetModCollections().Single();
        var patch = Directory.CreateDirectory(Path.Combine(game.Custom, row.PatchDirectoryName)).FullName;
        OwnFixture(row, game.Data, game.Custom, patch, Guid.NewGuid());
        File.WriteAllText(Path.Combine(Directory.CreateDirectory(Path.Combine(patch, "common")).FullName, "fix.txt"), "fix");
        row.PatchModEnabled = false;
        Assert.True(game.Storage.SetModCollections([row]));
        game.Restart();
        var entry = Path.Combine(game.Local, row.PatchDirectoryName + ".mod");
        File.WriteAllText(entry, $"name=\"{row.PatchDirectoryName}\"\npath=\"{patch.Replace('\\', '/')}\"\n");
        var before = Contents(game.Custom);
        using (ReadOnly(game.Custom))
        {
            await Begin(game);
            await ApplyOrder(game);
        }
        Assert.False(File.Exists(entry));
        Assert.Equal(before, Contents(game.Custom));
        Assert.Null((await game.Read()).LockReason);
    }

    [Fact]
    public void A_folder_held_without_a_lock_never_allows_a_write()
    {
        if (!OperatingSystem.IsWindows()) return;
        var data = Directory.CreateDirectory(Path.Combine(profile.FullName, "guarded")).FullName;
        var custom = Directory.CreateDirectory(Path.Combine(profile.FullName, "shared")).FullName;
        var guard = new PatchCompatibility();
        PatchTarget Target(bool reading) => new(custom, null, GameData: data, ReadOnly: reading);
        using (ReadOnly(custom))
        {
            Assert.True(Assert.Throws<PatchCompatibilityException>(() => guard.Acquire(Target(false))).IsWriteRefused());
            Assert.Throws<PatchCompatibilityException>(() => guard.Acquire(Target(true), Target(false)));
            using var reading = guard.Acquire(Target(true));
            using (guard.Acquire(Target(true))) { }
            Assert.True(Assert.Throws<PatchCompatibilityException>(() => guard.Acquire(Target(false))).IsWriteRefused());
        }
        // A folder that can be written is locked as before, also for reading.
        using var held = guard.Acquire(Target(true));
        Assert.True(File.Exists(Path.Combine(custom, PatchCompatibility.OwnershipDirectory, PatchCompatibility.LockFile)));
        using (guard.Acquire(Target(false))) { }
    }

    [Fact]
    public void Only_failures_of_the_system_count_as_a_refused_write()
    {
        Assert.False(new IOException("Changed.").IsFileFailure());
        Assert.False(PatchCompatibilityException.Protected().IsFileFailure());
        Assert.False(new LauncherDatabaseException(new UnauthorizedAccessException()).IsFileFailure());
        Assert.False(new InvalidDataException().IsFileFailure());
        Assert.True(new UnauthorizedAccessException().IsFileFailure());
        Assert.True(new AggregateException(new UnauthorizedAccessException()).IsFileFailure());
        Assert.True(new PatchCompatibilityException(new UnauthorizedAccessException()).IsFileFailure());
        if (!OperatingSystem.IsWindows()) return;
        var used = new IOException("Used.", unchecked((int)0x80070020));
        Assert.True(used.IsFileFailure());
        Assert.False(used.IsWriteRefused());
        Assert.False(new PatchCompatibilityException(used).IsFileFailure());
    }

    private static IDisposable ReadOnly(string folder)
    {
        var rule = new System.Security.AccessControl.FileSystemAccessRule(Environment.UserName,
            System.Security.AccessControl.FileSystemRights.Write | System.Security.AccessControl.FileSystemRights.DeleteSubdirectoriesAndFiles,
            System.Security.AccessControl.InheritanceFlags.ContainerInherit | System.Security.AccessControl.InheritanceFlags.ObjectInherit,
            System.Security.AccessControl.PropagationFlags.None, System.Security.AccessControl.AccessControlType.Deny);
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
}
