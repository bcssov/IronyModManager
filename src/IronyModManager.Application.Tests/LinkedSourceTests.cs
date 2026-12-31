using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using IronyModManager.IO.Common;
using IronyModManager.IO.Common.Readers;
using IronyModManager.Models.Common;
using IronyModManager.Services.Common;
using IronyModManager.Shared;
using Xunit;

namespace IronyModManager.Application.Tests;

// Linked folders and paths that cannot be reached behave as in v1 (#121).
public sealed partial class GameWorkspaceProfileTests
{
    private sealed class LinkedGame : IDisposable
    {
        private readonly string root;
        private readonly bool json;
        private readonly Stack<string> links = new();
        private readonly List<(string Descriptor, string Path)> members = [];

        public LinkedGame(GameWorkspaceProfileTests owner, ModDescriptorType type)
        {
            root = owner.profile.FullName;
            json = type != ModDescriptorType.DescriptorMod;
            Game = new(owner, type, box: "box");
            One = Mod(Game.Local, "one", "One");
            Steam = Mod(Game.Workshop, "111", "Steam");
            Zulu = Mod(Game.Custom, "zulu", "Zulu");
            MapLauncher(Game);
            Game.Restart();
        }

        public SourceGame Game { get; }
        public string One { get; set; }
        public string Steam { get; }
        public string Zulu { get; }

        public string Mod(string parent, string leaf, string name, string path = null)
        {
            var folder = Path.Combine(parent, leaf);
            if (json) Game.Add(parent, leaf, name);
            Directory.CreateDirectory(Path.Combine(folder, "common"));
            File.WriteAllText(Path.Combine(folder, "common", leaf + ".txt"), leaf);
            if (!json) File.WriteAllText(Path.Combine(folder, "descriptor.mod"), $"name=\"{name}\"\n");
            return Register(leaf, name, path ?? folder);
        }

        public string Register(string leaf, string name, string path)
        {
            var steam = leaf.All(char.IsDigit);
            var stem = steam ? "ugc_" + leaf : leaf;
            if (!json) File.WriteAllText(Path.Combine(Game.Local, stem + ".mod"),
                $"name=\"{name}\"\npath=\"{path.Replace('\\', '/')}\"\n" + (steam ? $"remote_file_id=\"{leaf}\"\n" : ""));
            members.Add((json ? $"irony-mod/{stem}.json" : $"mod/{stem}.mod", path));
            Game.Collection([.. members]);
            return path;
        }

        // Moves a folder away and leaves a link in its place, as a user does.
        public string Move(string path)
        {
            var target = Path.Combine(Directory.CreateDirectory(Path.Combine(root, "real")).FullName, links.Count + Path.GetFileName(path));
            Game.Workspace.StopSources();
            Directory.Move(path, target);
            Point(path, target);
            return target;
        }

        public void Point(string path, string target)
        {
            if (links.Contains(path)) Unlink(path); else links.Push(path);
            Link(path, target);
        }

        public string Place(string row) => row switch
        {
            "data" => Game.Data, "parent" => Path.Combine(root, "box"), "mod" => Game.Local, "custom" => Game.Custom,
            "workshop" => Game.Workshop, "local-mod" => One, "workshop-mod" => Steam, _ => null
        };

        public async Task<string> Apply()
        {
            await Game.Healthy();
            var page = Game.Page();
            var run = await Game.Workspace.RunAsync(new(page.WorkspaceId, "test", page.Revision, Game.Scan, page.Inspection), null,
                root, "apply", null, () => { }, _ => { }, default);
            Assert.True(run.Status == "applied", run.Status);
            return Launcher();
        }

        public string Launcher() => json ? string.Join("|", Exported(Game, ModDescriptorType.JsonMetadataV2, One, Steam, Zulu)) :
            File.ReadAllText(Path.Combine(Game.Data, "dlc_load.json"));

        public string[] Real() => [.. Directory.EnumerateFiles(Path.Combine(root, "real"), "*.txt", SearchOption.AllDirectories)
            .Order(StringComparer.Ordinal).Select(f => f + File.ReadAllText(f))];

        public void Dispose()
        {
            Game.Dispose();
            while (links.TryPop(out var link)) Unlink(link);
            foreach (var file in Directory.EnumerateFiles(root, "*", SearchOption.AllDirectories)) File.SetAttributes(file, FileAttributes.Normal);
        }
    }

    public static IEnumerable<object[]> LinkRows() =>
        from type in new[] { ModDescriptorType.DescriptorMod, ModDescriptorType.JsonMetadataV2 }
        from row in new[] { "none", "data", "parent", "mod", "custom", "workshop", "local-mod", "workshop-mod", "inside" }
        select new object[] { type, row };

    [Theory]
    [MemberData(nameof(LinkRows))]
    public async Task Linked_folders_work_like_real_ones(ModDescriptorType type, string row)
    {
        using var linked = new LinkedGame(this, type);
        var game = linked.Game;
        var expected = await linked.Apply();
        if (row == "inside")
        {
            var shared = Directory.CreateDirectory(Path.Combine(profile.FullName, "real", "shared")).FullName;
            File.WriteAllText(Path.Combine(shared, "s.txt"), "s");
            linked.Point(Path.Combine(linked.Steam, "common", "deep"), shared);
        }
        else if (linked.Place(row) is { } place) linked.Move(place);

        // The same collection, order and launcher paths. Paths keep the name the user configured.
        game.Restart();
        await game.Healthy();
        Assert.Equal(["One", "Steam", "Zulu"], game.Installed().Select(r => r.Name));
        Assert.Equal(["One:available", "Steam:available", "Zulu:available"], game.Members());
        Assert.Equal(expected, await linked.Apply());

        var package = Path.Combine(profile.FullName, "package.zip");
        await game.Healthy();
        using (var output = File.Create(package))
            Assert.Equal("ready", game.Workspace.ReviewFile(Scope(game), null, profile.FullName, "whole", null, null, output, default).Status);
        string[] contents = row == "inside" ? ["111.txt", "one.txt", "s.txt", "zulu.txt"] : ["111.txt", "one.txt", "zulu.txt"];
        using (var zip = ZipFile.OpenRead(package))
            Assert.Equal(contents, zip.Entries.Where(e => e.FullName.Contains("/common/")).Select(e => e.Name).Order(StringComparer.Ordinal));
        Protected(linked, game.Workspace.ReviewFile(Scope(game), null, profile.FullName, "order", null, null, new MemoryStream(), default).ProtectedRoots);
        Protected(linked, game.Workspace.MakeReport(Scope(game), null, "game", null, _ => { }, default).ProtectedRoots);
        // The collection has no patch, which is the one unavailable entry.
        var stats = game.Workspace.MakeReport(Scope(game), null, "collection", null, _ => { }, default).Stats;
        Assert.Equal((3, contents.Length, 0, 1), (stats.Groups, stats.Files, stats.Failed, stats.Unavailable));

        await game.Healthy();
        Assert.Equal("preview", game.Workspace.ReviewFile(Scope(game), null, profile.FullName, null, package, "Imported", null, default).Status);
        Assert.Equal("changed", (await ApplyReviewed(game)).Status);
        await Select(game, "Order");
        Assert.Equal("preview", ReviewMerge(game).Status);
        Assert.Equal("changed", (await ApplyReviewed(game)).Status);
        var merged = Path.Combine(game.Custom, game.Storage.GetModCollections().Single(c => c.IsSelected).MergedFolderName);
        var files = new DirectoryInfo(Path.Combine(merged, "common")).EnumerateFileSystemInfos("*", SearchOption.AllDirectories).ToArray();
        Assert.Equal(contents, files.OfType<FileInfo>().Select(f => f.Name).Order(StringComparer.Ordinal));
        Assert.DoesNotContain(files, f => f.LinkTarget != null);

        // Deleting the merge removes its own folder and nothing behind a link.
        var before = Directory.Exists(Path.Combine(profile.FullName, "real")) ? linked.Real().Where(f => !f.Contains("Merged")).ToArray() : [];
        await Select(game, "Merged Order");
        Assert.Equal("preview", ReviewMerge(game, "purgeMerge").Status);
        Assert.Equal("changed", (await ApplyReviewed(game)).Status);
        Assert.False(Directory.Exists(merged));
        if (before.Length > 0) Assert.Equal(before, linked.Real());
        await Select(game, "Order");
        Assert.Equal(["One:available", "Steam:available", "Zulu:available"], game.Members());
    }

    // The user must not be able to save a file over a mod. The desktop resolves these folders the same way.
    private void Protected(LinkedGame linked, string[] roots)
    {
        // The targets lie in the test profile, which is protected for another reason.
        var real = roots.Where(r => r != profile.FullName).Select(PatchCompatibility.Physical).ToArray();
        foreach (var mod in new[] { linked.One, linked.Steam, linked.Zulu }.Select(PatchCompatibility.Physical))
            Assert.Contains(real, root => (mod + Path.DirectorySeparatorChar).StartsWith(root + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public async Task A_mod_below_a_linked_group_is_protected_and_opens_at_its_real_location()
    {
        using var linked = new LinkedGame(this, ModDescriptorType.DescriptorMod);
        var game = linked.Game;
        var group = Directory.CreateDirectory(Path.Combine(game.Local, "group")).FullName;
        Directory.Move(linked.One, Path.Combine(group, "one"));
        linked.One = linked.Register("one", "One", Path.Combine(group, "one"));
        linked.Move(group);
        game.Restart();
        await game.Healthy();
        Protected(linked, game.Workspace.ReviewFile(Scope(game), null, profile.FullName, "order", null, null, new MemoryStream(), default).ProtectedRoots);
        Protected(linked, game.Workspace.MakeReport(Scope(game), null, "game", null, _ => { }, default).ProtectedRoots);
        var id = game.Installed().Single(r => r.Name == "One").Id;
        Assert.Equal(PatchCompatibility.Physical(linked.One), game.Workspace.ResolveTargets(game.Target(id), null, default).Targets.Open);
        // The copied path keeps the name the user configured.
        var member = game.Target() with { InstalledId = null, CollectionId = game.Storage.GetModCollections().Single(c => c.IsSelected).CollectionId, Position = 1 };
        Assert.Contains(Enumerable.Range(1, 3), i => game.Workspace.ResolveTargets(member with { Position = i }, null, default).Targets.Copy == linked.One);
    }

    [Theory]
    [InlineData(ModDescriptorType.DescriptorMod)]
    [InlineData(ModDescriptorType.JsonMetadataV2)]
    public async Task A_link_that_changes_after_the_merge_review_writes_nothing(ModDescriptorType type)
    {
        using var linked = new LinkedGame(this, type);
        var game = linked.Game;
        linked.Move(game.Custom);
        game.Restart();
        await game.Healthy();
        Assert.Equal("preview", ReviewMerge(game).Status);
        var other = Path.Combine(profile.FullName, "other");
        CopyTree(game.Custom, other);
        var before = linked.Real();
        linked.Point(game.Custom, other);
        var status = "";
        try { status = (await ApplyReviewed(game)).Status; } catch (Exception ex) when (ex is IOException or InvalidOperationException) { }
        Assert.NotEqual("changed", status);
        Assert.Equal(before, linked.Real());
        Assert.Equal(["zulu"], Directory.GetDirectories(other).Select(Path.GetFileName).Where(n => !n.StartsWith('.')));
    }

    private static void CopyTree(string from, string to)
    {
        Directory.CreateDirectory(to);
        foreach (var folder in Directory.GetDirectories(from, "*", SearchOption.AllDirectories)) Directory.CreateDirectory(Path.Combine(to, Path.GetRelativePath(from, folder)));
        foreach (var file in Directory.GetFiles(from, "*", SearchOption.AllDirectories)) File.Copy(file, Path.Combine(to, Path.GetRelativePath(from, file)));
    }

    [Theory]
    [InlineData(ModDescriptorType.DescriptorMod, "data")]
    [InlineData(ModDescriptorType.DescriptorMod, "mod")]
    [InlineData(ModDescriptorType.DescriptorMod, "custom")]
    [InlineData(ModDescriptorType.DescriptorMod, "workshop")]
    [InlineData(ModDescriptorType.DescriptorMod, "workshop-mod")]
    [InlineData(ModDescriptorType.JsonMetadataV2, "data")]
    [InlineData(ModDescriptorType.JsonMetadataV2, "mod")]
    [InlineData(ModDescriptorType.JsonMetadataV2, "custom")]
    [InlineData(ModDescriptorType.JsonMetadataV2, "workshop")]
    public async Task A_link_that_changes_after_the_scan_is_stale(ModDescriptorType type, string row)
    {
        using var linked = new LinkedGame(this, type);
        var game = linked.Game;
        var link = linked.Place(row);
        var target = linked.Move(link);
        game.Restart();
        var applied = await linked.Apply();
        var copy = target + "-copy";
        foreach (var file in Directory.EnumerateFiles(target, "*", SearchOption.AllDirectories))
        {
            var next = Path.Combine(copy, Path.GetRelativePath(target, file));
            Directory.CreateDirectory(Path.GetDirectoryName(next));
            File.Copy(file, next);
        }
        foreach (var folder in Directory.EnumerateDirectories(target, "*", SearchOption.AllDirectories))
            Directory.CreateDirectory(Path.Combine(copy, Path.GetRelativePath(target, folder)));

        await game.Healthy();
        var page = game.Page();
        game.Workspace.StopSources();
        linked.Point(link, copy);
        var run = await game.Workspace.RunAsync(new(page.WorkspaceId, "test", page.Revision, game.Scan, page.Inspection), null,
            profile.FullName, "apply", null, () => { }, _ => { }, default);
        Assert.Equal("stale", run.Status);
        Assert.Equal(applied, linked.Launcher());
        game.Restart();
        Assert.Equal(applied, await linked.Apply());
    }

    [Theory]
    [InlineData("disk")]
    [InlineData("drive")]
    [InlineData("share")]
    public async Task A_registered_path_that_cannot_be_reached_is_only_an_invalid_mod(string kind)
    {
        using var linked = new LinkedGame(this, ModDescriptorType.DescriptorMod);
        var game = linked.Game;
        var disk = Path.Combine(profile.FullName, "disk");
        var real = Directory.CreateDirectory(Path.Combine(profile.FullName, "real", "disk")).FullName;
        var leaf = kind == "disk" ? Path.Combine(disk, "extra") : OperatingSystem.IsWindows() ?
            kind == "share" ? @"\\127.0.0.1\no-such-share\extra" :
                Enumerable.Range('F', 21).Select(c => (char)c + @":\").Last(d => !Directory.Exists(d)) + @"mods\extra" : "/no-such-disk/mods/extra";
        linked.Mod(real, "extra", "Extra", leaf);
        string applied = null;
        if (kind == "disk")
        {
            linked.Point(disk, real);
            game.Restart();
            applied = await linked.Apply();
            // The disk is unplugged. The path leads through a link that has no target now.
            game.Workspace.StopSources();
            Directory.Move(real, real + "-away");
        }
        var registration = Path.Combine(game.Local, "extra.mod");
        var before = File.ReadAllText(registration);

        game.Restart();
        await game.Healthy();
        Assert.Equal(["One:available", "Steam:available", "Zulu:available", "Extra:invalid"], game.Members());
        Assert.Contains("one", await linked.Apply());
        Assert.Equal(before, File.ReadAllText(registration));

        // Both existing confirmations count it as a mod that will not come back.
        await game.Healthy();
        var offer = game.Review().Reload;
        var plan = await game.Workspace.ReloadAsync(new(Guid.NewGuid(), offer.Ticket, "reloadAll"), null, false, _ => { }, default);
        Assert.Equal(("planned", 1), (plan.Status, plan.WithoutReplacement));
        AddDlc(game);
        var selected = game.Game;
        selected.RefreshDescriptors = true;
        Assert.True(game.Get<IGameService>().Save(selected));
        await game.Healthy();
        var page = game.Page();
        var launch = await game.Workspace.RunAsync(new(page.WorkspaceId, "test", page.Revision, game.Scan, page.Inspection), null,
            profile.FullName, "launch", null, () => throw new InvalidOperationException(), _ => { }, default);
        Assert.Equal(("warning", 1, "extra.mod"), (launch.Status, launch.Missing, Assert.Single(launch.Losses)));
        Assert.Equal(before, File.ReadAllText(registration));

        if (kind != "disk")
        {
            // The user agreed. The run stops before it writes the order, and still names the mod that is gone.
            page = game.Page();
            var agreed = await game.Workspace.RunAsync(new(page.WorkspaceId, "test", page.Revision, game.Scan, page.Inspection), null,
                profile.FullName, "launch", launch.Ticket, () => throw new InvalidOperationException(), _ => { }, default);
            Assert.False(agreed.Applied);
            Assert.False(File.Exists(registration));
            Assert.Equal(("Extra (mod/extra.mod)", 1, 0), (Assert.Single(agreed.Lost.Names), agreed.Lost.Count, agreed.Lost.UnwrittenCount));
            return;
        }
        Directory.Move(real + "-away", real);
        game.Restart();
        Assert.Equal(applied, await linked.Apply());
        Assert.Equal(["One:available", "Steam:available", "Zulu:available", "Extra:available"], game.Members());
    }

    [Theory]
    [InlineData("folder")]
    [InlineData("archive")]
    [InlineData("drive")]
    [InlineData("all")]
    public async Task A_whole_export_skips_mods_that_do_not_exist_and_names_them(string kind)
    {
        using var linked = new LinkedGame(this, ModDescriptorType.DescriptorMod);
        var game = linked.Game;
        // The missing mod is in the middle, so a lost place would show.
        linked.Register("extra", "Extra", kind switch
        {
            "archive" => Path.Combine(game.Custom, "extra.zip"),
            "drive" when OperatingSystem.IsWindows() => Enumerable.Range('F', 21).Select(c => (char)c + @":\").Last(d => !Directory.Exists(d)) + @"mods\extra",
            _ => Path.Combine(game.Custom, "extra")
        });
        linked.Mod(game.Custom, "last", "Last");
        if (kind == "all")
        {
            game.Workspace.StopSources();
            foreach (var mod in new[] { linked.One, linked.Steam, linked.Zulu, Path.Combine(game.Custom, "last") }) Directory.Delete(mod, true);
        }
        string[] names = ["One", "Steam", "Zulu", "Extra", "Last"], missing = kind == "all" ? names : ["Extra"];
        game.Restart();
        await game.Healthy();
        Assert.Equal(names.Select(n => n + (missing.Contains(n) ? ":invalid" : ":available")), game.Members());

        var package = Path.Combine(profile.FullName, "package.zip");
        using (var output = File.Create(package))
        {
            var export = game.Workspace.ReviewFile(Scope(game), null, profile.FullName, "whole", null, null, output, default);
            Assert.Equal("ready", export.Status);
            Assert.Equal(missing, export.Review.Skipped);
            Assert.Equal((5, 5 - missing.Length, missing.Length, 5 - missing.Length),
                (export.Review.Members, export.Review.Resolved, export.Review.Missing, export.Review.Bundles));
        }
        using (var zip = ZipFile.OpenRead(package))
            Assert.Equal(kind == "all" ? [] : ["111.txt", "last.txt", "one.txt", "zulu.txt"],
                zip.Entries.Where(e => e.FullName.Contains("/common/")).Select(e => e.Name).Order(StringComparer.Ordinal));

        Assert.Equal("preview", game.Workspace.ReviewFile(Scope(game), null, profile.FullName, null, package, "Imported", null, default).Status);
        Assert.Equal("changed", (await ApplyReviewed(game)).Status);
        await Select(game, "Imported");
        Assert.Equal(names, game.Members().Select(m => m.Split(':')[0].Split(") ").Last()));
    }

    [Fact]
    public async Task A_whole_export_does_not_skip_a_mod_that_exists_but_cannot_be_read()
    {
        using var linked = new LinkedGame(this, ModDescriptorType.DescriptorMod);
        await linked.Game.Healthy();
        using (Break(linked.Zulu, "denied"))
        using (var output = new MemoryStream())
            Assert.ThrowsAny<Exception>(() => linked.Game.Workspace.ReviewFile(Scope(linked.Game), null, profile.FullName, "whole", null, null, output, default));
    }

    [Theory]
    [InlineData("custom")]
    [InlineData("workshop")]
    [InlineData("workshop-mod")]
    public async Task Delete_and_reload_keeps_everything_behind_a_link(string row)
    {
        using var linked = new LinkedGame(this, ModDescriptorType.DescriptorMod);
        var game = linked.Game;
        linked.Move(linked.Place(row));
        // Unreachable now, so its registration has no replacement.
        linked.Register("gone", "Gone", Path.Combine(profile.FullName, "missing", "gone"));
        game.Restart();
        await game.Healthy();
        var before = linked.Real();
        var offer = game.Review().Reload;
        var plan = await game.Workspace.ReloadAsync(new(Guid.NewGuid(), offer.Ticket, "reloadAll"), null, false, _ => { }, default);
        Assert.Equal(("planned", 1), (plan.Status, plan.WithoutReplacement));
        var report = await game.Workspace.ReloadAsync(new(Guid.NewGuid(), plan.Confirmation.Value, "reloadAll"), null, true, _ => { }, default);
        Assert.Equal(("missing", 4, 3), (report.Status, report.Deleted, report.Created));
        Assert.Equal(("Gone (mod/gone.mod)", 1, 0), (Assert.Single(report.Lost.Names), report.Lost.Count, report.Lost.UnwrittenCount));
        Assert.Equal(before, linked.Real());
        await game.Healthy();
        Assert.Equal(["One", "Steam", "Zulu"], game.Installed().Select(r => r.Name));
    }

    [Theory]
    [InlineData("reloadAll")]
    [InlineData("stopped")]
    [InlineData("kept")]
    public async Task A_mod_whose_descriptor_has_another_name_is_not_lost(string row)
    {
        using var linked = new LinkedGame(this, ModDescriptorType.DescriptorMod);
        var game = linked.Game;
        // other.mod leads to the folder of One. Irony itself writes one.mod for it.
        linked.Register("other", "One", linked.One);
        if (row != "kept") File.Delete(Path.Combine(game.Local, "one.mod"));
        game.Restart();
        // Without a stamp nothing is registered, so other.mod is still the only one.
        await game.Healthy();
        var offer = game.Review().Reload;
        var plan = await game.Workspace.ReloadAsync(new(Guid.NewGuid(), offer.Ticket, "reloadAll"), null, false, _ => { }, default);
        Assert.Equal(("planned", 0), (plan.Status, plan.WithoutReplacement));
        using var stop = new System.Threading.CancellationTokenSource();
        var report = await game.Workspace.ReloadAsync(new(Guid.NewGuid(), plan.Confirmation.Value, "reloadAll"), null, true,
            phase => { if (row == "stopped" && phase == "installing") stop.Cancel(); }, stop.Token);
        Assert.False(File.Exists(Path.Combine(game.Local, "other.mod")));
        Assert.Equal(0, report.Lost.Count);
        if (row == "stopped")
        {
            Assert.Equal(("cancelled", 3, false), (report.Status, report.Lost.UnwrittenCount, report.Lost.Complete));
            Assert.Contains("One (mod/other.mod)", report.Lost.Unwritten);
            return;
        }
        Assert.Equal(("complete", 0, true), (report.Status, report.Lost.UnwrittenCount, report.Lost.Complete));
        await game.Healthy();
        Assert.Equal(["One", "Steam", "Zulu"], game.Installed().Select(r => r.Name));
    }

    [Fact]
    public async Task A_reload_that_stops_after_the_deletion_names_the_mods_that_should_have_come_back()
    {
        using var linked = new LinkedGame(this, ModDescriptorType.DescriptorMod);
        var game = linked.Game;
        linked.Register("gone", "Gone", Path.Combine(profile.FullName, "missing", "gone"));
        game.Restart();
        await game.Healthy();
        var offer = game.Review().Reload;
        var plan = await game.Workspace.ReloadAsync(new(Guid.NewGuid(), offer.Ticket, "reloadAll"), null, false, _ => { }, default);
        Assert.Null(plan.Lost);
        using var stop = new System.Threading.CancellationTokenSource();
        var report = await game.Workspace.ReloadAsync(new(Guid.NewGuid(), plan.Confirmation.Value, "reloadAll"), null, true,
            phase => { if (phase == "installing") stop.Cancel(); }, stop.Token);
        Assert.Equal(("cancelled", 4, 0), (report.Status, report.Deleted, report.Created));
        Assert.Equal(["Gone (mod/gone.mod)"], report.Lost.Names);
        Assert.Equal((1, 3, 3), (report.Lost.Count, report.Lost.UnwrittenCount, report.Lost.Unwritten.Length));
    }

    [Theory]
    [InlineData(ModDescriptorType.DescriptorMod)]
    [InlineData(ModDescriptorType.JsonMetadataV2)]
    public async Task Two_names_of_one_folder_share_one_lock_and_list_each_mod_once(ModDescriptorType type)
    {
        using var linked = new LinkedGame(this, type);
        var game = linked.Game;
        // The custom folder becomes a second name of the local mod folder.
        Directory.Move(linked.Zulu, Path.Combine(game.Local, "zulu"));
        game.Workspace.StopSources();
        Directory.Delete(game.Custom, true);
        linked.Point(game.Custom, game.Local);
        game.Restart();
        await linked.Apply();
        Assert.Equal(["One", "Steam", "Zulu"], game.Installed().Select(r => r.Name));

        PatchTarget Target(string root) => new(root, null, GameData: game.Data);
        using (new PatchCompatibility().Acquire(Target(game.Local)))
        {
            // Another flow stands for another process.
            using (ExecutionContext.SuppressFlow())
                Assert.True(Task.Run(() => Assert.Throws<PatchCompatibilityException>(() => new PatchCompatibility().Acquire(Target(game.Custom)))).Wait(10000));
        }
        using (new PatchCompatibility().Acquire(Target(game.Custom), Target(game.Local))) { }

        Assert.Equal("preview", ReviewMerge(game).Status);
        Assert.Equal("changed", (await ApplyReviewed(game)).Status);
        await game.Healthy();
        Assert.Equal(game.Installed().Length, game.Installed().Select(r => r.Name).Distinct().Count());

        // The merge is found again under either name, so it can be repeated and deleted.
        await Select(game, "Order");
        Assert.Equal("preview", ReviewMerge(game).Status);
        Assert.Equal("changed", (await ApplyReviewed(game)).Status);
        await Select(game, "Merged Order");
        Assert.Equal("preview", ReviewMerge(game, "purgeMerge").Status);
        Assert.Equal("changed", (await ApplyReviewed(game)).Status);
        await game.Healthy();
        Assert.Equal(["One", "Steam", "Zulu"], game.Installed().Select(r => r.Name));
    }

    [Theory]
    [InlineData(ModDescriptorType.DescriptorMod)]
    [InlineData(ModDescriptorType.JsonMetadataV2)]
    public async Task Links_inside_a_replaced_or_deleted_folder_are_refused(ModDescriptorType type)
    {
        using var linked = new LinkedGame(this, type);
        var game = linked.Game;
        var kept = Directory.CreateDirectory(Path.Combine(profile.FullName, "real", "kept")).FullName;
        File.WriteAllText(Path.Combine(kept, "keep.txt"), "keep");
        await game.Healthy();
        Assert.Equal("preview", ReviewMerge(game).Status);
        Assert.Equal("changed", (await ApplyReviewed(game)).Status);
        var merged = Path.Combine(game.Custom, game.Storage.GetModCollections().Single(c => c.IsSelected).MergedFolderName);
        await Select(game, "Merged Order");
        linked.Point(Path.Combine(merged, "common", "link"), kept);
        await game.Healthy();
        Assert.ThrowsAny<Exception>(() => ReviewMerge(game, "purgeMerge"));
        Assert.True(Directory.Exists(merged));

        await Select(game, "Order");
        var row = game.Storage.GetModCollections().Single(c => c.Name == "Order");
        var patch = PatchOf(game, row);
        row.PatchModEnabled = true;
        Assert.True(game.Storage.SetModCollections([row]));
        linked.Point(Path.Combine(patch, "common", "link"), kept);
        game.Restart();
        await game.Healthy();
        Assert.ThrowsAny<Exception>(() => ReviewMerge(game));
        using (var output = new MemoryStream())
            Assert.ThrowsAny<Exception>(() => game.Workspace.ReviewFile(Scope(game), null, profile.FullName, "native", null, null, output, default));
        Assert.Equal("keep", File.ReadAllText(Path.Combine(kept, "keep.txt")));
    }

    // The second question of a deletion, as in v1.
    [Fact]
    public async Task A_merged_mod_is_only_offered_for_deletion_while_its_folder_exists()
    {
        using var linked = new LinkedGame(this, ModDescriptorType.DescriptorMod);
        var game = linked.Game;
        await game.Healthy();
        Assert.False(game.Page().Generated);
        Assert.Equal("preview", ReviewMerge(game).Status);
        Assert.Equal("changed", (await ApplyReviewed(game)).Status);
        await Select(game, "Merged Order");
        await game.Healthy();
        Assert.True(game.Page().Generated);
        var merged = Path.Combine(game.Custom, game.Storage.GetModCollections().Single(c => c.IsSelected).MergedFolderName);
        if (OperatingSystem.IsWindows())
            using (Break(merged, "denied"))
                Assert.True(game.Page().Generated);
        Directory.Move(merged, Path.Combine(profile.FullName, "gone"));
        await game.Healthy();
        Assert.False(game.Page().Generated);
    }

    [Theory]
    [InlineData(ModDescriptorType.DescriptorMod)]
    [InlineData(ModDescriptorType.JsonMetadataV2)]
    public async Task A_link_loop_ends_and_the_merge_names_the_sources(ModDescriptorType type)
    {
        using var linked = new LinkedGame(this, type);
        var game = linked.Game;
        linked.Point(Path.Combine(linked.Steam, "common", "again"), linked.Steam);
        game.Restart();
        await linked.Apply();
        using (var output = new MemoryStream())
            Assert.Throws<InvalidDataException>(() => game.Workspace.ReviewFile(Scope(game), null, profile.FullName, "whole", null, null, output, default));
        Assert.Throws<InvalidDataException>(() => ReviewMerge(game));
    }

    [Fact]
    public async Task An_unreadable_source_is_not_reported_as_a_destination_problem()
    {
        using var linked = new LinkedGame(this, ModDescriptorType.DescriptorMod);
        await linked.Game.Healthy();
        using (Break(linked.Zulu, "denied"))
        {
            var refused = Assert.Throws<InvalidOperationException>(() => ReviewMerge(linked.Game));
            Assert.Equal("sources", refused.Message);
            Assert.Equal(("denied", "Zulu"), refused.Cause());
        }
        Directory.CreateDirectory(Path.Combine(linked.Game.Custom, "Merged_Order"));
        Assert.Equal(default, Assert.ThrowsAny<IOException>(() => ReviewMerge(linked.Game)).Cause());
    }

    [Fact]
    public async Task A_refused_merge_names_the_collection_that_uses_the_folder()
    {
        using var linked = new LinkedGame(this, ModDescriptorType.DescriptorMod);
        var game = linked.Game;
        var other = game.Get<IModCollection>();
        other.Game = game.Storage.GetModCollections().Single(c => c.IsSelected).Game;
        other.Name = "Other";
        other.MergedFolderName = "Merged_Order";
        Assert.True(game.Storage.SetModCollections([.. game.Storage.GetModCollections(), other]));
        await game.Healthy();
        Assert.Equal(("taken", "Other"), Assert.ThrowsAny<IOException>(() => ReviewMerge(game)).Cause());
    }

    [Fact]
    public async Task An_import_separates_the_file_from_the_patch_folder()
    {
        using var linked = new LinkedGame(this, ModDescriptorType.DescriptorMod);
        var game = linked.Game;
        await game.Healthy();
        var row = game.Storage.GetModCollections().Single(c => c.IsSelected);
        PatchOf(game, row);
        row.PatchModEnabled = true;
        Assert.True(game.Storage.SetModCollections([row]));
        game.Restart();
        await game.Healthy();
        var file = Path.Combine(profile.FullName, "patch.zip");
        using (var output = File.Create(file))
            Assert.True(game.Workspace.ReviewFile(Scope(game), null, profile.FullName, "native", null, null, output, default).Review.Patch);
        (string, string) Import(string path) => Assert.ThrowsAny<Exception>(() =>
            game.Workspace.ReviewFile(Scope(game), null, profile.FullName, null, path, row.Name, null, default)).Cause();

        Assert.Equal(("missing", null), Import(Path.Combine(profile.FullName, "gone.zip")));
        var bad = Path.Combine(profile.FullName, "bad.zip");
        File.WriteAllText(bad, "not a collection");
        Assert.Equal(("format", null), Import(bad));
        using (File.Open(file, FileMode.Open, FileAccess.Read, FileShare.None))
            Assert.Equal((OperatingSystem.IsWindows() ? "inUse" : "file", null), Import(file));

        var other = game.Get<IModCollection>();
        other.Game = row.Game;
        other.Name = "Other";
        other.PatchDirectoryName = row.PatchDirectoryName;
        Assert.True(game.Storage.SetModCollections([.. game.Storage.GetModCollections(), other]));
        game.Restart();
        await game.Healthy();
        Assert.Equal(("shared", "Other"), Import(file));
    }

    [Fact]
    public void A_cause_keeps_the_exception_and_falls_back_to_the_system_error()
    {
        Assert.Equal(("shared", "Other"), new IOException().Because("shared", "Other").Cause());
        Assert.Equal(("denied", null), new InvalidOperationException("sources", new UnauthorizedAccessException()).Cause());
        Assert.Equal(default, new IOException().Cause());
        Assert.Equal(("inUse", null), new IOException("", unchecked((int)0x80070020)).Cause());
        var space = new MergeSpaceException("C:", 3, 2);
        Assert.Equal(("space", "C:", 3L, 2L), (space.Message, space.Disk, space.Needed, space.Free));
    }

    [Theory]
    [InlineData("denied", "local-mod")]
    [InlineData("denied", "workshop-mod")]
    [InlineData("denied", "unregistered")]
    [InlineData("broken-link", "workshop-mod")]
    [InlineData("broken-link", "workshop")]
    [InlineData("broken-link", "custom")]
    [InlineData("broken-link", "mod")]
    public async Task A_broken_link_or_an_unreadable_mod_locks(string failure, string row)
    {
        using var linked = new LinkedGame(this, ModDescriptorType.DescriptorMod);
        linked.Game.Workspace.StopSources();
        var place = linked.Place(row) ?? Directory.CreateDirectory(Path.Combine(linked.Game.Custom, "unregistered")).FullName;
        using (Break(place, failure))
        {
            linked.Game.Restart();
            Assert.NotNull((await linked.Game.Read()).LockReason);
            linked.Game.Workspace.StopSources();
        }
    }
}
