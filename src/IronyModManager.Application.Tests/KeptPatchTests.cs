using System;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading.Tasks;
using IronyModManager.IO.Common;
using IronyModManager.Models.Common;
using IronyModManager.Services.Common;
using IronyModManager.Shared;
using Xunit;

namespace IronyModManager.Application.Tests;

// A deleted collection can leave its patch behind. A collection with the same name can take it over later.
public sealed partial class GameWorkspaceProfileTests
{
    private string HistoryFile => Path.Combine(profile.FullName, "kept-patches.json");
    private KeptPatch[] History(SourceGame game)
    {
        var list = game.Workspace.ListKept(profile.FullName);
        Assert.Equal("ready", list.Status);
        return list.Patches;
    }

    private CollectionEditResult Lifecycle(SourceGame game, string operation, string name = null, string kept = null, CollectionPage page = null)
    {
        page ??= game.Page();
        return game.Workspace.EditCollection(new(Guid.NewGuid(), page.WorkspaceId, page.Stamp, "test", page.Revision, page.Active?.Id,
            operation == "create" ? null : page.Active?.Id, operation, name, Kept: kept), null, profile.FullName, () => { }, default);
    }

    private KeptDeletion Purge(SourceGame game, KeptPatch patch, string folder = null) =>
        game.Workspace.DeleteKept(profile.FullName, patch.Id, folder ?? patch.Folder, null, () => { });

    private void Open(SourceGame game, string name)
    {
        var page = game.Page();
        var target = page.Choices.Single(c => c.Name == name).Id;
        if (target == page.Active?.Id) return;
        Assert.Equal("changed", game.Workspace.SelectCollection(new(page.WorkspaceId, page.Stamp, "test", page.Revision, page.Active?.Id, target),
            null, () => { }).Status);
    }

    private static string Fix(string folder) => Path.Combine(folder, "common", "fix.txt");

    [Fact]
    public async Task A_kept_patch_stays_on_the_disk_and_a_linked_one_brings_only_itself()
    {
        using var game = await Patched();
        var before = Row(game, "Order");
        var record = File.ReadAllBytes(OwnerRecord(game, "Order"));
        Assert.Equal(0, game.Page().Kept);
        Assert.Equal("changed", Lifecycle(game, "deleteKeep").Status);
        Assert.DoesNotContain(game.Storage.GetModCollections(), c => c.Name == "Order");
        Assert.Equal("Order", File.ReadAllText(Fix(PatchFolder(game, "Order"))));
        Assert.Equal(record, File.ReadAllBytes(OwnerRecord(game, "Order")));
        var kept = Assert.Single(History(game));
        Assert.Equal(("Order", "test", "found"), (kept.Name, kept.Game, kept.Folder));
        Assert.InRange(kept.Deleted, DateTime.UtcNow.AddMinutes(-2), DateTime.UtcNow);
        Assert.Equal(1, game.Page().Kept);

        // Another name asks nothing. V1 compares names without upper and lower case.
        Assert.Equal("changed", Lifecycle(game, "create", "Fresh").Status);
        Assert.Null(game.Page().Offer);
        Assert.Equal("changed", Lifecycle(game, "create", "oRDER").Status);
        var offer = game.Page().Offer;
        Assert.Equal(kept.Id, Assert.Single(offer.Patches).Id);
        // A refresh of the page keeps the question.
        await game.Healthy();
        Assert.Equal(offer.Id, game.Page().Offer.Id);

        var linked = Lifecycle(game, "linkKept", kept: kept.Id);
        Assert.Equal(("changed", null), (linked.Status, linked.Reason));
        var row = Row(game, "oRDER");
        Assert.Equal((before.PatchDirectoryName, before.OwnershipRoot), (row.PatchDirectoryName, row.OwnershipRoot));
        Assert.NotEqual(before.OwnershipId, row.OwnershipId);
        Assert.Contains(row.OwnershipId.ToString(), File.ReadAllText(OwnerRecord(game, "Order")));
        Assert.Empty(row.Members);
        Assert.True(game.Page().Patch);
        Assert.Null(game.Page().Offer);
        Assert.False(File.Exists(HistoryFile));
        game.Restart();
        await game.Healthy();
        Assert.True(game.Page().Patch);
        Assert.Equal("changed", Change(game, "patchDelete").Status);
        Assert.False(Directory.Exists(PatchFolder(game, "Order")));
        Assert.Equal([CollectionPatch.Legacy("Other")], Records(game));
    }

    [Fact]
    public async Task A_permanent_deletion_leaves_nothing_and_a_collection_without_a_patch_has_nothing_to_keep()
    {
        using var game = await Patched();
        MapLauncher(game);
        Assert.Equal("applied", (await Apply(game)).Status);
        await game.Healthy();
        Assert.True(File.Exists(Registration(game, "Order")));
        Assert.Equal("changed", Lifecycle(game, "delete").Status);
        Assert.False(Directory.Exists(PatchFolder(game, "Order")));
        Assert.False(File.Exists(Registration(game, "Order")));
        Assert.False(File.Exists(HistoryFile));
        await game.Healthy();
        Assert.Equal("changed", Lifecycle(game, "create", "Bare").Status);
        var refused = Lifecycle(game, "deleteKeep");
        Assert.Equal(("blocked", "gone"), (refused.Status, refused.Reason));
        Assert.Contains(game.Storage.GetModCollections(), c => c.Name == "Bare");
        Assert.Equal("changed", Lifecycle(game, "delete").Status);
        Assert.False(File.Exists(HistoryFile));
    }

    [Theory]
    [InlineData("create")]
    [InlineData("rename")]
    [InlineData("duplicate")]
    [InlineData("import")]
    [InlineData("merge")]
    public async Task Every_action_that_gives_the_name_offers_the_patch_and_a_refusal_keeps_it(string action)
    {
        using var game = await Patched();
        var name = action switch { "duplicate" => "Plain (1)", "merge" => "Merged: Plain", _ => "Back" };
        Assert.Equal("changed", Lifecycle(game, "rename", name).Status);
        Assert.Equal("changed", Lifecycle(game, "deleteKeep").Status);
        await game.Healthy();
        // The new one has the two mods of the fixture, but no patch.
        Open(game, "Other");
        Assert.Equal("changed", Change(game, "patchDelete").Status);
        await game.Healthy();
        Assert.Equal("changed", Lifecycle(game, "rename", "Plain").Status);
        if (action == "import")
        {
            var file = Path.Combine(profile.FullName, "plain.zip");
            using (var output = File.Create(file))
                Assert.Equal("ready", game.Workspace.ReviewFile(Scope(game), null, profile.FullName, "native", null, null, output, default).Status);
            Assert.Equal("preview", game.Workspace.ReviewFile(Scope(game), null, profile.FullName, null, file, name, null, default).Status);
            Assert.Equal("changed", (await ApplyReviewed(game)).Status);
        }
        else if (action == "merge")
        {
            var review = ReviewMerge(game);
            Assert.Equal("preview", review.Status);
            name = review.Review.Name;
            if (name != "Merged: Plain")
            {
                // The history has the name that this locale gives to the merge.
                var text = File.ReadAllText(HistoryFile);
                File.WriteAllText(HistoryFile, text.Replace(JsonSerializer.Serialize("Merged: Plain"), JsonSerializer.Serialize(name)));
            }
            Assert.Equal("changed", (await ApplyReviewed(game)).Status);
        }
        else Assert.Equal("changed", Lifecycle(game, action, action == "duplicate" ? null : name).Status);
        await game.Healthy();
        var page = game.Page();
        Assert.Equal(name, page.Active.Name);
        var offered = Assert.Single(page.Offer.Patches);
        var members = Row(game, name).Members.Select(m => m.Descriptor).ToArray();
        var merged = Row(game, name).MergedFolderName;
        var owner = Row(game, name).OwnershipId;
        // No answer changes nothing, and the next change of this collection asks no more.
        Assert.Equal(1, page.Kept);
        Assert.Equal("changed", Lifecycle(game, "linkKept", kept: offered.Id).Status);
        var row = Row(game, name);
        Assert.Equal((merged, owner, CollectionPatch.Legacy("Order")), (row.MergedFolderName, row.OwnershipId, row.PatchDirectoryName));
        Assert.Equal(members, row.Members.Select(m => m.Descriptor));
        Assert.Equal("Order", File.ReadAllText(Fix(PatchFolder(game, "Order"))));
        Assert.Empty(History(game));
        if (action != "merge") return;
        // The proof of the merged mod still belongs to the collection, so both can be deleted together.
        await game.Healthy();
        Assert.True(game.Page().Generated);
        Assert.True(Directory.Exists(Path.Combine(game.Custom, merged)));
        Assert.Equal("preview", ReviewMerge(game, "purgeMergeKeep").Status);
        Assert.Equal("changed", (await ApplyReviewed(game)).Status);
        Assert.False(Directory.Exists(Path.Combine(game.Custom, merged)));
        Assert.DoesNotContain(game.Storage.GetModCollections(), c => c.Name == name);
        Assert.Equal((name, "found"), History(game).Select(k => (k.Name, k.Folder)).Single());
        Assert.False(File.Exists(Registration(game, "Order")));
    }

    [Fact]
    public async Task A_collection_with_a_patch_is_never_asked()
    {
        using var game = await Patched();
        Assert.Equal("changed", Lifecycle(game, "deleteKeep").Status);
        var kept = History(game).Single();
        await game.Healthy();
        Open(game, "Other");
        Assert.Equal("changed", Lifecycle(game, "rename", "Order").Status);
        Assert.Null(game.Page().Offer);
        var refused = Lifecycle(game, "linkKept", kept: kept.Id);
        Assert.Equal(("blocked", "own"), (refused.Status, refused.Reason));
        Assert.Equal("Other", File.ReadAllText(Fix(PatchFolder(game, "Other"))));
        Assert.Single(History(game));
    }

    [Fact]
    public async Task Two_patches_with_one_name_are_offered_with_their_dates()
    {
        using var game = await Patched();
        Assert.Equal("changed", Lifecycle(game, "deleteKeep").Status);
        await game.Healthy();
        Open(game, "Other");
        // The name was free, so the user is not asked for a collection that has a patch.
        Assert.Equal("changed", Lifecycle(game, "rename", "Order").Status);
        Assert.Equal("changed", Lifecycle(game, "deleteKeep").Status);
        await game.Healthy();
        Assert.Equal("changed", Lifecycle(game, "create", "Order").Status);
        var offered = game.Page().Offer.Patches;
        Assert.Equal(2, offered.Length);
        Assert.True(offered[0].Deleted >= offered[1].Deleted);
        Assert.Equal("changed", Lifecycle(game, "linkKept", kept: offered[1].Id).Status);
        Assert.Equal(CollectionPatch.Legacy("Order"), Row(game, "Order").PatchDirectoryName);
        Assert.Equal(offered[0].Id, Assert.Single(History(game)).Id);
        Assert.Equal("Other", File.ReadAllText(Fix(PatchFolder(game, "Other"))));
    }

    // Nothing is asked when the folder is not there or is not the kept one. The entry can always be removed.
    [Theory]
    [InlineData("missing", "missing")]
    [InlineData("marker", "foreign")]
    [InlineData("owner", "foreign")]
    [InlineData("places", "foreign")]
    [InlineData("link", "foreign")]
    [InlineData("disk", "unknown")]
    [InlineData("custom", "earlier")]
    public async Task A_folder_that_is_gone_or_foreign_is_neither_linked_nor_deleted(string problem, string state)
    {
        using var game = await Patched(custom: problem is "disk" or "custom");
        Assert.Equal("changed", Lifecycle(game, "deleteKeep").Status);
        await game.Healthy();
        var root = problem is "disk" or "custom" ? game.Custom : game.Local;
        var folder = Path.Combine(root, CollectionPatch.Legacy("Order"));
        var moved = Path.Combine(profile.FullName, "elsewhere");
        game.Workspace.StopSources();
        switch (problem)
        {
            case "missing": Directory.Delete(folder, true); break;
            case "marker": File.WriteAllText(Path.Combine(folder, PatchCompatibility.EmbeddedFile), "{}"); break;
            case "owner":
                var record = OwnerRecord(game, "Order");
                using (var json = JsonDocument.Parse(File.ReadAllText(record)))
                    File.WriteAllText(record, File.ReadAllText(record).Replace(json.RootElement.GetProperty("ownershipId").GetString()!, Guid.NewGuid().ToString()));
                break;
            case "places": CopyTree(folder, Path.Combine(game.Custom, CollectionPatch.Legacy("Order"))); break;
            case "link":
                Directory.Move(folder, moved);
                try { Directory.CreateSymbolicLink(folder, moved); }
                catch (IOException) { return; }
                break;
            case "disk": Directory.Move(game.Custom, moved); break;
            case "custom":
                var selected = game.Game;
                selected.CustomModDirectory = "";
                Assert.True(game.Get<IGameService>().Save(selected));
                break;
        }
        var kept = History(game).Single();
        Assert.Equal(state, kept.Folder);
        // The user learns where the folder stays, before the entry is removed.
        Assert.Equal(state == "missing" ? null : problem == "places" ? kept.Path : folder, kept.Path);
        Assert.Equal(state != "missing", kept.Path?.EndsWith(CollectionPatch.Legacy("Order")) == true);
        // What the user saw must still be true.
        Assert.Equal("stale", Purge(game, kept, "found").Status);
        if (problem is not ("disk" or "custom"))
        {
            await game.Healthy();
            Assert.Equal("changed", Lifecycle(game, "create", "Order").Status);
            Assert.Null(game.Page().Offer);
            var refused = Lifecycle(game, "linkKept", kept: kept.Id);
            Assert.Equal(("blocked", problem == "missing" ? "gone" : "foreign"), (refused.Status, refused.Reason));
        }
        Assert.Equal("changed", Purge(game, kept).Status);
        Assert.False(File.Exists(HistoryFile));
        var rest = problem switch { "missing" => null, "link" or "disk" => moved, _ => folder };
        if (problem == "disk") rest = Path.Combine(moved, CollectionPatch.Legacy("Order"));
        if (rest != null) Assert.Equal("Order", File.ReadAllText(Fix(rest)));
        Assert.True(problem != "custom" || Directory.Exists(folder));
        if (problem == "link") Directory.Delete(folder);
        if (problem == "disk") Directory.Move(moved, game.Custom);
    }

    [Fact]
    public async Task A_deletion_from_the_list_removes_the_folder_its_record_and_the_entry()
    {
        using var game = await Patched();
        Assert.Equal("changed", Lifecycle(game, "deleteKeep").Status);
        await game.Healthy();
        var kept = History(game).Single();
        using (File.Open(Fix(PatchFolder(game, "Order")), FileMode.Open, FileAccess.Read, FileShare.Read))
        {
            if (OperatingSystem.IsWindows())
            {
                // An open file stops it before anything is lost.
                var busy = Purge(game, kept);
                Assert.Equal("unavailable", busy.Status);
                Assert.Equal("found", History(game).Single().Folder);
                Assert.Empty(Directory.GetDirectories(game.Local, ".irony-stage-*"));
            }
        }
        var purged = Purge(game, kept);
        Assert.Equal(("changed", null), (purged.Status, purged.Reason));
        Assert.Equal(("blocked", "gone"), (Purge(game, kept).Status, Purge(game, kept).Reason));
        Assert.False(Directory.Exists(PatchFolder(game, "Order")));
        Assert.Equal([CollectionPatch.Legacy("Other")], Records(game));
        Assert.False(File.Exists(HistoryFile));
        Assert.Equal(0, game.Page().Kept);
    }

    [Fact]
    public async Task A_custom_folder_that_is_set_again_brings_the_patch_back()
    {
        using var game = await Patched(custom: true);
        Assert.Equal("changed", Lifecycle(game, "deleteKeep").Status);
        await game.Healthy();
        var custom = game.Custom;
        void Set(string folder)
        {
            game.Workspace.StopSources();
            game.Custom = folder;
            game.Restart();
            MapLauncher(game);
        }
        // Also an interrupted deletion waits for the folder.
        var text = File.ReadAllText(HistoryFile);
        File.WriteAllText(HistoryFile, text.Replace("\"Deleting\":false", "\"Deleting\":true"));
        Set(Directory.CreateDirectory(Path.Combine(profile.FullName, "second")).FullName);
        await game.Healthy();
        Assert.Equal("earlier", History(game).Single().Folder);
        Assert.Equal("changed", Lifecycle(game, "create", "Order").Status);
        Assert.Null(game.Page().Offer);
        var refused = Lifecycle(game, "linkKept", kept: History(game).Single().Id);
        Assert.Equal(("blocked", "gone"), (refused.Status, refused.Reason));
        Set(custom);
        // The first scan only accepts the changed settings, and the next start settles the patch.
        await game.Healthy();
        game.Workspace.RecoverCollectionWork(profile.FullName);
        Assert.Equal("found", History(game).Single().Folder);
        var again = Lifecycle(game, "linkKept", kept: History(game).Single().Id);
        Assert.Equal(("changed", null), (again.Status, again.Reason));
        Assert.True(game.Page().Patch);
    }

    // The start settles only the open game. The list must delete what an earlier stop left of another one.
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task The_list_ends_a_deletion_that_stopped_before(bool aside)
    {
        using var game = await Patched();
        var owner = Row(game, "Order").OwnershipId;
        Assert.Equal("changed", Lifecycle(game, "deleteKeep").Status);
        await game.Healthy();
        game.Workspace.StopSources();
        File.WriteAllText(HistoryFile, File.ReadAllText(HistoryFile).Replace("\"Deleting\":false", "\"Deleting\":true"));
        if (aside) Directory.Move(PatchFolder(game, "Order"), Path.Combine(game.Local, ".irony-stage-" + owner.ToString("N")));
        var purged = Purge(game, History(game).Single());
        Assert.Equal(("changed", null), (purged.Status, purged.Reason));
        Assert.False(Directory.Exists(PatchFolder(game, "Order")));
        Assert.Empty(Directory.GetDirectories(game.Local, ".irony-stage-*"));
        Assert.Equal([CollectionPatch.Legacy("Other")], Records(game));
        Assert.False(File.Exists(HistoryFile));
    }

    [Fact]
    public async Task A_link_that_stops_halfway_leaves_a_collection_that_can_be_saved()
    {
        if (!OperatingSystem.IsWindows()) return;
        using var game = await Patched();
        game.Workspace.WorkingStatus(profile.FullName, false);
        Assert.Equal("changed", Lifecycle(game, "deleteKeep").Status);
        await game.Healthy();
        // The other collection had a patch, and its folder was deleted by hand.
        Open(game, "Other");
        Assert.Equal("changed", Lifecycle(game, "rename", "Order").Status);
        game.Workspace.StopSources();
        Directory.Delete(PatchFolder(game, "Other"), true);
        await game.Healthy();
        var kept = History(game).Single();
        using (File.Open(OwnerRecord(game, "Order"), FileMode.Open, FileAccess.Read, FileShare.Read))
            Assert.Equal("failed", Lifecycle(game, "linkKept", kept: kept.Id).Status);
        Assert.Null(Row(game, "Order").OwnershipRoot);
        MembershipChange change = new(game.Scan, [], [1]);
        var page = game.Page();
        Assert.Equal("changed", game.Workspace.EditCollection(new(Guid.NewGuid(), page.WorkspaceId, page.Stamp, "test", page.Revision,
            page.Active.Id, page.Active.Id, "remove", null, change), null, profile.FullName, () => { }, default).Status);
        Assert.Equal("saved", game.Workspace.WorkingStatus(profile.FullName, true).State);
        Assert.False(File.Exists(Path.Combine(profile.FullName, "working-collection.bin")));
        Assert.Equal("changed", Lifecycle(game, "linkKept", kept: kept.Id).Status);
        Assert.Equal("Order", File.ReadAllText(Fix(PatchFolder(game, "Order"))));
        Assert.True(game.Page().Patch);
        Assert.Empty(History(game));
    }

    // The game and its launcher see a patch through this file, and Apply writes it only for the open collection.
    [Theory]
    [InlineData(ModDescriptorType.DescriptorMod)]
    [InlineData(ModDescriptorType.JsonMetadata)]
    [InlineData(ModDescriptorType.JsonMetadataV2)]
    public async Task A_kept_patch_is_never_in_the_game(ModDescriptorType type)
    {
        using var game = await Patched(type);
        var file = type == ModDescriptorType.DescriptorMod ? Registration(game, "Order") : Path.Combine(PatchFolder(game, "Order"), ".metadata", "metadata.json");
        var list = Path.Combine(game.Data, Launcher(type));
        Assert.Equal("applied", (await Apply(game)).Status);
        await game.Healthy();
        Assert.True(File.Exists(file));
        Assert.Contains(CollectionPatch.Legacy("Order"), File.ReadAllText(list));
        var answer = Lifecycle(game, "deleteKeep");
        Assert.Equal(("changed", null), (answer.Status, answer.Reason));
        Assert.False(File.Exists(file));
        await game.Healthy();
        // As in v1, a folder with this name is a patch and never an installed mod.
        Assert.Equal(["one", "two"], (await game.Get<IModService>().RefreshInstalledModsReadOnlyAsync(game.Game)).Mods.Select(m => m.Name.ToLowerInvariant()).Order());
        Open(game, "Other");
        Assert.Equal("applied", (await Apply(game)).Status);
        Assert.DoesNotContain(CollectionPatch.Legacy("Order"), File.ReadAllText(list));
        Assert.False(File.Exists(file));
        await game.Healthy();
        // The same name uses the patch again, and Apply writes the file again.
        var members = Row(game, "Other").Members;
        Assert.Equal("changed", Lifecycle(game, "create", "Order").Status);
        Assert.Equal("changed", Lifecycle(game, "linkKept", kept: game.Page().Offer.Patches.Single().Id).Status);
        var rows = game.Storage.GetModCollections().ToList();
        rows.Single(r => r.Name == "Order").Members = [.. members];
        Assert.True(game.Storage.SetModCollections(rows));
        game.Restart();
        MapLauncher(game);
        await game.Healthy();
        Assert.Equal("applied", (await Apply(game)).Status);
        Assert.Contains(CollectionPatch.Legacy("Order"), File.ReadAllText(list));
        Assert.True(File.Exists(file));
        Unprotect(game);
    }

    // Each stop is a state that a crash can leave. The next start ends or takes back what began, and the patch is never lost.
    [Theory]
    [InlineData("entry")]
    [InlineData("registration")]
    [InlineData("intent")]
    [InlineData("handed")]
    [InlineData("linked")]
    [InlineData("deleting")]
    [InlineData("aside")]
    [InlineData("half")]
    [InlineData("emptied")]
    [InlineData("removed")]
    [InlineData("released")]
    public async Task A_stop_between_two_steps_is_settled_at_the_next_start(string stop)
    {
        using var game = await Patched();
        MapLauncher(game);
        Assert.Equal("applied", (await Apply(game)).Status);
        await game.Healthy();
        var registration = File.ReadAllBytes(Registration(game, "Order"));
        var folder = PatchFolder(game, "Order");
        var owner = Row(game, "Order").OwnershipId;
        var ownerFile = OwnerRecord(game, "Order");
        var rows = game.Storage.GetModCollections().ToList();
        Assert.Equal("changed", Lifecycle(game, "deleteKeep").Status);
        await game.Healthy();
        Assert.Equal("changed", Lifecycle(game, "create", "Order").Status);
        game.Workspace.StopSources();
        var fresh = Row(game, "Order");
        var aside = Path.Combine(game.Local, ".irony-stage-" + owner.ToString("N"));
        void Entry(Guid? next, bool deleting)
        {
            var text = File.ReadAllText(HistoryFile);
            text = text.Replace("\"Next\":null", "\"Next\":" + (next == null ? "null" : $"\"{next}\"")).Replace("\"Deleting\":false", "\"Deleting\":" + (deleting ? "true" : "false"));
            File.WriteAllText(HistoryFile, text);
        }
        void Hand() => File.WriteAllText(ownerFile, File.ReadAllText(ownerFile).Replace(owner.ToString(), fresh.OwnershipId.ToString()));
        var unfinished = Path.Combine(Control(game), ".commit-" + fresh.OwnershipId.ToString("N"));
        switch (stop)
        {
            case "entry": Assert.True(game.Storage.SetModCollections(rows)); break;
            case "registration": File.WriteAllBytes(Registration(game, "Order"), registration); break;
            case "intent": Entry(fresh.OwnershipId, false); File.WriteAllText(unfinished, "{"); break;
            case "handed": Entry(fresh.OwnershipId, false); Hand(); break;
            case "linked":
                Entry(fresh.OwnershipId, false);
                Hand();
                var now = game.Storage.GetModCollections().ToList();
                (now.Single(r => r.Name == "Order").PatchDirectoryName, now.Single(r => r.Name == "Order").OwnershipRoot) =
                    (CollectionPatch.Legacy("Order"), rows.Single(r => r.Name == "Order").OwnershipRoot);
                Assert.True(game.Storage.SetModCollections(now));
                break;
            case "deleting": Entry(null, true); break;
            default:
                Entry(null, true);
                Directory.Move(folder, aside);
                if (stop == "half") File.Delete(Fix(aside));
                if (stop == "emptied") { Directory.Delete(aside, true); Directory.CreateDirectory(aside); }
                if (stop is "removed" or "released") Directory.Delete(aside, true);
                if (stop == "released") Directory.Delete(Path.GetDirectoryName(ownerFile)!, true);
                break;
        }
        game.Restart();
        // The game is known only after its registration, as at a real start.
        game.Workspace.RecoverCollectionWork(profile.FullName);
        await game.Healthy();
        Assert.False(File.Exists(unfinished));
        Assert.Empty(Directory.GetDirectories(game.Local, ".irony-stage-*"));
        var gone = stop is "aside" or "half" or "emptied" or "removed" or "released";
        var used = stop is "entry" or "linked";
        Assert.Equal(!gone, File.Exists(Fix(folder)));
        Assert.Equal(!gone && !used, File.Exists(HistoryFile));
        Assert.Equal(!gone, Records(game).Contains(CollectionPatch.Legacy("Order")));
        if (stop != "entry") Assert.False(File.Exists(Registration(game, "Order")));
        if (used) Assert.True(game.Page().Patch);
        if (gone || used) return;
        Open(game, "Order");
        Assert.Equal("changed", Lifecycle(game, "linkKept", kept: History(game).Single().Id).Status);
        Assert.Equal("Order", File.ReadAllText(Fix(folder)));
        Assert.True(game.Page().Patch);
    }

    [Fact]
    public async Task Ten_rounds_of_keeping_and_linking_leave_no_record()
    {
        using var game = await Patched();
        var control = Records(game).Length;
        var files = Directory.GetFiles(profile.FullName).Select(Path.GetFileName).Order().ToArray();
        for (var i = 0; i < 10; i++)
        {
            Assert.Equal("changed", Lifecycle(game, "deleteKeep").Status);
            Assert.Equal("changed", Lifecycle(game, "create", "Order").Status);
            Assert.Equal("changed", Lifecycle(game, "linkKept", kept: game.Page().Offer.Patches.Single().Id).Status);
            Assert.True(game.Page().Patch);
            if (i % 5 == 0) await game.Healthy();
        }
        Assert.Equal("Order", File.ReadAllText(Fix(PatchFolder(game, "Order"))));
        Assert.Equal(control, Records(game).Length);
        Assert.Empty(Directory.GetFileSystemEntries(game.Local, ".irony-stage-*"));
        Assert.Equal(files, Directory.GetFiles(profile.FullName).Select(Path.GetFileName).Order());
    }

    [Fact]
    public async Task None_of_it_enters_Undo()
    {
        using var game = await Patched();
        Assert.Equal("changed", Lifecycle(game, "deleteKeep").Status);
        await game.Healthy();
        Assert.False(game.Page().CanUndo);
        Open(game, "Other");
        Assert.Equal("changed", Change(game, "patchDelete").Status);
        await game.Healthy();
        Assert.Equal("changed", Lifecycle(game, "rename", "Order").Status);
        MembershipChange change = new(game.Scan, [], [1]);
        var page = game.Page();
        Assert.Equal("changed", game.Workspace.EditCollection(new(Guid.NewGuid(), page.WorkspaceId, page.Stamp, "test", page.Revision,
            page.Active.Id, page.Active.Id, "remove", null, change), null, profile.FullName, () => { }, default).Status);
        Assert.True(game.Page().CanUndo);
        Assert.Equal("changed", Lifecycle(game, "linkKept", kept: History(game).Single().Id).Status);
        // The steps stay, and none of them takes the patch away.
        Assert.True(game.Page().CanUndo);
        Assert.Equal("changed", Change(game, "undo").Status);
        Assert.Equal((2, true), (game.Page().Active.Count, game.Page().Patch));
        Assert.Equal(CollectionPatch.Legacy("Order"), Row(game, "Order").PatchDirectoryName);
    }

    [Fact]
    public async Task A_moved_data_folder_keeps_the_kept_patch()
    {
        using var game = await Patched();
        Assert.Equal("changed", Lifecycle(game, "deleteKeep").Status);
        await game.Healthy();
        game.Workspace.StopSources();
        var target = Path.Combine(profile.FullName, "restored");
        CopyTree(game.Data, target);
        Directory.Delete(game.Data, true);
        game.Data = target;
        game.Local = Path.Combine(target, "mod");
        game.Restart();
        MapLauncher(game);
        await game.Healthy();
        Assert.Equal("found", History(game).Single().Folder);
        Assert.Equal("changed", Lifecycle(game, "create", "Order").Status);
        Assert.Equal("changed", Lifecycle(game, "linkKept", kept: game.Page().Offer.Patches.Single().Id).Status);
        Assert.True(game.Page().Patch);
        Assert.Equal(PatchCompatibility.RootId(game.Local), Row(game, "Order").OwnershipRoot);
        Assert.Equal("changed", Lifecycle(game, "deleteKeep").Status);
        Assert.Equal("changed", Purge(game, History(game).Single()).Status);
        Assert.False(Directory.Exists(PatchFolder(game, "Order")));
    }

    [Fact]
    public async Task A_locked_game_changes_nothing()
    {
        using var game = await Patched();
        Assert.Equal("changed", Lifecycle(game, "deleteKeep").Status);
        await game.Healthy();
        var kept = History(game).Single();
        Assert.Equal("changed", Lifecycle(game, "create", "Order").Status);
        Assert.NotNull(game.Page().Offer);
        var safety = game.Get<IGameStateSafetyService>();
        safety.Lock(game.Game, GameStateLockReason.WriteAccessFailure, game.Data);
        // A locked game has no current scan.
        CollectionPage Page() => game.Workspace.BrowseCollections(new(game.Context.WorkspaceId, game.Context.Stamp, "test", 0, null, null, 0, "",
            "order", false, 0, 80, []), null, default);
        var refused = Lifecycle(game, "linkKept", kept: kept.Id, page: Page());
        Assert.Equal(("blocked", "locked"), (refused.Status, refused.Reason));
        var purge = Purge(game, kept);
        Assert.Equal(("blocked", "locked"), (purge.Status, purge.Reason));
        Assert.Equal("changed", Lifecycle(game, "rename", "Later", page: Page()).Status);
        Assert.Equal("changed", Lifecycle(game, "rename", "Order", page: Page()).Status);
        Assert.Null(Page().Offer);
        var other = Page();
        Assert.Equal("changed", game.Workspace.SelectCollection(new(other.WorkspaceId, other.Stamp, "test", other.Revision, other.Active.Id,
            other.Choices.Single(c => c.Name == "Other").Id), null, () => { }).Status);
        var delete = Lifecycle(game, "deleteKeep", page: Page());
        Assert.Equal(("blocked", "locked"), (delete.Status, delete.Reason));
        Assert.Single(History(game));
        Assert.True(Directory.Exists(PatchFolder(game, "Order")));
        Assert.True(Directory.Exists(PatchFolder(game, "Other")));
    }

    // The link brings a patch from the data folder to a merge in the custom folder.
    [Fact]
    public async Task A_merge_with_its_patch_in_another_folder_says_why_it_stays()
    {
        using var game = await Patched();
        Assert.Equal("changed", Lifecycle(game, "deleteKeep").Status);
        await game.Healthy();
        Open(game, "Other");
        Assert.Equal("preview", ReviewMerge(game).Status);
        Assert.Equal("changed", (await ApplyReviewed(game)).Status);
        await game.Healthy();
        Assert.Equal("changed", Lifecycle(game, "rename", "Order").Status);
        Assert.Equal("changed", Lifecycle(game, "linkKept", kept: History(game).Single().Id).Status);
        await game.Healthy();
        var merged = Path.Combine(game.Custom, Row(game, "Order").MergedFolderName);
        Assert.Equal(("apart", null), Record.Exception(() => ReviewMerge(game, "purgeMerge")).Cause());
        Assert.True(Directory.Exists(merged));
        Assert.True(Directory.Exists(PatchFolder(game, "Order")));
        // The way that the message names.
        Assert.Equal("preview", ReviewMerge(game, "purgeMergeKeep").Status);
        Assert.Equal("changed", (await ApplyReviewed(game)).Status);
        Assert.False(Directory.Exists(merged));
        await game.Healthy();
        Assert.Equal("changed", Purge(game, History(game).Single()).Status);
        Assert.False(Directory.Exists(PatchFolder(game, "Order")));
    }

    // A merge goes away with its patch, but another program holds the file that shows the patch to the launcher.
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task A_descriptor_that_stays_after_the_deletion_of_a_merge_is_told(bool keep)
    {
        if (!OperatingSystem.IsWindows()) return;
        // One deletion covers one mod folder, so a patch that goes too lies where the merge is written.
        using var game = await Patched(custom: !keep);
        Assert.Equal("changed", Lifecycle(game, "deleteKeep").Status);
        await game.Healthy();
        Open(game, "Other");
        Assert.Equal("preview", ReviewMerge(game).Status);
        Assert.Equal("changed", (await ApplyReviewed(game)).Status);
        await game.Healthy();
        Assert.Equal("changed", Lifecycle(game, "rename", "Order").Status);
        Assert.Equal("changed", Lifecycle(game, "linkKept", kept: History(game).Single().Id).Status);
        await game.Healthy();
        Assert.Equal("applied", (await Apply(game)).Status);
        await game.Healthy();
        var file = Registration(game, "Order");
        var merged = Path.Combine(game.Custom, Row(game, "Order").MergedFolderName);
        Assert.True(File.Exists(file));
        Assert.Equal("preview", ReviewMerge(game, keep ? "purgeMergeKeep" : "purgeMerge").Status);
        FileOperation answer;
        using (File.Open(file, FileMode.Open, FileAccess.Read, FileShare.Read)) answer = await ApplyReviewed(game);
        Assert.Equal(("changed", "registered", file), (answer.Status, answer.Reason, answer.Detail));
        Assert.True(File.Exists(file));
        Assert.DoesNotContain(game.Storage.GetModCollections(), c => c.Name == "Order");
        Assert.False(Directory.Exists(merged));
        Assert.Equal(keep, Directory.Exists(Path.Combine(keep ? game.Local : game.Custom, CollectionPatch.Legacy("Order"))));
        if (keep)
        {
            // Refresh and the next start remove it for a kept patch.
            game.Workspace.RecoverCollectionWork(profile.FullName);
            Assert.False(File.Exists(file));
        }
        else File.SetAttributes(file, FileAttributes.Normal);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task A_list_that_cannot_be_used_stops_the_deletion_of_a_merge_with_its_reason(bool late)
    {
        using var game = await Patched();
        Assert.Equal("changed", Lifecycle(game, "deleteKeep").Status);
        await game.Healthy();
        Open(game, "Other");
        Assert.Equal("preview", ReviewMerge(game).Status);
        Assert.Equal("changed", (await ApplyReviewed(game)).Status);
        await game.Healthy();
        Assert.Equal("changed", Lifecycle(game, "rename", "Order").Status);
        Assert.Equal("changed", Lifecycle(game, "linkKept", kept: History(game).Single().Id).Status);
        await game.Healthy();
        var folder = Path.Combine(game.Custom, Row(game, "Order").MergedFolderName);
        if (late)
        {
            Assert.Equal("preview", ReviewMerge(game, "purgeMergeKeep").Status);
            File.WriteAllText(HistoryFile, "{");
            var answer = await ApplyReviewed(game);
            Assert.Equal(("destination", "history", HistoryFile), (answer.Status, answer.Reason, answer.Detail));
        }
        else
        {
            File.WriteAllText(HistoryFile, "{");
            Assert.Equal(("history", HistoryFile), Record.Exception(() => ReviewMerge(game, "purgeMergeKeep")).Cause());
        }
        Assert.False(game.Workspace.RecoveryRequired);
        Assert.True(Directory.Exists(folder), folder);
        Assert.Contains(game.Storage.GetModCollections(), c => c.Name == "Order");
        File.Delete(HistoryFile);
        await game.Healthy();
        Assert.Equal("preview", ReviewMerge(game, "purgeMergeKeep").Status);
        Assert.Equal("changed", (await ApplyReviewed(game)).Status);
        Assert.False(Directory.Exists(folder));
        Assert.Equal("found", History(game).Single().Folder);
    }

    [Theory]
    [InlineData("{")]
    [InlineData("{\"IronyFormat\":\"irony-kept-patches\",\"IronyFormatVersion\":2,\"Entries\":[]}")]
    public async Task A_history_that_cannot_be_read_is_never_replaced(string text)
    {
        using var game = await Patched();
        File.WriteAllText(HistoryFile, text);
        await game.Healthy();
        Assert.Equal(-1, game.Page().Kept);
        Assert.Equal(("unreadable", HistoryFile), (game.Workspace.ListKept(profile.FullName).Status, game.Workspace.ListKept(profile.FullName).Detail));
        var refused = Lifecycle(game, "deleteKeep");
        Assert.Equal(("unavailable", "history"), (refused.Status, refused.Reason));
        Assert.Contains(game.Storage.GetModCollections(), c => c.Name == "Order");
        Assert.Equal("changed", Lifecycle(game, "create", "Fresh").Status);
        Assert.Equal(text, File.ReadAllText(HistoryFile));
        Assert.True(File.Exists(Fix(PatchFolder(game, "Order"))));
    }
}
