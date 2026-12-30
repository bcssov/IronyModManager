using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Security.AccessControl;
using System.Security.Principal;
using System.Threading.Tasks;
using IronyModManager.IO.Common;
using IronyModManager.Models.Common;
using IronyModManager.Services.Common;
using IronyModManager.Shared;
using IronyModManager.Storage.Common;
using SimpleInjector;
using Xunit;

namespace IronyModManager.Application.Tests;

// Games without descriptor files list their mod folders directly.
public sealed partial class GameWorkspaceProfileTests
{
    private sealed class SourceGame : IDisposable
    {
        private readonly GameWorkspaceProfileTests owner;
        private readonly ModDescriptorType type;
        private Container container;

        // The registry is what v1 or an earlier v2 left behind. Nothing here needs it.
        public SourceGame(GameWorkspaceProfileTests owner, ModDescriptorType type = ModDescriptorType.JsonMetadata,
            bool registry = false, bool local = true, bool custom = true, string box = "")
        {
            this.owner = owner;
            this.type = type;
            Data = Directory.CreateDirectory(Path.Combine(owner.profile.FullName, box, "data")).FullName;
            Local = Path.Combine(Data, "mod");
            if (local) Directory.CreateDirectory(Local);
            Workshop = Directory.CreateDirectory(Path.Combine(owner.profile.FullName, "workshop")).FullName;
            Custom = custom ? Directory.CreateDirectory(Path.Combine(owner.profile.FullName, "custom")).FullName : "";
            if (registry) Directory.CreateDirectory(Path.Combine(Data, "irony-mod"));
            Start();
        }

        public string Data { get; set; }
        public string Local { get; set; }
        public string Workshop { get; }
        public string Custom { get; set; }
        public SupportedMergeTypes Merge { get; set; } = SupportedMergeTypes.Basic;
        // Steam registration lists only Workshop folders that exist at start.
        public bool SteamStart { get; set; }
        public string Log { get; set; }
        public string[] MoreWorkshops { get; set; } = [];
        public GameWorkspace Workspace { get; set; }
        public IStorageProvider Storage { get; private set; }
        public IGame Game => container.GetInstance<IGameService>().GetSelected();
        public T Get<T>() where T : class => container.GetInstance<T>();
        public long Scan { get; private set; }
        private string Root => owner.profile.FullName;

        public void Start()
        {
            container = owner.Open();
            Storage = Get<IStorageProvider>();
            var game = Get<IGameType>();
            game.Name = "Fixture";
            game.Abrv = "test";
            game.UserDirectory = Data;
            game.WorkshopDirectory = !SteamStart || Directory.Exists(Workshop) ? [Workshop, .. MoreWorkshops] : [];
            game.ModDescriptorType = type;
            game.LogLocation = Log;
            game.SupportedMergeTypes = Merge;
            game.GameFolders = ["common"];
            game.SupportedOperatingSystems = SupportedOperatingSystems.Windows | SupportedOperatingSystems.Linux | SupportedOperatingSystems.OSX;
            Assert.True(Storage.RegisterGame(game));
            var prefs = Storage.GetPreferences();
            prefs.Game = "Fixture";
            Storage.SetPreferences(prefs);
            var selected = Game;
            // Saved settings also keep the data folder, which a test can move.
            if ((selected.CustomModDirectory ?? "") != Custom || selected.UserDirectory != Data)
            {
                selected.UserDirectory = Data;
                selected.CustomModDirectory = Custom;
                Assert.True(Get<IGameService>().Save(selected));
            }
            Workspace = Get<GameWorkspace>();
            Workspace.EnableReconciliation(Root);
        }

        public void Restart()
        {
            Stop();
            Start();
        }

        private void Stop()
        {
            if (container == null) return;
            Workspace.WorkingStatus(Root, true);
            Workspace.StopSources();
            container.Dispose();
            container = null;
        }

        public void Dispose() => Stop();

        public string Add(string root, string relative, string name = null, string extra = "")
        {
            var folder = Path.Combine(root, relative);
            Directory.CreateDirectory(Path.Combine(folder, ".metadata"));
            File.WriteAllText(Path.Combine(folder, ".metadata", "metadata.json"),
                $$"""{"name":"{{name ?? Path.GetFileName(folder)}}","id":"","version":"1.0"{{extra}}}""");
            return folder;
        }

        public async Task<WorkspaceSnapshot> Read()
        {
            var snapshot = await Workspace.InspectAsync("test", true, null, default);
            Scan = snapshot.Revision;
            return snapshot;
        }

        public async Task Healthy()
        {
            var snapshot = await Read();
            Assert.True(snapshot.Discovery?.Authoritative, snapshot.LockReason);
            Assert.Null(snapshot.LockReason);
            // The background inventory reacts to folder changes on its own. Let it finish first.
            Assert.True(System.Threading.SpinWait.SpinUntil(() => Workspace.Inventory?.Progress.Finished == true, 10000));
            Scan = Workspace.Inventory.Scan;
        }

        // The engine replaced the scan itself and announces it.
        public void Adopt()
        {
            Assert.True(System.Threading.SpinWait.SpinUntil(() => Workspace.Inventory is { Refresh: true, Progress.Finished: true }, 10000));
            Scan = Workspace.Inventory.Scan;
        }

        public InstalledRow[] Installed() => Workspace.BrowseInstalled(new(Context.WorkspaceId, Scan, "test", "", "name", false, 0, 80), default).Rows;
        // Two copies can share a name, so listed mods are identified by folder.
        public Dictionary<string, string> Keys() => Get<IModService>().InspectCatalogAsync(Game, Root, false, default).GetAwaiter().GetResult()
            .Mods.ToDictionary(m => Path.GetRelativePath(Root, m.FullPath).Replace('\\', '/'), m => m.DescriptorFile);
        public GameContext Context => Workspace.ReadContext(null).Context;
        public CollectionPage Page() => Workspace.BrowseCollections(new(Context.WorkspaceId, Context.Stamp, "test", Scan, null, null, 0, "", "order", false, 0, 80, []), null, default);

        public string[] Members() => Page().Rows.Select(r => $"{r.Name}:{r.Availability}").ToArray();

        public void Collection(params (string Descriptor, string Path)[] members)
        {
            var row = Get<IModCollection>();
            row.Game = "Fixture";
            row.Name = "Order";
            row.IsSelected = true;
            row.Mods = members.Select(m => m.Descriptor).ToArray();
            row.ModPaths = members.Select(m => m.Path).ToArray();
            row.ModNames = members.Select(m => "stored " + m.Descriptor).ToArray();
            Assert.True(Storage.SetModCollections([row]));
        }

        public void Aliases(params (string Descriptor, string Name)[] aliases) => Assert.True(Storage.SetModAliases(aliases.Select(a =>
        {
            var alias = Get<IModAlias>();
            alias.Game = "Fixture";
            alias.DescriptorFile = a.Descriptor;
            alias.NameOverride = a.Name;
            return alias;
        }).ToArray()));

        public ModTargetQuery Target(string id = null) =>
            new(Context.WorkspaceId, Context.Stamp, "test", Scan, Page().Revision, id, null, null);
        public ReloadReview Review(string id = null) => Workspace.ReviewReload(new(Target(id), "", Installed().Length), null, default);
        public Task<RefreshReport> Refresh(DescriptorOffer offer, string action = "refreshAll") =>
            Workspace.RefreshSourcesAsync(new(Guid.NewGuid(), offer.Ticket, action), null, default);

        // Every file and folder the game or v1 can see.
        public string[] Tree() => new[] { Data, Workshop, Custom }.Where(root => root != "").SelectMany(root =>
            Directory.EnumerateFileSystemEntries(root, "*", SearchOption.AllDirectories)).Order(StringComparer.Ordinal)
            .Select(p => $"{p}|{File.GetAttributes(p)}|{File.GetLastWriteTimeUtc(p).Ticks}|{(File.Exists(p) ? Convert.ToHexString(File.ReadAllBytes(p)) : "")}").ToArray();
    }

    [Theory]
    [InlineData(ModDescriptorType.JsonMetadata)]
    [InlineData(ModDescriptorType.JsonMetadataV2)]
    public async Task Json_sources_are_listed_from_every_root_without_writing(ModDescriptorType type)
    {
        using var game = new SourceGame(this, type);
        game.Add(game.Workshop, "123", "Workshop");
        var locked = game.Add(game.Local, "local", "Local");
        File.SetAttributes(Path.Combine(locked, ".metadata", "metadata.json"), FileAttributes.ReadOnly);
        game.Add(game.Local, "group/nested", "Nested");
        game.Add(game.Custom, "own", "Custom");
        game.Add(game.Local, "IronyModManager_Order", "IronyModManager_Order");
        Directory.CreateDirectory(Path.Combine(game.Local, "empty"));
        // Stale registrations belong to v1 and must be neither read nor repaired.
        Directory.CreateDirectory(Path.Combine(game.Data, "irony-mod"));
        File.WriteAllText(Path.Combine(game.Data, "irony-mod", "ghost.json"), "{ not json");
        var before = game.Tree();
        try
        {
            await game.Healthy();

            var rows = game.Installed();
            Assert.Equal(["Custom", "Local", "Nested", "Workshop"], rows.Select(r => r.Name));
            Assert.Equal(["irony-mod/own.json", "irony-mod/local.json", "irony-mod/nested.json", "irony-mod/ugc_123.json"], rows.Select(r => r.Descriptor));
            Assert.All(rows, r => Assert.False(r.Locked));
            Assert.All(rows, r => Assert.NotNull(r.Id));
            Assert.Equal("123", rows[^1].RemoteId);
            Assert.Equal(before, game.Tree());
        }
        finally { File.SetAttributes(Path.Combine(locked, ".metadata", "metadata.json"), FileAttributes.Normal); }
    }

    [Theory]
    [InlineData(".zip")]
    [InlineData(".bin")]
    public async Task Json_archives_are_never_mods_at_any_level(string extension)
    {
        using var game = new SourceGame(this);
        void Pack(params string[] path)
        {
            var file = Path.Combine(path) + extension;
            Directory.CreateDirectory(Path.GetDirectoryName(file));
            using var archive = ZipFile.Open(file, ZipArchiveMode.Create);
            using (var writer = new StreamWriter(archive.CreateEntry(".metadata/metadata.json").Open())) writer.Write("""{"name":"Archive","id":"","version":"1"}""");
            using (var writer = new StreamWriter(archive.CreateEntry("descriptor.mod").Open())) writer.Write("name=\"Archive\"");
        }
        foreach (var root in new[] { game.Local, game.Workshop, game.Custom })
        {
            Pack(root, "top");
            Pack(root, "plain", "inside");
            Pack(root, "group", "deep", "inside");
        }
        var real = game.Add(game.Local, "real", "Real");
        Pack(real, "payload");

        await game.Healthy();

        Assert.Equal("Real", Assert.Single(game.Installed()).Name);
    }

    [Fact]
    public async Task Json_malformed_metadata_stays_listed()
    {
        using var game = new SourceGame(this);
        File.WriteAllText(Path.Combine(game.Add(game.Local, "broken"), ".metadata", "metadata.json"), "{ not json");
        game.Add(game.Local, "good", "Good");

        await game.Healthy();

        Assert.Equal(["irony-mod/broken.json", "irony-mod/good.json"], game.Installed().Select(r => r.Descriptor).Order());
    }

    [Fact]
    public async Task Json_missing_local_folder_gives_virtual_members_and_its_return_is_noticed()
    {
        using var game = new SourceGame(this);
        var local = game.Add(game.Local, "local", "Local");
        game.Add(game.Custom, "own", "Custom");
        game.Collection(("irony-mod/local.json", local), ("irony-mod/own.json", ""));
        await game.Healthy();
        Assert.Equal(["Local:available", "Custom:available"], game.Members());

        Directory.Move(game.Local, game.Local + "-away");
        await game.Healthy();
        Assert.Equal(["stored irony-mod/local.json:missing", "Custom:available"], game.Members());
        Assert.False(Directory.Exists(game.Local));

        game.Restart();
        await game.Healthy();
        Assert.Single(game.Installed());
        Assert.False(Directory.Exists(game.Local));

        // The absence was an observation: once the folder exists, work based on it is stale.
        var page = game.Page();
        var offer = game.Review().Refresh;
        Directory.Move(game.Local + "-away", game.Local);
        Assert.Equal("stale", (await game.Workspace.RunAsync(new(page.WorkspaceId, "test", page.Revision, game.Scan, page.Inspection), null,
            profile.FullName, "apply", null, () => { }, _ => { }, default)).Status);
        Assert.Equal("refreshed", (await game.Refresh(offer)).Status);
        await game.Healthy();
        Assert.Equal(["Local:available", "Custom:available"], game.Members());
    }

    [Theory]
    [InlineData("workshop")]
    [InlineData("custom")]
    [InlineData("data")]
    public async Task Json_other_missing_roots_still_lock(string root)
    {
        using var game = new SourceGame(this);
        game.Add(game.Local, "local");
        await game.Healthy();
        Directory.Move(Path.Combine(profile.FullName, root), Path.Combine(profile.FullName, root + "-away"));

        var snapshot = await game.Read();

        Assert.Equal(nameof(GameStateLockReason.ExpectedSourceMissing), snapshot.LockReason);
        Assert.False(snapshot.Discovery.Authoritative);
    }

    // An access failure locks. It never shortens the list.
    [Theory]
    [InlineData("data/mod", "denied")]
    [InlineData("data/mod", "broken-link")]
    [InlineData("data/mod", "file")]
    [InlineData("data/mod/target", "broken-link")]
    [InlineData("custom/target/.metadata", "broken-link")]
    [InlineData("workshop", "denied")]
    [InlineData("custom", "denied")]
    [InlineData("data/mod/target", "denied")]
    [InlineData("workshop/target", "denied")]
    [InlineData("custom/target", "denied")]
    [InlineData("data/mod/target/.metadata/metadata.json", "denied")]
    [InlineData("workshop/target/.metadata/metadata.json", "denied")]
    [InlineData("custom/target/.metadata/metadata.json", "denied")]
    [InlineData("data/mod/target/.metadata/metadata.json", "in-use")]
    [InlineData("workshop/target/.metadata/metadata.json", "in-use")]
    [InlineData("custom/target/.metadata/metadata.json", "in-use")]
    public async Task Json_inaccessible_source_locks_and_never_shortens_the_list(string relative, string failure)
    {
        if (failure == "in-use" && !OperatingSystem.IsWindows()) return;
        using var game = new SourceGame(this);
        foreach (var root in new[] { game.Local, game.Workshop, game.Custom })
        {
            game.Add(root, "target", Path.GetFileName(root) + " target");
            game.Add(root, "other", Path.GetFileName(root) + " other");
        }
        await game.Healthy();
        Assert.Equal(6, game.Installed().Length);

        using (Break(Path.Combine(profile.FullName, relative), failure))
        {
            var snapshot = await game.Read();

            Assert.Equal(nameof(GameStateLockReason.DiscoveryUnavailable), snapshot.LockReason);
            Assert.False(snapshot.Discovery.Authoritative);
            Assert.True(snapshot.Discovery.Cached);
            Assert.Equal(6, snapshot.Discovery.Total);
        }

        // A readable source alone does not release the lock.
        Assert.Equal(nameof(GameStateLockReason.DiscoveryUnavailable), (await game.Read()).LockReason);
    }

    private sealed class Undo(Action action) : IDisposable
    {
        public void Dispose() => action();
    }

    private static void Link(string path, string target)
    {
        if (OperatingSystem.IsWindows())
        {
            // A junction needs no privilege, unlike a symbolic link.
            using var link = Process.Start(new ProcessStartInfo("cmd.exe", $"/c mklink /J \"{path}\" \"{target}\"") { CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = true });
            link.WaitForExit();
            Assert.Equal(0, link.ExitCode);
        }
        else Directory.CreateSymbolicLink(path, target);
    }

    private static void Unlink(string path)
    {
        if (OperatingSystem.IsWindows()) Directory.Delete(path); else File.Delete(path);
    }

    private static IDisposable Break(string path, string failure)
    {
        var aside = path + "-aside";
        switch (failure)
        {
            case "in-use":
                return new FileStream(path, FileMode.Open, FileAccess.ReadWrite, FileShare.None);
            case "file":
                Directory.Move(path, aside);
                File.WriteAllText(path, "");
                return new Undo(() => { File.Delete(path); Directory.Move(aside, path); });
            case "broken-link":
                Directory.Move(path, aside);
                var target = Directory.CreateDirectory(path + "-target").FullName;
                Link(path, target);
                Directory.Delete(target);
                return new Undo(() =>
                {
                    Unlink(path);
                    Directory.Move(aside, path);
                });
        }

        if (!OperatingSystem.IsWindows())
        {
            var mode = File.GetUnixFileMode(path);
            File.SetUnixFileMode(path, UnixFileMode.None);
            return new Undo(() => File.SetUnixFileMode(path, mode));
        }

        var rule = new FileSystemAccessRule(WindowsIdentity.GetCurrent().User, FileSystemRights.Read, AccessControlType.Deny);
        void Apply(Action<FileSystemSecurity> change)
        {
            if (File.Exists(path))
            {
                var info = new FileInfo(path);
                var access = info.GetAccessControl(AccessControlSections.Access);
                change(access);
                info.SetAccessControl(access);
            }
            else
            {
                var info = new DirectoryInfo(path);
                var access = info.GetAccessControl(AccessControlSections.Access);
                change(access);
                info.SetAccessControl(access);
            }
        }
        var file = File.Exists(path);
        Apply(a => a.AddAccessRule(rule));
        return new Undo(() =>
        {
            // The denied entry may no longer be probed, so restore by its known kind.
            if (file)
            {
                var clean = new FileSecurity();
                clean.SetAccessRuleProtection(false, false);
                new FileInfo(path).SetAccessControl(clean);
            }
            else
            {
                var clean = new DirectorySecurity();
                clean.SetAccessRuleProtection(false, false);
                new DirectoryInfo(path).SetAccessControl(clean);
            }
        });
    }

    [Fact]
    public async Task Json_same_leaf_copies_are_separate_mods_with_stable_keys()
    {
        using var game = new SourceGame(this);
        game.Add(game.Local, "same", "Same");
        game.Add(game.Custom, "same", "Same");
        // A local folder can carry a literal Workshop stem.
        game.Add(game.Workshop, "77", "Seven");
        game.Add(game.Local, "ugc_77", "Seven copy");
        // One root: the top-level folder first, then the ordinally first path.
        game.Add(game.Custom, "a/deep", "A");
        game.Add(game.Custom, "b/deep", "B");
        game.Add(game.Custom, "a/top", "Nested top");
        game.Add(game.Custom, "top", "Top");
        await game.Healthy();

        var rows = game.Installed();
        Assert.Equal(8, rows.Length);
        Assert.Equal(8, rows.Select(r => r.Id).Distinct().Count());
        Assert.All(rows, r => Assert.NotNull(r.Id));
        var keys = game.Keys();
        Assert.Equal("irony-mod/same.json", keys["data/mod/same"]);
        Assert.Matches("^irony-mod/@custom-[0-9a-f]{16}/same\\.json$", keys["custom/same"]);
        Assert.Equal("irony-mod/ugc_77.json", keys["workshop/77"]);
        Assert.Matches("^irony-mod/@mod-[0-9a-f]{16}/ugc_77\\.json$", keys["data/mod/ugc_77"]);
        Assert.Equal("irony-mod/deep.json", keys["custom/a/deep"]);
        Assert.Matches("^irony-mod/@custom-[0-9a-f]{16}/deep\\.json$", keys["custom/b/deep"]);
        Assert.Equal("irony-mod/top.json", keys["custom/top"]);
        Assert.Matches("^irony-mod/@custom-[0-9a-f]{16}/top\\.json$", keys["custom/a/top"]);

        await game.Healthy();
        Assert.Equal(keys, game.Keys());
        game.Restart();
        await game.Healthy();
        Assert.Equal(keys, game.Keys());
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Json_members_follow_their_folder_through_a_collision(bool restart)
    {
        using var game = new SourceGame(this);
        async Task Again()
        {
            if (restart) game.Restart();
            await game.Healthy();
        }
        var custom = game.Add(game.Custom, "same", "Custom");
        game.Collection(("irony-mod/same.json", custom));
        await game.Healthy();
        Assert.Equal(["Custom:available"], game.Members());
        var stored = Slots();

        // The collision appears. The stored key now belongs to the other copy.
        var local = game.Add(game.Local, "same", "Local");
        await Again();
        Assert.Equal(["Custom:available"], game.Members());
        Assert.Equal(stored, Slots());

        var keys = game.Keys();
        game.Collection(("irony-mod/same.json", custom), (keys["custom/same"], custom), ("irony-mod/same.json", local));
        game.Restart();
        await Again();
        Assert.Equal(["Custom:available", "Custom:available", "Local:available"], game.Members());
        stored = Slots();

        // The qualified copy is gone. Another member owns the remaining copy, so these are missing.
        Directory.Move(custom, Path.Combine(profile.FullName, "parked"));
        await Again();
        Assert.Equal(["stored irony-mod/same.json:missing", $"stored {keys["custom/same"]}:missing", "Local:available"], game.Members());

        // It returns: members bind to it again by path.
        Directory.Move(Path.Combine(profile.FullName, "parked"), custom);
        await Again();
        Assert.Equal(["Custom:available", "Custom:available", "Local:available"], game.Members());

        // The plain-key copy is gone: the collision and the qualifier disappear.
        Directory.Delete(local, true);
        await Again();
        Assert.Equal("irony-mod/same.json", Assert.Single(game.Installed()).Descriptor);
        Assert.Equal(["Custom:available", "Custom:available", "stored irony-mod/same.json:missing"], game.Members());

        // Nobody points at the remaining copy: the exact key falls back to it, the others stay missing.
        game.Collection((keys["custom/same"], Path.Combine(game.Custom, "gone")), ("irony-mod/same.json", local), ("irony-mod/same.json", local));
        game.Restart();
        await Again();
        Assert.Equal([$"stored {keys["custom/same"]}:missing", "Custom:available", "Custom:available"], game.Members());
        // Without stored paths the exact key still stands for the copy.
        game.Collection((keys["custom/same"], ""), ("irony-mod/same.json", ""));
        game.Restart();
        await Again();
        Assert.Equal([$"stored {keys["custom/same"]}:missing", "Custom:available"], game.Members());
        stored = Slots();

        // No copy remains.
        Directory.Delete(custom, true);
        await Again();
        Assert.All(game.Page().Rows, r => Assert.Equal("missing", r.Availability));
        // Resolution never rewrites stored slots.
        Assert.Equal(stored, Slots());

        (string, string)[] Slots() => game.Storage.GetModCollections().Single().Members.Select(m => (m.Descriptor, m.Path)).ToArray();
    }

    [Fact]
    public async Task Json_aliases_follow_keys_in_both_directions()
    {
        using var game = new SourceGame(this);
        string Alias(string name) => game.Installed().Single(r => r.Name == name).Alias;
        var custom = game.Add(game.Custom, "same", "Custom");
        game.Aliases(("irony-mod/same.json", "plain"));
        await game.Healthy();
        Assert.Equal("plain", Alias("Custom"));

        // The plain key moves to the new copy, and its alias moves with it.
        var local = game.Add(game.Local, "same", "Local");
        await game.Healthy();
        Assert.Equal("plain", Alias("Local"));
        Assert.True(string.IsNullOrEmpty(Alias("Custom")));
        var qualified = game.Keys()["custom/same"];

        // A qualified alias stays with its copy while that copy exists.
        game.Aliases((qualified, "qualified"));
        game.Restart();
        await game.Healthy();
        Assert.Equal("qualified", Alias("Custom"));
        Assert.True(string.IsNullOrEmpty(Alias("Local")));

        // Without that copy it applies to the plain key, unless that mod has its own alias.
        Directory.Move(custom, Path.Combine(profile.FullName, "parked"));
        await game.Healthy();
        Assert.Equal("qualified", Alias("Local"));
        game.Aliases((qualified, "qualified"), ("irony-mod/same.json", "own"));
        game.Restart();
        await game.Healthy();
        Assert.Equal("own", Alias("Local"));

        // The collision ends from the other side.
        game.Aliases((qualified, "qualified"));
        game.Restart();
        Directory.Move(Path.Combine(profile.FullName, "parked"), custom);
        Directory.Delete(local, true);
        await game.Healthy();
        Assert.Equal("qualified", Alias("Custom"));
    }

    [Fact]
    public async Task Json_undo_crosses_a_key_change()
    {
        using var game = new SourceGame(this);
        var custom = game.Add(game.Custom, "same", "Custom");
        game.Add(game.Custom, "other", "Other");
        game.Collection(("irony-mod/same.json", custom), ("irony-mod/other.json", Path.Combine(game.Custom, "other")));
        await game.Healthy();
        string Edit(string operation, MembershipChange change = null)
        {
            var page = game.Page();
            return game.Workspace.EditCollection(new(Guid.NewGuid(), page.WorkspaceId, page.Stamp, "test", page.Revision, page.Active.Id, page.Active.Id,
                operation, null, change), null, profile.FullName, () => { }, default).Status;
        }
        Assert.Equal("changed", Edit("remove", new(game.Scan, [], [1])));
        Assert.Equal(["Other:available"], game.Members());

        game.Add(game.Local, "same", "Local");
        await game.Healthy();
        Assert.Equal("changed", Edit("undo"));
        Assert.Equal(["Custom:available", "Other:available"], game.Members());

        Directory.Delete(Path.Combine(game.Local, "same"), true);
        await game.Healthy();
        Assert.Equal("changed", Edit("redo"));
        Assert.Equal("changed", Edit("undo"));
        Assert.Equal(["Custom:available", "Other:available"], game.Members());
    }

    [Fact]
    public async Task Json_apply_writes_both_same_leaf_folders()
    {
        using var game = new SourceGame(this, ModDescriptorType.JsonMetadataV2);
        var local = game.Add(game.Local, "same", "Local");
        var custom = game.Add(game.Custom, "same", "Custom");
        game.Collection(("irony-mod/same.json", custom), ("irony-mod/same.json", local));
        await game.Healthy();
        var page = game.Page();

        var run = await game.Workspace.RunAsync(new(page.WorkspaceId, "test", page.Revision, game.Scan, page.Inspection), null, profile.FullName,
            "apply", null, () => { }, _ => { }, default);

        Assert.Equal("applied", run.Status);
        var text = File.ReadAllText(Path.Combine(game.Data, "playsets.json"));
        string[] Paths() => System.Text.Json.JsonDocument.Parse(text).RootElement.GetProperty("playsets")[0].GetProperty("orderedListMods")
            .EnumerateArray().Select(m => m.GetProperty("path").GetString()).ToArray();
        Assert.Equal([custom.Replace('\\', '/') + "/", local.Replace('\\', '/') + "/"], Paths());
    }

    [Theory]
    [InlineData(ModDescriptorType.JsonMetadata, "content_load.json")]
    [InlineData(ModDescriptorType.JsonMetadataV2, "playsets.json")]
    public async Task Json_apply_puts_an_enabled_patch_mod_last(ModDescriptorType type, string file)
    {
        using var game = new SourceGame(this, type);
        var custom = game.Add(game.Custom, "zulu", "Zulu");
        var local = game.Add(game.Local, "one", "One");
        game.Collection(("irony-mod/zulu.json", custom), ("irony-mod/one.json", local));
        var row = game.Storage.GetModCollections().Single();
        var key = row.PatchDirectoryName;
        var patch = Directory.CreateDirectory(Path.Combine(game.Local, key)).FullName;
        OwnFixture(row, game.Data, game.Local, patch, Guid.NewGuid());
        var payload = Path.Combine(patch, "common", "fix.txt");
        Directory.CreateDirectory(Path.GetDirectoryName(payload));
        File.WriteAllText(payload, "a = 1");
        void Enable(bool enabled)
        {
            row.PatchModEnabled = enabled;
            Assert.True(game.Storage.SetModCollections([row]));
            game.Restart();
        }
        async Task<GameRun> Apply()
        {
            await game.Healthy();
            var page = game.Page();
            return await game.Workspace.RunAsync(new(page.WorkspaceId, "test", page.Revision, game.Scan, page.Inspection), null, profile.FullName,
                "apply", null, () => { }, _ => { }, default);
        }
        string[] Order()
        {
            var root = System.Text.Json.JsonDocument.Parse(File.ReadAllText(Path.Combine(game.Data, file))).RootElement;
            var list = type == ModDescriptorType.JsonMetadata ? root.GetProperty("enabledMods") : root.GetProperty("playsets")[0].GetProperty("orderedListMods");
            return list.EnumerateArray().Select(m => m.GetProperty("path").GetString().Replace('\\', '/').TrimEnd('/')).ToArray();
        }
        var mods = new[] { custom, local }.Select(p => p.Replace('\\', '/')).ToArray();
        var registration = Path.Combine(game.Data, "irony-mod", key + ".json");
        MapLauncher(game);
        var metadata = Path.Combine(patch, ".metadata", "metadata.json");

        Enable(true);
        var run = await Apply();
        Assert.Equal("applied", run.Status);
        Assert.True(run.PatchChanged);
        Assert.Equal([.. mods, patch.Replace('\\', '/')], Order());
        Assert.Equal(key, System.Text.Json.JsonDocument.Parse(File.ReadAllText(metadata)).RootElement.GetProperty("name").GetString());
        Assert.False(File.Exists(registration));
        if (type == ModDescriptorType.JsonMetadata) Assert.Equal([.. mods, patch.Replace('\\', '/')], LauncherPaths(game));

        // The patch is not a mod of its own, and applying again changes nothing.
        await game.Healthy();
        Assert.Equal(["One", "Zulu"], game.Installed().Select(r => r.Name).Order());
        run = await Apply();
        Assert.Equal("applied", run.Status);
        Assert.False(run.PatchChanged);
        Assert.Equal([.. mods, patch.Replace('\\', '/')], Order());

        // Disabling removes it from the order and changes no patch file.
        Enable(false);
        run = await Apply();
        Assert.Equal("applied", run.Status);
        Assert.False(run.PatchChanged);
        if (type == ModDescriptorType.JsonMetadata) Assert.Equal(mods, LauncherPaths(game));
        Assert.Equal(mods, Order());
        Assert.False(File.Exists(registration));
        Assert.Equal("a = 1", File.ReadAllText(payload));
    }

    [Theory]
    [InlineData("custom")]
    [InlineData("local")]
    public async Task Json_apply_writes_a_folder_once_when_its_twin_is_deleted(string deleted)
    {
        using var game = new SourceGame(this, ModDescriptorType.JsonMetadataV2);
        var custom = game.Add(game.Custom, "same", "Custom");
        var local = game.Add(game.Local, "same", "Local");
        var other = game.Add(game.Local, "other", "Other");
        await game.Healthy();
        var qualified = game.Keys()["custom/same"];
        game.Collection((qualified, custom), ("irony-mod/other.json", other), ("irony-mod/same.json", local));
        game.Restart();
        Directory.Delete(deleted == "custom" ? custom : local, true);
        await game.Healthy();
        var page = game.Page();
        Assert.Equal(deleted == "custom" ? ["missing", "available", "available"] : ["available", "available", "missing"], page.Rows.Select(r => r.Availability));

        var run = await game.Workspace.RunAsync(new(page.WorkspaceId, "test", page.Revision, game.Scan, page.Inspection), null, profile.FullName,
            "apply", null, () => { }, _ => { }, default);

        Assert.Equal("applied", run.Status);
        var paths = System.Text.Json.JsonDocument.Parse(File.ReadAllText(Path.Combine(game.Data, "playsets.json"))).RootElement.GetProperty("playsets")[0]
            .GetProperty("orderedListMods").EnumerateArray().Select(m => m.GetProperty("path").GetString().TrimEnd('/')).ToArray();
        string[] expected = deleted == "custom" ? [other, local] : [custom, other];
        Assert.Equal(expected.Select(p => p.Replace('\\', '/')), paths);

        // The missing member can be removed on its own.
        var position = Array.FindIndex(page.Rows, r => r.Availability == "missing") + 1;
        page = game.Page();
        var removed = game.Workspace.EditCollection(new(Guid.NewGuid(), page.WorkspaceId, game.Context.Stamp, "test", page.Revision, page.Active.Id, page.Active.Id,
            "removeVirtual", null, new(game.Scan, [], [position]), Inspection: page.Inspection), null, profile.FullName, () => { }, default);
        Assert.Equal("changed", removed.Status);
        Assert.All(game.Page().Rows, r => Assert.Equal("available", r.Availability));
        Assert.Equal(2, game.Page().Rows.Length);
    }

    [Fact]
    public async Task Json_missing_twin_takes_over_only_when_nothing_else_stands_for_the_folder()
    {
        using var game = new SourceGame(this);
        var custom = game.Add(game.Custom, "same", "Custom");
        var local = game.Add(game.Local, "same", "Local");
        await game.Healthy();
        var qualified = game.Keys()["custom/same"];
        game.Collection((qualified, custom), ("irony-mod/same.json", local));
        game.Restart();
        Directory.Delete(custom, true);
        await game.Healthy();
        Assert.Equal([$"stored {qualified}:missing", "Local:available"], game.Members());

        // Unchecking the installed mod removes only its own member. The old one then falls back to it, as in v1.
        CollectionEditResult Uncheck()
        {
            var page = game.Page();
            var list = game.Workspace.BrowseInstalled(new(page.WorkspaceId, game.Scan, "test", "", "name", false, 0, 80, "browse", page.Revision), default);
            return game.Workspace.EditCollection(new(Guid.NewGuid(), page.WorkspaceId, game.Context.Stamp, "test", page.Revision, page.Active.Id, page.Active.Id,
                "uncheck", null, new(game.Scan, [list.Rows.Single().Id], []), FilterId: list.FilterId), null, profile.FullName, () => { }, default);
        }
        Assert.Equal("changed", Uncheck().Status);
        Assert.Equal(["Local:available"], game.Members());
        Assert.Equal("changed", Uncheck().Status);
        Assert.Empty(game.Members());

        // One mod repeated under both of its keys stays repeated after the fallback.
        game.Collection((qualified, custom), ("irony-mod/same.json", custom));
        game.Restart();
        await game.Healthy();
        Assert.Equal(["Local:available", "Local:available"], game.Members());
    }

    // Owner decision for #120: the same folder name is the same mod, so a missing twin takes over again, as in v1.
    [Theory]
    [InlineData("deselectAll")]
    [InlineData("toggleAll")]
    public async Task Json_missing_twin_takes_over_after_a_bulk_uncheck(string operation)
    {
        using var game = new SourceGame(this);
        var custom = game.Add(game.Custom, "same", "Custom");
        var local = game.Add(game.Local, "same", "Local");
        await game.Healthy();
        var qualified = game.Keys()["custom/same"];
        game.Collection((qualified, custom), ("irony-mod/same.json", local));
        game.Restart();
        Directory.Delete(custom, true);
        await game.Healthy();
        var before = game.Storage.GetModCollections().Single().Members.Select(m => (m.Descriptor, m.Path)).ToArray();
        string Run(string command)
        {
            var page = game.Page();
            var list = game.Workspace.BrowseInstalled(new(page.WorkspaceId, game.Scan, "test", "", "name", false, 0, 80, "browse", page.Revision), default);
            var edit = new CollectionEdit(Guid.NewGuid(), page.WorkspaceId, game.Context.Stamp, "test", page.Revision, page.Active.Id, page.Active.Id, command, null);
            edit = command switch
            {
                "deselectAll" => edit with { Membership = new(game.Scan, [], []) },
                "toggleAll" => edit with { FilterId = list.FilterId },
                _ => edit
            };
            return game.Workspace.EditCollection(edit, null, profile.FullName, () => { }, default).Status;
        }

        Assert.Equal("changed", Run(operation));
        Assert.Equal(["Local:available"], game.Members());
        Assert.Equal("changed", Run("undo"));
        Assert.Equal([$"stored {qualified}:missing", "Local:available"], game.Members());
        Assert.Equal(before, game.Storage.GetModCollections().Single().Members.Select(m => (m.Descriptor, m.Path)));
        Assert.Equal("changed", Run(operation));
        Assert.Equal("changed", Run(operation));
        Assert.Empty(game.Members());
    }

    [Fact]
    public async Task Json_import_preview_counts_a_missing_twin_as_missing()
    {
        using var game = new SourceGame(this);
        var custom = game.Add(game.Custom, "same", "Custom");
        var local = game.Add(game.Local, "same", "Local");
        await game.Healthy();
        game.Collection((game.Keys()["custom/same"], custom), ("irony-mod/same.json", local));
        game.Restart();
        await game.Healthy();
        ReportScope Scope()
        {
            var page = game.Page();
            return new(page.WorkspaceId, "test", page.Revision, game.Scan, page.Inspection);
        }
        var file = Path.Combine(profile.FullName, "export.zip");
        using (var output = File.Create(file))
            Assert.Equal("ready", game.Workspace.ReviewFile(Scope(), null, profile.FullName, "native", null, null, output, default).Status);
        FileReview Preview()
        {
            var result = game.Workspace.ReviewFile(Scope(), null, profile.FullName, null, file, "Imported", null, default);
            Assert.Equal("preview", result.Status);
            return result.Review;
        }
        var both = Preview();
        Assert.Equal((2, 2, 0), (both.Members, both.Resolved, both.Missing));

        Directory.Delete(custom, true);
        await game.Healthy();
        var one = Preview();
        Assert.Equal((2, 1, 1), (one.Members, one.Resolved, one.Missing));
    }

    [Fact]
    public async Task Json_alias_edits_reach_a_missing_member_and_its_installed_twin()
    {
        using var game = new SourceGame(this);
        var top = game.Add(game.Workshop, "123", "Top");
        var nested = game.Add(game.Workshop, "group/123", "Nested");
        await game.Healthy();
        var qualified = game.Keys()["workshop/group/123"];
        game.Collection((qualified, nested), ("irony-mod/ugc_123.json", nested), ("irony-mod/ugc_123.json", top));
        game.Restart();
        Directory.Delete(nested, true);
        await game.Healthy();
        game.Workspace.WorkingStatus(profile.FullName, false);
        string[] Names() => game.Page().Rows.Select(r => string.IsNullOrEmpty(r.Alias) ? "-" : r.Alias)
            .Append(game.Installed().Single().Alias is { Length: > 0 } a ? a : "-").ToArray();
        string Edit(int position, string value)
        {
            var page = game.Page();
            var review = game.Workspace.ReviewMod(new(page.WorkspaceId, game.Context.Stamp, "test", game.Scan, page.Revision, null, page.Active.Id, position), null, default);
            return game.Workspace.EditAlias(new(Guid.NewGuid(), review.Alias.Ticket, value), null, () => { }, default).Status;
        }
        Assert.Equal(["missing", "missing", "available"], game.Page().Rows.Select(r => r.Availability));

        // The installed copy inherits the alias of the missing qualified member.
        Assert.Equal("changed", Edit(1, "lost"));
        Assert.Equal(["lost", "-", "lost", "lost"], Names());
        // Both rows with the plain key share its alias.
        Assert.Equal("changed", Edit(3, "own"));
        Assert.Equal(["lost", "own", "own", "own"], Names());
        Assert.Equal("changed", Edit(2, ""));
        Assert.Equal(["lost", "-", "lost", "lost"], Names());
        Assert.Equal("changed", Edit(1, ""));
        Assert.Equal(["-", "-", "-", "-"], Names());
    }

    [Fact]
    public async Task Json_clearing_an_alias_shows_the_inherited_one_and_allows_the_next_edit()
    {
        using var game = new SourceGame(this);
        // Only installed mods with a Workshop ID offer an alias on their row.
        game.Add(game.Workshop, "123", "Top");
        var nested = game.Add(game.Workshop, "group/123", "Nested");
        await game.Healthy();
        var qualified = game.Keys()["workshop/group/123"];
        Directory.Delete(nested, true);
        game.Aliases(("irony-mod/ugc_123.json", "own"), (qualified, "inherited"));
        game.Restart();
        await game.Healthy();
        InstalledRow Row() => game.Installed().Single();
        string Edit(string value)
        {
            game.Workspace.WorkingStatus(profile.FullName, false);
            var review = game.Workspace.ReviewMod(game.Target(Row().Id), null, default);
            return game.Workspace.EditAlias(new(Guid.NewGuid(), review.Alias.Ticket, value), null, () => { }, default).Status;
        }
        Assert.Equal("own", Row().Alias);

        Assert.Equal("changed", Edit(""));
        Assert.Equal("inherited", Row().Alias);
        Assert.Equal("changed", Edit(""));
        Assert.True(string.IsNullOrEmpty(Row().Alias));
        Assert.Equal("changed", Edit("again"));
        Assert.Equal("again", Row().Alias);
    }

    // An existing catalog proves that a mod folder was seen, so its loss locks after an upgrade too.
    [Theory]
    [InlineData(ModDescriptorType.DescriptorMod, 1)]
    [InlineData(ModDescriptorType.JsonMetadata, 2)]
    [InlineData(ModDescriptorType.JsonMetadataV2, 2)]
    public async Task Catalog_key_changes_only_for_games_without_descriptor_files(ModDescriptorType type, int format)
    {
        using var game = new SourceGame(this, type);
        await game.Healthy();
        var selected = game.Game;
        string Key(int value) => Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(System.Text.Json.JsonSerializer.SerializeToUtf8Bytes(new
        {
            Format = value, Parser = 1, selected.Type, selected.UserDirectory, selected.ModDescriptorType, selected.CustomModDirectory,
            selected.WorkshopDirectory, selected.SteamAppId, selected.BaseSteamGameDirectory, selected.LinuxProtonVersion
        })));

        Assert.NotNull(game.Storage.ReadCatalog(profile.FullName, Key(format)));
        Assert.Null(game.Storage.ReadCatalog(profile.FullName, Key(3 - format)));
    }

    [Theory]
    [InlineData(ModDescriptorType.JsonMetadata, "content_load.json")]
    [InlineData(ModDescriptorType.JsonMetadataV2, "playsets.json")]
    public async Task Json_dlc_save_keeps_the_mod_order(ModDescriptorType type, string file)
    {
        using var game = new SourceGame(this, type);
        var local = game.Add(game.Local, "one", "One");
        var first = game.Add(game.Custom, "zulu", "Zulu");
        game.Collection(("irony-mod/zulu.json", first), ("irony-mod/one.json", local));
        var install = Directory.CreateDirectory(Path.Combine(profile.FullName, "install")).FullName;
        File.WriteAllText(Path.Combine(install, "fixture.exe"), "fixture");
        var dlc = Directory.CreateDirectory(Path.Combine(install, "dlc", "first")).FullName;
        File.WriteAllText(Path.Combine(dlc, "first.dlc"), """{"name":"First","displayName":{"en":"First"},"id":{"paradox":"987"}}""");
        var selected = game.Game;
        selected.ExecutableLocation = Path.Combine(install, "fixture.exe");
        Assert.True(game.Get<IGameService>().Save(selected));
        var output = Path.Combine(game.Data, file);
        // Neither alphabetical nor root order.
        string[] order = [first.Replace('\\', '/'), local.Replace('\\', '/')];
        File.WriteAllText(output, type == ModDescriptorType.JsonMetadata
            ? $$"""{"enabledUGC":[],"disabledDLC":[],"enabledMods":[{"path":"{{order[0]}}"},{"path":"{{order[1]}}"}]}"""
            : $$"""{"file_version":"1.0.0","playsets":[{"DLC":[],"isActive":true,"isAutomaticallySorted":false,"name":"IronyModManager","orderedListMods":[{"isEnabled":true,"path":"{{order[0]}}/"},{"isEnabled":true,"path":"{{order[1]}}/"}]}]}""");
        await game.Healthy();
        DlcResult Edit(Guid? ticket = null, bool[] enabled = null) => game.Workspace.Dlc(
            new(game.Context.WorkspaceId, "test", game.Scan, ticket, enabled), null, profile.FullName, () => { }, default);

        var review = Edit();
        Assert.Equal("ready", review.Status);
        Assert.Equal(["First"], review.Rows.Select(r => r.Name));
        Assert.Equal("saved", Edit(review.Ticket, [false]).Status);

        var text = File.ReadAllText(output);
        Assert.Contains(type == ModDescriptorType.JsonMetadata ? "987" : "First", text);
        var saved = System.Text.Json.JsonDocument.Parse(text).RootElement;
        var list = type == ModDescriptorType.JsonMetadata ? saved.GetProperty("enabledMods") : saved.GetProperty("playsets")[0].GetProperty("orderedListMods");
        Assert.Equal(order, list.EnumerateArray().Select(m => m.GetProperty("path").GetString().TrimEnd('/')));
        Assert.False(Directory.Exists(Path.Combine(game.Data, "irony-mod")));
    }

    [Fact]
    public async Task Json_refresh_reads_every_root_and_writes_nothing()
    {
        using var game = new SourceGame(this);
        var gone = game.Add(game.Local, "gone", "Gone");
        game.Add(game.Custom, "stays", "Stays");
        game.Collection(("irony-mod/gone.json", gone));
        await game.Healthy();
        var row = game.Installed().Single(r => r.Name == "Stays").Id;
        var review = game.Review(row);
        Directory.Delete(gone, true);
        game.Add(game.Workshop, "5", "New");
        game.Add(game.Custom, "stays", "Renamed");
        var before = game.Tree();
        var store = File.ReadAllBytes(StoreFile);

        Assert.Null(review.Reload);
        Assert.True(review.Refresh.Single);
        var report = await game.Refresh(review.Refresh, "refresh");

        Assert.Equal("refreshed", report.Status);
        var published = game.Workspace.Reconciled(game.Workspace.Inventory.Scan);
        Assert.Equal(2, published.Discovery.Total);
        Assert.True(published.Discovery.Authoritative);
        Assert.Equal(before, game.Tree());
        Assert.Equal(store, File.ReadAllBytes(StoreFile));
        // One offer allows one refresh.
        Assert.Equal("stale", (await game.Refresh(review.Refresh, "refresh")).Status);
        await game.Healthy();
        Assert.Equal(["New", "Renamed"], game.Installed().Select(r => r.Name));
        Assert.Equal(["stored irony-mod/gone.json:missing"], game.Members());
    }

    [Fact]
    public async Task Json_refresh_is_refused_while_locked_and_keeps_the_lock()
    {
        using var game = new SourceGame(this);
        game.Add(game.Local, "local", "Local");
        await game.Healthy();
        DescriptorOffer offer;
        var target = game.Target();
        offer = game.Review().Refresh;
        var safety = game.Get<IGameStateSafetyService>();
        Assert.True(safety.Lock(game.Game, GameStateLockReason.WriteAccessFailure, "fixture"));
        var held = safety.GetLock(game.Game);

        Assert.Equal("stale", (await game.Refresh(offer)).Status);
        Assert.Null(game.Workspace.ReviewReload(new(target, "", 1), null, default).Refresh);
        Assert.Same(held, safety.GetLock(game.Game));
    }

    [Fact]
    public async Task Json_refresh_offer_expires_with_its_workspace_revision()
    {
        using var game = new SourceGame(this);
        game.Add(game.Local, "local", "Local");
        await game.Healthy();
        var offer = game.Review().Refresh;
        Assert.False(offer.Single);
        Assert.Equal("stale", (await game.Refresh(offer, "refresh")).Status);
        await game.Healthy();
        var scan = game.Scan;

        Assert.Equal("stale", (await game.Refresh(offer)).Status);
        Assert.Equal(scan, game.Scan);
        Assert.Single(game.Installed());
    }

    // Forwards every call and can hold one catalog scan after it has read the sources.
    public class HeldService : System.Reflection.DispatchProxy
    {
        public IModService Inner;
        public TaskCompletionSource Hold;
        public readonly TaskCompletionSource Reached = new(TaskCreationOptions.RunContinuationsAsynchronously);

        protected override object Invoke(System.Reflection.MethodInfo method, object[] args)
        {
            object result;
            try { result = method.Invoke(Inner, args); }
            catch (System.Reflection.TargetInvocationException ex) { throw ex.InnerException; }
            if (method.Name != nameof(IModService.InspectCatalogAsync) || Hold is not { } hold) return result;
            Hold = null;
            async Task<InstalledModsResult> Later()
            {
                var value = await (Task<InstalledModsResult>)result;
                Reached.SetResult();
                await hold.Task;
                return value;
            }
            return Later();
        }
    }

    [Fact]
    public async Task Json_refresh_result_superseded_by_a_newer_scan_is_not_published()
    {
        using var game = new SourceGame(this);
        game.Add(game.Local, "first", "First");
        var service = System.Reflection.DispatchProxy.Create<IModService, HeldService>();
        var held = (HeldService)(object)service;
        held.Inner = game.Get<IModService>();
        game.Workspace = new GameWorkspace(game.Get<IGameService>(), service, game.Get<IGameStateSafetyService>(), game.Get<IModCollectionService>());
        game.Workspace.EnableReconciliation(profile.FullName);
        await game.Healthy();
        var offer = game.Review().Refresh;
        var release = held.Hold = new(TaskCreationOptions.RunContinuationsAsynchronously);

        var refresh = game.Refresh(offer);
        await held.Reached.Task;
        game.Add(game.Local, "second", "Second");
        await game.Healthy();
        release.SetResult();

        Assert.Equal("stale", (await refresh).Status);
        Assert.Equal(["First", "Second"], game.Installed().Select(r => r.Name));
        Assert.Throws<DiscoveryException>(() => game.Workspace.Reconciled(game.Scan));
    }

    [Fact]
    public async Task Json_games_reject_descriptor_operations()
    {
        using var game = new SourceGame(this);
        game.Add(game.Local, "local", "Local");
        await game.Healthy();
        var snapshot = await game.Read();
        Assert.False(snapshot.Configuration.DescriptorFiles);
        var before = game.Tree();
        var review = game.Review(game.Installed().Single().Id);
        Assert.Null(review.Reload);
        Assert.Null(review.Menu?.Offer);
        foreach (var action in new[] { "check", "reload", "reloadAll" })
            Assert.Equal("unsupported", (await game.Workspace.ReloadAsync(new(Guid.NewGuid(), review.Refresh.Ticket, action), null, false, _ => { }, default)).Status);

        var context = game.Workspace.ReadContext(null);
        var draft = context.Candidate ?? context.Context.Draft;
        Assert.False(draft.RefreshDescriptors);
        Assert.Equal("invalid", game.Workspace.ChangeGame(context.Context.Stamp, "test", draft with { RefreshDescriptors = true }, null, () => { }).Status);
        Assert.Equal(before, game.Tree());
    }

    [Fact]
    public async Task Descriptor_games_keep_their_descriptor_list_and_actions()
    {
        using var game = new SourceGame(this, ModDescriptorType.DescriptorMod);
        Directory.CreateDirectory(Path.Combine(game.Local, "real"));
        File.WriteAllText(Path.Combine(game.Local, "real.mod"), "name=\"Real\"\npath=\"mod/real\"");
        // Metadata folders mean nothing to a descriptor game.
        game.Add(game.Local, "json", "Json");
        var snapshot = await game.Read();
        Assert.True(snapshot.Discovery.Authoritative);
        Assert.True(snapshot.Configuration.DescriptorFiles);
        Assert.Equal("mod/real.mod", Assert.Single(game.Installed()).Descriptor);

        var review = game.Review(game.Installed().Single().Id);

        Assert.NotNull(review.Reload);
        Assert.Null(review.Refresh);
        Assert.Equal("unsupported", (await game.Refresh(review.Reload)).Status);
    }

    private static string MergeLabel(string key) => key == "MergedCollectionPrefix" ? "Merged" : "M";

    [Theory]
    [InlineData(ModDescriptorType.JsonMetadata)]
    [InlineData(ModDescriptorType.JsonMetadataV2)]
    public async Task Json_merge_publishes_one_loadable_folder(ModDescriptorType type)
    {
        using var game = new SourceGame(this, type);
        var first = game.Add(game.Custom, "zulu", "Zulu");
        var second = game.Add(game.Local, "one", "One");
        foreach (var (folder, text) in new[] { (first, "a = 1"), (second, "b = 1") })
        {
            Directory.CreateDirectory(Path.Combine(folder, "common"));
            File.WriteAllText(Path.Combine(folder, "common", Path.GetFileName(folder) + ".txt"), text);
            File.WriteAllText(Path.Combine(folder, "common", "shared.txt"), text);
        }
        game.Collection(("irony-mod/zulu.json", first), ("irony-mod/one.json", second));
        await game.Healthy();
        var page = game.Page();
        var scope = new ReportScope(page.WorkspaceId, "test", page.Revision, game.Scan, page.Inspection);

        var review = game.Workspace.ReviewFile(scope, null, profile.FullName, "merge", null, null, null, default, _ => { }, MergeLabel);
        Assert.Equal("preview", review.Status);
        var result = await game.Workspace.ApplyFile(scope, null, profile.FullName, () => { }, _ => { }, default);
        Assert.Equal("changed", result.Status);

        var row = game.Storage.GetModCollections().Single(c => c.IsSelected);
        var leaf = row.MergedFolderName;
        var merged = Path.Combine(game.Custom, leaf);
        Assert.Equal([".metadata/metadata.json", "common/one.txt", "common/shared.txt", "common/zulu.txt"],
            Directory.GetFiles(merged, "*", SearchOption.AllDirectories).Select(f => Path.GetRelativePath(merged, f).Replace('\\', '/')).Order(StringComparer.Ordinal));
        // The later mod wins.
        Assert.Equal("b = 1", File.ReadAllText(Path.Combine(merged, "common", "shared.txt")));
        Assert.Equal("Merged Order", System.Text.Json.JsonDocument.Parse(File.ReadAllText(Path.Combine(merged, ".metadata", "metadata.json"))).RootElement.GetProperty("name").GetString());
        Assert.Equal("Merged Order", row.Name);
        var member = Assert.Single(row.Members);
        Assert.Equal(($"irony-mod/{leaf}.json", merged), (member.Descriptor, member.Path));
        await game.Healthy();
        Assert.Equal(["Merged Order:available"], game.Members());
        Assert.False(Directory.Exists(Path.Combine(game.Data, "irony-mod")));
    }

    [Fact]
    public async Task Json_merge_reads_metadata_from_the_source_folder()
    {
        using var game = new SourceGame(this);
        var local = game.Add(game.Local, "same", "Local", ""","relationships":[{"rel_type":"dependency","id":"","display_name":"From local","resource_type":"mod","version":"1"}]""");
        var custom = game.Add(game.Custom, "same", "Custom", ""","relationships":[{"rel_type":"dependency","id":"","display_name":"From custom","resource_type":"mod","version":"1"}]""");
        foreach (var folder in new[] { local, custom })
        {
            Directory.CreateDirectory(Path.Combine(folder, "common"));
            File.WriteAllText(Path.Combine(folder, "common", Path.GetFileName(Path.GetDirectoryName(folder)) + ".txt"), "a = 1");
        }
        // A misleading registration must not reach the merge.
        Directory.CreateDirectory(Path.Combine(game.Data, "irony-mod"));
        File.WriteAllText(Path.Combine(game.Data, "irony-mod", "same.json"), """{"name":"Stale registration","path":"nowhere"}""");
        game.Collection(("irony-mod/same.json", local), ("irony-mod/same.json", custom));
        await game.Healthy();
        var page = game.Page();
        var scope = new ReportScope(page.WorkspaceId, "test", page.Revision, game.Scan, page.Inspection);
        string Label(string key) => key == "MergedCollectionPrefix" ? "Merged" : "M";

        var review = game.Workspace.ReviewFile(scope, null, profile.FullName, "merge", null, null, null, default, _ => { }, Label);
        Assert.Equal("preview", review.Status);
        var result = await game.Workspace.ApplyFile(scope, null, profile.FullName, () => { }, _ => { }, default);

        Assert.Equal("changed", result.Status);
        var merged = Directory.GetFiles(game.Custom, "metadata.json", SearchOption.AllDirectories).Select(File.ReadAllText)
            .Single(t => t.Contains("From local", StringComparison.Ordinal) && t.Contains("From custom", StringComparison.Ordinal));
        Assert.DoesNotContain("Stale registration", merged);
    }
}
