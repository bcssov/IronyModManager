using System;
using System.IO;
using System.Linq;
using System.Text.Json.Nodes;
using System.Threading.Tasks;
using IronyModManager.IO.Common;
using IronyModManager.Models.Common;
using IronyModManager.Services.Common;
using Xunit;

namespace IronyModManager.Application.Tests;

// The merged mod and the patch of one collection can lie in different mod folders. V1 looks for each of them
// in the data folder first and then in the custom one.
public sealed partial class GameWorkspaceProfileTests
{
    private const string Merge = "Merged Other";

    // A merged mod in the named mod folder. The linked patch of its collection lies in the data folder of the game,
    // or in the custom folder when the merged mod is "swapped".
    private async Task<(SourceGame Game, string Merged, string Patch)> Split(string merged)
    {
        var game = await Patched();
        var custom = game.Custom;
        if (merged != "custom") Use(game, "");
        await game.Healthy();
        Assert.Equal("changed", Lifecycle(game, "rename", Merge).Status);
        var patch = Path.Combine(game.Local, Row(game, Merge).PatchDirectoryName);
        Assert.Equal("changed", Lifecycle(game, "deleteKeep").Status);
        await game.Healthy();
        Open(game, "Other");
        Assert.Equal("preview", ReviewMerge(game).Status);
        Assert.Equal("changed", (await ApplyReviewed(game)).Status);
        await game.Healthy();
        if (merged == "swapped")
        {
            Use(game, custom);
            var record = Path.GetRelativePath(game.Local, OwnerRecord(game, "Order"));
            var target = Path.Combine(custom, Path.GetFileName(patch));
            Directory.Move(patch, target);
            Directory.CreateDirectory(Path.GetDirectoryName(Path.Combine(custom, record)));
            File.Move(Path.Combine(game.Local, record), Path.Combine(custom, record));
            Directory.Delete(Path.GetDirectoryName(Path.Combine(game.Local, record)));
            patch = target;
            await game.Healthy();
            await game.Healthy();
        }
        Assert.Equal("changed", Lifecycle(game, "linkKept", kept: History(game).Single().Id).Status);
        if (merged == "data") Use(game, custom);
        await game.Healthy();
        await game.Healthy();
        var folder = Path.Combine(merged == "custom" ? custom : game.Local, Row(game, Merge).MergedFolderName);
        Assert.True(File.Exists(Path.Combine(folder, "descriptor.mod")));
        Assert.True(File.Exists(Fix(patch)));
        // Nothing here belongs to the operation.
        foreach (var root in new[] { game.Local, custom }) File.WriteAllText(Path.Combine(root, "own.txt"), "own");
        return (game, folder, patch);
    }

    private void Use(SourceGame game, string custom)
    {
        game.Workspace.StopSources();
        game.Custom = custom;
        game.Restart();
        MapLauncher(game);
    }

    private void Clean(SourceGame game, bool other = true)
    {
        Assert.False(File.Exists(Journal));
        foreach (var root in new[] { game.Local, game.Custom })
        {
            Assert.DoesNotContain(new DirectoryInfo(root).GetFileSystemInfos(), e => e.Name.StartsWith(".irony-stage-", StringComparison.Ordinal));
            Assert.Equal("own", File.ReadAllText(Path.Combine(root, "own.txt")));
        }
        foreach (var name in new[] { "one", "two" }) Assert.True(Directory.Exists(Path.Combine(game.Local, name)));
        // The patch of the other collection, with its owner.
        Assert.Equal(other, File.Exists(Fix(PatchFolder(game, "Other"))));
        Assert.Equal(other, File.Exists(OwnerRecord(game, "Other")));
    }

    [Theory]
    [InlineData("custom")]
    [InlineData("data")]
    [InlineData("swapped")]
    public async Task A_merge_is_replaced_in_its_own_folder(string place)
    {
        var (game, merged, patch) = await Split(place);
        using var _ = game;
        var before = PatchCompatibility.DirectoryId(merged);
        Open(game, "Other");
        Assert.Equal("preview", ReviewMerge(game).Status);
        var result = await ApplyReviewed(game);
        Assert.Equal(("changed", null), (result.Status, result.Reason));
        Assert.NotEqual(before, PatchCompatibility.DirectoryId(merged));
        Assert.True(File.Exists(Path.Combine(merged, "descriptor.mod")));
        Assert.False(Directory.Exists(Path.Combine(place == "custom" ? game.Local : game.Custom, Path.GetFileName(merged))));
        // As in v1, the patch of the replaced collection goes.
        Assert.False(Directory.Exists(patch));
        Assert.Equal([CollectionPatch.Legacy("Other")], Records(game));
        Assert.Equal((null, Path.GetFileName(merged)), (Row(game, Merge).OwnershipRoot, Row(game, Merge).MergedFolderName));
        Clean(game);
        await game.Healthy();
        // The new record names the folder, so it can be replaced and deleted again.
        Open(game, "Other");
        Assert.Equal("preview", ReviewMerge(game).Status);
        Assert.Equal("changed", (await ApplyReviewed(game)).Status);
        await game.Healthy();
        Assert.Equal("preview", ReviewMerge(game, "purgeMerge").Status);
        Assert.Equal("changed", (await ApplyReviewed(game)).Status);
        Assert.False(Directory.Exists(merged));
        Clean(game);
    }

    [Theory]
    [InlineData("custom", "purgeMerge")]
    [InlineData("custom", "purgeMergeKeep")]
    [InlineData("data", "purgeMerge")]
    [InlineData("data", "purgeMergeKeep")]
    [InlineData("swapped", "purgeMerge")]
    [InlineData("swapped", "purgeMergeKeep")]
    public async Task A_merge_and_its_patch_are_deleted_each_in_its_own_folder(string place, string mode)
    {
        var (game, merged, patch) = await Split(place);
        using var _ = game;
        Assert.Equal("preview", ReviewMerge(game, mode).Status);
        var result = await ApplyReviewed(game);
        Assert.Equal(("changed", null), (result.Status, result.Reason));
        Assert.False(Directory.Exists(merged));
        Assert.Equal(mode == "purgeMergeKeep", File.Exists(Fix(patch)));
        Assert.DoesNotContain(game.Storage.GetModCollections(), c => c.Name == Merge);
        Clean(game);
        await game.Healthy();
        if (mode != "purgeMergeKeep")
        {
            Assert.Equal([CollectionPatch.Legacy("Other")], Records(game));
            return;
        }
        Assert.Equal("changed", Purge(game, History(game).Single()).Status);
        Assert.False(Directory.Exists(patch));
        Clean(game);
    }

    // The disk and the profile are left as a crash leaves them. The next start ends both folders the same way.
    [Theory]
    [InlineData("custom", "merge", "install", false)]
    [InlineData("custom", "merge", "commit", false)]
    [InlineData("custom", "merge", "commit", true)]
    [InlineData("custom", "purgeMerge", "install", false)]
    [InlineData("custom", "purgeMerge", "commit", false)]
    [InlineData("custom", "purgeMerge", "commit", true)]
    [InlineData("swapped", "merge", "install", false)]
    [InlineData("swapped", "merge", "commit", false)]
    [InlineData("swapped", "merge", "commit", true)]
    [InlineData("swapped", "purgeMerge", "install", false)]
    [InlineData("swapped", "purgeMerge", "commit", false)]
    [InlineData("swapped", "purgeMerge", "commit", true)]
    public async Task An_interrupted_operation_in_two_folders_ends_or_goes_back_in_both(string place, string mode, string phase, bool committed)
    {
        // Only an open file on Windows can stand in for a crash.
        if (!OperatingSystem.IsWindows()) return;
        var (game, merged, patch) = await Split(place);
        using var _ = game;
        var before = PatchCompatibility.DirectoryId(merged);
        if (mode == "merge") Open(game, "Other");
        Assert.Equal("preview", ReviewMerge(game, mode).Status);
        await Interrupt(game, phase);
        if (committed)
        {
            var rows = game.Storage.GetModCollections().ToList();
            if (mode == "merge") rows.Single(r => r.Name == Merge).OwnershipRoot = null;
            else rows.RemoveAll(r => r.Name == Merge);
            Assert.True(game.Storage.SetModCollections(rows));
        }
        game.Restart();
        game.Workspace.RecoverCollectionWork(profile.FullName);
        Assert.Equal(!committed || mode == "merge", File.Exists(Path.Combine(merged, "descriptor.mod")));
        if (Directory.Exists(merged)) Assert.Equal(!committed, before == PatchCompatibility.DirectoryId(merged));
        Assert.Equal(!committed, File.Exists(Fix(patch)));
        Assert.Equal(!committed, File.Exists(Path.Combine(Path.GetDirectoryName(patch), PatchCompatibility.OwnershipDirectory,
            Path.GetFileName(patch), PatchCompatibility.OwnerFile)));
        Clean(game);
        await game.Healthy();
    }

    // The replaced collection has a patch in the data folder of the game, but no merged mod yet.
    [Theory]
    [InlineData(null, false)]
    [InlineData("install", false)]
    [InlineData("commit", true)]
    public async Task A_first_merge_goes_to_the_custom_folder_and_the_replaced_patch_leaves_the_data_folder(string phase, bool committed)
    {
        if (phase != null && !OperatingSystem.IsWindows()) return;
        using var game = await Patched();
        Assert.Equal("changed", Lifecycle(game, "rename", Merge).Status);
        var patch = Path.Combine(game.Local, Row(game, Merge).PatchDirectoryName);
        Assert.Null(Row(game, Merge).MergedFolderName);
        await game.Healthy();
        foreach (var root in new[] { game.Local, game.Custom }) File.WriteAllText(Path.Combine(root, "own.txt"), "own");
        Open(game, "Other");
        Assert.Equal("preview", ReviewMerge(game).Status);
        var merged = Path.Combine(game.Custom, "Merged_Other");
        if (phase == null) Assert.Equal("changed", (await ApplyReviewed(game)).Status);
        else
        {
            await Interrupt(game, phase);
            var job = JsonNode.Parse(File.ReadAllText(Journal))["Merge"];
            Assert.NotNull(job["Root"]);
            Assert.Null(job["Old"]);
            if (committed)
            {
                var rows = game.Storage.GetModCollections().ToList();
                var row = rows.Single(r => r.Name == Merge);
                (row.OwnershipRoot, row.MergedFolderName) = (null, (string)job["Leaf"]);
                Assert.True(game.Storage.SetModCollections(rows));
            }
            game.Restart();
            game.Workspace.RecoverCollectionWork(profile.FullName);
        }
        var done = phase == null || committed;
        Assert.Equal(done, File.Exists(Path.Combine(merged, "descriptor.mod")));
        Assert.Equal(!done, File.Exists(Fix(patch)));
        Assert.Equal(!done, Records(game).Contains(Path.GetFileName(patch)));
        Assert.False(Directory.Exists(Path.Combine(game.Local, "Merged_Other")));
        Clean(game);
        await game.Healthy();
    }

    // A foreign folder with the same name in the other mod folder is never touched.
    [Theory]
    [InlineData("custom", "purgeMerge")]
    [InlineData("data", "purgeMerge")]
    [InlineData("custom", "merge")]
    [InlineData("data", "merge")]
    public async Task A_second_folder_with_the_name_stops_everything(string place, string mode)
    {
        var (game, merged, patch) = await Split(place);
        using var _ = game;

        var other = Directory.CreateDirectory(Path.Combine(place == "data" ? game.Custom : game.Local, Path.GetFileName(merged))).FullName;
        File.WriteAllText(Path.Combine(other, "keep.txt"), "keep");
        await game.Healthy();
        if (mode == "merge") Open(game, "Other");
        Assert.Equal(("twice", Path.GetFileName(merged)), Record.Exception(() => ReviewMerge(game, mode)).Cause());
        Assert.Equal("keep", File.ReadAllText(Path.Combine(other, "keep.txt")));
        Assert.True(File.Exists(Path.Combine(merged, "descriptor.mod")));
        Assert.True(File.Exists(Fix(patch)));
        Clean(game);
    }
}
