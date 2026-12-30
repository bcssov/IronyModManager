using System;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using IronyModManager.IO.Common;
using IronyModManager.Models.Common;
using IronyModManager.Services.Common;
using IronyModManager.Storage.Common;
using Xunit;

namespace IronyModManager.Application.Tests;

public sealed partial class GameWorkspaceProfileTests
{
    // One game with two mods, a collection with a patch and the merge of that collection.
    private sealed class MovedGame : IDisposable
    {
        private readonly GameWorkspaceProfileTests owner;
        private string link;

        public MovedGame(GameWorkspaceProfileTests owner, ModDescriptorType type = ModDescriptorType.DescriptorMod, bool custom = false)
        {
            this.owner = owner;
            Type = type;
            Game = new(owner, type, custom: custom, box: "box");
            Mod("rel", "mod/rel");
            Mod("abs", Path.Combine(Game.Local, "abs"));
            var row = Row("Order", true);
            Assert.True(Game.Storage.SetModCollections([row]));
            var rows = Game.Storage.GetModCollections().ToList();
            Assert.Null(rows[0].OwnershipRoot);
            owner.PatchOf(Game, rows[0]);
            Assert.True(Game.Storage.SetModCollections(rows));
            Start();
        }

        public SourceGame Game { get; }
        public ModDescriptorType Type { get; }
        public IModCollection Order => Find("Order");
        public string Patch => Path.Combine(Game.Local, Order.PatchDirectoryName);
        public string Record => Path.Combine(Game.Local, PatchCompatibility.OwnershipDirectory, Order.PatchDirectoryName, PatchCompatibility.OwnerFile);
        private bool Json => Type != ModDescriptorType.DescriptorMod;

        public IModCollection Find(string name) => Game.Storage.GetModCollections().Single(r => r.Name == name);

        public IModCollection Row(string name, bool selected)
        {
            var row = Game.Get<IModCollection>();
            row.Game = "Fixture";
            row.Name = name;
            row.IsSelected = selected;
            row.Mods = Json ? ["irony-mod/rel.json", "irony-mod/abs.json"] : ["mod/rel.mod", "mod/abs.mod"];
            row.ModNames = ["rel", "abs"];
            row.ModPaths = ["", ""];
            return row;
        }

        private void Mod(string leaf, string path)
        {
            var folder = Path.Combine(Game.Local, leaf);
            if (Json) Game.Add(Game.Local, leaf);
            Directory.CreateDirectory(Path.Combine(folder, "common"));
            File.WriteAllText(Path.Combine(folder, "common", leaf + ".txt"), leaf);
            if (Json) return;
            File.WriteAllText(Path.Combine(folder, "descriptor.mod"), $"name=\"{leaf}\"\n");
            File.WriteAllText(Path.Combine(Game.Local, leaf + ".mod"), $"name=\"{leaf}\"\npath=\"{path.Replace('\\', '/')}\"\n");
        }

        public void Start()
        {
            MapLauncher(Game);
            Game.Restart();
            MapLauncher(Game);
        }

        public async Task Merge()
        {
            await Select(Game, "Order");
            Assert.Equal("preview", owner.ReviewMerge(Game).Status);
            Assert.Equal("changed", (await owner.ApplyReviewed(Game)).Status);
            await Select(Game, "Order");
        }

        // The copy gets new folder identities, as on another disk or from a backup.
        public void Move(string how, bool open = true)
        {
            Game.Workspace.StopSources();
            Game.Dispose();
            var from = how == "mod" ? Game.Local : Game.Data;
            var to = Path.Combine(owner.profile.FullName, "moved");
            CopyTree(from, to);
            Writable(from);
            if (how == "contents")
            {
                // Restored into the existing mod folder, which keeps its own identity.
                foreach (var entry in new DirectoryInfo(Game.Local).GetFileSystemInfos())
                    if (entry is DirectoryInfo folder) folder.Delete(true); else entry.Delete();
                CopyTree(Path.Combine(to, "mod"), Game.Local);
            }
            else if (how is "restored" or "mod")
            {
                Directory.Delete(from, true);
                CopyTree(to, from);
            }
            else
            {
                Directory.Move(from, from + "-old");
                if (how == "link") Link(link = from, to);
                else Use(to);
            }
            if (open) Open();
        }

        public void Open()
        {
            Game.Start();
            MapLauncher(Game);
        }

        public void Use(string data)
        {
            Game.Data = data;
            Game.Local = Path.Combine(data, "mod");
        }

        public (string Status, FileReview Review) Export(string format, string file)
        {
            using var output = File.Create(file);
            var result = Game.Workspace.ReviewFile(Scope(Game), null, owner.profile.FullName, format, null, null, output, default);
            return (result.Status, result.Review);
        }

        public string Edit(string operation, string name = null, MembershipChange change = null)
        {
            var page = Game.Page();
            return Game.Workspace.EditCollection(new(Guid.NewGuid(), page.WorkspaceId, page.Stamp, "test", page.Revision, page.Active.Id, page.Active.Id,
                operation, name, change), null, owner.profile.FullName, () => { }, default).Status;
        }

        public async Task<string> Run()
        {
            var page = Game.Page();
            return (await Game.Workspace.RunAsync(new(page.WorkspaceId, "test", page.Revision, Game.Scan, page.Inspection), null,
                owner.profile.FullName, "apply", null, () => { }, _ => { }, default)).Status;
        }

        private static void Writable(string root)
        {
            foreach (var file in Directory.GetFiles(root, "*", SearchOption.AllDirectories)) File.SetAttributes(file, FileAttributes.Normal);
        }

        public void Dispose()
        {
            Game.Dispose();
            if (link != null) Unlink(link);
            foreach (var root in new[] { "box", "moved" }.Select(p => Path.Combine(owner.profile.FullName, p)).Where(Directory.Exists)) Writable(root);
        }
    }

    [Theory]
    [InlineData("path")]
    [InlineData("link")]
    [InlineData("restored")]
    public async Task A_moved_or_restored_data_folder_keeps_its_patch(string how)
    {
        using var moved = new MovedGame(this);
        var game = moved.Game;
        await game.Healthy();
        // An installed descriptor with the old path must not survive the next Apply.
        Assert.Equal("applied", await moved.Run());
        var before = moved.Order.OwnershipRoot;
        moved.Move(how);

        await game.Healthy();
        Assert.NotEqual(before, moved.Order.OwnershipRoot);
        Assert.Equal(PatchCompatibility.RootId(game.Local), moved.Order.OwnershipRoot);

        Assert.Equal("applied", await moved.Run());
        // v1 writes the absolute path of the patch below the configured data folder.
        Assert.Contains("path=\"" + moved.Patch.Replace('\\', '/') + "\"",
            File.ReadAllText(Path.Combine(game.Local, moved.Order.PatchDirectoryName + ".mod")));
        Assert.Contains("mod/" + moved.Order.PatchDirectoryName + ".mod", File.ReadAllText(Path.Combine(game.Data, "dlc_load.json")));

        await game.Healthy();
        var file = Path.Combine(profile.FullName, "patch.zip");
        var export = moved.Export("native", file);
        Assert.Equal(("ready", true), (export.Status, export.Review.Patch));
        Assert.Equal("preview", game.Workspace.ReviewFile(Scope(game), null, profile.FullName, null, file, "Order", null, default).Status);
        Assert.Equal("changed", (await ApplyReviewed(game)).Status);
        await Select(game, "Order");
        Assert.Equal("changed", moved.Edit("duplicate"));
        await Select(game, "Order");
        var patch = moved.Patch;
        Assert.Equal("changed", moved.Edit("delete"));
        Assert.False(Directory.Exists(patch));

        // Nothing is left to correct, so another start writes nothing.
        await Select(game, "Order (1)");
        game.Restart();
        var store = File.ReadAllBytes(StoreFile);
        await game.Healthy();
        Assert.Equal(store, File.ReadAllBytes(StoreFile));
    }

    [Theory]
    [InlineData("path", "purgeMerge")]
    [InlineData("link", "purgeMerge")]
    [InlineData("restored", "purgeMerge")]
    [InlineData("link", "merge")]
    [InlineData("restored", "merge")]
    [InlineData("contents", "purgeMerge")]
    [InlineData("contents", "merge")]
    [InlineData("contents", "changed")]
    [InlineData("contents", "missing")]
    [InlineData("mod", "purgeMerge", ModDescriptorType.DescriptorMod, true)]
    [InlineData("mod", "merge", ModDescriptorType.DescriptorMod, true)]
    [InlineData("mod", "descriptor", ModDescriptorType.DescriptorMod, true)]
    [InlineData("restored", "purgeMerge", ModDescriptorType.JsonMetadata)]
    [InlineData("restored", "merge", ModDescriptorType.JsonMetadataV2)]
    [InlineData("restored", "changed")]
    [InlineData("restored", "descriptor")]
    [InlineData("restored", "missing")]
    public async Task A_moved_or_restored_merge_is_proven_by_its_content(string how, string action, ModDescriptorType type = ModDescriptorType.DescriptorMod,
        bool custom = false)
    {
        using var moved = new MovedGame(this, type, custom);
        var game = moved.Game;
        await game.Healthy();
        await moved.Merge();
        var name = game.Storage.GetModCollections().Single(r => r.Name != "Order").Name;
        var merged = moved.Find(name).MergedFolderName;
        moved.Move(how, false);
        // With a custom folder the merge sits there, and only its registration moves with the data folder.
        var folder = Path.Combine(custom ? game.Custom : game.Local, merged);
        Assert.True(Directory.Exists(folder));
        var descriptor = Directory.GetFiles(game.Local, "*.mod").SingleOrDefault(f => Path.GetFileName(f).StartsWith("Merged", StringComparison.OrdinalIgnoreCase));
        // JSON games register nothing.
        Assert.Equal(type == ModDescriptorType.DescriptorMod, descriptor != null);
        switch (action)
        {
            case "changed": File.AppendAllText(Path.Combine(folder, "common", "rel.txt"), "x"); break;
            case "descriptor": File.AppendAllText(descriptor, "\n# x"); break;
            case "missing": Directory.Delete(folder, true); break;
        }
        moved.Open();
        await Select(game, action == "purgeMerge" ? name : "Order");
        var tree = game.Tree();
        var record = Directory.GetFiles(profile.FullName, "merged-*.json").Single();
        var receipt = File.ReadAllBytes(record);

        if (action is "purgeMerge" or "merge")
        {
            Assert.Equal("preview", ReviewMerge(game, action).Status);
            // Reviewing alone writes nothing.
            Assert.Equal(receipt, File.ReadAllBytes(record));
            Assert.Equal("changed", (await ApplyReviewed(game)).Status);
            Assert.Equal(action == "merge", Directory.Exists(folder));
            if (descriptor != null) Assert.Equal(action == "merge", File.Exists(descriptor));
            Assert.Equal(action == "merge", File.Exists(record));
            return;
        }
        Assert.Throws<Shared.PatchMismatchException>(() => ReviewMerge(game));
        Assert.Equal(tree, game.Tree());
        Assert.Equal(receipt, File.ReadAllBytes(record));
    }

    [Theory]
    [InlineData("owner")]
    [InlineData("pending")]
    [InlineData("broken-record")]
    [InlineData("no-record")]
    [InlineData("marker")]
    [InlineData("link")]
    [InlineData("shared")]
    [InlineData("two-roots")]
    public async Task A_moved_patch_without_exact_proof_is_refused_and_nothing_changes(string kind)
    {
        using var moved = new MovedGame(this, custom: kind == "two-roots");
        var game = moved.Game;
        await game.Healthy();
        var stored = moved.Order.OwnershipRoot;
        var rows = game.Storage.GetModCollections().ToList();
        moved.Move("path", false);
        var leaf = rows[0].PatchDirectoryName;
        var patch = Path.Combine(game.Local, leaf);
        var record = Path.Combine(game.Local, PatchCompatibility.OwnershipDirectory, leaf, PatchCompatibility.OwnerFile);
        var text = File.ReadAllText(record);
        switch (kind)
        {
            case "owner": File.WriteAllText(record, text.Replace(rows[0].OwnershipId.ToString(), Guid.NewGuid().ToString())); break;
            case "pending": File.WriteAllText(record, text.Replace("committed", "pending")); break;
            case "broken-record": File.WriteAllText(record, "{"); break;
            case "no-record": File.Delete(record); break;
            case "marker": File.Delete(Path.Combine(patch, PatchCompatibility.EmbeddedFile)); break;
            case "two-roots": CopyTree(patch, Path.Combine(game.Custom, leaf)); break;
            case "link":
                Directory.Move(patch, Path.Combine(profile.FullName, "away"));
                Link(patch, Path.Combine(profile.FullName, "away"));
                break;
        }
        moved.Open();
        if (kind == "shared")
        {
            rows = game.Storage.GetModCollections().ToList();
            var other = moved.Row("Other", false);
            other.MergedFolderName = leaf;
            rows.Add(other);
            Assert.True(game.Storage.SetModCollections(rows));
            game.Restart();
        }
        try
        {
            // Taking the lock may add its own file, which also changes the time of the folder around it.
            string[] Files() => [.. new[] { game.Data, game.Custom }.Where(r => r != "")
                .SelectMany(r => Directory.EnumerateFiles(r, "*", SearchOption.AllDirectories)).Order(StringComparer.Ordinal)
                .Where(f => Path.GetFileName(f) != PatchCompatibility.LockFile).Select(f => f + Convert.ToHexString(File.ReadAllBytes(f)))];
            var tree = Files();
            await game.Healthy();
            Assert.Equal(stored, moved.Order.OwnershipRoot);
            if (kind is not ("link" or "two-roots"))
            {
                Assert.Equal("mismatch", await moved.Run());
                Assert.Throws<Shared.PatchMismatchException>(() => moved.Export("native", Path.Combine(profile.FullName, "no.zip")));
                Assert.Contains(moved.Edit("delete"), new[] { "mismatch", "blocked" });
            }
            else Assert.NotEqual("changed", moved.Edit("delete"));
            Assert.Equal(stored, moved.Order.OwnershipRoot);
            Assert.Equal(tree, Files());
        }
        finally { if (kind == "link") Unlink(patch); }
    }

    [Theory]
    [InlineData(ModDescriptorType.DescriptorMod)]
    [InlineData(ModDescriptorType.JsonMetadata)]
    [InlineData(ModDescriptorType.JsonMetadataV2)]
    public async Task A_data_folder_can_move_away_and_back(ModDescriptorType type)
    {
        using var moved = new MovedGame(this, type);
        var game = moved.Game;
        await game.Healthy();
        var (home, first) = (game.Data, moved.Order.OwnershipRoot);
        moved.Move("path");
        await game.Healthy();
        var second = moved.Order.OwnershipRoot;
        Assert.NotEqual(first, second);
        Assert.Equal("applied", await moved.Run());

        game.Dispose();
        Directory.Move(home + "-old", home);
        moved.Use(home);
        moved.Open();
        await game.Healthy();
        Assert.Equal(first, moved.Order.OwnershipRoot);
        Assert.Equal("applied", await moved.Run());
    }

    [Fact]
    public async Task Only_the_selected_game_is_checked()
    {
        using var moved = new MovedGame(this);
        var game = moved.Game;
        await game.Healthy();
        var stored = moved.Order.OwnershipRoot;
        var rows = game.Storage.GetModCollections().ToList();
        var other = moved.Row("Other", true);
        other.Game = "Another";
        rows.Add(other);
        Assert.True(game.Storage.SetModCollections(rows));
        // Its own proven patch in the same mod folder, so only the game keeps it from being accepted.
        rows = game.Storage.GetModCollections().ToList();
        PatchOf(game, rows.Single(r => r.Name == "Other"));
        Assert.True(game.Storage.SetModCollections(rows));
        Assert.Equal(stored, moved.Find("Other").OwnershipRoot);
        moved.Move("restored");
        await game.Healthy();
        Assert.NotEqual(stored, moved.Order.OwnershipRoot);
        Assert.Equal(stored, moved.Find("Other").OwnershipRoot);
    }

    // A patch from an earlier build can sit in the custom folder, which moves on its own.
    [Fact]
    public async Task A_moved_custom_folder_keeps_its_patch()
    {
        using var moved = new MovedGame(this, custom: true);
        var game = moved.Game;
        await game.Healthy();
        var rows = game.Storage.GetModCollections().ToList();
        Directory.Delete(moved.Patch, true);
        Directory.Delete(Path.GetDirectoryName(moved.Record), true);
        var patch = Directory.CreateDirectory(Path.Combine(game.Custom, rows[0].PatchDirectoryName)).FullName;
        OwnFixture(rows[0], game.Data, game.Custom, patch, Guid.NewGuid());
        Assert.True(game.Storage.SetModCollections(rows));
        moved.Start();
        await game.Healthy();
        var stored = moved.Order.OwnershipRoot;
        Assert.Equal(PatchCompatibility.RootId(game.Custom), stored);

        game.Dispose();
        var copy = Path.Combine(profile.FullName, "copy");
        CopyTree(game.Custom, copy);
        Directory.Delete(game.Custom, true);
        CopyTree(copy, game.Custom);
        moved.Open();
        await game.Healthy();
        Assert.NotEqual(stored, moved.Order.OwnershipRoot);
        Assert.Equal(PatchCompatibility.RootId(game.Custom), moved.Order.OwnershipRoot);
        Assert.Equal("changed", moved.Edit("delete"));
        Assert.False(Directory.Exists(patch));
    }

    // An absent or unreadable folder says nothing about the patch.
    [Theory]
    [InlineData("data")]
    [InlineData("mod")]
    [InlineData("patch")]
    public async Task A_missing_folder_never_clears_the_stored_identity(string part)
    {
        using var moved = new MovedGame(this);
        var game = moved.Game;
        await game.Healthy();
        var stored = moved.Order.OwnershipRoot;
        var path = part switch { "data" => game.Data, "mod" => game.Local, _ => moved.Patch };
        game.Dispose();
        Directory.Move(path, path + "-away");
        moved.Open();
        await game.Read();
        Assert.Equal(stored, moved.Order.OwnershipRoot);

        game.Dispose();
        Directory.Move(path + "-away", path);
        moved.Open();
        await game.Healthy();
        Assert.Equal(stored, moved.Order.OwnershipRoot);
        Assert.Equal("applied", await moved.Run());
    }

    // The checkpoint of a crashed session is bound to the old identity. It is published before the new one is stored.
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task A_crash_checkpoint_survives_a_move_and_the_acceptance(bool afterwards)
    {
        using var moved = new MovedGame(this);
        var game = moved.Game;
        if (afterwards) moved.Move("restored");
        game.Workspace.WorkingStatus(profile.FullName, false);
        await game.Healthy();
        var store = File.ReadAllBytes(StoreFile);
        var journal = Path.Combine(profile.FullName, "working-collection.bin");
        Assert.Equal("changed", moved.Edit("remove", change: new(game.Scan, [], [1])));
        byte[] pending = null;
        Assert.True(SpinWait.SpinUntil(() =>
        {
            try { return (pending = File.ReadAllBytes(journal)).Length > 32; }
            catch (IOException) { return false; }
        }, 5000));
        if (afterwards) game.Dispose(); else moved.Move("restored", false);
        // Put back what a crash before the durable save leaves behind.
        File.WriteAllBytes(StoreFile, store);
        File.WriteAllBytes(journal, pending);

        moved.Open();
        game.Get<IModCollectionService>().WorkingCollections(profile.FullName, true);
        Assert.False(File.Exists(journal));
        await game.Healthy();
        Assert.Equal(["abs:available"], game.Members());
        Assert.Equal(PatchCompatibility.RootId(game.Local), moved.Order.OwnershipRoot);
        Assert.Equal("applied", await moved.Run());
    }

    [Fact]
    public async Task Undo_and_redo_after_the_acceptance_keep_the_new_identity()
    {
        using var moved = new MovedGame(this);
        var game = moved.Game;
        game.Workspace.WorkingStatus(profile.FullName, false);
        await game.Healthy();
        var before = moved.Order.OwnershipRoot;
        Assert.Equal("changed", moved.Edit("remove", change: new(game.Scan, [], [1])));

        // Restored from a copy while Irony stays open. The edit may still be waiting for its save.
        game.Workspace.StopSources();
        var copy = Path.Combine(profile.FullName, "copy");
        CopyTree(game.Data, copy);
        Directory.Delete(game.Data, true);
        CopyTree(copy, game.Data);
        game.Get<IModService>().InvalidateInstalledMods(game.Game);
        await game.Healthy();
        var after = moved.Order.OwnershipRoot;
        Assert.NotEqual(before, after);

        foreach (var (operation, members) in new[] { ("undo", new[] { "rel:available", "abs:available" }), ("redo", ["abs:available"]), ("undo", ["rel:available", "abs:available"]) })
        {
            Assert.Equal("changed", moved.Edit(operation));
            Assert.Equal(members, game.Members());
            Assert.Equal("saved", game.Workspace.WorkingStatus(profile.FullName, true).State);
            Assert.Equal(after, moved.Order.OwnershipRoot);
        }
        Assert.Equal("applied", await moved.Run());
        game.Restart();
        await game.Healthy();
        Assert.Equal(after, moved.Order.OwnershipRoot);
    }

    // The new identity is saved, but the refresh that did it is cancelled before it ends.
    [Fact]
    public async Task A_refresh_cancelled_after_the_acceptance_leaves_no_old_identity_behind()
    {
        using var moved = new MovedGame(this);
        var game = moved.Game;
        game.Workspace.WorkingStatus(profile.FullName, false);
        await game.Healthy();
        var before = moved.Order.OwnershipRoot;
        Assert.Equal(2, game.Members().Length);
        game.Workspace.StopSources();
        var copy = Path.Combine(profile.FullName, "copy");
        CopyTree(game.Data, copy);
        Directory.Delete(game.Data, true);
        CopyTree(copy, game.Data);
        game.Get<IModService>().InvalidateInstalledMods(game.Game);
        using var stop = new CancellationTokenSource();
        var database = game.Get<IDatabase>();
        void Cancel(object sender, System.ComponentModel.PropertyChangingEventArgs e)
        {
            if (e.PropertyName == nameof(IDatabase.ModCollection)) stop.Cancel();
        }
        database.PropertyChanging += Cancel;
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => game.Workspace.InspectAsync("test", true, null, stop.Token));
        database.PropertyChanging -= Cancel;
        var after = moved.Order.OwnershipRoot;
        Assert.NotEqual(before, after);

        await game.Healthy();
        Assert.Equal("changed", moved.Edit("remove", change: new(game.Scan, [], [1])));
        Assert.Equal("saved", game.Workspace.WorkingStatus(profile.FullName, true).State);
        Assert.Equal(after, moved.Order.OwnershipRoot);
        game.Restart();
        await game.Healthy();
        Assert.Equal(["abs:available"], game.Members());
        Assert.Equal("applied", await moved.Run());
    }

    [Theory]
    [InlineData("deleted", "delete", "changed")]
    [InlineData("deleted-and-moved", "delete", "changed")]
    [InlineData("deleted", "duplicate", "changed")]
    [InlineData("custom-missing", "duplicate", "")]
    [InlineData("mod-missing", "delete", "")]
    [InlineData("custom-missing", "delete", "")]
    [InlineData("data-missing", "delete", "")]
    public async Task A_collection_can_be_deleted_after_its_patch_folder_but_not_while_a_disk_is_missing(string kind, string operation, string expected)
    {
        using var moved = new MovedGame(this, custom: kind == "custom-missing");
        var game = moved.Game;
        await game.Healthy();
        game.Dispose();
        moved.Open();
        var patch = moved.Patch;
        if (kind.StartsWith("deleted", StringComparison.Ordinal)) Directory.Delete(patch, true);
        if (kind == "deleted-and-moved") moved.Move("path");
        var gone = kind switch { "mod-missing" => game.Local, "custom-missing" => game.Custom, "data-missing" => game.Data, _ => null };
        await game.Read();
        if (gone != null)
        {
            // The disk drops out after the list was read, so the review itself has nothing to complain about.
            game.Workspace.StopSources();
            Directory.Move(gone, gone + "-away");
            await game.Read();
        }
        else await game.Healthy();

        var result = moved.Edit(operation);

        if (expected.Length > 0) Assert.Equal(expected, result);
        else Assert.Contains(result, new[] { "blocked", "unavailable" });
        Assert.Equal(operation == "duplicate" || result != "changed", game.Storage.GetModCollections().Any(r => r.Name == "Order"));
        if (gone != null) Directory.Move(gone + "-away", gone);
    }

    // The patch lies in the custom mod folder. The user sets another one, or none.
    private static MovedGame InCustomFolder(GameWorkspaceProfileTests owner, string change, params string[] more)
    {
        var moved = new MovedGame(owner, custom: true);
        var game = moved.Game;
        game.Merge = IronyModManager.Models.Common.SupportedMergeTypes.Basic | IronyModManager.Models.Common.SupportedMergeTypes.Zip;
        Directory.Delete(moved.Patch, true);
        Directory.Delete(Path.GetDirectoryName(moved.Record)!, true);
        var rows = game.Storage.GetModCollections().Concat(more.Select(name => moved.Row(name, false))).ToList();
        foreach (var row in rows.Where(r => more.Length == 0 || more.Contains(r.Name)))
        {
            var patch = Directory.CreateDirectory(Path.Combine(game.Custom, row.PatchDirectoryName)).FullName;
            OwnFixture(row, game.Data, game.Custom, patch, Guid.NewGuid());
            Directory.CreateDirectory(Path.Combine(patch, "common"));
            File.WriteAllText(Path.Combine(patch, "common", "fix.txt"), "fix");
            if (change == "gone") Directory.Delete(patch, true);
        }
        if (more.Length > 0) rows[0].OwnershipRoot = null;
        Assert.True(game.Storage.SetModCollections(rows));
        if (change == "other") game.Custom = Directory.CreateDirectory(Path.Combine(owner.profile.FullName, "custom-2")).FullName;
        if (change == "cleared") game.Custom = "";
        moved.Start();
        return moved;
    }

    [Theory]
    [InlineData("kept", "native")]
    [InlineData("kept", "merge")]
    [InlineData("kept", "duplicate")]
    [InlineData("gone", "native")]
    [InlineData("gone", "whole")]
    [InlineData("gone", "merge")]
    [InlineData("gone", "compress")]
    [InlineData("gone", "duplicate")]
    [InlineData("other", "native")]
    [InlineData("other", "whole")]
    [InlineData("other", "merge")]
    [InlineData("other", "compress")]
    [InlineData("other", "duplicate")]
    [InlineData("cleared", "native")]
    [InlineData("cleared", "whole")]
    [InlineData("cleared", "merge")]
    [InlineData("cleared", "compress")]
    [InlineData("cleared", "duplicate")]
    public async Task Work_without_the_patch_says_so(string change, string action)
    {
        using var moved = InCustomFolder(this, change);
        var game = moved.Game;
        var old = Path.Combine(profile.FullName, "custom", moved.Order.PatchDirectoryName, "common", "fix.txt");
        await game.Healthy();
        var expected = change switch { "kept" => null, "gone" => "gone", _ => "earlier" };

        if (action == "duplicate")
        {
            var page = game.Page();
            var result = game.Workspace.EditCollection(new(Guid.NewGuid(), page.WorkspaceId, page.Stamp, "test", page.Revision, page.Active.Id, page.Active.Id,
                action, null), null, profile.FullName, () => { }, default);
            Assert.Equal(("changed", expected), (result.Status, result.Reason));
            Assert.Equal(change == "kept", game.Storage.GetModCollections().Single(r => r.IsSelected).OwnershipRoot != null);
        }
        else if (action is "native" or "whole")
        {
            using var output = File.Create(Path.Combine(profile.FullName, "export.bin"));
            var result = game.Workspace.ReviewFile(Scope(game), null, profile.FullName, action, null, null, output, default);
            Assert.Equal(("ready", change == "kept", expected), (result.Status, result.Review.Patch, result.Review.PatchMissing));
        }
        else
        {
            var result = ReviewMerge(game, action);
            Assert.Equal(("preview", change == "kept", expected), (result.Status, result.Review?.Patch, result.Review?.PatchMissing));
            var applied = await ApplyReviewed(game);
            Assert.Equal(("changed", expected), (applied.Status, applied.Review.PatchMissing));
        }
        Assert.Equal(change != "gone", File.Exists(old));
    }

    // The old result is deleted together with its patch. Irony cannot do that in a folder that is not set any more.
    [Theory]
    [InlineData("other")]
    [InlineData("gone")]
    public async Task A_merge_does_not_leave_the_patch_of_its_old_result_behind(string change)
    {
        using var moved = InCustomFolder(this, change, "Merged Order");
        await moved.Game.Healthy();
        if (change == "other") Assert.Throws<IronyModManager.Shared.PatchMismatchException>(() => ReviewMerge(moved.Game));
        else Assert.Equal(("preview", null), (ReviewMerge(moved.Game) is var result ? result.Status : null, result.Review.PatchMissing));
    }
}
