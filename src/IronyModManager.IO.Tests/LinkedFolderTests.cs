using System;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using IronyModManager.IO.Common;
using IronyModManager.Shared;
using Xunit;

namespace IronyModManager.IO.Tests;

public sealed class LinkedFolderTests : IDisposable
{
    private readonly DirectoryInfo root = Directory.CreateTempSubdirectory("irony-links-");

    private string At(params string[] parts) => Path.Combine([root.FullName, .. parts]);

    private static void Link(string path, string target)
    {
        if (!OperatingSystem.IsWindows())
        {
            Directory.CreateSymbolicLink(path, target);
            return;
        }
        using var link = Process.Start(new ProcessStartInfo("cmd.exe", $"/c mklink /J \"{path}\" \"{target}\"")
            { CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = true });
        link.WaitForExit();
        Assert.Equal(0, link.ExitCode);
    }

    private static void Unlink(string path)
    {
        if (OperatingSystem.IsWindows()) Directory.Delete(path); else File.Delete(path);
    }

    // The fake stands for cloud storage: the reparse attribute is there, a link target is not.
    [Theory]
    [InlineData(FileAttributes.Directory | FileAttributes.ReparsePoint)]
    [InlineData(FileAttributes.Archive | FileAttributes.ReparsePoint)]
    [InlineData(FileAttributes.Archive)]
    public void An_entry_without_a_link_target_is_ordinary(FileAttributes attributes) =>
        Assert.False(PatchCompatibility.IsLink(attributes, null));

    [Theory]
    [InlineData(0xA000000Cu, true)]
    [InlineData(0xA0000003u, true)]
    [InlineData(0x9000001Au, false)]
    [InlineData(0x9000701Au, false)]
    [InlineData(0x80000013u, false)]
    public void Only_symbolic_links_and_junctions_are_links(uint tag, bool link) =>
        Assert.Equal(link, PatchCompatibility.IsLinkTag(tag));

    [Fact]
    public void Every_name_of_a_folder_leads_to_one_location()
    {
        var real = Directory.CreateDirectory(At("real", "mods")).FullName;
        Link(At("parent"), At("real"));
        Link(At("second"), At("parent", "mods"));
        try
        {
            Assert.Equal(real, PatchCompatibility.Physical(At("second")));
            Assert.Equal(real, PatchCompatibility.Physical(At("parent", "mods") + Path.DirectorySeparatorChar));
            Assert.Equal(Path.Combine(real, "new", "leaf"), PatchCompatibility.Physical(At("second", "new", "leaf")));
            Assert.Equal(PatchCompatibility.DirectoryId(real), PatchCompatibility.RootId(At("second")));
            // The strict identity follows parents and still refuses the folder itself.
            Assert.Equal(PatchCompatibility.DirectoryId(real), PatchCompatibility.DirectoryId(At("parent", "mods")));
            Assert.Throws<PatchCompatibilityException>(() => PatchCompatibility.DirectoryId(At("second")));
        }
        finally
        {
            Unlink(At("second"));
            Unlink(At("parent"));
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void A_link_without_a_target_or_onto_itself_is_refused(bool loop)
    {
        Directory.CreateDirectory(At("target"));
        Link(At("link"), At("target"));
        Directory.Delete(At("target"));
        if (loop) Link(At("target"), At("link"));
        try { Assert.ThrowsAny<Exception>(() => PatchCompatibility.RootId(At("link"))); }
        finally
        {
            Unlink(At("link"));
            if (loop) Unlink(At("target"));
        }
    }

    [Fact]
    public void A_loop_of_three_links_is_refused()
    {
        string[] names = ["a", "b", "c"];
        foreach (var name in names) Directory.CreateDirectory(At(name));
        for (var i = 0; i < 3; i++)
        {
            Directory.Delete(At(names[i]));
            Link(At(names[i]), At(names[(i + 1) % 3]));
        }
        try
        {
            Assert.ThrowsAny<Exception>(() => PatchCompatibility.RootId(At("a", "mod")));
            Assert.Throws<PatchCompatibilityException>(() => new PatchCompatibility().Acquire(new PatchTarget(At("a", "mod"), null, GameData: At("a"))));
        }
        finally
        {
            foreach (var name in names) Unlink(At(name));
        }
    }

    [Fact]
    public void A_lock_is_taken_at_the_real_location()
    {
        Directory.CreateDirectory(At("real", "data", "mod"));
        Link(At("link"), At("real"));
        var control = At("real", "data", PatchCompatibility.GameDirectory);
        try
        {
            var target = new PatchTarget(At("link", "data", "mod"), null, GameData: At("link", "data"));
            using (new PatchCompatibility().Acquire(target))
            {
                Assert.True(Directory.Exists(control));
                Assert.True(Directory.Exists(At("real", "data", "mod", PatchCompatibility.OwnershipDirectory)));
            }

            // A link in place of the control folder itself stays refused.
            Directory.Delete(control, true);
            Directory.CreateDirectory(At("other"));
            Link(control, At("other"));
            try { Assert.Throws<PatchCompatibilityException>(() => new PatchCompatibility().Acquire(target)); }
            finally { Unlink(control); }
            Assert.Empty(Directory.EnumerateFileSystemEntries(At("other")));
        }
        finally { Unlink(At("link")); }
    }

    // A disk mounted into a folder is a junction to the name of its volume.
    [Fact]
    public void A_mounted_volume_is_read()
    {
        if (!OperatingSystem.IsWindows()) return;
        var drive = Path.GetPathRoot(root.FullName);
        var name = new StringBuilder(64);
        Assert.True(GetVolumeNameForVolumeMountPoint(drive, name, 64));
        Link(At("disk"), name.ToString());
        try
        {
            var inside = At("disk", Path.GetRelativePath(drive, Directory.CreateDirectory(At("mods")).FullName));
            Assert.Equal(PatchCompatibility.DirectoryId(At("mods")), PatchCompatibility.RootId(inside));
        }
        finally { Unlink(At("disk")); }
    }

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, EntryPoint = "GetVolumeNameForVolumeMountPointW")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetVolumeNameForVolumeMountPoint(string path, StringBuilder name, uint length);

    public void Dispose() => root.Delete(true);
}
