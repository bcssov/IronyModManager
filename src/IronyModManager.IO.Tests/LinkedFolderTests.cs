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

    [Theory]
    [InlineData("mods/a/b/c/mod", false)]
    [InlineData("mods/a/b/c/mod/missing", false)]
    [InlineData("mods/a/b/c/mod/file.txt", false)]
    [InlineData("mods/a/b/c/mod/file.txt/child", true)]
    [InlineData("mods/file.txt/a/b", true)]
    public void A_source_needs_real_folders_above_it(string path, bool refused)
    {
        Directory.CreateDirectory(At("mods", "a", "b", "c", "mod"));
        File.WriteAllText(At("mods", "a", "b", "c", "mod", "file.txt"), "file");
        File.WriteAllText(At("mods", "file.txt"), "file");
        VerifySource(At(path.Split('/')), refused);
    }

    [Theory]
    [InlineData("", true)]
    [InlineData("a", true)]
    [InlineData("a/b/mod", true)]
    [InlineData("a/other", false)]
    public void A_marker_at_any_level_protects_everything_below_it(string marked, bool refused)
    {
        var mod = Directory.CreateDirectory(At("mods", "a", "b", "mod")).FullName;
        Directory.CreateDirectory(At("mods", "a", "other"));
        Link(At("link"), At("mods"));
        Link(At("direct"), mod);
        try
        {
            string[] names = [mod, At("mods", "a", "b", "mod", "missing"), At("link", "a", "b", "mod"), At("direct")];
            foreach (var name in names) VerifySource(name, false);
            File.WriteAllText(Path.Combine([root.FullName, "mods", .. marked.Split('/'), PatchCompatibility.EmbeddedFile]), "{}");
            foreach (var name in names) VerifySource(name, refused);
        }
        finally
        {
            Unlink(At("link"));
            Unlink(At("direct"));
        }
    }

    // The folder that holds the link is protected, the target is not.
    [Fact]
    public void A_link_inside_a_protected_folder_is_refused()
    {
        Directory.CreateDirectory(At("free", "mod"));
        Directory.CreateDirectory(At("patch", "a"));
        Link(At("patch", "a", "link"), At("free"));
        try
        {
            VerifySource(At("patch", "a", "link"), false);
            File.WriteAllText(At("patch", PatchCompatibility.EmbeddedFile), "{}");
            VerifySource(At("patch", "a", "link"), true);
            VerifySource(At("free", "mod"), false);
        }
        finally { Unlink(At("patch", "a", "link")); }
    }

    [Theory]
    [InlineData("folder")]
    [InlineData("file")]
    [InlineData("link")]
    public void Ownership_at_any_level_is_refused_without_its_lock(string kind)
    {
        var mod = Directory.CreateDirectory(At("data", "mod", "a", "b")).FullName;
        var control = At("data", "mod", PatchCompatibility.OwnershipDirectory);
        if (kind == "folder") Directory.CreateDirectory(control);
        else if (kind == "file") File.WriteAllText(control, "file");
        else Link(control, Directory.CreateDirectory(At("other")).FullName);
        try
        {
            VerifySource(mod, true);
            VerifySource(At("data", "mod"), true);
            VerifySource(At("data"), false);
        }
        finally
        {
            if (kind == "link") Unlink(control);
        }
    }

    [Fact]
    public void A_held_lock_allows_other_mods_and_still_protects_a_patch_and_a_migration()
    {
        Directory.CreateDirectory(At("real", "data", "mod", "a", "b"));
        Link(At("link"), At("real"));
        try
        {
            var guard = new PatchCompatibility();
            using (guard.Acquire(new PatchTarget(At("link", "data", "mod"), null, GameData: At("link", "data"))))
            {
                var control = At("real", "data", "mod", PatchCompatibility.OwnershipDirectory);
                foreach (var name in new[] { "real", "link" })
                {
                    guard.VerifyDescriptorSource(At(name, "data", "mod", "a", "b"));
                    var slot = Directory.CreateDirectory(Path.Combine(control, "a")).FullName;
                    Assert.Throws<PatchCompatibilityException>(() => guard.VerifyDescriptorSource(At(name, "data", "mod", "a", "b")));
                    guard.VerifyDescriptorSource(At(name, "data", "mod", "c"));
                    Directory.Delete(slot);
                    var pending = Path.Combine(control, PatchCompatibility.PendingFile);
                    File.WriteAllText(pending, "{}");
                    Assert.Throws<PatchCompatibilityException>(() => guard.VerifyDescriptorSource(At(name, "data", "mod", "c")));
                    File.Delete(pending);
                }
            }
        }
        finally { Unlink(At("link")); }
    }

    private static void VerifySource(string path, bool refused)
    {
        var error = Record.Exception(() => new PatchCompatibility().VerifyDescriptorSource(path));
        if (refused) Assert.IsType<PatchCompatibilityException>(error); else Assert.Null(error);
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

    // Windows follows this link, but .NET reports a wrong target. The folder behind it cannot be checked for markers.
    [Fact]
    public void A_source_below_a_link_that_cannot_be_resolved_is_refused()
    {
        if (!OperatingSystem.IsWindows()) return;
        Directory.CreateDirectory(At("real", "mod"));
        var drive = Path.GetPathRoot(root.FullName);
        var device = new StringBuilder(1024);
        Assert.NotEqual(0u, QueryDosDevice(drive.TrimEnd('\\'), device, 1024));
        Link(At("link"), $@"\\?\GLOBALROOT{device}\{Path.GetRelativePath(drive, At("real"))}");
        try
        {
            Assert.True(Directory.Exists(At("link", "mod")));
            VerifySource(At("link", "mod"), true);
        }
        finally { Unlink(At("link")); }
    }

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, EntryPoint = "QueryDosDeviceW")]
    private static extern uint QueryDosDevice(string name, StringBuilder target, uint length);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, EntryPoint = "GetVolumeNameForVolumeMountPointW")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetVolumeNameForVolumeMountPoint(string path, StringBuilder name, uint length);

    public void Dispose() => root.Delete(true);
}
