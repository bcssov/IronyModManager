using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using IronyModManager.IO.Common;
using IronyModManager.Models.Common;
using IronyModManager.Services.Common;
using IronyModManager.Shared;
using Xunit;

namespace IronyModManager.Application.Tests;

// As in v1, the patch of a collection is switched on and off and deleted next to the collection.
public sealed partial class GameWorkspaceProfileTests
{
    // Two collections with a patch each. The first one is open.
    private async Task<SourceGame> Patched(ModDescriptorType type = ModDescriptorType.DescriptorMod, bool custom = false)
    {
        var game = new SourceGame(this, type);
        game.Add(game.Local, "one", "One");
        game.Add(game.Local, "two", "Two");
        var json = type != ModDescriptorType.DescriptorMod;
        if (!json)
            foreach (var name in new[] { "one", "two" })
                File.WriteAllText(Path.Combine(game.Local, name + ".mod"), $"name=\"{name}\"\npath=\"mod/{name}\"\n");
        MapLauncher(game);
        var rows = new[] { "Order", "Other" }.Select(name =>
        {
            var row = LegacyRow(game, name, null, name == "Order");
            row.Mods = json ? ["irony-mod/one.json", "irony-mod/two.json"] : ["mod/one.mod", "mod/two.mod"];
            row.ModNames = ["One", "Two"];
            row.ModPaths = [Path.Combine(game.Local, "one"), Path.Combine(game.Local, "two")];
            row.PatchDirectoryName = CollectionPatch.Legacy(name);
            var root = custom ? game.Custom : game.Local;
            var folder = json ? game.Add(root, row.PatchDirectoryName) : Directory.CreateDirectory(Path.Combine(root, row.PatchDirectoryName)).FullName;
            Directory.CreateDirectory(Path.Combine(folder, "common"));
            File.WriteAllText(Path.Combine(folder, "common", "fix.txt"), name);
            OwnFixture(row, game.Data, root, folder, Guid.NewGuid());
            return row;
        }).ToArray();
        Assert.True(game.Storage.SetModCollections(rows));
        game.Restart();
        MapLauncher(game);
        await game.Healthy();
        return game;
    }

    private CollectionEditResult Change(SourceGame game, string operation, Action commit = null, CollectionPage page = null)
    {
        page ??= game.Page();
        return game.Workspace.EditCollection(new(Guid.NewGuid(), page.WorkspaceId, page.Stamp, "test", page.Revision, page.Active.Id, page.Active.Id,
            operation, null), null, profile.FullName, commit ?? (() => { }), default);
    }

    private static IModCollection Row(SourceGame game, string name) => game.Storage.GetModCollections().Single(c => c.Name == name);
    private static string PatchFolder(SourceGame game, string name) => Path.Combine(game.Local, CollectionPatch.Legacy(name));
    private static string Registration(SourceGame game, string name) => PatchFolder(game, name) + ".mod";

    [Theory]
    [InlineData(ModDescriptorType.DescriptorMod)]
    [InlineData(ModDescriptorType.JsonMetadata)]
    [InlineData(ModDescriptorType.JsonMetadataV2)]
    public async Task A_patch_leaves_and_joins_the_list_of_the_game_only_with_Apply(ModDescriptorType type)
    {
        using var game = await Patched(type);
        var list = Path.Combine(game.Data, Launcher(type));
        async Task<bool> Listed()
        {
            await game.Healthy();
            Assert.Equal("applied", (await Apply(game)).Status);
            await game.Healthy();
            var text = File.ReadAllText(list);
            Assert.Contains("one", text);
            Assert.DoesNotContain(CollectionPatch.Legacy("Other"), text);
            return text.Contains(CollectionPatch.Legacy("Order"));
        }
        Assert.True(game.Page().Patch);
        Assert.True(await Listed());

        var before = File.ReadAllBytes(list);
        var undo = game.Page().CanUndo;
        Assert.Equal("changed", Change(game, "patchOff").Status);
        Assert.Equal("unchanged", Change(game, "patchOff").Status);
        // Only the collection changed. The game follows with the next Apply.
        Assert.Equal(before, File.ReadAllBytes(list));
        Assert.True(File.Exists(Path.Combine(PatchFolder(game, "Order"), "common", "fix.txt")));
        Assert.Equal((false, true, undo), (game.Page().Active.PatchEnabled, game.Page().Patch, game.Page().CanUndo));
        Assert.True(Row(game, "Other").PatchModEnabled);
        game.Restart();
        MapLauncher(game);
        Assert.False(await Listed());

        Assert.Equal("changed", Change(game, "patchOn").Status);
        Assert.True(await Listed());

        Assert.Equal("changed", Change(game, "patchDelete").Status);
        Assert.False(Directory.Exists(PatchFolder(game, "Order")));
        Assert.False(File.Exists(Registration(game, "Order")));
        Assert.True(File.Exists(Path.Combine(PatchFolder(game, "Other"), "common", "fix.txt")));
        Assert.Equal((true, false), (game.Page().Active.PatchEnabled, game.Page().Patch));
        Assert.False(await Listed());
        Assert.Equal(2, game.Page().Active.Count);
        Assert.True(Directory.Exists(Path.Combine(game.Local, "one")));
    }

    [Theory]
    [InlineData("rename")]
    [InlineData("duplicate")]
    [InlineData("delete")]
    [InlineData("native")]
    [InlineData("moved")]
    public async Task A_collection_works_after_its_patch_was_deleted(string next)
    {
        using var game = await Patched();
        File.SetAttributes(Path.Combine(PatchFolder(game, "Order"), "common", "fix.txt"), FileAttributes.ReadOnly);
        Assert.Equal("changed", Change(game, "patchDelete").Status);
        Assert.Empty(Directory.GetFileSystemEntries(game.Local, ".irony-stage-*"));
        Assert.False(File.Exists(Path.Combine(profile.FullName, "collection-work.json")));
        game.Restart();
        MapLauncher(game);
        await game.Healthy();
        Assert.Equal(("blocked", "gone"), (Change(game, "patchOff").Status, Change(game, "patchDelete").Reason));
        if (next == "native") Assert.True(new FileInfo(await ExportFile(game, this, "native")).Length > 0);
        else if (next == "moved")
        {
            // A folder that comes back later is not proven to belong to this collection.
            Directory.CreateDirectory(PatchFolder(game, "Order"));
            File.WriteAllText(Path.Combine(PatchFolder(game, "Order"), "keep.txt"), "mine");
            Assert.Equal("mismatch", Change(game, "patchDelete").Status);
            Assert.True(File.Exists(Path.Combine(PatchFolder(game, "Order"), "keep.txt")));
        }
        else
        {
            var page = game.Page();
            Assert.Equal("changed", game.Workspace.EditCollection(new(Guid.NewGuid(), page.WorkspaceId, page.Stamp, "test", page.Revision,
                page.Active.Id, page.Active.Id, next, next == "rename" ? "New" : null), null, profile.FullName, () => { }, default).Status);
        }
        Assert.True(File.Exists(Path.Combine(PatchFolder(game, "Other"), "common", "fix.txt")));
    }

    [Fact]
    public async Task A_page_looks_for_the_folder_only_once_per_scan()
    {
        using var game = await Patched();
        Assert.True(game.Page().Patch);
        Directory.Move(PatchFolder(game, "Order"), PatchFolder(game, "Order") + "-away");
        Assert.True(game.Page().Patch);
        // The action looks at the disk itself, and its answer corrects the page.
        Assert.Equal("gone", Change(game, "patchOff").Reason);
        Assert.False(game.Page().Patch);
    }

    [Fact]
    public async Task Undo_keeps_its_steps_and_never_touches_the_patch()
    {
        using var game = await Patched();
        MembershipChange change = new(game.Scan, [], [1]);
        var page = game.Page();
        Assert.Equal("changed", game.Workspace.EditCollection(new(Guid.NewGuid(), page.WorkspaceId, page.Stamp, "test", page.Revision,
            page.Active.Id, page.Active.Id, "remove", null, change), null, profile.FullName, () => { }, default).Status);
        Assert.Equal("changed", Change(game, "patchOff").Status);
        Assert.Equal("changed", Change(game, "patchDelete").Status);
        await game.Healthy();
        Assert.True(game.Page().CanUndo);
        Assert.Equal("changed", Change(game, "undo").Status);
        page = game.Page();
        Assert.Equal((2, false, false), (page.Active.Count, page.Active.PatchEnabled, page.Patch));
        // The members of the last step reached the profile together with the switch.
        game.Workspace.WorkingStatus(profile.FullName, true);
        Assert.False(Row(game, "Order").PatchModEnabled);
        Assert.Equal(2, Row(game, "Order").Mods.Count());
    }

    [Theory]
    [InlineData("owner", "mismatch", null)]
    [InlineData("marker", "mismatch", null)]
    [InlineData("root", "mismatch", null)]
    [InlineData("shared", "blocked", "shared")]
    [InlineData("merged", "blocked", "shared")]
    [InlineData("linkedFolder", "unavailable", null)]
    [InlineData("linkedChild", "unavailable", null)]
    [InlineData("replaced", "mismatch", null)]
    [InlineData("locked", "blocked", "locked")]
    public async Task A_patch_that_is_not_proven_is_never_deleted(string problem, string status, string reason)
    {
        using var game = await Patched();
        var folder = PatchFolder(game, "Order");
        var outside = Directory.CreateDirectory(Path.Combine(profile.FullName, "outside")).FullName;
        File.WriteAllText(Path.Combine(outside, "keep.txt"), "mine");
        var record = Path.Combine(game.Local, PatchCompatibility.OwnershipDirectory, Path.GetFileName(folder), PatchCompatibility.OwnerFile);
        var rows = game.Storage.GetModCollections().ToList();
        switch (problem)
        {
            case "owner": File.WriteAllText(record, File.ReadAllText(record).Replace(rows.Single(r => r.Name == "Order").OwnershipId.ToString(), Guid.NewGuid().ToString())); break;
            case "marker": File.Delete(Path.Combine(folder, PatchCompatibility.EmbeddedFile)); break;
            case "root": rows.Single(r => r.Name == "Order").OwnershipRoot = null; break;
            case "shared": rows.Single(r => r.Name == "Other").PatchDirectoryName = Path.GetFileName(folder); break;
            case "merged": rows.Single(r => r.Name == "Other").MergedFolderName = Path.GetFileName(folder); break;
            case "linkedFolder":
                Directory.Move(folder, folder + "-real");
                Link(folder, folder + "-real");
                break;
            case "linkedChild": Link(Path.Combine(folder, "link"), outside); break;
            case "replaced":
                Directory.Move(folder, folder + "-real");
                Directory.CreateDirectory(folder);
                File.WriteAllText(Path.Combine(folder, "keep.txt"), "mine");
                break;
        }
        if (problem is "root" or "shared" or "merged")
        {
            Assert.True(game.Storage.SetModCollections(rows));
            game.Restart();
            MapLauncher(game);
            await game.Healthy();
        }
        var page = game.Page();
        if (problem == "locked")
            game.Get<IGameStateSafetyService>().Lock(game.Game, GameStateLockReason.WriteAccessFailure, game.Data, new IOException());
        // Only the lock file of Irony may change.
        string[] Files() => Directory.EnumerateFileSystemEntries(game.Data, "*", new EnumerationOptions { RecurseSubdirectories = true, AttributesToSkip = 0 })
            .Where(p => Path.GetFileName(p) != PatchCompatibility.LockFile && !p.Contains("logs")).Order(StringComparer.Ordinal)
            .Select(p => p + "|" + (File.Exists(p) ? File.ReadAllText(p) : "")).ToArray();
        var before = Files();
        var stored = game.Storage.GetModCollections().Select(r => (r.Name, r.PatchModEnabled, r.OwnershipRoot)).ToArray();
        var result = Change(game, "patchDelete", () => Assert.Fail("Nothing may be committed."), page);
        Assert.Equal((status, reason), (result.Status, reason == null ? null : result.Reason));
        var after = Files();
        if (problem.StartsWith("linked", StringComparison.Ordinal)) Directory.Delete(problem == "linkedFolder" ? folder : Path.Combine(folder, "link"));
        Assert.Equal(before, after);
        Assert.Equal(stored, game.Storage.GetModCollections().Select(r => (r.Name, r.PatchModEnabled, r.OwnershipRoot)));
        Assert.Equal("mine", File.ReadAllText(Path.Combine(outside, "keep.txt")));
        if (problem == "locked") Assert.Equal("locked", Change(game, "patchOff", null, page).Reason);
    }

    [Theory]
    [InlineData("foreign")]
    [InlineData("inUse")]
    public async Task What_a_deletion_leaves_behind_is_named(string problem)
    {
        if (problem == "inUse" && !OperatingSystem.IsWindows()) return;
        using var game = await Patched();
        await game.Healthy();
        Assert.Equal("applied", (await Apply(game)).Status);
        await game.Healthy();
        var file = Registration(game, "Order");
        File.SetAttributes(file, FileAttributes.Normal);
        FileStream held = null;
        if (problem == "foreign") File.WriteAllText(file, "name=\"Mine\"\npath=\"mod/one\"\n");
        else held = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.Read);
        using (held)
        {
            var result = Change(game, "patchDelete");
            Assert.Equal(("changed", "left", file), (result.Status, result.Reason, result.Detail));
        }
        Assert.True(File.Exists(file));
        Assert.False(Directory.Exists(PatchFolder(game, "Order")));
        await game.Healthy();
        Assert.Equal("applied", (await Apply(game)).Status);
        Assert.Equal(problem == "foreign", File.Exists(file));
    }

    [Fact]
    public async Task A_patch_that_a_program_uses_stays_whole()
    {
        if (!OperatingSystem.IsWindows()) return;
        using var game = await Patched();
        var file = Path.Combine(PatchFolder(game, "Order"), "common", "fix.txt");
        using (new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.Read))
        {
            var result = Change(game, "patchDelete");
            Assert.Equal("failed", result.Status);
            Assert.Null(result.Revision);
        }
        Assert.Equal("Order", File.ReadAllText(file));
        Assert.False(File.Exists(Path.Combine(profile.FullName, "collection-work.json")));
        await game.Healthy();
        Assert.True(game.Page().Patch);
        Assert.Equal("changed", Change(game, "patchDelete").Status);
    }

    [Fact]
    public async Task A_deletion_that_stops_halfway_names_the_rest_and_ends_after_a_restart()
    {
        if (!OperatingSystem.IsWindows()) return;
        using var game = await Patched();
        var inner = new DirectoryInfo(Path.Combine(PatchFolder(game, "Order"), "common"));
        var rule = new System.Security.AccessControl.FileSystemAccessRule(Environment.UserName,
            System.Security.AccessControl.FileSystemRights.Delete | System.Security.AccessControl.FileSystemRights.DeleteSubdirectoriesAndFiles,
            System.Security.AccessControl.InheritanceFlags.ObjectInherit, System.Security.AccessControl.PropagationFlags.None,
            System.Security.AccessControl.AccessControlType.Deny);
        void Access(DirectoryInfo folder, bool deny)
        {
            var security = folder.GetAccessControl();
            if (deny) security.AddAccessRule(rule); else security.RemoveAccessRule(rule);
            folder.SetAccessControl(security);
        }
        Access(inner, true);
        CollectionEditResult result;
        try { result = Change(game, "patchDelete"); }
        finally
        {
            var left = Directory.GetDirectories(game.Local, ".irony-stage-*").SingleOrDefault() ?? PatchFolder(game, "Order");
            Access(new DirectoryInfo(Path.Combine(left, "common")), false);
        }
        var rest = Directory.GetDirectories(game.Local, ".irony-stage-*").Single();
        Assert.Equal(("cleanup", rest), (result.Status, result.Detail));
        Assert.True(game.Workspace.RecoveryRequired);
        Assert.False(Directory.Exists(PatchFolder(game, "Order")));
        Assert.Null(Row(game, "Order").OwnershipRoot);
        game.Workspace.RecoverCollectionWork(profile.FullName);
        Assert.False(Directory.Exists(rest));
        Assert.True(Directory.Exists(PatchFolder(game, "Other")));
    }

    // Irony stopped after the folder was set aside. The profile decides whether the deletion counts.
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task An_interrupted_deletion_is_finished_or_taken_back(bool committed)
    {
        using var game = await Patched();
        var row = Row(game, "Order");
        var token = Guid.NewGuid();
        var live = PatchFolder(game, "Order");
        var stage = Path.Combine(game.Local, ".irony-stage-" + token.ToString("N"));
        var owner = System.Text.Json.JsonDocument.Parse(File.ReadAllText(Path.Combine(game.Local, PatchCompatibility.OwnershipDirectory,
            row.PatchDirectoryName, PatchCompatibility.OwnerFile))).RootElement.GetProperty("transactionId").GetGuid();
        game.Workspace.StopSources();
        Directory.Move(live, stage);
        File.WriteAllText(Path.Combine(profile.FullName, "collection-work.json"), System.Text.Json.JsonSerializer.Serialize(new { Token = token, row.Game,
            Root = game.Local, Key = row.PatchDirectoryName, Id = row.CollectionId, Delete = true, Owner = row.OwnershipId, RootId = row.OwnershipRoot,
            OwnerTransaction = owner, DirectoryId = PatchCompatibility.DirectoryId(stage), Keep = true }));
        if (committed)
        {
            var rows = game.Storage.GetModCollections().ToList();
            rows.Single(r => r.Name == "Order").OwnershipRoot = null;
            Assert.True(game.Storage.SetModCollections(rows));
        }
        game.Workspace.RecoverCollectionWork(profile.FullName);
        Assert.False(Directory.Exists(stage));
        Assert.Equal(!committed, File.Exists(Path.Combine(live, "common", "fix.txt")));
        Assert.False(File.Exists(Path.Combine(profile.FullName, "collection-work.json")));
        await game.Healthy();
        Assert.Equal(!committed, game.Page().Patch);
        Assert.Equal(committed ? "blocked" : "changed", Change(game, "patchDelete").Status);
    }

    [Theory]
    [InlineData("error.log", true)]
    [InlineData("folder", false)]
    [InlineData("missing", false)]
    public void The_error_log_is_read_from_the_data_folder_that_is_set(string kind, bool shown)
    {
        using var game = new SourceGame(this, ModDescriptorType.DescriptorMod);
        var log = Path.Combine(Directory.CreateDirectory(Path.Combine(game.Data, "logs")).FullName, "error.log");
        if (kind == "folder") Directory.CreateDirectory(log);
        else if (kind != "missing") File.WriteAllText(log, "text");
        // The default folder of the game has a log too. V1 would show this one.
        game.Log = Path.Combine(Directory.CreateDirectory(Path.Combine(profile.FullName, "default", "logs")).FullName, "error.log");
        File.WriteAllText(game.Log, "old");
        game.Restart();
        Assert.Equal(shown ? log : null, game.Workspace.FindErrorLog());

        // The user sets another data folder.
        game.Data = Directory.CreateDirectory(Path.Combine(profile.FullName, "moved")).FullName;
        var moved = Path.Combine(Directory.CreateDirectory(Path.Combine(game.Data, "logs")).FullName, "error.log");
        game.Restart();
        Assert.Null(game.Workspace.FindErrorLog());
        File.WriteAllText(moved, "new");
        Assert.Equal(moved, game.Workspace.FindErrorLog());
    }

    // The user deletes the patch and puts the folder back, for example from a backup.
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task A_patch_folder_that_comes_back_is_only_used_when_its_owner_is_known(bool throughIrony)
    {
        using var game = await Patched();
        var live = PatchFolder(game, "Order");
        var backup = Path.Combine(profile.FullName, "backup");
        CopyTree(live, backup);
        if (throughIrony) Assert.Equal("changed", Change(game, "patchDelete").Status);
        else Directory.Delete(live, true);
        CopyTree(backup, live);
        game.Restart();
        MapLauncher(game);
        await game.Healthy();
        Assert.True(game.Page().Patch);
        Assert.Equal(["one:available", "two:available"], game.Members());

        var run = await Apply(game);
        var list = Path.Combine(game.Data, "dlc_load.json");
        if (!throughIrony)
        {
            Assert.Equal("applied", run.Status);
            Assert.Contains(CollectionPatch.Legacy("Order"), File.ReadAllText(list));
            Assert.True(new FileInfo(await ExportFile(game, this, "native")).Length > 0);
            Assert.Equal("changed", Change(game, "patchDelete").Status);
            Assert.False(Directory.Exists(live));
            return;
        }
        // The deletion ended the ownership. Nothing is applied, exported or deleted, and the folder stays whole.
        Assert.Equal(("mismatch", false), (run.Status, run.Applied));
        Assert.False(File.Exists(list));
        await Assert.ThrowsAsync<PatchMismatchException>(() => ExportFile(game, this, "native"));
        Assert.Equal("mismatch", Change(game, "patchDelete").Status);
        var page = game.Page();
        Assert.Equal("mismatch", game.Workspace.EditCollection(new(Guid.NewGuid(), page.WorkspaceId, page.Stamp, "test", page.Revision,
            page.Active.Id, page.Active.Id, "delete", null), null, profile.FullName, () => { }, default).Status);
        Assert.Equal("Order", File.ReadAllText(Path.Combine(live, "common", "fix.txt")));
    }
}
