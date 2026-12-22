using System;
using System.Collections.Generic;
using System.Data.Common;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading.Tasks;
using IronyModManager.IO.Common;
using IronyModManager.IO.Common.Mods;
using IronyModManager.IO.Common.Readers;
using IronyModManager.Models.Common;
using IronyModManager.Services.Common;
using IronyModManager.Shared;
using Xunit;

namespace IronyModManager.Application.Tests;

// Games without descriptor files never write or lease irony-mod.
public sealed partial class GameWorkspaceProfileTests
{
    // The launcher database of JsonMetadata games needs the mappings the host registers at startup.
    private static void MapLauncher(SourceGame game)
    {
        var orm = game.Get<IModWriter>().GetType().Assembly.GetTypes().Single(t => typeof(PostStartup).IsAssignableFrom(t));
        ((PostStartup)Activator.CreateInstance(orm)).OnPostStartup();
    }

    // Enabled mods of the Irony playset in load order. They match by folder and carry no registry id.
    private static string[] LauncherPaths(SourceGame game)
    {
        var type = Type.GetType("Microsoft.Data.Sqlite.SqliteConnection, Microsoft.Data.Sqlite", true);
        using var connection = (DbConnection)Activator.CreateInstance(type, $"Data Source={Path.Combine(game.Data, "launcher-v2.sqlite")};Mode=ReadOnly;Pooling=False");
        connection.Open();
        using var command = connection.CreateCommand();
        command.CommandText = """
            SELECT m.dirPath, m.gameRegistryId FROM playsets_mods pm JOIN mods m ON m.id = pm.modId JOIN playsets p ON p.id = pm.playsetId
            WHERE p.isActive = 1 AND pm.enabled = 1 ORDER BY pm.position
            """;
        using var rows = command.ExecuteReader();
        var result = new List<string>();
        while (rows.Read())
        {
            Assert.True(rows.IsDBNull(1) || rows.GetString(1).Length == 0);
            result.Add(rows.GetString(0).Replace('\\', '/').TrimEnd('/'));
        }
        return [.. result];
    }

    private static string Registry(SourceGame game) => Path.Combine(game.Data, "irony-mod");

    private static string[] Entries(SourceGame game) => new DirectoryInfo(Registry(game)).EnumerateFileSystemInfos("*", new EnumerationOptions
    {
        RecurseSubdirectories = true, AttributesToSkip = 0
    }).OrderBy(e => e.FullName, StringComparer.Ordinal).Select(e =>
    {
        // Listing can return a stale time for a directory.
        e.Refresh();
        return $"{e.FullName}|{e.Attributes}|{e.CreationTimeUtc.Ticks}|{e.LastWriteTimeUtc.Ticks}|" +
        (e is FileInfo ? Convert.ToHexString(File.ReadAllBytes(e.FullName)) : "");
    }).Append(new DirectoryInfo(Registry(game)).LastWriteTimeUtc.Ticks.ToString()).ToArray();

    private static (string First, string Second) Mods(SourceGame game)
    {
        var first = game.Add(game.Custom, "zulu", "Zulu");
        var second = game.Add(game.Local, "one", "One");
        foreach (var folder in new[] { first, second })
        {
            Directory.CreateDirectory(Path.Combine(folder, "common"));
            File.WriteAllText(Path.Combine(folder, "common", Path.GetFileName(folder) + ".txt"), Path.GetFileName(folder));
        }
        game.Collection(("irony-mod/zulu.json", first), ("irony-mod/one.json", second));
        return (first, second);
    }

    private string AddDlc(SourceGame game)
    {
        var install = Directory.CreateDirectory(Path.Combine(profile.FullName, "install")).FullName;
        File.WriteAllText(Path.Combine(install, "fixture.exe"), "fixture");
        var dlc = Directory.CreateDirectory(Path.Combine(install, "dlc", "first")).FullName;
        File.WriteAllText(Path.Combine(dlc, "first.dlc"), """{"name":"First","displayName":{"en":"First"},"id":{"paradox":"987"}}""");
        var selected = game.Game;
        selected.ExecutableLocation = Path.Combine(install, "fixture.exe");
        Assert.True(game.Get<IGameService>().Save(selected));
        return install;
    }

    private static ReportScope Scope(SourceGame game)
    {
        var page = game.Page();
        return new(page.WorkspaceId, "test", page.Revision, game.Scan, page.Inspection);
    }

    private FileOperation ReviewMerge(SourceGame game, string mode = "merge") => game.Workspace.ReviewFile(Scope(game), null, profile.FullName,
        mode, null, null, null, default, _ => { }, MergeLabel);

    private Task<FileOperation> ApplyReviewed(SourceGame game, Action<string> phase = null) =>
        game.Workspace.ApplyFile(Scope(game), null, profile.FullName, () => { }, phase ?? (_ => { }), default);

    private string PatchOf(SourceGame game, IModCollection row)
    {
        var patch = Directory.CreateDirectory(Path.Combine(game.Local, row.PatchDirectoryName)).FullName;
        OwnFixture(row, game.Data, game.Local, patch, Guid.NewGuid());
        Directory.CreateDirectory(Path.Combine(patch, "common"));
        File.WriteAllText(Path.Combine(patch, "common", "fix.txt"), "fix");
        return patch;
    }

    [Theory]
    [InlineData(ModDescriptorType.JsonMetadata)]
    [InlineData(ModDescriptorType.JsonMetadataV2)]
    public async Task Json_writes_leave_an_existing_irony_mod_untouched(ModDescriptorType type)
    {
        using var game = new SourceGame(this, type);
        Mods(game);
        var row = game.Storage.GetModCollections().Single();
        var patch = PatchOf(game, row);
        row.PatchModEnabled = true;
        Assert.True(game.Storage.SetModCollections([row]));
        AddDlc(game);
        // What v1 or an earlier v2 left behind, including files the old writers would have replaced or removed.
        foreach (var name in new[] { "zulu", row.PatchDirectoryName, "Merged_Order" })
            File.WriteAllText(Path.Combine(Registry(game), name + ".json"), $$"""{"name":"{{name}}","path":"{{patch.Replace('\\', '/')}}"}""");
        File.SetAttributes(Path.Combine(Registry(game), "zulu.json"), FileAttributes.ReadOnly);
        Directory.CreateDirectory(Path.Combine(Registry(game), "nested"));
        File.WriteAllText(Path.Combine(Registry(game), "nested", "note.txt"), "keep");
        game.Restart();
        MapLauncher(game);
        var before = Entries(game);
        async Task Apply()
        {
            await game.Healthy();
            var page = game.Page();
            Assert.Equal("applied", (await game.Workspace.RunAsync(new(page.WorkspaceId, "test", page.Revision, game.Scan, page.Inspection), null,
                profile.FullName, "apply", null, () => { }, _ => { }, default)).Status);
            Assert.Equal(before, Entries(game));
        }

        await Apply();
        Assert.True(File.Exists(Path.Combine(patch, ".metadata", "metadata.json")));
        row = game.Storage.GetModCollections().Single();
        row.PatchModEnabled = false;
        Assert.True(game.Storage.SetModCollections([row]));
        game.Restart();
        await Apply();

        await game.Healthy();
        DlcResult Dlc(Guid? ticket = null, bool[] enabled = null) => game.Workspace.Dlc(
            new(game.Context.WorkspaceId, "test", game.Scan, ticket, enabled), null, profile.FullName, () => { }, default);
        Assert.Equal("saved", Dlc(Dlc().Ticket, [false]).Status);
        Assert.Equal(before, Entries(game));

        var package = Path.Combine(profile.FullName, "package.zip");
        using (var output = File.Create(package))
            Assert.Equal("ready", game.Workspace.ReviewFile(Scope(game), null, profile.FullName, "whole", null, null, output, default).Status);
        Assert.Equal("preview", game.Workspace.ReviewFile(Scope(game), null, profile.FullName, null, package, "Imported", null, default).Status);
        var imported = await ApplyReviewed(game);
        Assert.Equal(("changed", 2), (imported.Status, imported.Installed));
        Assert.Equal(before, Entries(game));

        await game.Healthy();
        Assert.Equal("preview", ReviewMerge(game).Status);
        Assert.Equal("changed", (await ApplyReviewed(game)).Status);
        Assert.Equal(before, Entries(game));
        File.SetAttributes(Path.Combine(Registry(game), "zulu.json"), FileAttributes.Normal);
    }

    // Discovery still locks a game without the folder until the last slice, so this drives the services below it.
    [Theory]
    [InlineData(ModDescriptorType.JsonMetadata, "content_load.json")]
    [InlineData(ModDescriptorType.JsonMetadataV2, "playsets.json")]
    public async Task Json_writes_need_no_irony_mod(ModDescriptorType type, string file)
    {
        using var game = new SourceGame(this, type);
        var (first, second) = Mods(game);
        var row = game.Storage.GetModCollections().Single();
        var patch = PatchOf(game, row);
        row.PatchModEnabled = true;
        Assert.True(game.Storage.SetModCollections([row]));
        AddDlc(game);
        MapLauncher(game);
        await game.Healthy();
        var package = Path.Combine(profile.FullName, "package.zip");
        using (var output = File.Create(package))
            Assert.Equal("ready", game.Workspace.ReviewFile(Scope(game), null, profile.FullName, "whole", null, null, output, default).Status);
        var mods = game.Get<IModService>();
        var collections = (ICollectionFileService)game.Get<IModCollectionService>();
        var selected = game.Game;
        async Task<IMod[]> Installed() => [.. (await mods.InspectCatalogAsync(selected, profile.FullName, false, default)).Mods];
        IMod[] Members(IMod[] installed) => [.. mods.InspectMembers(installed, Active(), default).Select(m => m.Mod)];
        IModCollection Active() => game.Storage.GetModCollections().Single(c => c.IsSelected);
        IModCollection[] Rows() => [.. game.Storage.GetModCollections()];
        var catalog = await Installed();
        Directory.Delete(Registry(game));

        var run = ((IGameApply)mods).ApplyOrder(selected, Active(), Members(catalog), catalog, profile.FullName, () => true, () => { }, _ => { }, default);
        Assert.Equal("applied", run.Status);
        Assert.Contains(patch.Replace('\\', '/'), File.ReadAllText(Path.Combine(game.Data, file)).Replace("\\\\", "/"));

        var dlc = ((IGameDlc)mods).ReviewDlc(selected, profile.FullName, null, null, () => true, () => { }, default);
        Assert.Equal("ready", dlc.Status);
        Assert.Equal("saved", ((IGameDlc)mods).ReviewDlc(selected, profile.FullName, dlc.Evidence, [false], () => true, () => { }, default).Status);

        var merge = collections.ReviewMerge(selected, "merge", "Merged", "M", Active(), Members(catalog), Rows(), catalog, profile.FullName, _ => { }, default);
        Assert.Equal("changed", collections.Merge(selected, merge, Rows(), profile.FullName, () => true, () => { }, _ => { }, default).Status);
        Assert.True(File.Exists(Path.Combine(game.Custom, Active().MergedFolderName, "common", "zulu.txt")));

        var import = collections.Preview(selected, package, null, "Imported", Rows(), catalog, profile.FullName, default);
        Assert.Equal("changed", collections.Import(selected, import, Rows(), profile.FullName, () => true, () => { }, default).Status);
        Assert.Equal(2, Directory.GetDirectories(Path.Combine(game.Custom, import.Bundle)).Length);

        Assert.False(Directory.Exists(Registry(game)));
        Assert.True(Directory.Exists(first) && Directory.Exists(second));
    }

    // With Workshop mods alone there is no mod root to lease, but the game data still has one.
    [Theory]
    [InlineData(ModDescriptorType.JsonMetadata)]
    [InlineData(ModDescriptorType.JsonMetadataV2)]
    public async Task Json_games_without_mod_roots_still_lease_the_game_data(ModDescriptorType type)
    {
        using var game = new SourceGame(this, type);
        game.Collection(("irony-mod/111.json", game.Add(game.Workshop, "111", "Workshop")));
        AddDlc(game);
        MapLauncher(game);
        var selected = game.Game;
        selected.CustomModDirectory = "";
        Assert.True(game.Get<IGameService>().Save(selected));
        Directory.Delete(game.Local, true);
        Directory.Delete(game.Custom, true);
        await game.Healthy();
        selected = game.Game;
        Assert.True(string.IsNullOrEmpty(selected.CustomModDirectory));
        var mods = game.Get<IModService>();
        var apply = (IGameApply)mods;
        var active = game.Storage.GetModCollections().Single();
        var installed = (await mods.InspectCatalogAsync(selected, profile.FullName, false, default)).Mods.ToArray();
        Assert.Single(installed);
        DlcReview Dlc(string expected, bool[] enabled) =>
            ((IGameDlc)mods).ReviewDlc(selected, profile.FullName, expected, enabled, () => true, () => { }, default);
        var review = Dlc(null, null);
        Assert.Equal("ready", review.Status);
        string[] Files() => [.. Directory.GetFiles(game.Data, "*", SearchOption.AllDirectories).Where(f => !f.EndsWith(PatchCompatibility.LockFile, StringComparison.Ordinal))
            .Order(StringComparer.Ordinal).Select(f => f + Convert.ToHexString(File.ReadAllBytes(f)))];
        var before = Files();
        var asked = false;
        bool Current() { asked = true; return false; }

        // A separate task keeps the lease out of this flow, as another process would hold it.
        var held = await Task.Run(() => new PatchCompatibility().Acquire(new PatchTarget(game.Local, null, OptionalRoot: true, GameData: game.Data)));
        try
        {
            Assert.Throws<PatchCompatibilityException>(() => apply.CanPrepareLaunch(selected, active, profile.FullName));
            Assert.Throws<PatchCompatibilityException>(() => apply.Dispatch(selected, profile.FullName, false, Current));
            Assert.NotEqual("saved", Dlc(review.Evidence, [false]).Status);
            Assert.NotEqual("applied", apply.ApplyOrder(selected, active, installed, installed, profile.FullName, Current, () => { }, _ => { }, default).Status);
            Assert.False(asked);
            Assert.Equal(before, Files());
        }
        finally { held.Dispose(); }

        Assert.True(apply.CanPrepareLaunch(selected, active, profile.FullName));
        Assert.False(apply.Dispatch(selected, profile.FullName, false, Current));
        Assert.True(asked);
        Assert.Equal("saved", Dlc(review.Evidence, [false]).Status);
        var page = game.Page();
        Assert.Equal("applied", (await game.Workspace.RunAsync(new(page.WorkspaceId, "test", page.Revision, game.Scan, page.Inspection), null,
            profile.FullName, "apply", null, () => { }, _ => { }, default)).Status);
        Assert.False(Directory.Exists(game.Local));
        Assert.Empty(Directory.GetFileSystemEntries(Registry(game)));
    }

    private string Journal => Path.Combine(profile.FullName, "collection-work.json");

    // Holding the journal makes the commit and the immediate rollback fail, which leaves the disk as a crash would.
    private async Task Interrupt(SourceGame game, string phase)
    {
        FileStream held = null;
        try
        {
            var result = await ApplyReviewed(game, p => { if (p == phase) held ??= new FileStream(Journal, FileMode.Open, FileAccess.Read, FileShare.None); });
            Assert.Equal("recovery", result.Status);
        }
        finally { held?.Dispose(); }
        Assert.True(File.Exists(Journal));
    }

    // Commits the interrupted work the way the profile store does: the receipt is the journal hash.
    private void CommitInterrupted(SourceGame game)
    {
        var job = JsonNode.Parse(File.ReadAllText(Journal));
        var rows = game.Storage.GetModCollections().ToList();
        rows.RemoveAll(c => c.CollectionId == (string)job["Id"]);
        foreach (var item in rows) item.IsSelected = false;
        var row = game.Get<IModCollection>();
        row.Game = "Fixture";
        row.Name = "Merged Order";
        row.IsSelected = true;
        row.CollectionId = (string)job["Id"];
        row.OwnershipId = (Guid)job["Owner"];
        row.MergedFolderName = (string)job["Merge"]?["Leaf"] ?? (string)job["Bundle"];
        row.Mods = [$"irony-mod/{row.MergedFolderName}.json"];
        row.ModPaths = [Path.Combine(game.Custom, row.MergedFolderName)];
        row.ModNames = ["Merged Order"];
        rows.Add(row);
        Assert.True(game.Storage.SetModCollections(rows));
    }

    private static JsonNode Register(string folder, string leaf, string body)
    {
        var path = Path.Combine(folder, leaf + ".json");
        File.WriteAllText(path, body);
        DescriptorProof.Read(path, out var proof);
        return new JsonObject { ["File"] = leaf + ".json", ["Proof"] = JsonSerializer.SerializeToNode(proof) };
    }

    // The manifest an earlier v2 build wrote: the same folder proof plus the irony-mod registration.
    private string AgeManifest(SourceGame game, string leaf)
    {
        var manifest = Directory.GetFiles(profile.FullName, "merged-*.json").Single();
        var item = JsonNode.Parse(File.ReadAllText(manifest));
        Assert.Null(item["RegistryId"]);
        Assert.Empty(item["Registrations"].AsArray());
        item["RegistryId"] = PatchCompatibility.DirectoryId(Registry(game));
        item["Registrations"] = new JsonArray(Register(Registry(game), leaf, "{\"name\":\"old\"}"));
        File.WriteAllText(manifest, item.ToJsonString());
        return Path.Combine(Registry(game), leaf + ".json");
    }

    private async Task<string> Merged(SourceGame game)
    {
        Mods(game);
        await game.Healthy();
        Assert.Equal("preview", ReviewMerge(game).Status);
        Assert.Equal("changed", (await ApplyReviewed(game)).Status);
        return game.Storage.GetModCollections().Single(c => c.IsSelected).MergedFolderName;
    }

    private static async Task Select(SourceGame game, string name)
    {
        var rows = game.Storage.GetModCollections().ToList();
        foreach (var row in rows) row.IsSelected = row.Name == name;
        Assert.True(game.Storage.SetModCollections(rows));
        game.Restart();
        await game.Healthy();
    }

    [Theory]
    [InlineData(ModDescriptorType.JsonMetadata, "merge", true)]
    [InlineData(ModDescriptorType.JsonMetadata, "purgeMerge", true)]
    [InlineData(ModDescriptorType.JsonMetadataV2, "merge", true)]
    [InlineData(ModDescriptorType.JsonMetadataV2, "purgeMerge", true)]
    [InlineData(ModDescriptorType.JsonMetadataV2, "merge", false)]
    [InlineData(ModDescriptorType.JsonMetadataV2, "purgeMerge", false)]
    public async Task Json_merge_manifests_replace_and_purge_only_the_folder(ModDescriptorType type, string mode, bool old)
    {
        using var game = new SourceGame(this, type);
        var leaf = await Merged(game);
        if (old) AgeManifest(game, leaf);
        var before = Entries(game);
        File.WriteAllText(Path.Combine(game.Custom, "zulu", "common", "zulu.txt"), "changed");
        await Select(game, mode == "merge" ? "Order" : "Merged Order");

        var review = ReviewMerge(game, mode);
        Assert.Equal("preview", review.Status);
        Assert.Equal((1, leaf), (review.Review.PreviousDescriptors, Assert.Single(review.Review.Outputs)));
        Assert.Equal("changed", (await ApplyReviewed(game)).Status);

        var folder = Path.Combine(game.Custom, leaf);
        Assert.Equal(mode == "merge", Directory.Exists(folder));
        if (mode == "merge") Assert.Equal("changed", File.ReadAllText(Path.Combine(folder, "common", "zulu.txt")));
        Assert.Equal(before, Entries(game));
        var manifests = Directory.GetFiles(profile.FullName, "merged-*.json");
        if (mode == "purgeMerge") Assert.Empty(manifests);
        else Assert.Empty(JsonNode.Parse(File.ReadAllText(Assert.Single(manifests)))["Registrations"].AsArray());
    }

    [Fact]
    public async Task Json_old_merge_manifest_still_proves_the_folder()
    {
        using var game = new SourceGame(this);
        var leaf = await Merged(game);
        // The registration may be gone, but a changed folder is never removed.
        File.Delete(AgeManifest(game, leaf));
        var note = Path.Combine(game.Custom, leaf, "note.txt");
        File.WriteAllText(note, "user data");
        await Select(game, "Merged Order");
        Assert.ThrowsAny<Exception>(() => ReviewMerge(game, "purgeMerge"));
        Assert.Equal("user data", File.ReadAllText(note));
        File.Delete(note);
        await Select(game, "Merged Order");
        Assert.Equal("preview", ReviewMerge(game, "purgeMerge").Status);
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(false, true)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public async Task Json_interrupted_merge_recovers_without_irony_mod(bool replace, bool committed)
    {
        using var game = new SourceGame(this, ModDescriptorType.JsonMetadataV2);
        string leaf = null;
        if (replace)
        {
            leaf = await Merged(game);
            File.WriteAllText(Path.Combine(game.Custom, "zulu", "common", "zulu.txt"), "changed");
            await Select(game, "Order");
        }
        else
        {
            Mods(game);
            await game.Healthy();
        }
        var before = Entries(game);
        Assert.Equal("preview", ReviewMerge(game).Status);
        await Interrupt(game, "install");
        leaf ??= (string)JsonNode.Parse(File.ReadAllText(Journal))["Merge"]["Leaf"];
        if (committed) CommitInterrupted(game);
        Assert.Equal(before, Entries(game));
        Directory.Delete(Registry(game));

        game.Workspace.RecoverCollectionWork(profile.FullName);

        Assert.False(File.Exists(Journal));
        Assert.False(Directory.Exists(Registry(game)));
        Assert.DoesNotContain(Directory.GetDirectories(game.Custom), d => Path.GetFileName(d).StartsWith(".irony-stage-", StringComparison.Ordinal));
        var folder = Path.Combine(game.Custom, leaf);
        Assert.Equal(replace || committed, Directory.Exists(folder));
        if (replace || committed) Assert.Equal(replace && committed ? "changed" : "zulu", File.ReadAllText(Path.Combine(folder, "common", "zulu.txt")));
    }

    // A journal from the build before this change: registrations are staged and published under irony-mod.
    [Theory]
    [InlineData(false, false, false)]
    [InlineData(false, true, false)]
    [InlineData(true, false, false)]
    [InlineData(true, true, false)]
    [InlineData(true, false, true)]
    [InlineData(true, true, true)]
    public async Task Json_interrupted_merge_in_the_old_format_recovers(bool replace, bool committed, bool removed)
    {
        using var game = new SourceGame(this);
        if (replace)
        {
            await Merged(game);
            File.WriteAllText(Path.Combine(game.Custom, "zulu", "common", "zulu.txt"), "changed");
            await Select(game, "Order");
        }
        else
        {
            Mods(game);
            await game.Healthy();
        }
        File.WriteAllText(Path.Combine(Registry(game), "zulu.json"), "foreign");
        Assert.Equal("preview", ReviewMerge(game).Status);
        await Interrupt(game, "install");
        var job = JsonNode.Parse(File.ReadAllText(Journal));
        var leaf = (string)job["Merge"]["Leaf"];
        var id = PatchCompatibility.DirectoryId(Registry(game));
        var stage = Path.Combine(Registry(game), ".irony-stage-" + ((Guid)job["ImportToken"]).ToString("N"));
        Directory.CreateDirectory(stage + "-new");
        Directory.CreateDirectory(stage + "-prior");
        var merge = job["Merge"];
        merge["Registry"] = "irony-mod";
        merge["RegistryId"] = id;
        merge["NewFiles"] = PatchCompatibility.DirectoryId(stage + "-new");
        merge["SavedFiles"] = PatchCompatibility.DirectoryId(stage + "-prior");
        merge["Next"]["RegistryId"] = id;
        merge["Next"]["Registrations"] = new JsonArray(Register(Registry(game), leaf, "new"));
        if (replace)
        {
            merge["Old"]["RegistryId"] = id;
            merge["Old"]["Registrations"] = new JsonArray(Register(stage + "-prior", leaf, "old"));
        }
        File.WriteAllText(Journal, job.ToJsonString());
        if (committed) CommitInterrupted(game);
        if (removed) Directory.Delete(Registry(game), true);

        game.Workspace.RecoverCollectionWork(profile.FullName);

        Assert.False(File.Exists(Journal));
        var folder = Path.Combine(game.Custom, leaf);
        Assert.Equal(replace || committed, Directory.Exists(folder));
        if (replace || committed) Assert.Equal(replace && committed ? "changed" : "zulu", File.ReadAllText(Path.Combine(folder, "common", "zulu.txt")));
        if (removed)
        {
            Assert.False(Directory.Exists(Registry(game)));
            return;
        }
        var registration = Path.Combine(Registry(game), leaf + ".json");
        Assert.Equal(replace || committed, File.Exists(registration));
        if (replace || committed) Assert.Equal(committed ? "new" : "old", File.ReadAllText(registration));
        Assert.Equal("foreign", File.ReadAllText(Path.Combine(Registry(game), "zulu.json")));
        Assert.DoesNotContain(Directory.GetDirectories(Registry(game)), d => Path.GetFileName(d).StartsWith(".irony-stage-", StringComparison.Ordinal));

        // The next purge works from that manifest and leaves the registration alone.
        if (!committed) return;
        var before = Entries(game);
        await Select(game, "Merged Order");
        Assert.Equal("preview", ReviewMerge(game, "purgeMerge").Status);
        Assert.Equal("changed", (await ApplyReviewed(game)).Status);
        Assert.False(Directory.Exists(folder));
        Assert.Equal(before, Entries(game));
    }

    // Import journals never named irony-mod, so the format is the same before and after this change.
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Json_interrupted_import_recovers_without_irony_mod(bool committed)
    {
        using var game = new SourceGame(this);
        Mods(game);
        await game.Healthy();
        var package = Path.Combine(profile.FullName, "package.zip");
        using (var output = File.Create(package))
            Assert.Equal("ready", game.Workspace.ReviewFile(Scope(game), null, profile.FullName, "whole", null, null, output, default).Status);
        Assert.Equal("preview", game.Workspace.ReviewFile(Scope(game), null, profile.FullName, null, package, "Imported", null, default).Status);
        await Interrupt(game, "commit");
        var bundle = (string)JsonNode.Parse(File.ReadAllText(Journal))["Bundle"];
        if (committed) CommitInterrupted(game);
        Directory.Delete(Registry(game));

        game.Workspace.RecoverCollectionWork(profile.FullName);

        Assert.False(File.Exists(Journal));
        Assert.False(Directory.Exists(Registry(game)));
        Assert.Equal(committed, Directory.Exists(Path.Combine(game.Custom, bundle)));
        Assert.True(Directory.Exists(Path.Combine(game.Custom, "zulu")));
    }

    [Fact]
    public async Task Descriptor_games_still_require_merge_registrations()
    {
        using var game = new SourceGame(this, ModDescriptorType.DescriptorMod);
        Directory.CreateDirectory(Path.Combine(game.Local, "one", "common"));
        File.WriteAllText(Path.Combine(game.Local, "one", "common", "one.txt"), "one");
        File.WriteAllText(Path.Combine(game.Local, "one.mod"), "name=\"One\"\npath=\"mod/one\"");
        game.Collection(("mod/one.mod", ""));
        await game.Healthy();
        Assert.Equal("preview", ReviewMerge(game).Status);
        Assert.Equal("changed", (await ApplyReviewed(game)).Status);
        var leaf = game.Storage.GetModCollections().Single(c => c.IsSelected).MergedFolderName;
        Assert.True(File.Exists(Path.Combine(game.Local, leaf + ".mod")));
        var manifest = Directory.GetFiles(profile.FullName, "merged-*.json").Single();
        var original = File.ReadAllText(manifest);
        var item = JsonNode.Parse(original);
        Assert.Single(item["Registrations"].AsArray());
        await game.Healthy();
        item["Registrations"] = new JsonArray();
        File.WriteAllText(manifest, item.ToJsonString());
        Assert.ThrowsAny<Exception>(() => ReviewMerge(game, "purgeMerge"));
        item["RegistryId"] = null;
        File.WriteAllText(manifest, item.ToJsonString());
        Assert.ThrowsAny<Exception>(() => ReviewMerge(game, "purgeMerge"));
        File.WriteAllText(manifest, original);
        Assert.Equal("preview", ReviewMerge(game, "purgeMerge").Status);
        Assert.Equal("changed", (await ApplyReviewed(game)).Status);
        Assert.False(File.Exists(Path.Combine(game.Local, leaf + ".mod")));
    }
}
