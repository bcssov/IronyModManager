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
            // Another folder with this name has no marker, so it is not proven to be a patch.
            Directory.CreateDirectory(PatchFolder(game, "Order"));
            File.WriteAllText(Path.Combine(PatchFolder(game, "Order"), "keep.txt"), "mine");
            var refused = Change(game, "patchDelete");
            Assert.Equal(("mismatch", "marker"), (refused.Status, refused.Reason));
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
        if (problem is "shared" or "merged")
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

    private static string Control(SourceGame game) => Path.Combine(game.Local, PatchCompatibility.OwnershipDirectory);
    private static string OwnerRecord(SourceGame game, string name) => Path.Combine(Control(game), CollectionPatch.Legacy(name), PatchCompatibility.OwnerFile);

    // What was told since the last call.
    private readonly HashSet<Guid> heard = [];
    private ReturnedPatch[] Notes(SourceGame game) => [.. game.Workspace.PatchNotes.Where(n => heard.Add(n.Note))];

    private static string[] Records(SourceGame game) => [.. Directory.GetFileSystemEntries(Control(game)).Select(Path.GetFileName).Where(n => n != "guard.lock")];
    // Apply protects the registration of the patch, so the test folder could not be removed.
    private static void Unprotect(SourceGame game)
    {
        foreach (var file in new[] { "Order", "Other" }.Select(name => Registration(game, name)).Where(File.Exists))
            File.SetAttributes(file, FileAttributes.Normal);
    }

    private CollectionEditResult Edit(SourceGame game, string operation)
    {
        var page = game.Page();
        return game.Workspace.EditCollection(new(Guid.NewGuid(), page.WorkspaceId, page.Stamp, "test", page.Revision,
            page.Active.Id, page.Active.Id, operation, null), null, profile.FullName, () => { }, default);
    }

    // The patch folder was deleted by hand or through Irony, and the user put it back, for example from a backup.
    [Theory]
    [InlineData(true, true, "apply")]
    [InlineData(true, false, "apply")]
    [InlineData(false, true, "apply")]
    [InlineData(false, false, "apply")]
    [InlineData(true, true, "native")]
    [InlineData(true, false, "native")]
    [InlineData(false, true, "native")]
    [InlineData(false, false, "native")]
    [InlineData(true, true, "duplicate")]
    [InlineData(true, false, "duplicate")]
    [InlineData(false, true, "duplicate")]
    [InlineData(false, false, "duplicate")]
    [InlineData(true, true, "delete")]
    [InlineData(true, false, "delete")]
    [InlineData(false, true, "delete")]
    [InlineData(false, false, "delete")]
    [InlineData(true, true, "patchDelete")]
    [InlineData(true, false, "patchDelete")]
    [InlineData(false, true, "patchDelete")]
    [InlineData(false, false, "patchDelete")]
    public async Task A_patch_folder_that_comes_back_works_as_before(bool throughIrony, bool refreshed, string action)
    {
        using var game = await Patched();
        var live = PatchFolder(game, "Order");
        var backup = Path.Combine(profile.FullName, "backup");
        CopyTree(live, backup);
        if (throughIrony) Assert.Equal("changed", Change(game, "patchDelete").Status);
        else Directory.Delete(live, true);
        await game.Healthy();
        Assert.False(game.Page().Patch);
        Assert.Empty(Notes(game));
        CopyTree(backup, live);
        // Without the scan, the folder came back between the last scan and the action.
        if (refreshed)
        {
            await game.Healthy();
            Assert.Equal(throughIrony ? ["Order"] : [], Notes(game).Where(n => n.Reason == null).Select(n => n.Name));
            Assert.True(game.Page().Patch);
        }
        switch (action)
        {
            case "apply":
                Assert.Equal("applied", (await Apply(game)).Status);
                Assert.Contains(CollectionPatch.Legacy("Order"), File.ReadAllText(Path.Combine(game.Data, "dlc_load.json")));
                Unprotect(game);
                break;
            case "native":
                var file = await ExportFile(game, this, "native");
                using (var archive = System.IO.Compression.ZipFile.OpenRead(file))
                    Assert.Contains(archive.Entries, e => e.FullName.EndsWith("fix.txt", StringComparison.Ordinal));
                break;
            case "duplicate":
                Assert.Equal("changed", Edit(game, action).Status);
                var copy = game.Storage.GetModCollections().Single(c => c.IsSelected);
                Assert.Equal("Order", File.ReadAllText(Path.Combine(game.Local, copy.PatchDirectoryName, "common", "fix.txt")));
                Assert.True(Directory.Exists(live));
                break;
            default:
                Assert.Equal("changed", Edit(game, action).Status);
                Assert.False(Directory.Exists(live));
                Assert.False(File.Exists(OwnerRecord(game, "Order")));
                break;
        }
        if (!refreshed) Assert.Equal(throughIrony ? ["Order"] : [], Notes(game).Select(n => n.Name));
        Assert.True(File.Exists(OwnerRecord(game, "Other")));
        Assert.False(File.Exists(Path.Combine(profile.FullName, "collection-work.json")));
    }

    // As in v1, a collection whose patch folder is gone works without a patch.
    [Theory]
    [InlineData(true, "apply")]
    [InlineData(false, "apply")]
    [InlineData(true, "native")]
    [InlineData(false, "native")]
    [InlineData(true, "duplicate")]
    [InlineData(false, "duplicate")]
    [InlineData(true, "delete")]
    [InlineData(false, "delete")]
    [InlineData(true, "patchDelete")]
    [InlineData(false, "patchDelete")]
    public async Task A_collection_works_while_its_patch_folder_is_missing(bool throughIrony, string action)
    {
        using var game = await Patched();
        if (throughIrony) Assert.Equal("changed", Change(game, "patchDelete").Status);
        else Directory.Delete(PatchFolder(game, "Order"), true);
        await game.Healthy();
        switch (action)
        {
            case "apply":
                Assert.Equal("applied", (await Apply(game)).Status);
                Assert.DoesNotContain(CollectionPatch.Legacy("Order"), File.ReadAllText(Path.Combine(game.Data, "dlc_load.json")));
                break;
            case "native":
                using (var archive = System.IO.Compression.ZipFile.OpenRead(await ExportFile(game, this, "native")))
                    Assert.DoesNotContain(archive.Entries, e => e.FullName.EndsWith("fix.txt", StringComparison.Ordinal));
                break;
            case "patchDelete":
                Assert.Equal("gone", Edit(game, action).Reason);
                break;
            default:
                Assert.Equal("changed", Edit(game, action).Status);
                if (action == "delete") Assert.False(Directory.Exists(Path.GetDirectoryName(OwnerRecord(game, "Order"))));
                else
                {
                    var copy = game.Storage.GetModCollections().Single(c => c.IsSelected);
                    Assert.Null(copy.OwnershipRoot);
                    Assert.Equal(2, copy.Mods.Count());
                    Assert.False(Directory.Exists(Path.Combine(game.Local, copy.PatchDirectoryName)));
                }
                break;
        }
        Assert.Empty(Notes(game));
        Assert.True(File.Exists(OwnerRecord(game, "Other")));
    }

    [Fact]
    public async Task Ten_rounds_of_deletion_and_return_leave_no_record()
    {
        using var game = await Patched();
        var live = PatchFolder(game, "Order");
        var backup = Path.Combine(profile.FullName, "backup");
        CopyTree(live, backup);
        MembershipChange change = new(game.Scan, [], [1]);
        var page = game.Page();
        Assert.Equal("changed", game.Workspace.EditCollection(new(Guid.NewGuid(), page.WorkspaceId, page.Stamp, "test", page.Revision,
            page.Active.Id, page.Active.Id, "remove", null, change), null, profile.FullName, () => { }, default).Status);
        for (var i = 0; i < 10; i++)
        {
            Assert.Equal("changed", Change(game, "patchDelete").Status);
            Assert.False(Directory.Exists(live));
            CopyTree(backup, live);
            await game.Healthy();
            Assert.Equal(("Order", null), Notes(game).Select(n => (n.Name, n.Reason)).Single());
            Assert.True(game.Page().CanUndo);
            Assert.Single(Directory.GetFiles(Path.GetDirectoryName(OwnerRecord(game, "Order"))!));
        }
        Assert.Equal("changed", Change(game, "undo").Status);
        Assert.Equal(2, game.Page().Active.Count);
        Assert.Equal("changed", Edit(game, "delete").Status);
        Assert.Equal([CollectionPatch.Legacy("Other")], Records(game));
        Assert.Empty(Directory.GetFileSystemEntries(game.Local, ".irony-stage-*"));
    }

    [Theory]
    [InlineData("marker", "marker")]
    [InlineData("noMarker", "marker")]
    [InlineData("owner", "owner")]
    [InlineData("damaged", "owner")]
    [InlineData("shared", "shared")]
    [InlineData("merged", "shared")]
    [InlineData("otherGame", "shared")]
    [InlineData("places", "places")]
    [InlineData("name", "name")]
    [InlineData("linkedFolder", "links")]
    [InlineData("linkedChild", "links")]
    [InlineData("reserved", "links")]
    [InlineData("locked", null)]
    [InlineData("pending", "pending")]
    public async Task A_returned_folder_with_a_problem_is_not_linked_and_the_reason_is_named(string problem, string reason)
    {
        using var game = await Patched();
        var folder = PatchFolder(game, "Order");
        var record = OwnerRecord(game, "Order");
        var rows = game.Storage.GetModCollections().ToList();
        var order = rows.Single(r => r.Name == "Order");
        order.OwnershipRoot = null;
        var outside = Directory.CreateDirectory(Path.Combine(profile.FullName, "outside")).FullName;
        File.WriteAllText(Path.Combine(outside, "keep.txt"), "mine");
        if (problem is not ("owner" or "damaged")) Directory.Delete(Path.GetDirectoryName(record)!, true);
        var marker = Path.Combine(folder, PatchCompatibility.EmbeddedFile);
        var journal = Path.Combine(profile.FullName, "collection-work.json");
        switch (problem)
        {
            case "marker": File.AppendAllText(marker, " "); break;
            case "noMarker": File.Delete(marker); break;
            case "owner": File.WriteAllText(record, File.ReadAllText(record).Replace(order.OwnershipId.ToString(), Guid.NewGuid().ToString())); break;
            case "damaged": File.WriteAllText(record, "{"); break;
            case "shared": rows.Single(r => r.Name == "Other").PatchDirectoryName = Path.GetFileName(folder); break;
            case "merged": rows.Single(r => r.Name == "Other").MergedFolderName = Path.GetFileName(folder); break;
            case "otherGame":
                var foreign = rows.Single(r => r.Name == "Other");
                foreign.Game = "Unknown";
                foreign.PatchDirectoryName = Path.GetFileName(folder);
                break;
            case "places": CopyTree(folder, Path.Combine(game.Custom, Path.GetFileName(folder))); break;
            case "name":
                if (!OperatingSystem.IsWindows()) return;
                Directory.Move(folder, folder + "-x");
                Directory.Move(folder + "-x", Path.Combine(game.Local, Path.GetFileName(folder).ToUpperInvariant()));
                break;
            case "linkedFolder":
                Directory.Move(folder, folder + "-real");
                Link(folder, folder + "-real");
                break;
            case "linkedChild": Link(Path.Combine(folder, "link"), outside); break;
            case "reserved": File.WriteAllText(Path.Combine(folder, "common", PatchCompatibility.EmbeddedFile), "mine"); break;
        }
        Assert.True(game.Storage.SetModCollections(rows));
        if (problem == "locked") game.Get<IGameStateSafetyService>().Lock(game.Game, GameStateLockReason.WriteAccessFailure, game.Data, new IOException());
        if (problem == "pending") File.WriteAllText(journal, "{}");
        string[] Files() => Directory.EnumerateFileSystemEntries(game.Data, "*", new EnumerationOptions { RecurseSubdirectories = true, AttributesToSkip = 0 })
            .Concat(Directory.EnumerateFileSystemEntries(game.Custom, "*", SearchOption.AllDirectories))
            .Where(p => Path.GetFileName(p) != PatchCompatibility.LockFile && !p.Contains("logs")).Order(StringComparer.Ordinal)
            .Select(p => p + "|" + (File.Exists(p) ? File.ReadAllText(p) : "")).ToArray();
        var before = Files();
        var answers = game.Get<IModCollectionService>().LinkReturnedPatches(game.Game, profile.FullName);
        var answer = answers.Single(a => a.Name == "Order");
        Assert.Equal((reason ?? "locked", null), (answer.Reason, answer.Root));
        Assert.Null(Row(game, "Order").OwnershipRoot);
        Assert.Equal(before, Files());
        if (reason is null or "pending" or "otherGame" || problem is "places") { File.Delete(journal); CleanLinks(); return; }

        // The same with the workspace. The reason is told once, and the refused action names it.
        game.Restart();
        MapLauncher(game);
        await game.Healthy();
        Assert.Equal([reason], Notes(game).Where(n => n.Name == "Order").Select(n => n.Reason));
        await game.Healthy();
        Assert.Empty(Notes(game));
        if (reason != "shared")
        {
            var refused = Edit(game, "delete");
            Assert.Equal(("mismatch", reason), (refused.Status, refused.Reason));
            Assert.NotNull(refused.Detail);
            var run = await Apply(game);
            Assert.False(run.Applied);
            if (run.Status == "mismatch") Assert.Equal(reason, run.Reason);
        }
        Assert.Null(Row(game, "Order").OwnershipRoot);
        CleanLinks();

        void CleanLinks()
        {
            if (problem.StartsWith("linked", StringComparison.Ordinal)) Directory.Delete(problem == "linkedFolder" ? folder : Path.Combine(folder, "link"));
        }
    }

    // Irony stopped while it linked the folder. The profile does not know the owner yet.
    [Theory]
    [InlineData("record", true)]
    [InlineData("record", false)]
    [InlineData("temporary", true)]
    [InlineData("temporary", false)]
    [InlineData("torn", true)]
    [InlineData("torn", false)]
    [InlineData("folder", true)]
    [InlineData("folder", false)]
    public async Task An_interrupted_link_is_finished_or_removed(string stopped, bool returns)
    {
        using var game = await Patched();
        var row = Row(game, "Order");
        var folder = PatchFolder(game, "Order");
        var slot = Path.GetDirectoryName(OwnerRecord(game, "Order"))!;
        var temporary = Path.Combine(Control(game), ".commit-" + row.OwnershipId.ToString("N"));
        var complete = File.ReadAllBytes(OwnerRecord(game, "Order"));
        var rows = game.Storage.GetModCollections().ToList();
        rows.Single(r => r.Name == "Order").OwnershipRoot = null;
        Assert.True(game.Storage.SetModCollections(rows));
        if (stopped != "record")
        {
            Directory.Delete(slot, true);
            File.WriteAllBytes(temporary, stopped == "torn" ? complete[..10] : complete);
            if (stopped == "folder") Directory.CreateDirectory(slot);
        }
        if (!returns) Directory.Delete(folder, true);
        game.Restart();
        MapLauncher(game);
        await game.Healthy();
        if (returns)
        {
            Assert.Null(Notes(game).Single().Reason);
            Assert.NotNull(Row(game, "Order").OwnershipRoot);
            Assert.Equal("applied", (await Apply(game)).Status);
            Unprotect(game);
            await game.Healthy();
        }
        Assert.Equal("changed", Edit(game, "delete").Status);
        Assert.Equal([CollectionPatch.Legacy("Other")], Records(game));
        Assert.False(Directory.Exists(folder));
    }

    // The folder is gone, but the record names someone else. Deleting the collection leaves it alone.
    [Fact]
    public async Task A_record_of_another_owner_stays_when_the_collection_is_deleted()
    {
        using var game = await Patched();
        var record = OwnerRecord(game, "Order");
        File.WriteAllText(record, File.ReadAllText(record).Replace(Row(game, "Order").OwnershipId.ToString(), Guid.NewGuid().ToString()));
        var before = File.ReadAllText(record);
        Directory.Delete(PatchFolder(game, "Order"), true);
        await game.Healthy();
        Assert.Equal("changed", Edit(game, "delete").Status);
        Assert.Equal(before, File.ReadAllText(record));
    }

    [Fact]
    public async Task A_record_that_cannot_be_removed_is_named()
    {
        if (!OperatingSystem.IsWindows()) return;
        using var game = await Patched();
        Directory.Delete(PatchFolder(game, "Order"), true);
        await game.Healthy();
        using (new FileStream(OwnerRecord(game, "Order"), FileMode.Open, FileAccess.Read, FileShare.Read))
        {
            var result = Edit(game, "delete");
            Assert.Equal(("changed", "left", Path.GetDirectoryName(OwnerRecord(game, "Order"))), (result.Status, result.Reason, result.Detail));
        }
        Assert.DoesNotContain(game.Storage.GetModCollections(), c => c.Name == "Order");
    }
}
