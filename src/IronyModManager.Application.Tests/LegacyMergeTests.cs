using System;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using IronyModManager.IO.Common;
using IronyModManager.Models.Common;
using IronyModManager.Services.Common;
using IronyModManager.Shared;
using Xunit;

namespace IronyModManager.Application.Tests;

// V1 stores only the folder name of a merged mod. The folder and its descriptor are checked before anything is deleted.
public sealed partial class GameWorkspaceProfileTests
{
    private static string AddMod(SourceGame game, string root, string leaf, string target = null)
    {
        var folder = Path.Combine(root, leaf);
        Directory.CreateDirectory(Path.Combine(folder, "common"));
        File.WriteAllText(Path.Combine(folder, "common", "content.txt"), leaf);
        File.WriteAllText(Path.Combine(folder, "descriptor.mod"), $"name=\"{leaf}\"\n");
        File.WriteAllText(Path.Combine(game.Local, leaf + ".mod"), $"name=\"{leaf}\"\npath=\"{(target ?? folder).Replace('\\', '/')}\"\n");
        return folder;
    }

    private static IModCollection LegacyRow(SourceGame game, string name, string merged, bool selected)
    {
        var row = game.Get<IModCollection>();
        row.Game = "Fixture";
        row.Name = name;
        row.IsSelected = selected;
        row.Mods = ["mod/Plain.mod"];
        row.ModNames = ["Plain"];
        row.ModPaths = [""];
        row.MergedFolderName = merged;
        return row;
    }

    // "Merged" is the mod that v1 merged. "Merged Two" begins with the same text and is another mod.
    private async Task<SourceGame> Legacy(string merged = "Merged", bool custom = false, params IModCollection[] more)
    {
        var game = new SourceGame(this, ModDescriptorType.DescriptorMod);
        AddMod(game, game.Local, "Plain");
        AddMod(game, custom ? game.Custom : game.Local, "Merged");
        AddMod(game, custom ? game.Custom : game.Local, "Merged Two");
        Assert.True(game.Storage.SetModCollections([LegacyRow(game, "Order", merged, true), LegacyRow(game, "Other", null, false), .. more]));
        game.Restart();
        await game.Healthy();
        return game;
    }

    private string DeleteCollection(SourceGame game)
    {
        var page = game.Page();
        return game.Workspace.EditCollection(new(Guid.NewGuid(), page.WorkspaceId, page.Stamp, "test", page.Revision, page.Active.Id, page.Active.Id,
            "delete", null, null), null, profile.FullName, () => { }, default).Status;
    }

    private async Task Refused(SourceGame game, string reason, string detail = null)
    {
        var before = Contents(game.Data).Concat(Contents(game.Custom)).ToArray();
        var review = ReviewLegacy(game);
        Assert.Equal((reason, detail), review);
        Assert.Equal(before, Contents(game.Data).Concat(Contents(game.Custom)).ToArray());
        Assert.Contains(game.Storage.GetModCollections(), c => c.Name == "Order");
        // The user can still agree to delete the collection alone.
        await game.Healthy();
        Assert.Equal("changed", DeleteCollection(game));
        Assert.DoesNotContain(game.Storage.GetModCollections(), c => c.Name == "Order");
        Assert.Equal(before, Contents(game.Data).Concat(Contents(game.Custom)).ToArray());
    }

    private (string, string) ReviewLegacy(SourceGame game)
    {
        var error = Record.Exception(() => ReviewMerge(game, "purgeMerge"));
        Assert.NotNull(error);
        return error.Cause();
    }

    private static void Protect(string folder)
    {
        foreach (var path in new[] { Path.Combine(folder, "common", "content.txt"), Path.Combine(folder, "common"), folder })
            File.SetAttributes(path, File.GetAttributes(path) | FileAttributes.ReadOnly);
    }

    [Theory]
    [InlineData("install", false)]
    [InlineData("commit", false)]
    [InlineData("commit", true)]
    public async Task An_interrupted_deletion_ends_at_the_next_start(string phase, bool committed)
    {
        // Only an open file on Windows can stand in for a crash.
        if (!OperatingSystem.IsWindows()) return;
        using var game = await Legacy();
        var folder = Path.Combine(game.Local, "Merged");
        Protect(folder);
        Assert.Equal("preview", ReviewMerge(game, "purgeMerge").Status);
        await Interrupt(game, phase);
        // The deletion was stored right before the program ended.
        if (committed) Assert.True(game.Storage.SetModCollections(game.Storage.GetModCollections().Where(r => r.Name != "Order").ToList()));
        game.Restart();
        game.Workspace.RecoverCollectionWork(profile.FullName);

        Assert.False(File.Exists(Journal));
        Assert.Equal(!committed, File.Exists(Path.Combine(folder, "common", "content.txt")));
        Assert.Equal(!committed, File.Exists(Path.Combine(game.Local, "Merged.mod")));
        Assert.Equal(!committed, game.Storage.GetModCollections().Any(r => r.Name == "Order"));
        Assert.True(File.Exists(Path.Combine(game.Local, "Merged Two", "common", "content.txt")));
        Assert.DoesNotContain(new DirectoryInfo(game.Local).GetFileSystemInfos(), e => e.Name.StartsWith(".irony-stage-", StringComparison.Ordinal));
        await game.Healthy();
        if (committed) return;
        foreach (var path in Directory.GetFileSystemEntries(folder, "*", SearchOption.AllDirectories).Append(folder)) File.SetAttributes(path, FileAttributes.Normal);
    }

    [Fact]
    public async Task Only_the_folder_that_the_question_named_is_deleted()
    {
        using var game = await Legacy(custom: true);
        var shown = game.Page().MergedFolder;
        Assert.Equal(Path.Combine(game.Custom, "Merged"), shown);
        FileOperation Review() => game.Workspace.ReviewFile(Scope(game), null, profile.FullName, "purgeMerge", shown, null, null, default, _ => { }, MergeLabel);
        // A folder with the same name appears in the place that is searched first.
        var other = Directory.CreateDirectory(Path.Combine(game.Local, "Merged")).FullName;
        File.WriteAllText(Path.Combine(other, "keep.txt"), "keep");
        await game.Healthy();
        Assert.IsType<PatchCompatibilityException>(Record.Exception(() => { Review(); }));
        // The shown folder is gone, so only the other one is left.
        var away = Path.Combine(profile.FullName, "away");
        Directory.Move(shown, away);
        await game.Healthy();
        Assert.Equal("stale", Review().Status);
        Assert.Equal("stale", (await ApplyReviewed(game)).Status);
        Assert.True(File.Exists(Path.Combine(other, "keep.txt")));
        Assert.Equal(2, game.Storage.GetModCollections().Count());
        Directory.Move(away, shown);
        Directory.Delete(other, true);
        await game.Healthy();
        Assert.Equal("preview", Review().Status);
        Assert.Equal("changed", (await ApplyReviewed(game)).Status);
        Assert.False(Directory.Exists(shown));
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(true, false)]
    [InlineData(false, true)]
    public async Task Yes_deletes_the_mod_that_v1_merged(bool custom, bool readOnly)
    {
        using var game = await Legacy(custom: custom);
        var root = custom ? game.Custom : game.Local;
        var folder = Path.Combine(root, "Merged");
        var page = game.Page();
        Assert.False(page.Generated);
        Assert.Equal(folder, page.MergedFolder);
        if (readOnly) Protect(folder);

        var review = ReviewMerge(game, "purgeMerge");
        Assert.Equal(("preview", "purgeLegacy", 1), (review.Status, review.Review.Format, review.Review.PreviousDescriptors));
        Assert.True(Directory.Exists(folder));
        Assert.Equal("changed", (await ApplyReviewed(game)).Status);

        Assert.False(Directory.Exists(folder));
        Assert.False(File.Exists(Path.Combine(game.Local, "Merged.mod")));
        Assert.True(File.Exists(Path.Combine(root, "Merged Two", "common", "content.txt")));
        Assert.True(File.Exists(Path.Combine(game.Local, "Merged Two.mod")));
        Assert.True(File.Exists(Path.Combine(game.Local, "Plain.mod")));
        Assert.DoesNotContain(new DirectoryInfo(root).GetFileSystemInfos(), e => e.Name.StartsWith(".irony-stage-", StringComparison.Ordinal));
        Assert.Equal("Other", Assert.Single(game.Storage.GetModCollections()).Name);
        await game.Healthy();
        Assert.False(File.Exists(Path.Combine(profile.FullName, "collection-work.json")));
    }

    [Fact]
    public async Task No_and_cancel_keep_the_mod_that_v1_merged()
    {
        using var game = await Legacy();
        var before = Contents(game.Data);
        // Cancel: the question alone writes nothing.
        Assert.Equal(Path.Combine(game.Local, "Merged"), game.Page().MergedFolder);
        Assert.Equal("preview", ReviewMerge(game, "purgeMerge").Status);
        Assert.Equal(before, Contents(game.Data));
        Assert.Equal(2, game.Storage.GetModCollections().Count());
        // No: only the collection.
        Assert.Equal("changed", DeleteCollection(game));
        Assert.Equal(before, Contents(game.Data));
        Assert.Equal("Other", Assert.Single(game.Storage.GetModCollections()).Name);
    }

    [Fact]
    public async Task A_merged_folder_that_is_gone_needs_no_question()
    {
        using var game = await Legacy();
        Directory.Delete(Path.Combine(game.Local, "Merged"), true);
        Assert.Null(game.Page().MergedFolder);
        await game.Healthy();
        Assert.Equal("changed", DeleteCollection(game));
        Assert.True(File.Exists(Path.Combine(game.Local, "Merged Two", "common", "content.txt")));
    }

    [Theory]
    [InlineData("../mod/Merged")]
    [InlineData("Merged/common")]
    [InlineData("../../outside")]
    [InlineData("Merged/../Plain")]
    [InlineData(".")]
    [InlineData("..")]
    [InlineData("Merged.")]
    [InlineData("rooted")]
    public async Task A_name_with_a_path_deletes_nothing(string name)
    {
        var outside = Directory.CreateDirectory(Path.Combine(profile.FullName, "outside")).FullName;
        File.WriteAllText(Path.Combine(outside, "keep.txt"), "keep");
        using var game = await Legacy(name == "rooted" ? outside : name);
        Assert.NotNull(game.Page().MergedFolder);
        await Refused(game, "outside");
        Assert.True(File.Exists(Path.Combine(outside, "keep.txt")));
    }

    [Fact]
    public async Task An_address_of_another_computer_is_never_asked()
    {
        using var game = await Legacy(@"\\irony.invalid\share\Merged");
        Assert.Null(game.Page().MergedFolder);
    }

    [Fact]
    public async Task A_link_is_never_deleted()
    {
        using var game = await Legacy();
        var folder = Path.Combine(game.Local, "Merged");
        var target = Path.Combine(profile.FullName, "elsewhere");
        Directory.Move(folder, target);
        Link(folder, target);
        await game.Healthy();
        try
        {
            Assert.Equal(folder, game.Page().MergedFolder);
            Assert.Equal(("link", null), ReviewLegacy(game));
            Assert.True(File.Exists(Path.Combine(target, "common", "content.txt")));
            Assert.True(File.Exists(Path.Combine(game.Local, "Merged.mod")));
        }
        finally { Directory.Delete(folder); }
    }

    [Theory]
    [InlineData("prefix")]
    [InlineData("marker")]
    [InlineData("owner")]
    public async Task A_patch_folder_is_never_deleted(string kind)
    {
        using var game = await Legacy();
        var rows = game.Storage.GetModCollections().ToList();
        var order = rows.Single(r => r.Name == "Order");
        if (kind == "prefix")
        {
            AddMod(game, game.Local, order.MergedFolderName = "IronyModManager_Order");
            File.Delete(Path.Combine(game.Local, "IronyModManager_Order.mod"));
        }
        if (kind == "marker") File.WriteAllText(Path.Combine(game.Local, "Merged", PatchCompatibility.EmbeddedFile), "{}");
        if (kind == "owner") order.MergedFolderName = Directory.CreateDirectory(Path.Combine(game.Local, rows.Single(r => r.Name == "Other").PatchDirectoryName)).Name;
        if (kind == "owner") File.WriteAllText(Path.Combine(game.Local, order.MergedFolderName, "fix.txt"), "fix");
        Assert.True(game.Storage.SetModCollections(rows));
        game.Restart();
        await game.Healthy();
        var before = Contents(game.Data);
        Assert.Equal(("patch", null), ReviewLegacy(game));
        Assert.Equal(before, Contents(game.Data));
    }

    [Theory]
    [InlineData("merged")]
    [InlineData("Merged/")]
    public async Task A_folder_of_another_collection_stays(string name)
    {
        using var game = await Legacy();
        var rows = game.Storage.GetModCollections().ToList();
        rows.Single(r => r.Name == "Other").MergedFolderName = name;
        Assert.True(game.Storage.SetModCollections(rows));
        game.Restart();
        await game.Healthy();
        await Refused(game, "merged", "Other");
    }

    // A compressed merge holds one archive for each mod, a bundle that v1 imported also folders.
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task All_mods_inside_the_folder_go_with_it(bool custom)
    {
        using var game = await Legacy(custom: custom);
        var root = custom ? game.Custom : game.Local;
        var folder = Path.Combine(root, "Merged");
        File.Delete(Path.Combine(game.Local, "Merged.mod"));
        File.Delete(Path.Combine(folder, "descriptor.mod"));
        AddMod(game, folder, "Inner");
        // "Merged Two" begins with the same text and also holds a mod.
        AddMod(game, Path.Combine(root, "Merged Two"), "Stays");
        foreach (var name in new[] { "First", "Second" })
        {
            using (var zip = ZipFile.Open(Path.Combine(folder, name + ".zip"), ZipArchiveMode.Create))
            using (var entry = new StreamWriter(zip.CreateEntry("descriptor.mod").Open())) entry.Write($"name=\"{name}\"\n");
            File.WriteAllText(Path.Combine(game.Local, name + ".mod"), $"name=\"{name}\"\narchive=\"{Path.Combine(folder, name + ".zip").Replace('\\', '/')}\"\n");
        }
        await game.Healthy();
        var page = game.Page();
        Assert.Equal((folder, 3), (page.MergedFolder, page.MergedMods));

        var review = ReviewMerge(game, "purgeMerge");
        Assert.Equal(("preview", 3), (review.Status, review.Review.PreviousDescriptors));
        Assert.Equal("changed", (await ApplyReviewed(game)).Status);
        Assert.False(Directory.Exists(folder));
        Assert.Equal(["Merged Two.mod", "Plain.mod", "Stays.mod"], Directory.GetFiles(game.Local, "*.mod").Select(Path.GetFileName).Order(StringComparer.Ordinal));
        Assert.True(File.Exists(Path.Combine(root, "Merged Two", "Stays", "common", "content.txt")));
        await game.Healthy();
        Assert.Equal(["Merged Two", "Plain", "Stays"], game.Installed().Select(m => m.Name).Order(StringComparer.Ordinal));
    }

    [Fact]
    public async Task A_mod_on_an_unreachable_share_does_not_end_the_count()
    {
        if (!OperatingSystem.IsWindows()) return;
        using var game = await Legacy();
        var mods = (await game.Get<IModService>().InspectCatalogAsync(game.Game, profile.FullName, false, default)).Mods.ToArray();
        foreach (var name in new[] { "Plain", "Merged Two" })
        {
            var mod = mods.Single(m => m.Name == name);
            // This computer has no such share. The saved list still calls the mod valid.
            mod.FullPath = @"\\127.0.0.1\irony-no-such-share\" + name;
            mod.IsValid = true;
        }
        Assert.Equal(1, game.Get<IModCollectionService>().CountMods(Path.Combine(game.Local, "Merged"), mods));
    }

    [Fact]
    public async Task A_mod_that_joins_the_folder_after_the_review_stops_the_deletion()
    {
        using var game = await Legacy();
        Assert.Equal(1, game.Page().MergedMods);
        Assert.Equal("preview", ReviewMerge(game, "purgeMerge").Status);
        AddMod(game, Path.Combine(game.Local, "Merged"), "Inner");
        var before = Contents(game.Data);
        Assert.NotEqual("changed", (await ApplyReviewed(game)).Status);
        Assert.Equal(before, Contents(game.Data));
        Assert.Equal(2, game.Storage.GetModCollections().Count());
    }

    [Fact]
    public async Task A_folder_with_several_mods_goes_without_descriptor_files_too()
    {
        using var game = new SourceGame(this, ModDescriptorType.JsonMetadataV2);
        var plain = game.Add(game.Local, "Plain");
        game.Add(game.Local, "Merged/One", "One");
        game.Add(game.Local, "Merged/Two", "Two");
        game.Add(game.Local, "Merged Two/Stays", "Stays");
        game.Collection(("irony-mod/Plain.json", plain));
        var rows = game.Storage.GetModCollections().ToList();
        rows.Single().MergedFolderName = "Merged";
        Assert.True(game.Storage.SetModCollections(rows));
        game.Restart();
        await game.Healthy();
        Assert.Equal(2, game.Page().MergedMods);
        Assert.Equal("preview", ReviewMerge(game, "purgeMerge").Status);
        Assert.Equal("changed", (await ApplyReviewed(game)).Status);
        Assert.False(Directory.Exists(Path.Combine(game.Local, "Merged")));
        await game.Healthy();
        Assert.Equal(["Plain", "Stays"], game.Installed().Select(m => m.Name).Order(StringComparer.Ordinal));
    }

    [Theory]
    [InlineData(FileShare.None, "inUse")]
    [InlineData(FileShare.Read, "inUse")]
    public async Task A_file_in_use_deletes_nothing(FileShare share, string reason)
    {
        if (!OperatingSystem.IsWindows()) return;
        using var game = await Legacy();
        var before = Contents(game.Data);
        var file = Path.Combine(game.Local, "Merged", "common", "content.txt");
        using (new FileStream(file, FileMode.Open, FileAccess.Read, share))
            Assert.Equal((reason, null), ReviewLegacy(game));
        // Opened after the review, right before the deletion.
        Assert.Equal("preview", ReviewMerge(game, "purgeMerge").Status);
        using (new FileStream(file, FileMode.Open, FileAccess.Read, share))
        {
            var result = await ApplyReviewed(game);
            Assert.Equal(("destination", reason), (result.Status, result.Reason));
        }
        Assert.Equal(before, Contents(game.Data));
        Assert.Equal(2, game.Storage.GetModCollections().Count());
        Assert.False(File.Exists(Path.Combine(profile.FullName, "collection-work.json")));
        // Nothing is left behind, so the same answer works once the file is closed.
        Assert.Equal("preview", ReviewMerge(game, "purgeMerge").Status);
        Assert.Equal("changed", (await ApplyReviewed(game)).Status);
        Assert.False(Directory.Exists(Path.Combine(game.Local, "Merged")));
    }

    [Theory]
    [InlineData("content")]
    [InlineData("link")]
    [InlineData("gone")]
    [InlineData("other")]
    public async Task The_folder_is_checked_again_right_before_the_deletion(string change)
    {
        using var game = await Legacy();
        var folder = Path.Combine(game.Local, "Merged");
        var target = Path.Combine(profile.FullName, "elsewhere");
        Assert.Equal("preview", ReviewMerge(game, "purgeMerge").Status);
        if (change == "content") File.WriteAllText(Path.Combine(folder, "common", "new.txt"), "new");
        if (change is "link" or "gone") Directory.Move(folder, target);
        if (change == "link") Link(folder, target);
        if (change == "other")
        {
            var rows = game.Storage.GetModCollections().ToList();
            rows.Single(r => r.Name == "Other").MergedFolderName = "Merged";
            Assert.True(game.Storage.SetModCollections(rows));
        }
        try
        {
            var result = await ApplyReviewed(game);
            Assert.NotEqual("changed", result.Status);
            Assert.NotEqual("recovery", result.Status);
            var kept = change is "link" or "gone" ? target : folder;
            Assert.True(File.Exists(Path.Combine(kept, "common", "content.txt")));
            Assert.True(File.Exists(Path.Combine(game.Local, "Merged.mod")));
            Assert.Equal(2, game.Storage.GetModCollections().Count());
        }
        finally { if (change == "link") Directory.Delete(folder); }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task The_patch_goes_with_the_merged_mod_only_from_the_same_folder(bool custom)
    {
        using var moved = new MovedGame(this, custom: custom);
        var game = moved.Game;
        AddMod(game, custom ? game.Custom : game.Local, "Merged");
        var rows = game.Storage.GetModCollections().ToList();
        rows.Single().MergedFolderName = "Merged";
        Assert.True(game.Storage.SetModCollections(rows));
        moved.Start();
        await game.Healthy();
        var patch = moved.Patch;
        if (custom)
        {
            Assert.Equal(("apart", null), ReviewLegacy(game));
            Assert.True(Directory.Exists(Path.Combine(game.Custom, "Merged")));
            Assert.True(Directory.Exists(patch));
            return;
        }
        Assert.Equal("preview", ReviewMerge(game, "purgeMerge").Status);
        Assert.Equal("changed", (await ApplyReviewed(game)).Status);
        Assert.False(Directory.Exists(patch));
        Assert.False(Directory.Exists(Path.Combine(game.Local, "Merged")));
        Assert.Empty(game.Storage.GetModCollections());
    }
}
