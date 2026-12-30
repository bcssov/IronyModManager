using IronyModManager.IO.Common;
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;
using Xunit;

namespace IronyModManager.Headless.Tests;

public sealed class IpcProcessTests : EngineProcess
{
    [Fact]
    public async Task Ipc_description_is_profile_independent_and_matches_initialization()
    {
        await using var ipc = StartIpc();
        await ipc.SendAsync("""{"jsonrpc":"2.0","id":9,"method":"session.describe","params":{"extra":true}}""");
        AssertError(await ipc.ReceiveAsync(), -32602, 9);
        var description = await DescribeSession(ipc);
        Assert.False(Directory.Exists(Profile));
        Assert.Contains("profile.lifecycle.v1", description.GetProperty("capabilities").EnumerateArray().Select(c => c.GetString()));
        Assert.Equal(64, description.GetProperty("catalogRevision").GetString().Length);
        await ipc.SendAsync("""{"jsonrpc":"2.0","id":10,"method":"preferences.locale.get"}""");
        AssertError(await ipc.ReceiveAsync(), -32011, 10);
        Assert.True(JsonElement.DeepEquals(description, await InitializeIpc(ipc)));
        await StopIpc(ipc);
    }

    [Fact]
    public async Task Ipc_description_does_not_open_or_lock_an_occupied_profile()
    {
        Directory.CreateDirectory(Profile);
        var path = Path.Combine(Profile, "profile.lock");
        await using var held = File.Open(path, FileMode.CreateNew, FileAccess.ReadWrite, FileShare.None);
        await using var ipc = StartIpc();
        var description = await DescribeSession(ipc);
        Assert.Equal("IronyModManager.Headless", description.GetProperty("engine").GetProperty("name").GetString());
        Assert.Equal(path, Assert.Single(Directory.GetFileSystemEntries(Profile)));
        await StopIpc(ipc);
    }

    [Fact]
    public async Task Ipc_collection_requires_explicit_fields_and_bounds_the_full_escaped_response()
    {
        var source = NewDirectory("legacy");
        var data = NewDirectory("data");
        var mods = Directory.CreateDirectory(Path.Combine(data, "mod")).FullName;
        var file = Path.Combine(source, "Database_1.28.json");
        WriteExecutionFixture(file, "Keep", "2026-01-01T00:00:00Z", data);
        var items = JsonNode.Parse(File.ReadAllText(file));
        items.AsArray().Single(i => (string)i["Name"] == "Preferences")["Value"]["Game"] = "Stellaris";
        var collections = IdentityRows(items, "ModCollection");
        var aliases = IdentityRows(items, "ModAliases");
        collections.Clear();
        aliases.Clear();
        var label = new string('漢', 256);
        var descriptors = Enumerable.Range(0, 80).Select(i => new string('界', 510) + i.ToString("D2")).ToArray();
        for (var i = 0; i < 80; i++)
        {
            var name = new string('名', 8190) + i.ToString("D2");
            collections.Add(JsonSerializer.SerializeToNode(new { Game = "Stellaris", Name = name, IsSelected = i == 0,
                Mods = i == 0 ? descriptors : i == 1 ? Enumerable.Range(0, 80).Select(n => $"mod/{n}.mod").ToArray() : [],
                ModNames = i == 0 ? Enumerable.Repeat(label, 80).ToArray() : [],
                ModIds = i == 0 ? Enumerable.Repeat(new { SteamId = 1234567890123456789L }, 80).ToArray() : [] }));
            aliases.Add(JsonSerializer.SerializeToNode(new { Game = "Stellaris", DescriptorFile = descriptors[i], NameOverride = label }));
            File.WriteAllText(Path.Combine(mods, i + ".mod"), $"name=\"Test {i}\"\npath=\"mod/fixture\"");
        }
        File.WriteAllText(file, items.ToJsonString());
        await using var ipc = StartIpc(data, legacyRoot: source);
        var review = await InspectOnboarding(ipc);
        Assert.Equal("Completed", await CompleteOnboarding(ipc, review, "migrate", review.GetProperty("token").GetString(), "hr", "light"));
        await InitializeIpc(ipc);
        var bytes = File.ReadAllBytes(StoreFile);
        async Task<JsonElement> Call(string method, object parameters)
        {
            await ipc.SendAsync(JsonSerializer.Serialize(new { jsonrpc = "2.0", id = 987654321, method, @params = parameters }));
            return await ipc.ReceiveAsync();
        }
        var context = (await Call("game.context", new { })).GetProperty("result").GetProperty("context");
        var gameId = context.GetProperty("activeGameId").GetString();
        var scan = (await Call("workspace.inspect", new { gameId, refresh = true })).GetProperty("result");
        var workspaceId = scan.GetProperty("workspaceId");
        var installed = (await Call("mods.page", new { workspaceId, gameId, revision = scan.GetProperty("revision"),
            search = "", sort = "name", descending = false, offset = 0, limit = 80 })).GetProperty("result");
        var installedIds = installed.GetProperty("rows").EnumerateArray().Select(r => r.GetProperty("id").GetString()).ToArray();
        Assert.Equal(80, installedIds.Length);
        var query = JsonSerializer.SerializeToNode(new { workspaceId, gameId, stamp = context.GetProperty("stamp"),
            scan = 0, revision = (string)null, collectionId = (string)null, catalogOffset = 0, search = "",
            sort = "order", descending = false, offset = 0, limit = 80, installedIds = Array.Empty<string>() }).AsObject();
        Assert.Equal("unknown", (await Call("collections.page", query)).GetProperty("result").GetProperty("authority").GetString());
        foreach (var key in query.Select(k => k.Key))
        {
            var missing = query.DeepClone().AsObject();
            missing.Remove(key);
            AssertError(await Call("collections.page", missing), -32602, 987654321);
        }
        query["scan"] = scan.GetProperty("revision").GetInt64();
        query["installedIds"] = JsonSerializer.SerializeToNode(new[] { installedIds[0], installedIds[0] });
        AssertError(await Call("collections.page", query), -32602, 987654321);
        query["installedIds"] = JsonSerializer.SerializeToNode(installedIds);
        query["search"] = "odabran:da && izvor:steam";
        var envelope = await Call("collections.page", query);
        var page = envelope.GetProperty("result");
        Assert.Equal(80, page.GetProperty("choices").GetArrayLength());
        var rows = page.GetProperty("rows");
        Assert.Equal(80, rows.GetArrayLength());
        Assert.Equal(label, rows[79].GetProperty("alias").GetString());
        Assert.Equal("1234567890123456789", rows[79].GetProperty("remoteId").GetString());
        Assert.Equal(80, rows[79].GetProperty("position").GetInt32());
        var size = Encoding.UTF8.GetByteCount(envelope.GetRawText());
        Console.WriteLine($"Collection wire envelope {size} bytes");
        Assert.InRange(size, 1, 1024 * 1024);
        Assert.Equal(8192, page.GetProperty("active").GetProperty("name").GetString().Length);
        query["revision"] = Guid.NewGuid();
        AssertError(await Call("collections.page", query), -32018, 987654321);
        query["revision"] = null;
        query["search"] = "";
        query["collectionId"] = page.GetProperty("choices").EnumerateArray().Single(c =>
            !c.GetProperty("selected").GetBoolean() && c.GetProperty("count").GetInt32() == 80).GetProperty("id").GetString();
        var correlated = await Call("collections.page", query);
        Assert.Equal(80, correlated.GetProperty("result").GetProperty("included").GetArrayLength());
        var correlatedSize = Encoding.UTF8.GetByteCount(correlated.GetRawText());
        Console.WriteLine($"Correlated wire envelope {correlatedSize} bytes");
        Assert.InRange(correlatedSize, 1, 1024 * 1024);
        var command = JsonSerializer.SerializeToNode(new
        {
            workspaceId, gameId, stamp = context.GetProperty("stamp"), revision = page.GetProperty("revision"),
            activeId = page.GetProperty("active").GetProperty("id"), collectionId = query["collectionId"]
        }).AsObject();
        foreach (var key in command.Select(k => k.Key))
        {
            var missing = command.DeepClone().AsObject();
            missing.Remove(key);
            AssertError(await Call("collections.select", missing), -32602, 987654321);
        }
        Assert.Equal(bytes, File.ReadAllBytes(StoreFile));
        var committed = (await Call("collections.select", command)).GetProperty("result");
        Assert.Equal("changed", committed.GetProperty("status").GetString());
        Assert.Equal((string)query["collectionId"], committed.GetProperty("activeId").GetString());
        var readback = (await Call("collections.page", query)).GetProperty("result");
        Assert.Equal(committed.GetProperty("revision").GetGuid(), readback.GetProperty("revision").GetGuid());
        Assert.Equal(80, readback.GetProperty("included").GetArrayLength());
        Assert.Equal("stale", (await Call("collections.select", command)).GetProperty("result").GetProperty("status").GetString());

        command["revision"] = committed.GetProperty("revision").GetGuid();
        command["activeId"] = committed.GetProperty("activeId").GetString();
        command["operation"] = "create";
        command["attempt"] = Guid.NewGuid();
        command["name"] = "Fresh RPC collection";
        var selected = File.ReadAllBytes(StoreFile);
        foreach (var key in command.Select(k => k.Key))
        {
            var missing = command.DeepClone().AsObject();
            missing.Remove(key);
            AssertError(await Call("collections.edit", missing), -32602, 987654321);
        }
        Assert.Equal(selected, File.ReadAllBytes(StoreFile));
        var created = (await Call("collections.edit", command)).GetProperty("result");
        Assert.Equal("changed", created.GetProperty("status").GetString());
        var saved = File.ReadAllBytes(StoreFile);
        Assert.Equal(created.GetRawText(), (await Call("collections.result", command)).GetProperty("result").GetRawText());
        Assert.Equal("stale", (await Call("collections.edit", command)).GetProperty("result").GetProperty("status").GetString());
        Assert.Equal(saved, File.ReadAllBytes(StoreFile));
        await StopIpc(ipc);
    }
}

public sealed class IpcCollectionTests : EngineProcess
{
    [Fact]
    public async Task Registered_names_are_exact_scan_scoped_and_independent_of_filter_and_membership()
    {
        var source = NewDirectory("legacy");
        var data = NewDirectory("data");
        var mods = Directory.CreateDirectory(Path.Combine(data, "mod")).FullName;
        var file = Path.Combine(source, "Database_1.28.json");
        WriteExecutionFixture(file, "Keep", "2026-01-01T00:00:00Z", data);
        var items = JsonNode.Parse(File.ReadAllText(file));
        items.AsArray().Single(i => (string)i["Name"] == "Preferences")["Value"]["Game"] = "Stellaris";
        IdentityRows(items, "ModCollection").Clear();
        File.WriteAllText(file, items.ToJsonString());
        Directory.CreateDirectory(Path.Combine(mods, "shared"));
        void Register(int i, string name) => File.WriteAllText(Path.Combine(mods, $"{i}.mod"),
            $"name=\"{name}\"\npath=\"mod/{(i == 2 ? "missing" : "shared")}\"");
        string[] names = ["ŽMOD", "ŽMOD", "ŽMOD", "žmod", "Z\u030cMOD", "", "", " ", "Solo"];
        for (var i = 0; i < names.Length; i++) Register(i, names[i]);
        await using var ipc = StartIpc(data, legacyRoot: source);
        var review = await InspectOnboarding(ipc);
        Assert.Equal("Completed", await CompleteOnboarding(ipc, review, "migrate", review.GetProperty("token").GetString(), "hr", "light"));
        await InitializeIpc(ipc);
        async Task<JsonElement> Call(string method, object parameters)
        {
            await ipc.SendAsync(JsonSerializer.Serialize(new { jsonrpc = "2.0", id = 222, method, @params = parameters }));
            return await ipc.ReceiveAsync();
        }
        var gameId = "Stellaris";
        async Task<JsonElement> Scan() => (await Call("workspace.inspect", new { gameId, refresh = true })).GetProperty("result");
        var scan = await Scan();
        Assert.Equal(1, scan.GetProperty("discovery").GetProperty("duplicateNames").GetInt32());
        var workspaceId = scan.GetProperty("workspaceId");
        var revision = scan.GetProperty("revision");
        await Call("mods.page", new { workspaceId, gameId, revision, search = "Solo", sort = "name", descending = false, offset = 0, limit = 80 });
        var query = new { workspaceId, gameId, revision, offset = 0 };
        var rows = (await Call("mods.names.v1", query)).GetProperty("result").GetProperty("rows").EnumerateArray().ToArray();
        Assert.Equal(3, rows.Length);
        Assert.All(rows, row => Assert.Equal("ŽMOD", row.GetProperty("name").GetString()));
        Assert.Equal(3, rows.Select(row => row.GetProperty("descriptor").GetString()).Distinct().Count());
        File.Delete(Path.Combine(mods, "2.mod"));
        Register(1, "Changed");
        var updated = (await Scan()).GetProperty("discovery");
        Assert.True(!updated.TryGetProperty("duplicateNames", out var count) || count.ValueKind == JsonValueKind.Null);
        Register(1, "ŽMOD");
        Assert.Equal(1, (await Scan()).GetProperty("discovery").GetProperty("duplicateNames").GetInt32());
        Assert.Equal(-32018, (await Call("mods.names.v1", query)).GetProperty("error").GetProperty("code").GetInt32());
        await StopIpc(ipc);
    }

    [Fact]
    public async Task Reload_confirms_a_filter_revalidates_outputs_and_rebinds_without_an_active_collection()
    {
        var source = NewDirectory("legacy");
        var data = NewDirectory("data");
        var mods = Directory.CreateDirectory(Path.Combine(data, "mod")).FullName;
        var file = Path.Combine(source, "Database_1.28.json");
        WriteExecutionFixture(file, "Keep", "2026-01-01T00:00:00Z", data);
        var items = JsonNode.Parse(File.ReadAllText(file));
        items.AsArray().Single(i => (string)i["Name"] == "Preferences")["Value"]["Game"] = "Stellaris";
        var collections = IdentityRows(items, "ModCollection");
        collections.Clear();
        foreach (var name in new[] { "a", "b", "c" })
        {
            if (name != "c") Directory.CreateDirectory(Path.Combine(mods, name, "nested"));
            if (name != "c") File.WriteAllText(Path.Combine(mods, name, "fixture.txt"), "keep");
            File.WriteAllText(Path.Combine(mods, name + ".mod"), $"name=\"{name}\"\npath=\"mod/{name}/nested\"");
        }
        var fresh = Directory.CreateDirectory(Path.Combine(mods, "new")).FullName;
        // Early Workshop .bin payloads are ZIP archives. A root *.mod
        // inside the archive is also a supported metadata fallback.
        var archive = Path.Combine(mods, "legacy.bin");
        using (var zip = System.IO.Compression.ZipFile.Open(archive, System.IO.Compression.ZipArchiveMode.Create))
        using (var writer = new StreamWriter(zip.CreateEntry("old.mod").Open()))
            writer.WriteLine("name=\"Legacy\"\nversion=\"7.3.0\"");
        var backup = Path.Combine(fresh, "old.zip");
        var pdx = Path.Combine(Directory.CreateDirectory(Path.Combine(mods, "pdx_4180")).FullName, "unrelated.zip");
        foreach (var path in new[] { backup, pdx })
        {
            using var zip = System.IO.Compression.ZipFile.Open(path, System.IO.Compression.ZipArchiveMode.Create);
            using var writer = new StreamWriter(zip.CreateEntry("descriptor.mod").Open());
            writer.WriteLine(path == pdx ? "name=\"Paradox sample\"" : "name=\"Backup\"");
        }
        var backupBytes = File.ReadAllBytes(backup);
        var pdxBytes = File.ReadAllBytes(pdx);
        File.WriteAllText(Path.Combine(fresh, "alternative.mod"), "name=\"Wrong\"");
        var fallback = Directory.CreateDirectory(Path.Combine(mods, "portraits")).FullName;
        File.WriteAllText(Path.Combine(fallback, "more_presapient_portraits.mod"), "name=\"Premium Presapient Portraits\"");
        var originalArchive = File.ReadAllBytes(archive);
        var sourceFile = Path.Combine(fresh, "descriptor.mod");
        File.WriteAllText(sourceFile, "name=\"New mod\"");
        File.WriteAllText(file, items.ToJsonString());
        await using var ipc = StartIpc(data, legacyRoot: source);
        var review = await InspectOnboarding(ipc);
        Assert.Equal("Completed", await CompleteOnboarding(ipc, review, "migrate", review.GetProperty("token").GetString(), "hr", "light"));
        await InitializeIpc(ipc);
        await Call("workspace.working", new { });
        var bytes = File.ReadAllBytes(StoreFile);
        async Task<JsonElement> Call(string method, object parameters)
        {
            await ipc.SendAsync(JsonSerializer.Serialize(new { jsonrpc = "2.0", id = 987654321, method, @params = parameters }));
            return await ipc.ReceiveAsync();
        }
        var context = (await Call("game.context", new { })).GetProperty("result").GetProperty("context");
        var gameId = context.GetProperty("activeGameId").GetString();
        var scan = (await Call("workspace.inspect", new { gameId, refresh = true })).GetProperty("result");
        var workspaceId = scan.GetProperty("workspaceId");
        var installed = (await Call("mods.page", new { workspaceId, gameId, revision = scan.GetProperty("revision"),
            search = "", sort = "name", descending = false, offset = 0, limit = 80 })).GetProperty("result");
        var installedIds = installed.GetProperty("rows").EnumerateArray().Select(r => r.GetProperty("id").GetString()).ToArray();
        Assert.Equal(3, installedIds.Length);
        var query = new { workspaceId, gameId, stamp = context.GetProperty("stamp"), scan = scan.GetProperty("revision"),
            revision = (string)null, collectionId = (string)null, catalogOffset = 0, search = "", sort = "order",
            descending = false, offset = 0, limit = 80, installedIds };
        async Task<JsonElement> Page() => (await Call("collections.page", query)).GetProperty("result");
        var first = await Page();

        var target = JsonSerializer.SerializeToNode(new { workspaceId, gameId, query.stamp, query.scan,
            revision = first.GetProperty("revision"), installedId = installedIds[0], collectionId = (string)null, position = (int?)null }).AsObject();
        target["installedId"] = null;
        async Task<JsonElement> Plan()
        {
            var offer = (await Call("mods.reload.review.v1", new { target, search = "c", count = 1 }))
                .GetProperty("result").GetProperty("reload");
            var command = new { ticket = offer.GetProperty("ticket"), attempt = Guid.NewGuid(), action = "reloadAll" };
            return (await Call("mods.reload.plan.v1", command)).GetProperty("result");
        }
        var orphan = Path.Combine(mods, "c.mod");
        var output = Path.Combine(mods, "new.mod");
        var plan = await Plan();
        Assert.Equal(1, plan.GetProperty("delete").GetInt32());
        Assert.Equal(1, plan.GetProperty("withoutReplacement").GetInt32());
        Assert.Equal(4, plan.GetProperty("create").GetInt32());
        Assert.True(File.Exists(orphan));
        Assert.False(File.Exists(output));
        File.WriteAllText(sourceFile, "name=\"Revised\"\nversion=\"7.3.0\"\nsupported_version=\"v4.6.*\"");
        var stale = new { ticket = plan.GetProperty("confirmation"), attempt = Guid.NewGuid(), action = "reloadAll" };
        Assert.Equal("stale", (await Call("mods.reload.v1", stale)).GetProperty("result").GetProperty("status").GetString());
        Assert.True(File.Exists(orphan));
        Assert.False(File.Exists(output));
        var replacement = (await Call("workspace.reconciled.v1", new { scan = query.scan.GetInt64() + 1 })).GetProperty("result");
        target["scan"] = replacement.GetProperty("revision").GetInt64();
        await Call("mods.page", new { workspaceId, gameId, revision = target["scan"], search = "", sort = "name", descending = false, offset = 0, limit = 80 });
        var next = await Plan();
        var apply = new { ticket = next.GetProperty("confirmation"), attempt = Guid.NewGuid(), action = "reloadAll" };
        var effects = (await Call("mods.reload.v1", apply)).GetProperty("result");
        Assert.Equal("missing", effects.GetProperty("status").GetString());
        Assert.Equal(1, effects.GetProperty("deleted").GetInt32());
        Assert.Equal(4, effects.GetProperty("created").GetInt32());
        Assert.False(File.Exists(orphan));
        Assert.Contains("Revised", File.ReadAllText(output));
        Assert.Contains("version=\"7.3.0\"", File.ReadAllLines(output));
        Assert.Contains("supported_version=\"v4.6.*\"", File.ReadAllLines(output));
        Assert.Equal(effects.GetRawText(), (await Call("mods.reload.result.v1", apply)).GetProperty("result").GetRawText());
        Assert.Equal("keep", File.ReadAllText(Path.Combine(mods, "a", "fixture.txt")));
        Assert.Equal(bytes, File.ReadAllBytes(StoreFile));
        var local = Path.Combine(mods, "legacy.mod");
        Assert.Contains("legacy.bin", File.ReadAllText(local));
        Assert.Contains("version=\"7.3.0\"", File.ReadAllLines(local));
        Assert.DoesNotContain("supported_version", File.ReadAllText(local));
        Assert.Equal(originalArchive, File.ReadAllBytes(archive));
        Assert.Equal(backupBytes, File.ReadAllBytes(backup));
        Assert.False(File.Exists(Path.Combine(mods, "old.mod")));
        Assert.Equal(pdxBytes, File.ReadAllBytes(pdx));
        var pdxText = File.ReadAllText(Path.Combine(mods, "pdx_4180.mod"));
        Assert.Contains("unrelated.zip", pdxText);
        Assert.Contains("4180", pdxText);
        Assert.Contains("Premium Presapient Portraits", File.ReadAllText(Path.Combine(mods, "portraits.mod")));
        var postScan = query.scan.GetInt64() + 2;
        var post = (await Call("mods.page", new { workspaceId, gameId, revision = postScan,
            search = "", sort = "name", descending = false, offset = 0, limit = 80 })).GetProperty("result");
        var paradox = post.GetProperty("rows").EnumerateArray().Single(row => row.GetProperty("descriptor").GetString() == "mod/pdx_4180.mod");
        Assert.Equal("Paradox", paradox.GetProperty("source").GetString());
        Assert.Equal("4180", paradox.GetProperty("remoteId").GetString());
        Assert.True(new FileInfo(local).IsReadOnly);
        File.SetAttributes(local, FileAttributes.Normal);
        await StopIpc(ipc);
    }

    [Fact]
    public async Task Descriptor_actions_bind_the_filter_without_an_active_collection_and_verify_disk()
    {
        var source = NewDirectory("legacy");
        var data = NewDirectory("data");
        var mods = Directory.CreateDirectory(Path.Combine(data, "mod")).FullName;
        var file = Path.Combine(source, "Database_1.28.json");
        WriteExecutionFixture(file, "Keep", "2026-01-01T00:00:00Z", data);
        var items = JsonNode.Parse(File.ReadAllText(file));
        items.AsArray().Single(i => (string)i["Name"] == "Preferences")["Value"]["Game"] = "Stellaris";
        var collections = IdentityRows(items, "ModCollection");
        collections.Clear();
        foreach (var name in new[] { "a", "b", "c" })
        {
            if (name != "c") Directory.CreateDirectory(Path.Combine(mods, name, "nested"));
            if (name != "c") File.WriteAllText(Path.Combine(mods, name, "fixture.txt"), "keep");
            File.WriteAllText(Path.Combine(mods, name + ".mod"), $"name=\"{name}\"\npath=\"mod/{name}/nested\"");
        }
        File.WriteAllText(file, items.ToJsonString());
        await using var ipc = StartIpc(data, legacyRoot: source);
        var review = await InspectOnboarding(ipc);
        Assert.Equal("Completed", await CompleteOnboarding(ipc, review, "migrate", review.GetProperty("token").GetString(), "hr", "light"));
        await InitializeIpc(ipc);
        await Call("workspace.working", new { });
        var bytes = File.ReadAllBytes(StoreFile);
        async Task<JsonElement> Call(string method, object parameters)
        {
            await ipc.SendAsync(JsonSerializer.Serialize(new { jsonrpc = "2.0", id = 987654321, method, @params = parameters }));
            return await ipc.ReceiveAsync();
        }
        var context = (await Call("game.context", new { })).GetProperty("result").GetProperty("context");
        var gameId = context.GetProperty("activeGameId").GetString();
        var scan = (await Call("workspace.inspect", new { gameId, refresh = true })).GetProperty("result");
        var workspaceId = scan.GetProperty("workspaceId");
        var installed = (await Call("mods.page", new { workspaceId, gameId, revision = scan.GetProperty("revision"),
            search = "", sort = "name", descending = false, offset = 0, limit = 80 })).GetProperty("result");
        var installedIds = installed.GetProperty("rows").EnumerateArray().Select(r => r.GetProperty("id").GetString()).ToArray();
        Assert.Equal(3, installedIds.Length);
        var query = new { workspaceId, gameId, stamp = context.GetProperty("stamp"), scan = scan.GetProperty("revision"),
            revision = (string)null, collectionId = (string)null, catalogOffset = 0, search = "", sort = "order",
            descending = false, offset = 0, limit = 80, installedIds };
        async Task<JsonElement> Page() => (await Call("collections.page", query)).GetProperty("result");
        var first = await Page();

        var target = JsonSerializer.SerializeToNode(new { workspaceId, gameId, query.stamp, query.scan,
            revision = first.GetProperty("revision"), installedId = installedIds[0], collectionId = (string)null, position = (int?)null }).AsObject();
        async Task<JsonElement> Offer(string search, int count) =>
            (await Call("mods.attributes.review.v1", new { target, search, count })).GetProperty("result").GetProperty("offer");
        async Task<JsonElement> Execute(string action)
        {
            var ticket = (await Offer("", 3)).GetProperty("ticket");
            var command = new { ticket, attempt = Guid.NewGuid(), action };
            var result = (await Call("mods.attributes.v1", command)).GetProperty("result");
            Assert.Equal(result.GetRawText(), (await Call("mods.attributes.result.v1", command)).GetProperty("result").GetRawText());
            return result;
        }

        Assert.Equal(JsonValueKind.Null, (await Offer("", 2)).ValueKind);
        var proof = (await Offer("a", 1)).GetProperty("ticket");
        var descriptor = Path.Combine(mods, "a.mod");
        var baseline = File.ReadAllBytes(descriptor);
        if (OperatingSystem.IsWindows()) File.SetAttributes(descriptor, FileAttributes.Archive | FileAttributes.Hidden);
        var original = File.GetAttributes(descriptor);
        var one = new { ticket = proof, attempt = Guid.NewGuid(), action = "lockAll" };
        Assert.True((await Call("mods.attributes.v1", new { one.ticket, one.attempt, one.action, path = descriptor })).TryGetProperty("error", out _));
        try
        {
            var locked = (await Call("mods.attributes.v1", one)).GetProperty("result");
            Assert.Equal(1, locked.GetProperty("changed").GetInt32());
            Assert.Equal(locked.GetRawText(), (await Call("mods.attributes.v1", one)).GetProperty("result").GetRawText());
            Assert.Equal((original & ~FileAttributes.Normal) | FileAttributes.ReadOnly, File.GetAttributes(descriptor));
            Assert.False(new FileInfo(Path.Combine(mods, "b.mod")).IsReadOnly);
            Assert.Equal(1, (await Execute("lock")).GetProperty("unchanged").GetInt32());
            Assert.Equal(1, (await Execute("unlock")).GetProperty("changed").GetInt32());
            Assert.Equal(original, File.GetAttributes(descriptor));
            Assert.Equal(3, (await Execute("lockAll")).GetProperty("changed").GetInt32());
            Assert.Equal(3, (await Execute("unlockAll")).GetProperty("changed").GetInt32());

            // Preserve the nested source timestamp: rejection must come from the marker.
            var nested = Path.Combine(mods, "b", "nested");
            var before = Directory.GetLastWriteTimeUtc(nested);
            File.WriteAllText(Path.Combine(nested, ".irony-patch.json"), "{}");
            Directory.SetLastWriteTimeUtc(nested, before);
            Assert.Equal(1, (await Execute("lockAll")).GetProperty("refused").GetInt32());
            Assert.False(new FileInfo(Path.Combine(mods, "b.mod")).IsReadOnly);
            await Execute("unlockAll");
            File.Move(Path.Combine(mods, "b.mod"), Path.Combine(mods, "b.old"));
            File.WriteAllText(Path.Combine(mods, "c.mod"), "replacement");
            var partial = await Execute("lockAll");
            Assert.Equal(1, partial.GetProperty("missing").GetInt32());
            Assert.Equal(1, partial.GetProperty("refused").GetInt32());
            Assert.Equal(1, partial.GetProperty("changed").GetInt32());
            Assert.False(new FileInfo(Path.Combine(mods, "c.mod")).IsReadOnly);
            Assert.Equal(baseline, File.ReadAllBytes(descriptor));
            Assert.Equal(bytes, File.ReadAllBytes(StoreFile));
            var stale = (await Offer("", 3)).GetProperty("ticket");
            await Call("workspace.inspect", new { gameId, refresh = true });
            Assert.Equal("stale", (await Call("mods.attributes.v1", new { attempt = Guid.NewGuid(), ticket = stale,
                action = "unlock" })).GetProperty("result").GetProperty("status").GetString());
        }
        finally
        {
            foreach (var path in Directory.GetFiles(mods, "*.mod")) File.SetAttributes(path, FileAttributes.Normal);
        }
        await StopIpc(ipc);
    }

    [Fact]
    public async Task Alias_review_binds_occurrences_to_shared_working_profile_without_history()
    {
        var source = NewDirectory("legacy");
        var data = NewDirectory("data");
        var mods = Directory.CreateDirectory(Path.Combine(data, "mod")).FullName;
        var file = Path.Combine(source, "Database_1.28.json");
        WriteExecutionFixture(file, "Keep", "2026-01-01T00:00:00Z", data);
        var items = JsonNode.Parse(File.ReadAllText(file));
        items.AsArray().Single(i => (string)i["Name"] == "Preferences")["Value"]["Game"] = "Stellaris";
        var collections = IdentityRows(items, "ModCollection");
        collections.Clear();
        collections.Add(JsonSerializer.SerializeToNode(new { Game = "Stellaris", Name = "Review", IsSelected = true,
            Mods = new[] { "mod/a.mod", "mod/a.mod", "mod/gone.mod" }, ModNames = new[] { "First", "Second", "Gone" } }));
        foreach (var name in new[] { "a", "b", "c" })
        {
            Directory.CreateDirectory(Path.Combine(mods, name));
            File.WriteAllText(Path.Combine(mods, name, "fixture.txt"), "keep");
            File.WriteAllText(Path.Combine(mods, name + ".mod"), $"name=\"{name}\"\npath=\"mod/{name}\"");
        }
        File.WriteAllText(file, items.ToJsonString());
        await using var ipc = StartIpc(data, legacyRoot: source);
        var review = await InspectOnboarding(ipc);
        Assert.Equal("Completed", await CompleteOnboarding(ipc, review, "migrate", review.GetProperty("token").GetString(), "hr", "light"));
        await InitializeIpc(ipc);
        await Call("workspace.working", new { });
        var bytes = File.ReadAllBytes(StoreFile);
        async Task<JsonElement> Call(string method, object parameters)
        {
            await ipc.SendAsync(JsonSerializer.Serialize(new { jsonrpc = "2.0", id = 987654321, method, @params = parameters }));
            return await ipc.ReceiveAsync();
        }
        var context = (await Call("game.context", new { })).GetProperty("result").GetProperty("context");
        var gameId = context.GetProperty("activeGameId").GetString();
        var scan = (await Call("workspace.inspect", new { gameId, refresh = true })).GetProperty("result");
        var workspaceId = scan.GetProperty("workspaceId");
        var installed = (await Call("mods.page", new { workspaceId, gameId, revision = scan.GetProperty("revision"),
            search = "", sort = "name", descending = false, offset = 0, limit = 80 })).GetProperty("result");
        var installedIds = installed.GetProperty("rows").EnumerateArray().Select(r => r.GetProperty("id").GetString()).ToArray();
        Assert.Equal(3, installedIds.Length);
        var query = new { workspaceId, gameId, stamp = context.GetProperty("stamp"), scan = scan.GetProperty("revision"),
            revision = (string)null, collectionId = (string)null, catalogOffset = 0, search = "", sort = "order",
            descending = false, offset = 0, limit = 80, installedIds };
        async Task<JsonElement> Page() => (await Call("collections.page", query)).GetProperty("result");
        var first = await Page();
        var id = first.GetProperty("active").GetProperty("id");
        var target = JsonSerializer.SerializeToNode(new { workspaceId, gameId, query.stamp, query.scan,
            revision = first.GetProperty("revision"), installedId = installedIds[0], collectionId = (string)null, position = (int?)null }).AsObject();
        var resolved = (await Call("mods.targets.v1", target)).GetProperty("result").GetProperty("targets");
        Assert.Equal(Path.Combine(mods, "a"), resolved.GetProperty("open").GetString());

        async Task<JsonElement> Offer() => (await Call("mods.review.v1", target)).GetProperty("result").GetProperty("alias");
        Assert.Equal(JsonValueKind.Null, (await Offer()).ValueKind); // installed local without RemoteId
        target["installedId"] = null;
        target["collectionId"] = id.GetString();
        target["position"] = 2;
        var stale = await Offer();
        var ticket = (await Offer()).GetProperty("ticket");
        Assert.Equal(bytes, File.ReadAllBytes(StoreFile));
        async Task<string> Edit(JsonElement proof, string value)
        {
            var command = new { attempt = Guid.NewGuid(), ticket = proof, value };
            var outcome = (await Call("mods.alias.v1", command)).GetProperty("result");
            Assert.Equal(outcome.GetRawText(), (await Call("mods.alias.v1", command)).GetProperty("result").GetRawText());
            Assert.Equal("stale", (await Call("mods.alias.v1", new { command.attempt, command.ticket, value = value + "!" }))
                .GetProperty("result").GetProperty("status").GetString());
            Assert.Equal(outcome.GetRawText(), (await Call("mods.alias.result.v1", command)).GetProperty("result").GetRawText());
            Assert.Equal("unconfirmed", (await Call("mods.alias.result.v1", new { command.attempt, command.ticket, value = value + "!" }))
                .GetProperty("result").GetProperty("status").GetString());
            return outcome.GetProperty("status").GetString();
        }
        Assert.Equal("stale", await Edit(stale.GetProperty("ticket"), "wrong"));
        Assert.Equal("changed", await Edit(ticket, "  Žuti 星  "));
        Assert.Equal("stale", await Edit(ticket, "wrong"));
        var updated = await Page();
        Assert.False(updated.GetProperty("canUndo").GetBoolean());
        Assert.All(updated.GetProperty("rows").EnumerateArray().Take(2), row => Assert.Equal("Žuti 星", row.GetProperty("alias").GetString()));
        Assert.Equal("unchanged", await Edit((await Offer()).GetProperty("ticket"), "Žuti 星 "));
        Assert.Equal(1, (await Call("workspace.flush", new { })).GetProperty("result").GetProperty("persisted").GetInt32());
        var saved = File.ReadAllBytes(StoreFile);
        Assert.NotEqual(bytes, saved);
        Assert.Equal("unchanged", await Edit((await Offer()).GetProperty("ticket"), "Žuti 星"));
        await Call("workspace.flush", new { });
        Assert.Equal(saved, File.ReadAllBytes(StoreFile));
        target["position"] = 3;
        Assert.Equal("changed", await Edit((await Offer()).GetProperty("ticket"), "Missing"));
        target["position"] = 1;
        Assert.Equal("changed", await Edit((await Offer()).GetProperty("ticket"), "  "));
        Assert.Equal(3, (await Call("workspace.flush", new { })).GetProperty("result").GetProperty("persisted").GetInt32());
        var rows = (await Page()).GetProperty("rows");
        Assert.Equal(JsonValueKind.Null, rows[1].GetProperty("alias").ValueKind);
        Assert.Equal("Missing", rows[2].GetProperty("alias").GetString());
    }

    [Fact]
    public async Task Dlc_edits_require_a_current_catalog_and_preserve_order_and_profile()
    {
        var source = NewDirectory("legacy");
        var data = NewDirectory("data");
        var mods = Directory.CreateDirectory(Path.Combine(data,"mod")).FullName;
        var file = Path.Combine(source,"Database_1.28.json");
        WriteExecutionFixture(file,"Keep","2026-01-01T00:00:00Z",data);
        var items = JsonNode.Parse(File.ReadAllText(file));
        var settings = items.AsArray().Single(i => (string)i["Name"]=="Preferences")["Value"];
        settings["Game"] = "Stellaris";
        var install = NewDirectory("install");
        var exe = Path.Combine(install, "fixture.exe");
        File.WriteAllText(exe, "fixture");
        IdentityRows(items, "GameSettings")[0]["ExecutableLocation"] = exe;
        var regular = Directory.CreateDirectory(Path.Combine(install, "dlc", "one")).FullName;
        var builtin = Directory.CreateDirectory(Path.Combine(install, "builtin_dlc")).FullName;
        var descriptor = Path.Combine(regular, "one.dlc");
        File.WriteAllText(descriptor, "name=\"Zenith\"");
        File.WriteAllText(Path.Combine(builtin, "two.dlc"), "name=\"Aurora\"");
        var output = Path.Combine(data, "dlc_load.json");
        var order = new[] { "mod/a.mod", "mod/b.mod", "mod/a.mod" };
        File.WriteAllText(output, JsonSerializer.Serialize(new { enabled_mods = order,
            disabled_dlcs = new[] { "DLC/one/one.dlc", "unknown.dlc" }, custom = 42 }));
        File.WriteAllText(file,items.ToJsonString());
        await using var ipc = StartIpc(data,legacyRoot:source);
        var migration = await InspectOnboarding(ipc);
        Assert.Equal("Completed",await CompleteOnboarding(ipc,migration,"migrate",migration.GetProperty("token").GetString(),"en","light"));
        await InitializeIpc(ipc);
        async Task<JsonElement> Call(string method,object args)
        {
            await ipc.SendAsync(JsonSerializer.Serialize(new{jsonrpc="2.0",id=26,method,@params=args}));
            return (await ipc.ReceiveAsync()).GetProperty("result");
        }
        var context = (await Call("game.context",new{})).GetProperty("context");
        var gameId = context.GetProperty("activeGameId").GetString();
        var scan = await Call("workspace.inspect",new{gameId,refresh=true});
        var workspaceId = scan.GetProperty("workspaceId");
        Task<JsonElement> Edit(string ticket = null, bool[] enabled = null) =>
            Call("game.dlc.v1", new { workspaceId, gameId, scan = scan.GetProperty("revision"), ticket, enabled });
        var before = File.ReadAllBytes(StoreFile);
        var original = File.ReadAllBytes(output);
        var first = await Edit();
        Assert.Equal("ready", first.GetProperty("status").GetString());
        var rows = first.GetProperty("rows");
        Assert.Equal("Aurora", rows[0].GetProperty("name").GetString());
        Assert.True(rows[0].GetProperty("enabled").GetBoolean());
        Assert.False(rows[1].GetProperty("enabled").GetBoolean());
        File.AppendAllText(descriptor, " ");
        var stale = await Edit(first.GetProperty("ticket").GetString(), [false, true]);
        Assert.Equal("stale", stale.GetProperty("status").GetString());
        Assert.Equal(original, File.ReadAllBytes(output));
        var ticket = (await Edit()).GetProperty("ticket").GetString();
        var saved = await Edit(ticket, [false, true]);
        Assert.Equal("saved", saved.GetProperty("status").GetString());
        Assert.Equal("stale", (await Edit(ticket, [true, true])).GetProperty("status").GetString());
        var json = JsonNode.Parse(File.ReadAllText(output));
        Assert.Equal(42, (int)json["custom"]);
        Assert.Equal(order, json["enabled_mods"].AsArray().Select(v => (string)v));
        Assert.Equal(new[] { "unknown.dlc", "builtin_dlc/two.dlc" }, json["disabled_dlcs"].AsArray().Select(v => (string)v));
        Assert.Equal(before, File.ReadAllBytes(StoreFile));
    }

    [Fact]
    public async Task Game_order_stages_both_databases_and_preserves_canonical_occurrences()
    {
        var source = NewDirectory("legacy");
        var data = NewDirectory("data");
        var mods = Directory.CreateDirectory(Path.Combine(data,"mod")).FullName;
        var file = Path.Combine(source,"Database_1.28.json");
        WriteExecutionFixture(file,"Keep","2026-01-01T00:00:00Z",data);
        var items = JsonNode.Parse(File.ReadAllText(file));
        var settings = items.AsArray().Single(i => (string)i["Name"]=="Preferences")["Value"];
        settings["Game"] = "Stellaris";
        var rows = IdentityRows(items,"ModCollection");
        rows.Clear();
        rows.Add(JsonSerializer.SerializeToNode(new { Game="Stellaris",Name="Original",IsSelected=true,PatchModEnabled=false,
            Mods=new[]{"mod/a.mod","mod/b.mod","mod/gone.mod","mod/a.mod"},ModNames=new[]{"a","b","gone","a"} }));
        foreach (var name in new[]{"a","b"})
        {
            var common = Directory.CreateDirectory(Path.Combine(mods,name,"common")).FullName;
            File.WriteAllText(Path.Combine(common,"winner.txt"),name);
            File.WriteAllText(Path.Combine(mods,name+".mod"),$"name=\"{name}\"\npath=\"mod/{name}\"\nversion=\"1.2\"\nsupported_version=\"4.*\"\n"+
                (name=="a" ? "dependencies={ \"b\" }" : ""));
        }
        File.WriteAllText(file,items.ToJsonString());
        await using var ipc = StartIpc(data,legacyRoot:source);
        var migration = await InspectOnboarding(ipc);
        Assert.Equal("Completed",await CompleteOnboarding(ipc,migration,"migrate",migration.GetProperty("token").GetString(),"en","light"));
        await InitializeIpc(ipc);
        async Task<JsonElement> Call(string method,object args)
        {
            await ipc.SendAsync(JsonSerializer.Serialize(new{jsonrpc="2.0",id=26,method,@params=args}));
            return (await ipc.ReceiveAsync()).GetProperty("result");
        }
        var context = (await Call("game.context",new{})).GetProperty("context");
        var gameId = context.GetProperty("activeGameId").GetString();
        var scan = await Call("workspace.inspect",new{gameId,refresh=true});
        var workspaceId = scan.GetProperty("workspaceId");
        var query = new { workspaceId,gameId,stamp=context.GetProperty("stamp"),scan=scan.GetProperty("revision"),
            revision=(string)null,collectionId=(string)null,catalogOffset=0,search="",sort="order",descending=false,
            offset=0,limit=80,installedIds=Array.Empty<string>() };
        var first = await Call("collections.page",query);
        var scope = new {workspaceId,gameId,revision=first.GetProperty("revision"),query.scan,inspection=first.GetProperty("inspection")};
        var id = Guid.NewGuid();
        Task<JsonElement> Command(string operation,string ticket=null) =>
            Call("game.run.v1",new{id,scope,operation,mode="apply",ticket});
        var before = File.ReadAllBytes(StoreFile);
        var dlc = Path.Combine(data,"dlc_load.json");
        var beta = Path.Combine(data,"launcher-v2_openbeta.sqlite");
        File.WriteAllText(dlc,JsonSerializer.Serialize(new{custom=42,disabled_dlcs=new[]{"dlc/test.dlc"}}));
        var original = File.ReadAllBytes(dlc);
        File.WriteAllText(beta,"invalid database");
        var arm = await Command("arm");
        var ticket = arm.GetProperty("ticket").GetString();
        Assert.Equal("stale",(await Command("execute",Guid.NewGuid().ToString())).GetProperty("status").GetString());
        Assert.Equal("failed",(await Command("execute",ticket)).GetProperty("status").GetString());
        Assert.Equal(original,File.ReadAllBytes(dlc));
        Assert.False(File.Exists(Path.Combine(data,"launcher-v2.sqlite")));
        File.Delete(beta);
        for (var i=0;i<2;i++)
        {
            id = Guid.NewGuid();
            ticket = (await Command("arm")).GetProperty("ticket").GetString();
            var result = await Command("execute",ticket);
            Assert.Equal("applied",result.GetProperty("status").GetString());
            Assert.Equal(1,result.GetProperty("skipped").GetInt32());
            Assert.Equal(result.GetRawText(),(await Command("result",ticket)).GetRawText());
            Assert.Equal(result.GetRawText(),(await Command("execute",ticket)).GetRawText());
            var json = JsonNode.Parse(File.ReadAllText(dlc));
            Assert.Equal(42,(int)json["custom"]);
            Assert.Equal("dlc/test.dlc",(string)json["disabled_dlcs"][0]);
            Assert.Equal(new[]{"mod/a.mod","mod/b.mod","mod/a.mod"},json["enabled_mods"].AsArray().Select(m=>(string)m));
            Assert.True(File.Exists(beta));
            Assert.True(File.Exists(Path.Combine(data,"launcher-v2.sqlite")));
            Assert.Equal(before,File.ReadAllBytes(StoreFile));
        }
    }

    [Theory]
    [InlineData("merge", false)]
    [InlineData("compress", false)]
    [InlineData("merge", true)]
    [InlineData("compress", true)]
    public async Task Merge_is_reviewed_exact_and_reconciled(string format, bool changed)
    {
        var source = NewDirectory("legacy");
        var data = NewDirectory("data");
        var mods = Directory.CreateDirectory(Path.Combine(data,"mod")).FullName;
        var file = Path.Combine(source,"Database_1.28.json");
        WriteExecutionFixture(file,"Keep","2026-01-01T00:00:00Z",data);
        var items = JsonNode.Parse(File.ReadAllText(file));
        var settings = items.AsArray().Single(i => (string)i["Name"]=="Preferences")["Value"];
        settings["Game"] = "Stellaris";
        settings["MergeCollectionModNameTemplate"] = "{Name} {Merged}";
        settings["MergedCollectionNameTemplate"] = "{Name} - {Merged}";
        var rows = IdentityRows(items,"ModCollection");
        rows.Clear();
        rows.Add(JsonSerializer.SerializeToNode(new { Game="Stellaris",Name="Original",IsSelected=true,PatchModEnabled=false,
            Mods=new[]{"mod/a.mod","mod/b.mod","mod/gone.mod","mod/a.mod"},ModNames=new[]{"a","b","gone","a"} }));
        foreach (var name in new[]{"a","b"})
        {
            var common = Directory.CreateDirectory(Path.Combine(mods,name,"common")).FullName;
            File.WriteAllText(Path.Combine(common,"winner.txt"),name);
            File.WriteAllText(Path.Combine(mods,name+".mod"),$"name=\"{name}\"\npath=\"mod/{name}\"\nversion=\"1.2\"\nsupported_version=\"4.*\"\n"+
                (name=="a" ? "dependencies={ \"b\" }" : ""));
        }
        File.WriteAllText(file,items.ToJsonString());
        var modName = "{0} - (Merged Original)";
        var collectionName = "Original (Merged)";
        await using (var setup = StartIpc(data,legacyRoot:source))
        {
            var migration = await InspectOnboarding(setup);
            Assert.Equal("Completed",await CompleteOnboarding(setup,migration,"migrate",migration.GetProperty("token").GetString(),"en","light"));
            await InitializeIpc(setup);
            // Each migrated v1 text appears under the label that matches its effect.
            Assert.Equal(("{Name} - {Merged}","{Name} {Merged}"),await MergeTemplates(setup,new{}));
            if (changed)
            {
                modName = "M (Merged Original) {0}";
                collectionName = "C (Merged) Original";
                await MergeTemplates(setup,new{mod="M {Merged} {Name}"});
                Assert.Equal(("M {Merged} {Name}","C {Merged} {Name}"),await MergeTemplates(setup,new{collection="C {Merged} {Name}"}));
            }
            await StopIpc(setup);
        }
        await using var ipc = StartIpc(data,legacyRoot:source);
        await InitializeIpc(ipc);
        if (changed) Assert.Equal(("M {Merged} {Name}","C {Merged} {Name}"),await MergeTemplates(ipc,new{}));
        async Task<JsonElement> Call(string method,object args)
        {
            await ipc.SendAsync(JsonSerializer.Serialize(new{jsonrpc="2.0",id=26,method,@params=args}));
            return (await ipc.ReceiveAsync()).GetProperty("result");
        }
        var context = (await Call("game.context",new{})).GetProperty("context");
        var gameId = context.GetProperty("activeGameId").GetString();
        var scan = await Call("workspace.inspect",new{gameId,refresh=true});
        var workspaceId = scan.GetProperty("workspaceId");
        var query = new { workspaceId,gameId,stamp=context.GetProperty("stamp"),scan=scan.GetProperty("revision"),
            revision=(string)null,collectionId=(string)null,catalogOffset=0,search="",sort="order",descending=false,
            offset=0,limit=80,installedIds=Array.Empty<string>() };
        var first = await Call("collections.page",query);
        var scope = new {workspaceId,gameId,revision=first.GetProperty("revision"),query.scan,inspection=first.GetProperty("inspection")};
        var id = Guid.NewGuid();
        Task<JsonElement> Command(string operation,string ticket=null) =>
            Call("collections.files.v1",new{id,scope,operation,format,ticket});
        var before = File.ReadAllBytes(StoreFile);
        var preview = await Command("preview");
        var review = preview.GetProperty("review");
        Assert.Equal(collectionName,review.GetProperty("name").GetString());
        Assert.Equal(1,review.GetProperty("missing").GetInt32());
        var leaf = review.GetProperty("artifact").GetString();
        var folder = Path.Combine(mods,leaf);
        Assert.False(Directory.Exists(folder));
        await Command("discard");
        Assert.Equal("stale",(await Command("apply",preview.GetProperty("ticket").GetString())).GetProperty("status").GetString());
        Assert.Equal(before,File.ReadAllBytes(StoreFile));
        var sibling = Directory.CreateDirectory(folder+"_2");
        var keep = Path.Combine(sibling.FullName,"keep.txt");
        File.WriteAllText(keep,"keep");
        var ticket = (await Command("preview")).GetProperty("ticket").GetString();
        Assert.Equal("changed",(await Command("apply",ticket)).GetProperty("status").GetString());
        Assert.Equal("changed",(await Command("result",ticket)).GetProperty("status").GetString());
        Assert.Equal("stale",(await Command("apply",ticket)).GetProperty("status").GetString());
        if (format=="merge")
        {
            Assert.Equal("a",File.ReadAllText(Path.Combine(folder,"common","winner.txt")));
            Assert.True(File.Exists(Path.Combine(folder,"descriptor.mod")));
        }
        else
        {
            foreach (var descriptor in Directory.GetFiles(mods,"*Merged_Original*.mod"))
            {
                var attributes = File.GetAttributes(descriptor);
                File.SetAttributes(descriptor,attributes & ~FileAttributes.ReadOnly);
                Assert.True(attributes.HasFlag(FileAttributes.ReadOnly));
            }
            Assert.Equal(new[]{"a","b"}.Select(name=>string.Format(modName,name)),
                Directory.GetFiles(folder,"*.zip").Select(DescriptorName).Order());
            foreach (var output in Directory.GetFiles(folder,"*.zip"))
            {
                using var zip = System.IO.Compression.ZipFile.OpenRead(output);
                using var reader = new StreamReader(zip.GetEntry("descriptor.mod").Open());
                var text = reader.ReadToEnd();
                Assert.Contains("1.2",text);
                Assert.Contains("4.*",text);
                Assert.Contains("(Merged Original)",text);
            }
        }
        Assert.Equal("keep",File.ReadAllText(keep));
        Assert.Equal("b",File.ReadAllText(Path.Combine(mods,"b","common","winner.txt")));
        Assert.Contains(IdentityRows(JsonNode.Parse(File.ReadAllText(StoreFile))["items"],"ModCollection"),
            row=>(string)row["Name"]==collectionName);

        static string DescriptorName(string archive)
        {
            using var zip = System.IO.Compression.ZipFile.OpenRead(archive);
            using var reader = new StreamReader(zip.GetEntry("descriptor.mod").Open());
            return System.Text.RegularExpressions.Regex.Match(reader.ReadToEnd(),"(?m)^name=\"(.*?)\"").Groups[1].Value;
        }
    }

    private async Task<(string Mod, string Collection)> MergeTemplates(IpcChild ipc,object change)
    {
        await ipc.SendAsync(JsonSerializer.Serialize(new{jsonrpc="2.0",id=27,method="preferences.mergeTemplates.v1",@params=change}));
        var result = (await ipc.ReceiveAsync()).GetProperty("result");
        return (result.GetProperty("mod").GetString(),result.GetProperty("collection").GetString());
    }

    [Fact]
    public async Task Merge_templates_need_both_parts_and_an_empty_text_survives_a_restart()
    {
        await using (var ipc = StartIpc())
        {
            var session = await InitializeIpc(ipc);
            Assert.Contains("preferences.mergeTemplates.v1",session.GetProperty("capabilities").EnumerateArray().Select(c=>c.GetString()));
            Assert.Equal(("",""),await MergeTemplates(ipc,new{}));
            Assert.Equal(("{Merged} {Name}",""),await MergeTemplates(ipc,new{mod="{Merged} {Name}"}));
            Assert.Equal(("{Merged} {Name}","{Name}{Merged}"),await MergeTemplates(ipc,new{collection="{Name}{Merged}"}));
            var before = File.ReadAllBytes(StoreFile);
            foreach (var text in new[]{"plain","{Name}","{Merged}","{Name} { Merged }","{Name} {Merged} {Other}","{Name} {Merged} {","{Name} {Merged} \\",
                " ","{Name} {Merged}\n","{Name} {Merged}"+new string('x',114)})
            {
                await ipc.SendAsync(JsonSerializer.Serialize(new{jsonrpc="2.0",id=28,method="preferences.mergeTemplates.v1",@params=new{mod=text}}));
                AssertError(await ipc.ReceiveAsync(),-32602,28);
            }
            Assert.Equal(before,File.ReadAllBytes(StoreFile));
            if (OperatingSystem.IsWindows())
            {
                File.SetAttributes(StoreFile,FileAttributes.ReadOnly);
                try
                {
                    await ipc.SendAsync("""{"jsonrpc":"2.0","id":29,"method":"preferences.mergeTemplates.v1","params":{"mod":""}}""");
                    var failed = await ipc.ReceiveAsync();
                    AssertError(failed,-32014,29);
                    Assert.Equal("denied",failed.GetProperty("error").GetProperty("data").GetProperty("problem").GetString());
                }
                finally { File.SetAttributes(StoreFile,FileAttributes.Normal); }
                Assert.Equal(("{Merged} {Name}","{Name}{Merged}"),await MergeTemplates(ipc,new{}));
            }
            Assert.Equal(("","{Name}{Merged}"),await MergeTemplates(ipc,new{mod=""}));
            await StopIpc(ipc);
        }
        await using var reopened = StartIpc();
        await InitializeIpc(reopened);
        Assert.Equal(("","{Name}{Merged}"),await MergeTemplates(reopened,new{}));
        await StopIpc(reopened);
    }

    private async Task<string> Shortcuts(IpcChild ipc,object change)
    {
        await ipc.SendAsync(JsonSerializer.Serialize(new{jsonrpc="2.0",id=31,method="preferences.shortcuts.v1",@params=change}));
        return (await ipc.ReceiveAsync()).GetProperty("result").GetProperty("shortcuts").GetRawText();
    }

    [Fact]
    public async Task Shortcuts_survive_a_restart_and_a_damaged_value_does_not_block_the_start()
    {
        await using (var ipc = StartIpc())
        {
            var session = await InitializeIpc(ipc);
            Assert.Contains("preferences.shortcuts.v1",session.GetProperty("capabilities").EnumerateArray().Select(c=>c.GetString()));
            Assert.Equal("{}",await Shortcuts(ipc,new{}));
            await Shortcuts(ipc,new{changes=new Dictionary<string,string>{["undo"]="F6",["redo"]="F7"}});
            var before = File.ReadAllBytes(StoreFile);
            foreach (var change in new object[]{new{changes=new Dictionary<string,string>{[""]="F6"}},new{changes=new Dictionary<string,string>{["undo"]=""}},
                new{changes=new Dictionary<string,string>{["undo"]="F 6"}},new{changes=new Dictionary<string,string>{["undo"]=new string('x',65)}}})
            {
                await ipc.SendAsync(JsonSerializer.Serialize(new{jsonrpc="2.0",id=32,method="preferences.shortcuts.v1",@params=change}));
                AssertError(await ipc.ReceiveAsync(),-32602,32);
            }
            Assert.Equal(before,File.ReadAllBytes(StoreFile));
            if (OperatingSystem.IsWindows())
            {
                File.SetAttributes(StoreFile,FileAttributes.ReadOnly);
                try
                {
                    await ipc.SendAsync("""{"jsonrpc":"2.0","id":33,"method":"preferences.shortcuts.v1","params":{"reset":true}}""");
                    var failed = await ipc.ReceiveAsync();
                    AssertError(failed,-32014,33);
                    Assert.Equal("denied",failed.GetProperty("error").GetProperty("data").GetProperty("problem").GetString());
                }
                finally { File.SetAttributes(StoreFile,FileAttributes.Normal); }
            }
            await StopIpc(ipc);
        }
        await using (var reopened = StartIpc())
        {
            await InitializeIpc(reopened);
            Assert.Equal("""{"redo":"F7","undo":"F6"}""",await Shortcuts(reopened,new{}));
            await StopIpc(reopened);
        }
        foreach (var damaged in new[]{"5","{\"undo\":\"F6\"}","[1]","\"no json\"","true"})
        {
            var document = System.Text.Json.Nodes.JsonNode.Parse(File.ReadAllText(StoreFile));
            var entry = document["items"].AsArray().Single(i=>(string)i["Name"]=="Preferences");
            entry["Value"]["Shortcuts"] = System.Text.Json.Nodes.JsonNode.Parse(damaged);
            File.WriteAllText(StoreFile,document.ToJsonString());
            await using var ipc = StartIpc();
            await InitializeIpc(ipc);
            Assert.Equal("{}",await Shortcuts(ipc,new{}));
            Assert.Equal("""{"undo":"F8"}""",await Shortcuts(ipc,new{changes=new Dictionary<string,string>{["undo"]="F8"}}));
            await StopIpc(ipc);
        }
    }

    [Fact]
    public async Task Search_terms_migrate_independently_and_survive_restart_without_rewriting_equal_preferences()
    {
        var source = NewDirectory("legacy");
        var data = NewDirectory("data");
        var file = Path.Combine(source, "Database_1.28.json");
        WriteExecutionFixture(file, "Keep", "2026-01-01T00:00:00Z", data);
        var items = JsonNode.Parse(File.ReadAllText(file));
        var state = new { CollectionJumpOnPositionChange = true, InstalledModsSearchTerm = "  Ž && izvor:steam", CollectionModsSearchTerm = "custom:ABC",
            InstalledModsSortColumn = "modVersion", InstalledModsSortMode = 2, CollectionModsSelectedMod = "mod/one.mod" };
        items.AsArray().Add(JsonSerializer.SerializeToNode(new { Type = "IronyModManager.Models.AppState", Name = "AppState", Value = state }));
        File.WriteAllText(file, items.ToJsonString());
        var legacy = File.ReadAllBytes(file);
        async Task<JsonElement> Search(IpcChild child, string installed = null, string members = null)
        {
            await child.SendAsync(JsonSerializer.Serialize(new { jsonrpc = "2.0", id = 19, method = "mods.search.v1", @params = new { installed, members } }));
            return await child.ReceiveAsync();
        }

        await using var ipc = StartIpc(data, legacyRoot: source);
        var review = await InspectOnboarding(ipc);
        Assert.Equal("Completed", await CompleteOnboarding(ipc, review, "migrate", review.GetProperty("token").GetString(), "hr", "light"));
        await InitializeIpc(ipc);
        var before = File.ReadAllBytes(StoreFile);
        var original = (await Search(ipc)).GetProperty("result");
        Assert.Equal(state.InstalledModsSearchTerm, original.GetProperty("installed").GetString());
        Assert.Equal(state.CollectionModsSearchTerm, original.GetProperty("members").GetString());
        Assert.Equal(original.GetRawText(), (await Search(ipc, state.InstalledModsSearchTerm)).GetProperty("result").GetRawText());
        // The order and the selected mod of v1 are taken over.
        (string, bool, string) Order(JsonElement terms) =>
            (terms.GetProperty("sort").GetString(), terms.GetProperty("descending").GetBoolean(), terms.GetProperty("selected").GetString());
        async Task<JsonElement> Remember(IpcChild child, object terms)
        {
            await child.SendAsync(JsonSerializer.Serialize(new { jsonrpc = "2.0", id = 19, method = "mods.search.v1", @params = terms }));
            return await child.ReceiveAsync();
        }
        Assert.Equal(("version", true, "mod/one.mod"), Order(original));
        AssertError(await Search(ipc, "", new string('x', 257)), -32602, 19);
        foreach (var bad in new object[] { new { installed = "", members = "", sort = "source", descending = true }, new { installed = "", members = "", sort = "name" },
            new { installed = "", members = "", descending = true }, new { installed = "", members = "", selected = new string('x', 4097) } })
            AssertError(await Remember(ipc, bad), -32602, 19);
        Assert.Equal(before, File.ReadAllBytes(StoreFile));
        Assert.Equal(state.CollectionModsSearchTerm, (await Search(ipc, "")).GetProperty("result").GetProperty("members").GetString());
        var query = new string('ž', 256);
        Assert.Equal("", (await Search(ipc, members: query)).GetProperty("result").GetProperty("installed").GetString());
        await Remember(ipc, new { installed = (string)null, members = (string)null, sort = "selected", descending = false, selected = "mod/two.mod" });
        await StopIpc(ipc);

        await using var reopened = StartIpc(data);
        await InitializeIpc(reopened);
        var restored = (await Search(reopened)).GetProperty("result");
        Assert.Equal(query, restored.GetProperty("members").GetString());
        Assert.Equal("", restored.GetProperty("installed").GetString());
        Assert.Equal(("selected", false, "mod/two.mod"), Order(restored));
        await reopened.SendAsync("""{"jsonrpc":"2.0","id":20,"method":"collections.focus.v1","params":{"enabled":null}}""");
        Assert.True((await reopened.ReceiveAsync()).GetProperty("result").GetBoolean());
        Assert.Equal(legacy, File.ReadAllBytes(file));
        await StopIpc(reopened);
    }

    [Fact]
    public async Task The_window_of_v1_is_taken_over()
    {
        var source = NewDirectory("legacy");
        var data = NewDirectory("data");
        var file = Path.Combine(source, "Database_1.28.json");
        WriteExecutionFixture(file, "Keep", "2026-01-01T00:00:00Z", data);
        var items = JsonNode.Parse(File.ReadAllText(file));
        items.AsArray().Add(JsonSerializer.SerializeToNode(new { Type = "IronyModManager.Models.WindowState", Name = "WindowState",
            Value = new { Width = 1300, Height = 820, LocationX = -1900, LocationY = 40, IsMaximized = true } }));
        File.WriteAllText(file, items.ToJsonString());
        async Task<string> Window(IpcChild child)
        {
            await child.SendAsync("""{"jsonrpc":"2.0","id":19,"method":"preferences.window.v1"}""");
            return (await child.ReceiveAsync()).GetProperty("result").GetRawText();
        }

        await using (var ipc = StartIpc(data, legacyRoot: source))
        {
            var review = await InspectOnboarding(ipc);
            Assert.Equal("Completed", await CompleteOnboarding(ipc, review, "migrate", review.GetProperty("token").GetString(), "hr", "light"));
            var session = await InitializeIpc(ipc);
            Assert.Contains("preferences.window.v1", session.GetProperty("capabilities").EnumerateArray().Select(c => c.GetString()));
            await StopIpc(ipc);
        }
        await using var reopened = StartIpc(data);
        await InitializeIpc(reopened);
        Assert.Equal("""{"width":1300,"height":820,"x":-1900,"y":40,"maximized":true}""", await Window(reopened));
        await StopIpc(reopened);
    }

    [Fact]
    public async Task A_profile_without_a_window_has_no_place_for_it()
    {
        await using var ipc = StartIpc();
        await InitializeIpc(ipc);
        await ipc.SendAsync("""{"jsonrpc":"2.0","id":19,"method":"preferences.window.v1"}""");
        Assert.Equal("""{"width":null,"height":null,"x":null,"y":null,"maximized":false}""", (await ipc.ReceiveAsync()).GetProperty("result").GetRawText());
        await StopIpc(ipc);
    }

    [Fact]
    public async Task Collection_context_migrates_focus_and_removes_only_one_missing_slot()
    {
        var source = NewDirectory("legacy");
        var data = NewDirectory("data");
        var mods = Directory.CreateDirectory(Path.Combine(data, "mod")).FullName;
        var file = Path.Combine(source, "Database_1.28.json");
        WriteExecutionFixture(file, "Keep", "2026-01-01T00:00:00Z", data);
        var items = JsonNode.Parse(File.ReadAllText(file));
        items.AsArray().Single(i => (string)i["Name"] == "Preferences")["Value"]["Game"] = "Stellaris";
        items.AsArray().Add(JsonSerializer.SerializeToNode(new { Type = "IronyModManager.Models.AppState", Name = "AppState", Value = new { CollectionJumpOnPositionChange = true } }));
        var collections = IdentityRows(items, "ModCollection");
        collections.Clear();
        collections.Add(JsonSerializer.SerializeToNode(new { Game = "Stellaris", Name = "Review", IsSelected = true, PatchModEnabled = false,
            Mods = new[] { "mod/a.mod", "mod/gone.mod", "mod/gone.mod" }, ModNames = new[] { "First", "Second", "Gone" } }));
        Directory.CreateDirectory(Path.Combine(mods, "a", "common"));
        File.WriteAllBytes(Path.Combine(mods, "a", "common", "a.txt"), "abc\n"u8.ToArray());
        foreach (var name in new[] { "a", "b", "c" })
        {
            Directory.CreateDirectory(Path.Combine(mods, name));
            File.WriteAllText(Path.Combine(mods, name, "fixture.txt"), "keep");
            File.WriteAllText(Path.Combine(mods, name + ".mod"), $"name=\"{name}\"\npath=\"mod/{name}\"");
        }
        foreach (var (fileName, canonical, remote) in new[] { ("d", "Twin", 123), ("e", "Twin", 456), ("f", "Shared", 123), ("g", "Shared", 123) })
        {
            Directory.CreateDirectory(Path.Combine(mods, fileName));
            File.WriteAllText(Path.Combine(mods, fileName + ".mod"), $"name=\"{canonical}\"\npath=\"mod/{fileName}\"\nremote_file_id=\"{remote}\"");
        }
        File.WriteAllText(file, items.ToJsonString());
        await using var ipc = StartIpc(data, legacyRoot: source);
        var review = await InspectOnboarding(ipc);
        Assert.Equal("Completed", await CompleteOnboarding(ipc, review, "migrate", review.GetProperty("token").GetString(), "hr", "light"));
        await InitializeIpc(ipc);
        var bytes = File.ReadAllBytes(StoreFile);
        async Task<JsonElement> Call(string method, object parameters)
        {
            await ipc.SendAsync(JsonSerializer.Serialize(new { jsonrpc = "2.0", id = 987654321, method, @params = parameters }));
            return await ipc.ReceiveAsync();
        }
        var context = (await Call("game.context", new { })).GetProperty("result").GetProperty("context");
        var gameId = context.GetProperty("activeGameId").GetString();
        var scan = (await Call("workspace.inspect", new { gameId, refresh = true })).GetProperty("result");
        var workspaceId = scan.GetProperty("workspaceId");
        var installed = (await Call("mods.page", new { workspaceId, gameId, revision = scan.GetProperty("revision"),
            search = "", sort = "name", descending = false, offset = 0, limit = 80 })).GetProperty("result");
        var installedIds = installed.GetProperty("rows").EnumerateArray().Select(r => r.GetProperty("id").GetString()).ToArray();
        Assert.Equal(7, installedIds.Length);
        var query = new { workspaceId, gameId, stamp = context.GetProperty("stamp"), scan = scan.GetProperty("revision"),
            revision = (string)null, collectionId = (string)null, catalogOffset = 0, search = "", sort = "order",
            descending = false, offset = 0, limit = 80, installedIds };
        async Task<JsonElement> Page() => (await Call("collections.page", query)).GetProperty("result");
        var first = await Page();
        Assert.True(first.GetProperty("hashCollection").GetBoolean());
        var reportId = Guid.NewGuid();
        var reportScope = new { workspaceId, gameId, revision = first.GetProperty("revision"), query.scan, inspection = first.GetProperty("inspection") };
        async Task<JsonElement> Report(string operation, byte[] data = null)
        {
            var response = await Call("reports.v1", new { id = reportId, scope = reportScope, operation, offset = 0, size = data?.Length ?? 0, data });
            return response.GetProperty("result");
        }
        async Task<JsonElement> Native(string operation, string path = null, string ticket = null)
            {
                var response = await Call("collections.files.v1", new { id = reportId, scope = reportScope, operation, path, format = "order", ticket });
                return response.GetProperty("result");
            }
            var output = await Native("export");
            Assert.Equal("ready", output.GetProperty("status").GetString());
            var archive = Path.Combine(source,"review.zip");
            File.WriteAllBytes(archive,(await Native("read")).GetProperty("data").GetBytesFromBase64());
            var proposal = await Native("preview",archive);
            Assert.Equal("preview",proposal.GetProperty("status").GetString());
            var summary = proposal.GetProperty("review");
            Assert.Equal(3,summary.GetProperty("members").GetInt32());
            Assert.Equal(2,summary.GetProperty("missing").GetInt32());
            Assert.Equal(1,summary.GetProperty("repeated").GetInt32());
            Assert.True(summary.GetProperty("replace").GetBoolean());
            await Native("discard");
            Assert.Equal("stale",(await Native("apply",ticket:proposal.GetProperty("ticket").GetString())).GetProperty("status").GetString());
            Assert.Equal(bytes,File.ReadAllBytes(StoreFile));
            var exported = await Report("collection");
        Assert.Equal("ready", exported.GetProperty("status").GetString());
        Assert.Equal(2, exported.GetProperty("stats").GetProperty("excluded").GetInt32());
        var body = (await Report("read")).GetProperty("data").GetBytesFromBase64();
        using (var doc = JsonDocument.Parse(body))
        {
            var only = Assert.Single(doc.RootElement.EnumerateArray());
            Assert.Equal("a", only.GetProperty("Name").GetString());
            var digest = Assert.Single(only.GetProperty("Reports").EnumerateArray());
            Assert.Equal("ee25d9a9f3bea83e45224ad2eba26662", digest.GetProperty("Hash").GetString());
        }
        await Report("upload", body);
        Assert.Equal("incomplete", (await Report("verify")).GetProperty("status").GetString());
        await Report("discard");
        await Report("upload", Encoding.UTF8.GetBytes("[]"));
        Assert.Equal("invalid", (await Report("verify")).GetProperty("status").GetString());
        Assert.Equal(bytes, File.ReadAllBytes(StoreFile));
        var id = first.GetProperty("active").GetProperty("id");
        JsonObject Intent(JsonElement page, string[] ids, int[] positions) => JsonSerializer.SerializeToNode(new
        {
            workspaceId, gameId, query.stamp, revision = page.GetProperty("revision"), activeId = id, collectionId = id,
            attempt = Guid.NewGuid(), operation = ids.Length == 0 ? "remove" : "add", name = (string)null,
            membership = new { query.scan, installedIds = ids, positions }
        }).AsObject();
        await Call("workspace.working", new { });
        async Task<bool> Focus(bool? enabled) => (await Call("collections.focus.v1", new { enabled })).GetProperty("result").GetBoolean();
        Assert.True(await Focus(null));
        Assert.True(await Focus(true));
        Assert.Equal(bytes, File.ReadAllBytes(StoreFile));
        Assert.False(await Focus(false));
        Assert.False((await Page()).GetProperty("canUndo").GetBoolean());

        JsonObject Remove(JsonElement page, params int[] positions)
        {
            var command = Intent(page, [], positions);
            command["inspection"] = page.GetProperty("inspection").GetString();
            command["operation"] = "removeVirtual";
            return command;
        }
        async Task<string> Status(JsonObject command) =>
            (await Call("collections.edit", command)).GetProperty("result").GetProperty("status").GetString();
        AssertError(await Call("collections.edit", Remove(first, 2, 3)), -32602, 987654321);
        Assert.Equal("blocked", await Status(Remove(first, 1)));
        var stale = Remove(first, 3);
        stale["inspection"] = Guid.NewGuid();
        Assert.Equal("stale", await Status(stale));
        var remove = Remove(first, 3);
        Assert.Equal("changed", await Status(remove));
        Assert.Equal("changed", (await Call("collections.result", remove)).GetProperty("result").GetProperty("status").GetString());
        var remaining = (await Page()).GetProperty("rows");
        Assert.Equal(2, remaining.GetArrayLength());
        Assert.Equal(first.GetProperty("rows")[1].GetRawText(), remaining[1].GetRawText());
        foreach (var action in new[] { "undo", "redo" })
        {
            var history = Intent(await Page(), [], []);
            history.Remove("membership");
            history["operation"] = action;
            Assert.Equal("changed", await Status(history));
            Assert.Equal((action == "undo" ? first.GetProperty("rows") : remaining).GetRawText(), (await Page()).GetProperty("rows").GetRawText());
            Assert.Equal("stale", await Status(remove));
        }
        Assert.Equal(3, (await Call("workspace.flush", new { })).GetProperty("result").GetProperty("persisted").GetInt32());
        var baseline = await Page();
        var profile = File.ReadAllBytes(StoreFile);
        async Task<JsonElement> Clipboard(JsonElement page, string operation, string text = null) =>
            (await Call("collections.clipboard.v1", new { inspection = page.GetProperty("inspection"),
                revision = page.GetProperty("revision"), operation, text })).GetProperty("result");
        JsonObject Import(JsonElement preview)
        {
            var command = Remove(baseline);
            command["operation"] = "importOrder";
            command["importTicket"] = preview.GetProperty("ticket").GetString();
            return command;
        }
        var original = $"a{Environment.NewLine}Second{Environment.NewLine}";
        foreach (var operation in new[] { "copyOrder", "copyMetadata" })
            Assert.Equal(original, (await Clipboard(baseline, operation)).GetProperty("text").GetString());
        foreach (var invalid in new[] { "", "  \r\n ", "a ||  || url", "a\u2028b", "a || v || not-a-url", new string('x', 150001) })
            Assert.Equal("invalid", (await Clipboard(baseline, "preview", invalid)).GetProperty("status").GetString());
        var unknown = await Clipboard(baseline, "preview", "a\nNot registered");
        Assert.True(unknown.GetProperty("applicable").GetBoolean());
        Assert.Equal(1, unknown.GetProperty("unknown").GetInt32());
        var cancelled = await Clipboard(baseline, "preview", "\t a \t\nSecond");
        Assert.True(cancelled.GetProperty("applicable").GetBoolean());
        var discarded = await Call("collections.clipboard.v1", new { operation = "discard",
            revision = baseline.GetProperty("revision"), inspection = baseline.GetProperty("inspection"),
            ticket = cancelled.GetProperty("ticket") });
        Assert.Equal("discarded", discarded.GetProperty("result").GetProperty("status").GetString());
        Assert.Equal("stale", await Status(Import(cancelled)));
        var same = await Clipboard(baseline, "preview", original);
        Assert.Equal("unchanged", await Status(Import(same)));
        Assert.Equal(profile, File.ReadAllBytes(StoreFile));
        const string steam = "https://steamcommunity.com/sharedfiles/filedetails/?id=";
        foreach (var conflict in new[] { "Twin", $"a || {steam}123", $"Twin || {steam}999", $"Shared || {steam}123" })
        {
            var warning = await Clipboard(baseline, "preview", conflict);
            Assert.True(warning.GetProperty("applicable").GetBoolean());
            Assert.Equal(1, warning.GetProperty("ambiguous").GetInt32());
            Assert.Equal(JsonValueKind.Null, warning.GetProperty("rows")[0].GetProperty("descriptor").ValueKind);
        }
        var missing = await Clipboard(baseline, "preview", "a\nNot registered\nTwin\nSecond");
        Assert.Equal(2, missing.GetProperty("added").GetInt32());
        Assert.Equal("changed", await Status(Import(missing)));
        var inserted = await Page();
        foreach (var position in new[] { 1, 2 })
        {
            var placeholder = inserted.GetProperty("rows")[position];
            Assert.Equal("missing", placeholder.GetProperty("availability").GetString());
            Assert.Equal(JsonValueKind.Null, placeholder.GetProperty("descriptor").ValueKind);
        }
        Assert.Equal($"a{Environment.NewLine}Not registered{Environment.NewLine}Twin{Environment.NewLine}Second{Environment.NewLine}",
            (await Clipboard(inserted, "copyOrder")).GetProperty("text").GetString());
        var restoreOriginal = Intent(inserted, [], []);
        restoreOriginal.Remove("membership");
        restoreOriginal["operation"] = "undo";
        Assert.Equal("changed", await Status(restoreOriginal));
        baseline = await Page();
        var twins = $"Twin || 1 || {steam}456\nTwin || {steam}123";
        Assert.Equal("changed", await Status(Import(await Clipboard(baseline, "preview", twins))));
        baseline = await Page();
        var reverse = $"Twin || {steam}123\nTwin || {steam}456";
        var swapped = await Clipboard(baseline, "preview", reverse);
        Assert.Equal(2, swapped.GetProperty("moved").GetInt32());
        Assert.Equal(0, swapped.GetProperty("repeated").GetInt32());
        Assert.Equal("changed", await Status(Import(swapped)));
        var swappedPage = await Page();
        Assert.Equal(reverse.Replace("\n", Environment.NewLine) + Environment.NewLine,
            (await Clipboard(swappedPage, "copyMetadata")).GetProperty("text").GetString());
        for (var i = 0; i < 2; i++)
        {
            var back = Intent(await Page(), [], []);
            back.Remove("membership");
            back["operation"] = "undo";
            Assert.Equal("changed", await Status(back));
        }
        baseline = await Page();
        var order = await Clipboard(baseline, "preview", " B || 1.0\rSecond\r\n\nb\n");
        Assert.True(order.GetProperty("applicable").GetBoolean());
        Assert.Equal(2, order.GetProperty("added").GetInt32());
        Assert.Equal(1, order.GetProperty("repeated").GetInt32());
        Assert.Equal(1, order.GetProperty("removed").GetInt32());
        var apply = Import(order);
        Assert.Equal("changed", await Status(apply));
        Assert.Equal("changed", (await Call("collections.result", apply)).GetProperty("result").GetProperty("status").GetString());
        Assert.Equal("stale", await Status(apply));
        var after = await Page();
        Assert.Equal($"b{Environment.NewLine}Second{Environment.NewLine}b{Environment.NewLine}",
            (await Clipboard(after, "copyOrder")).GetProperty("text").GetString());
        var undo = Intent(after, [], []);
        undo.Remove("membership");
        undo["operation"] = "undo";
        Assert.Equal("changed", await Status(undo));
        var restored = await Page();
        Assert.Equal(baseline.GetProperty("rows").GetRawText(), restored.GetProperty("rows").GetRawText());
        var approved = await Clipboard(restored, "preview", "b");
        var staleImport = Import(approved);
        staleImport["inspection"] = restored.GetProperty("inspection").GetString();
        staleImport["revision"] = restored.GetProperty("revision").GetString();
        File.WriteAllText(Path.Combine(mods, "other.mod"), "name=\"b\"\npath=\"mod/c\"");
        Assert.Equal("stale", await Status(staleImport));
        Assert.Equal(original, (await Clipboard(await Page(), "copyOrder")).GetProperty("text").GetString());
    }

    [Fact]
    public async Task Ipc_membership_uses_exact_reviewed_occurrences_and_fifo_readback()
    {
        var source = NewDirectory("legacy");
        var data = NewDirectory("data");
        var mods = Directory.CreateDirectory(Path.Combine(data, "mod")).FullName;
        var file = Path.Combine(source, "Database_1.28.json");
        WriteExecutionFixture(file, "Keep", "2026-01-01T00:00:00Z", data);
        var items = JsonNode.Parse(File.ReadAllText(file));
        items.AsArray().Single(i => (string)i["Name"] == "Preferences")["Value"]["Game"] = "Stellaris";
        var collections = IdentityRows(items, "ModCollection");
        collections.Clear();
        collections.Add(JsonSerializer.SerializeToNode(new { Game = "Stellaris", Name = "Review", IsSelected = true,
            Mods = new[] { "mod/a.mod", "mod/a.mod", "mod/gone.mod" }, ModNames = new[] { "First", "Second", "Gone" } }));
        foreach (var name in new[] { "a", "b", "c" })
        {
            Directory.CreateDirectory(Path.Combine(mods, name));
            File.WriteAllText(Path.Combine(mods, name, "fixture.txt"), "keep");
            File.WriteAllText(Path.Combine(mods, name + ".mod"), $"name=\"{name}\"\npath=\"mod/{name}\"");
        }
        File.WriteAllText(file, items.ToJsonString());
        await using var ipc = StartIpc(data, legacyRoot: source);
        var review = await InspectOnboarding(ipc);
        Assert.Equal("Completed", await CompleteOnboarding(ipc, review, "migrate", review.GetProperty("token").GetString(), "hr", "light"));
        await InitializeIpc(ipc);
        var bytes = File.ReadAllBytes(StoreFile);
        async Task<JsonElement> Call(string method, object parameters)
        {
            await ipc.SendAsync(JsonSerializer.Serialize(new { jsonrpc = "2.0", id = 987654321, method, @params = parameters }));
            return await ipc.ReceiveAsync();
        }
        var context = (await Call("game.context", new { })).GetProperty("result").GetProperty("context");
        var gameId = context.GetProperty("activeGameId").GetString();
        var scan = (await Call("workspace.inspect", new { gameId, refresh = true })).GetProperty("result");
        var workspaceId = scan.GetProperty("workspaceId");
        var installed = (await Call("mods.page", new { workspaceId, gameId, revision = scan.GetProperty("revision"),
            search = "", sort = "name", descending = false, offset = 0, limit = 80 })).GetProperty("result");
        var installedIds = installed.GetProperty("rows").EnumerateArray().Select(r => r.GetProperty("id").GetString()).ToArray();
        Assert.Equal(3, installedIds.Length);
        var query = new { workspaceId, gameId, stamp = context.GetProperty("stamp"), scan = scan.GetProperty("revision"),
            revision = (string)null, collectionId = (string)null, catalogOffset = 0, search = "", sort = "order",
            descending = false, offset = 0, limit = 80, installedIds };
        async Task<JsonElement> Page() => (await Call("collections.page", query)).GetProperty("result");
        var first = await Page();
        var id = first.GetProperty("active").GetProperty("id");
        var target = JsonSerializer.SerializeToNode(new { workspaceId, gameId, query.stamp, query.scan,
            revision = first.GetProperty("revision"), installedId = installedIds[0], collectionId = (string)null, position = (int?)null }).AsObject();
        var resolved = (await Call("mods.targets.v1", target)).GetProperty("result").GetProperty("targets");
        Assert.Equal(Path.Combine(mods, "a"), resolved.GetProperty("open").GetString());
        var injected = target.DeepClone();
        injected["path"] = mods;
        AssertError(await Call("mods.targets.v1", injected), -32602, 987654321);
        JsonObject Intent(JsonElement page, string[] ids, int[] positions) => JsonSerializer.SerializeToNode(new
        {
            workspaceId, gameId, query.stamp, revision = page.GetProperty("revision"), activeId = id, collectionId = id,
            attempt = Guid.NewGuid(), operation = ids.Length == 0 ? "remove" : "add", name = (string)null,
            membership = new { query.scan, installedIds = ids, positions }
        }).AsObject();
        var add = Intent(first, [installedIds[2], installedIds[1]], []);
        foreach (var key in new[] { "positions", "installedIds", "scan" })
        {
            var missing = add.DeepClone();
            missing["membership"].AsObject().Remove(key);
            AssertError(await Call("collections.edit", missing), -32602, 987654321);
        }
        AssertError(await Call("collections.edit", Intent(first, [], [1, 1])), -32602, 987654321);
        Assert.Equal(bytes, File.ReadAllBytes(StoreFile));
        var answer = (await Call("collections.edit", add)).GetProperty("result");
        Assert.Equal("changed", answer.GetProperty("status").GetString());
        AssertError(await Call("mods.targets.v1", target), -32018, 987654321);
        Assert.Equal(answer.GetRawText(), (await Call("collections.result", add)).GetProperty("result").GetRawText());
        var changed = add.DeepClone();
        changed["membership"]["installedIds"][0] = installedIds[0];
        Assert.Equal("unconfirmed", (await Call("collections.result", changed)).GetProperty("result").GetProperty("status").GetString());
        Assert.Equal("stale", (await Call("collections.edit", add)).GetProperty("result").GetProperty("status").GetString());
        var second = await Page();
        Assert.Equal(3, second.GetProperty("included").GetArrayLength());
        Assert.Equal(new[] { "mod/a.mod", "mod/a.mod", "mod/gone.mod", "mod/c.mod", "mod/b.mod" },
            second.GetProperty("rows").EnumerateArray().Select(r => r.GetProperty("descriptor").GetString()));
        JsonObject Move(JsonElement reviewed, int destination, params int[] positions)
        {
            var move = Intent(reviewed, [], []);
            move.Remove("membership");
            move["operation"] = "move";
            move["move"] = JsonSerializer.SerializeToNode(new { positions, destination });
            return move;
        }
        var snapshot = File.ReadAllBytes(StoreFile);
        foreach (var malformed in new[] { Move(second, 0, 1), Move(second, 1, 2, 2), Move(second, 1),
                     Move(second, 1, Enumerable.Range(1, 81).ToArray()), Move(second, 1, -1) })
        {
            AssertError(await Call("collections.edit", malformed), -32602, 987654321);
            AssertError(await Call("collections.result", malformed), -32602, 987654321);
        }
        Assert.Equal(snapshot, File.ReadAllBytes(StoreFile));
        var move = Move(second, 3, 4, 2);
        var moved = (await Call("collections.edit", move)).GetProperty("result");
        Assert.Equal("changed", moved.GetProperty("status").GetString());
        Assert.Equal(moved.GetRawText(), (await Call("collections.result", move)).GetProperty("result").GetRawText());
        move["move"]["destination"] = 2;
        Assert.Equal("unconfirmed", (await Call("collections.result", move)).GetProperty("result").GetProperty("status").GetString());
        var reordered = await Page();
        Assert.Equal(new[] { "mod/a.mod", "mod/gone.mod", "mod/a.mod", "mod/c.mod", "mod/b.mod" },
            reordered.GetProperty("rows").EnumerateArray().Select(r => r.GetProperty("descriptor").GetString()));
        Assert.Equal("stale", (await Call("collections.edit", Intent(second, [], [2]))).GetProperty("result").GetProperty("status").GetString());
        Assert.Equal("changed", (await Call("collections.edit", Move(reordered, 2, 3))).GetProperty("result").GetProperty("status").GetString());
        second = await Page();
        var remove = Intent(second, [], [2, 3]);
        Assert.Equal("changed", (await Call("collections.edit", remove)).GetProperty("result").GetProperty("status").GetString());
        Assert.Equal(3, (await Page()).GetProperty("included").GetArrayLength());
        Assert.Equal("stale", (await Call("collections.edit", remove)).GetProperty("result").GetProperty("status").GetString());
        var sort = Intent(await Page(), [], []);
        sort.Remove("membership");
        sort["operation"] = "sortAsc";
        AssertError(await Call("collections.edit", sort), -32602, 987654321);
        sort["sortScan"] = query.scan.GetInt64();
        var sorted = (await Call("collections.edit", sort)).GetProperty("result");
        Assert.Equal("changed", sorted.GetProperty("status").GetString());
        Assert.Equal(sorted.GetRawText(), (await Call("collections.result", sort)).GetProperty("result").GetRawText());
        var ascending = await Page();
        Assert.Equal("asc", ascending.GetProperty("nameOrder").GetString());
        Assert.Equal(new[] { "mod/a.mod", "mod/b.mod", "mod/c.mod" },
            ascending.GetProperty("rows").EnumerateArray().Select(r => r.GetProperty("descriptor").GetString()));
        var filter = (await Call("mods.page", new { workspaceId, gameId, revision = query.scan, mode = "browse",
            library = ascending.GetProperty("revision"), search = "", sort = "name", descending = false, offset = 0, limit = 1 })).GetProperty("result");
        Assert.Equal("all", filter.GetProperty("header").GetString());
        var toggle = Intent(ascending, [], []);
        toggle.Remove("membership");
        toggle["operation"] = "toggleAll";
        AssertError(await Call("collections.edit", toggle), -32602, 987654321);
        toggle["filterId"] = filter.GetProperty("filterId").GetString();
        var cleared = (await Call("collections.edit", toggle)).GetProperty("result");
        Assert.Equal("changed", cleared.GetProperty("status").GetString());
        Assert.Equal(cleared.GetRawText(), (await Call("collections.result", toggle)).GetProperty("result").GetRawText());
        Assert.Empty((await Page()).GetProperty("rows").EnumerateArray());
        foreach (var operation in new[] { "undo", "undo", "redo", "redo", "undo" })
        {
            var current = await Page();
            Assert.True(current.GetProperty(operation == "undo" ? "canUndo" : "canRedo").GetBoolean());
            var history = Intent(current, [], []);
            history.Remove("membership");
            history["operation"] = operation;
            var changedHistory = (await Call("collections.edit", history)).GetProperty("result");
            Assert.Equal("changed", changedHistory.GetProperty("status").GetString());
            Assert.Equal(changedHistory.GetRawText(), (await Call("collections.result", history)).GetProperty("result").GetRawText());
            Assert.Equal("stale", (await Call("collections.edit", history)).GetProperty("result").GetProperty("status").GetString());
        }
        Assert.Equal(ascending.GetProperty("rows").GetRawText(), (await Page()).GetProperty("rows").GetRawText());
        var reviewed = await Page();
        Assert.True(reviewed.GetProperty("canDeselectAll").GetBoolean());
        var right = Intent(reviewed, [], []);
        right["operation"] = "deselectAll";
        foreach (var malformed in new[] { Intent(reviewed, [installedIds[0]], []), Intent(reviewed, [], [1]) })
        {
            malformed["operation"] = "deselectAll";
            foreach (var method in new[] { "collections.edit", "collections.result" })
                AssertError(await Call(method, malformed), -32602, 987654321);
        }
        var zero = right.DeepClone();
        zero["membership"]["scan"] = 0;
        AssertError(await Call("collections.edit", zero), -32602, 987654321);
        var removed = (await Call("collections.edit", right)).GetProperty("result");
        Assert.Equal("changed", removed.GetProperty("status").GetString());
        Assert.Equal(removed.GetRawText(), (await Call("collections.result", right)).GetProperty("result").GetRawText());
        var substituted = right.DeepClone();
        substituted["membership"]["scan"] = query.scan.GetInt64() + 1;
        Assert.Equal("unconfirmed", (await Call("collections.result", substituted)).GetProperty("result").GetProperty("status").GetString());
        Assert.Equal("stale", (await Call("collections.edit", right)).GetProperty("result").GetProperty("status").GetString());
        var empty = await Page();
        Assert.False(empty.GetProperty("canDeselectAll").GetBoolean());
        Assert.False(empty.GetProperty("canRedo").GetBoolean());
        Assert.Empty(empty.GetProperty("rows").EnumerateArray());
        var noop = Intent(empty, [], []);
        noop["operation"] = "deselectAll";
        Assert.Equal("unchanged", (await Call("collections.edit", noop)).GetProperty("result").GetProperty("status").GetString());
        await StopIpc(ipc);
    }
}

public sealed class IpcSessionTests : EngineProcess
{
    [Fact]
    public async Task Publication_requires_current_credit_across_inspection_ABA()
    {
        var source = NewDirectory("legacy");
        var data = NewDirectory("data");
        var file = Path.Combine(source, "Database_1.28.json");
        WriteExecutionFixture(file, "Keep", "2026-01-01T00:00:00Z", data);
        var items = JsonNode.Parse(File.ReadAllText(file));
        items.AsArray().Single(i => (string)i["Name"] == "Preferences")["Value"]["Game"] = "Stellaris";
        var collections = IdentityRows(items, "ModCollection");
        collections.Clear();
        var names = Enumerable.Range(0, 1800).Select(i => new string('銀', 140) + $" \"{i}\"").ToArray();
        foreach (var name in new[] { "A", "B" })
            collections.Add(JsonSerializer.SerializeToNode(new { Game = "Stellaris", Name = name, IsSelected = name == "A",
                Mods = names.Select((_, i) => $"mod/{i % 1500}.mod").ToArray(), ModNames = names }));
        File.WriteAllText(file, items.ToJsonString());
        await using var ipc = StartIpc(data, legacyRoot: source);
        var review = await InspectOnboarding(ipc);
        Assert.Equal("Completed", await CompleteOnboarding(ipc, review, "migrate", review.GetProperty("token").GetString(), "hr", "light"));
        await InitializeIpc(ipc);
        async Task<JsonElement> Call(string method, object args)
        {
            await ipc.SendAsync(JsonSerializer.Serialize(new { jsonrpc = "2.0", id = 4, method, @params = args }));
            return await ipc.ReceiveAsync();
        }
        var context = (await Call("game.context", new { })).GetProperty("result").GetProperty("context");
        var query = new { workspaceId = context.GetProperty("workspaceId"), gameId = context.GetProperty("activeGameId"),
            stamp = context.GetProperty("stamp"), scan = 0, revision = (string)null, collectionId = (string)null,
            catalogOffset = 0, search = "", sort = "order", descending = false, offset = 0, limit = 80, installedIds = Array.Empty<string>() };
        async Task<JsonElement> Start(string collectionId, string basis = null)
        {
            var result = await Call("workspace.members.v1", new { query = query with { collectionId = collectionId }, @base = basis });
            return result.GetProperty("result");
        }
        // More starts than can be prepared at once wait for their turn. A refused read would empty the panel for a moment.
        for (var id = 100; id < 108; id++)
            await ipc.SendAsync(JsonSerializer.Serialize(new { jsonrpc = "2.0", id, method = "workspace.members.v1", @params = new { query, @base = (string)null } }));
        for (var id = 100; id < 108; id++)
        {
            var reply = await ipc.ReceiveAsync();
            Assert.False(reply.TryGetProperty("error", out var refused) && refused.GetProperty("code").GetInt32() == -32003, reply.GetRawText()[..Math.Min(300, reply.GetRawText().Length)]);
        }
        var first = await Start(null);
        Assert.False(first.GetProperty("complete").GetBoolean());
        var choices = first.GetProperty("header").GetProperty("choices");
        var other = choices.EnumerateArray().Single(c => c.GetProperty("name").GetString() == "B").GetProperty("id").GetString();
        var generation = first.GetProperty("generation").GetString();
        var credit = new { panel = "members", generation, offset = first.GetProperty("delta").GetArrayLength(), sequence = 1 };
        AssertError(await Call("workspace.credit.v1", credit with { sequence = 2 }), -32018, 4);
        var second = await Start(other, generation);
        Assert.Equal(JsonValueKind.Null, second.GetProperty("basis").ValueKind);
        AssertError(await Call("workspace.credit.v1", credit), -32018, 4);
        var third = await Start(null);
        AssertError(await Call("workspace.credit.v1", credit), -32018, 4);
        var current = third.GetProperty("generation").GetString();
        Assert.NotEqual(generation, current);
        var count = third.GetProperty("delta").GetArrayLength();
        var part = third;
        var sequence = 1;
        while (!part.GetProperty("complete").GetBoolean())
        {
            Assert.True((await Call("game.context", new { })).TryGetProperty("result", out _));
            var next = credit with { generation = current, offset = count, sequence = sequence++ };
            part = (await Call("workspace.credit.v1", next)).GetProperty("result");
            Assert.Equal(count, part.GetProperty("offset").GetInt32());
            AssertError(await Call("workspace.credit.v1", next), -32018, 4);
            count += part.GetProperty("delta").GetArrayLength();
        }
        Assert.Equal(names.Length, count);
        var delta = await Start(null, current);
        Assert.True(delta.GetProperty("complete").GetBoolean());
        Assert.Equal(current, delta.GetProperty("basis").GetString());
        Assert.Equal(1, delta.GetProperty("delta")[0][1].GetInt32());
        await StopIpc(ipc);
    }

    [Fact]
    public async Task Working_checkpoint_survives_process_loss_and_blocks_stale_recovery()
    {
        var source = NewDirectory("legacy");
        var data = NewDirectory("data");
        var mods = Directory.CreateDirectory(Path.Combine(data, "mod")).FullName;
        var file = Path.Combine(source, "Database_1.28.json");
        WriteExecutionFixture(file, "Keep", "2026-01-01T00:00:00Z", data);
        var items = JsonNode.Parse(File.ReadAllText(file));
        items.AsArray().Single(i => (string)i["Name"] == "Preferences")["Value"]["Game"] = "Stellaris";
        var collections = IdentityRows(items, "ModCollection");
        collections.Clear();
        collections.Add(JsonSerializer.SerializeToNode(new { Game = "Stellaris", Name = "Review", IsSelected = true,
            Mods = new[] { "mod/a.mod", "mod/a.mod", "mod/gone.mod" }, ModNames = new[] { "First", "Second", "Gone" } }));
        foreach (var name in new[] { "a", "b", "c" })
        {
            Directory.CreateDirectory(Path.Combine(mods, name));
            File.WriteAllText(Path.Combine(mods, name, "fixture.txt"), "keep");
            File.WriteAllText(Path.Combine(mods, name + ".mod"), $"name=\"{name}\"\npath=\"mod/{name}\"");
        }
        File.WriteAllText(file, items.ToJsonString());
        byte[] journal;
        var path = Path.Combine(Profile, "working-collection.bin");
        await using (var ipc = StartIpc(data, legacyRoot: source))
        {
            var review = await InspectOnboarding(ipc);
            Assert.Equal("Completed", await CompleteOnboarding(ipc, review, "migrate", review.GetProperty("token").GetString(), "hr", "light"));
            await InitializeIpc(ipc);
            async Task<JsonElement> Result(string method, object args)
            {
                await ipc.SendAsync(JsonSerializer.Serialize(new { jsonrpc = "2.0", id = 4, method, @params = args }));
                return (await ipc.ReceiveAsync()).GetProperty("result");
            }
            Assert.Equal("saved", (await Result("workspace.working", new { })).GetProperty("state").GetString());
            var context = (await Result("game.context", new { })).GetProperty("context");
            var workspaceId = context.GetProperty("workspaceId");
            var gameId = context.GetProperty("activeGameId");
            var stamp = context.GetProperty("stamp");
            await ipc.SendAsync(JsonSerializer.Serialize(new { jsonrpc = "2.0", id = 21, method = "collections.edit", @params = new { } }));
            AssertError(await ipc.ReceiveAsync(), -32018, 21);
            var reconciled = await Result("workspace.inspect", new { gameId, refresh = true });
            Assert.True(reconciled.GetProperty("discovery").GetProperty("authoritative").GetBoolean());
            var query = new { workspaceId, gameId, stamp, scan = reconciled.GetProperty("revision").GetInt64(), revision = (string)null,
                collectionId = (string)null, catalogOffset = 0, search = "", sort = "order",
                descending = false, offset = 0, limit = 1, installedIds = Array.Empty<string>() };
            var part = await Result("workspace.members", new { query, @base = (string)null });
            using var batch = JsonDocument.Parse(part.GetProperty("data").GetBytesFromBase64());
            Assert.Equal(3, batch.RootElement.GetProperty("delta").GetArrayLength());
            var page = batch.RootElement.GetProperty("header");
            var id = page.GetProperty("active").GetProperty("id");
            var prior = File.ReadAllBytes(StoreFile);
            var edit = new { workspaceId, stamp, gameId, activeId = id, collectionId = id, name = (string)null,
                attempt = Guid.NewGuid(), operation = "move", revision = page.GetProperty("revision"),
                move = new { positions = new[] { 1 }, destination = 3 } };
            var answer = await Result("collections.edit", edit);
            Assert.Equal("changed", answer.GetProperty("status").GetString());
            Assert.Equal(answer.GetRawText(), (await Result("collections.result", edit)).GetRawText());
            // The engine can still write the file when it appears.
            for (var i = 0; ; i++)
            {
                try { journal = File.ReadAllBytes(path); break; }
                catch (IOException) when (i < 400) { await Task.Delay(5); }
            }
            Assert.Equal(prior, File.ReadAllBytes(StoreFile));
            // IpcChild.DisposeAsync kills this owned process without shutdown.
        }
        await using (var restart = StartIpc(data, legacyRoot: source))
        {
            await InitializeIpc(restart);
            Assert.False(File.Exists(path));
            using var profile = JsonDocument.Parse(File.ReadAllBytes(StoreFile));
            var slots = ItemsByName(profile.RootElement.GetProperty("items"))["ModCollection"][0].GetProperty("Members");
            Assert.Equal("First", slots[2].GetProperty("Name").GetString());
            await StopIpc(restart);
        }
        var durable = File.ReadAllBytes(StoreFile);
        journal[^1] ^= 1;
        File.WriteAllBytes(path, journal);
        await using var damaged = StartIpc(data, legacyRoot: source);
        await damaged.SendAsync("""{"jsonrpc":"2.0","id":9,"method":"session.initialize","params":{"protocolVersion":{"major":1,"minor":0}}}""");
        AssertError(await damaged.ReceiveAsync(), -32017, 9);
        Assert.Equal(journal, File.ReadAllBytes(path));
        Assert.Equal(durable, File.ReadAllBytes(StoreFile));
    }

    [Fact]
    public async Task Ipc_handshake_negotiates_protocol_and_exposes_only_engine_contract()
    {
        await using var ipc = StartIpc();
        await ipc.SendAsync("""{"jsonrpc":"2.0","id":0,"method":"engine.info"}""");
        AssertError(await ipc.ReceiveAsync(), -32011, 0);
        await ipc.SendAsync("""{"jsonrpc":"2.0","id":1,"method":"session.initialize","params":{"protocolVersion":{"major":2,"minor":0}}}""");
        var incompatible = await ipc.ReceiveAsync();
        AssertError(incompatible, -32010, 1);
        Assert.Equal(1, incompatible.GetProperty("error").GetProperty("data").GetProperty("supportedVersions")[0].GetProperty("major").GetInt32());
        Assert.False(Directory.Exists(Profile));
        var initialized = await InitializeIpc(ipc);
        Assert.Equal(1, initialized.GetProperty("protocolVersion").GetProperty("major").GetInt32());
        Assert.Equal(0, initialized.GetProperty("protocolVersion").GetProperty("minor").GetInt32());
        Assert.Equal(1024 * 1024, initialized.GetProperty("maximumPayloadBytes").GetInt32());
        Assert.Contains("mods.discover", initialized.GetProperty("capabilities").EnumerateArray().Select(item => item.GetString()));

        await ipc.SendAsync("""{"jsonrpc":"2.0","id":"info","method":"engine.info","params":{}}""");
        var response = await ipc.ReceiveAsync();
        Assert.Equal("info", response.GetProperty("id").GetString());
        var engine = response.GetProperty("result");
        Assert.True(JsonElement.DeepEquals(initialized.GetProperty("engine"), engine));
        Assert.Equal("IronyModManager.Headless", engine.GetProperty("name").GetString());
        Assert.Contains(".NET", engine.GetProperty("runtime").GetString());
        await StopIpc(ipc);
    }

    [Fact]
    public async Task The_error_log_is_named_only_while_it_exists()
    {
        await using var ipc = StartIpc();
        var initialized = await InitializeIpc(ipc);
        var capabilities = initialized.GetProperty("capabilities").EnumerateArray().Select(c => c.GetString()).ToArray();
        Assert.Contains("engine.logs.v1", capabilities);
        Assert.Contains("collections.patch.v1", capabilities);
        async Task<JsonElement> Call(string method, object parameters = null)
        {
            await ipc.SendAsync(parameters == null ? $$"""{"jsonrpc":"2.0","id":7,"method":"{{method}}"}""" :
                JsonSerializer.Serialize(new { jsonrpc = "2.0", id = 7, method, @params = parameters }));
            return (await ipc.ReceiveAsync()).GetProperty("result").Clone();
        }
        async Task<string> Logs() => (await Call("engine.logs.v1")).GetProperty("errorLog").GetString();
        var gameId = (await Call("games.list")).EnumerateArray().Single(g => g.GetProperty("name").GetString() == "Stellaris").GetProperty("id").GetString();
        var context = (await Call("game.context")).GetProperty("context");
        if (context.GetProperty("activeGameId").GetString() != gameId) await Call("game.select", new { stamp = context.GetProperty("stamp"), gameId });
        Assert.Null(await Logs());
        var log = Path.Combine(Directory.CreateDirectory(Path.Combine(root, "fixture-games", "Stellaris", "logs")).FullName, "error.log");
        File.WriteAllText(log, "text");
        Assert.Equal(log, await Logs());
        File.Delete(log);
        Directory.CreateDirectory(log);
        Assert.Null(await Logs());
        // After a change of the game the entry belongs to the new game.
        var other = Path.Combine(Directory.CreateDirectory(Path.Combine(root, "fixture-games", "Hearts of Iron IV", "logs")).FullName, "error.log");
        File.WriteAllText(other, "text");
        Directory.Delete(log);
        File.WriteAllText(log, "text");
        Assert.Equal(log, await Logs());
        var second = (await Call("games.list")).EnumerateArray().Single(g => g.GetProperty("name").GetString() == "HeartsofIronIV").GetProperty("id").GetString();
        context = (await Call("game.context")).GetProperty("context");
        await Call("game.select", new { stamp = context.GetProperty("stamp"), gameId = second });
        Assert.Equal(other, await Logs());
        await StopIpc(ipc);
    }

    [Fact]
    public async Task Ipc_discovers_unicode_mods_and_preserves_a_game_safety_lock()
    {
        var data = Directory.CreateDirectory(Path.Combine(root, "game-data")).FullName;
        var mod = Directory.CreateDirectory(Path.Combine(data, "mod")).FullName;
        Directory.CreateDirectory(Path.Combine(mod, "fixture"));
        var descriptor = Path.Combine(mod, "fixture.mod");
        File.WriteAllText(descriptor, "name=\"Étoile žuta\"\npath=\"mod/fixture\"\n");

        await using var ipc = StartIpc(data);
        await InitializeIpc(ipc);
        var request = """{"jsonrpc":"2.0","id":"žuta","method":"mods.discover","params":{"gameId":"stellaris"}}""";
        Assert.True(Encoding.UTF8.GetByteCount(request) > request.Length);
        await ipc.SendFragmentedAsync(request);
        var response = await ipc.ReceiveAsync();
        Assert.Equal("žuta", response.GetProperty("id").GetString());
        var result = response.GetProperty("result");
        Assert.True(result.GetProperty("authoritative").GetBoolean());
        Assert.False(result.GetProperty("locked").GetBoolean());
        var found = Assert.Single(result.GetProperty("mods").EnumerateArray());
        Assert.Equal("Étoile žuta", found.GetProperty("name").GetString());
        Assert.Equal("mod/fixture.mod", found.GetProperty("descriptorFile").GetString());
        Assert.False(found.TryGetProperty("fullPath", out _));

        var offline = Path.Combine(data, "mod-offline");
        Directory.Move(mod, offline);
        await ipc.SendAsync(request);
        var unavailable = (await ipc.ReceiveAsync()).GetProperty("result");
        Assert.False(unavailable.GetProperty("authoritative").GetBoolean());
        Assert.True(unavailable.GetProperty("locked").GetBoolean());
        Assert.Equal("Étoile žuta", Assert.Single(unavailable.GetProperty("mods").EnumerateArray()).GetProperty("name").GetString());

        Directory.Move(offline, mod);
        await ipc.SendAsync(request);
        var stillLocked = (await ipc.ReceiveAsync()).GetProperty("result");
        Assert.False(stillLocked.GetProperty("authoritative").GetBoolean());
        Assert.True(stillLocked.GetProperty("locked").GetBoolean());
        Assert.Contains("Étoile žuta", File.ReadAllText(descriptor));
        await StopIpc(ipc);
    }

    [Theory]
    [InlineData("fresh")]
    [InlineData("configured")]
    [InlineData("occupied")]
    [InlineData("protected")]
    [InlineData("locked")]
    [InlineData("parent")]
    public async Task Standard_bootstrap_requires_current_active_authority(string mode)
    {
        var data = Path.Combine(root, "first-use");
        var mod = Path.Combine(data, "mod");
        if (mode != "parent") Directory.CreateDirectory(data);
        if (mode == "occupied") File.WriteAllText(mod, "keep");
        if (mode == "protected") File.WriteAllText(Path.Combine(data, ".irony-patch.json"), "keep");
        await using var ipc = StartIpc(mode == "configured" ? null : data);
        var init = await InitializeIpc(ipc);
        Assert.Contains("workspace.prepare.v1", init.GetProperty("capabilities").EnumerateArray().Select(c => c.GetString()));
        async Task<JsonElement> Call(string method, object parameters)
        {
            await ipc.SendAsync(JsonSerializer.Serialize(new { jsonrpc = "2.0", id = 42, method, @params = parameters }));
            return await ipc.ReceiveAsync();
        }

        const string gameId = "Stellaris";
        var context = (await Call("game.context", new { })).GetProperty("result").GetProperty("context");
        var stamp = context.GetProperty("stamp").GetString();
        if (context.GetProperty("activeGameId").GetString() != gameId)
            stamp = (await Call("game.select", new { gameId, stamp })).GetProperty("result").GetProperty("context").GetProperty("stamp").GetString();
        if (mode == "configured")
        {
            Assert.Contains("game.folders.v1", init.GetProperty("capabilities").EnumerateArray().Select(c => c.GetString()));
            // The mod folder itself was picked. Its data folder is saved.
            var draft = new { executable = "", data = mod, custom = "", arguments = "", closeAfterLaunch = true, refreshDescriptors = false };
            var saved = (await Call("game.configure", new { gameId, stamp, draft, pickedData = true, askCustom = true })).GetProperty("result");
            Assert.Equal("changed", saved.GetProperty("status").GetString());
            Assert.Equal(data, saved.GetProperty("context").GetProperty("draft").GetProperty("data").GetString());
            AssertError(await Call("workspace.prepare.v1", new { gameId, stamp }), -32018, 42);
            stamp = saved.GetProperty("context").GetProperty("stamp").GetString();
        }
        var profile = File.ReadAllBytes(StoreFile);
        AssertError(await Call("workspace.prepare.v1", new { gameId, stamp = new string('0', 64) }), -32018, 42);
        AssertError(await Call("workspace.prepare.v1", new { gameId = "vic3", stamp }), -32018, 42);
        await Call("workspace.inspect", new { gameId, refresh = mode == "locked" });
        Assert.False(Directory.Exists(mod));
        if (mode is "fresh" or "locked") Assert.Empty(Directory.GetFileSystemEntries(data));
        var result = (await Call("workspace.prepare.v1", new { gameId, stamp })).GetProperty("result");
        Assert.Equal(mode is "fresh" or "configured", result.GetProperty("discovery").GetProperty("authoritative").GetBoolean());
        Assert.Equal(mode is "fresh" or "configured", Directory.Exists(mod));
        // The complete check of the new folder releases the lock of the change.
        if (mode == "configured") Assert.Equal(JsonValueKind.Null, result.GetProperty("lockReason").ValueKind);
        Assert.False(Directory.Exists(Path.Combine(data, "irony-mod")));
        if (mode == "fresh")
        {
            Assert.Equal("available", result.GetProperty("configuration").GetProperty("sources").GetProperty("descriptors").GetString());
            Assert.Equal(0, result.GetProperty("discovery").GetProperty("total").GetInt32());
            Assert.True(File.Exists(Path.Combine(mod, ".irony-ownership-v1", "guard.lock")));
            Directory.Move(mod, mod + "-offline");
            var lost = (await Call("workspace.prepare.v1", new { gameId, stamp })).GetProperty("result");
            Assert.Equal("ExpectedSourceMissing", lost.GetProperty("lockReason").GetString());
            Assert.Equal(mod, lost.GetProperty("lockFolder").GetString());
            Assert.False(Directory.Exists(mod));
        }
        else if (mode != "configured") Assert.False(string.IsNullOrEmpty(result.GetProperty("lockReason").GetString()));
        if (mode == "parent") Assert.False(Directory.Exists(data));
        if (mode == "occupied") Assert.Equal("keep", File.ReadAllText(mod));
        if (mode == "protected") Assert.Equal("keep", File.ReadAllText(Path.Combine(data, ".irony-patch.json")));
        Assert.Equal(profile, File.ReadAllBytes(StoreFile));
        await StopIpc(ipc);
        if (mode != "fresh") return;

        await using var reopened = StartIpc(data);
        await InitializeIpc(reopened);
        await reopened.SendAsync("""{"jsonrpc":"2.0","id":43,"method":"game.context"}""");
        var next = (await reopened.ReceiveAsync()).GetProperty("result").GetProperty("context");
        await reopened.SendAsync(JsonSerializer.Serialize(new { jsonrpc = "2.0", id = 44, method = "workspace.prepare.v1",
            @params = new { gameId, stamp = next.GetProperty("stamp") } }));
        var offline = (await reopened.ReceiveAsync()).GetProperty("result");
        Assert.Equal("ExpectedSourceMissing", offline.GetProperty("lockReason").GetString());
        Assert.True(offline.GetProperty("discovery").GetProperty("cached").GetBoolean());
        Assert.False(Directory.Exists(mod));
        await StopIpc(reopened);
    }

    [Fact]
    public async Task Ipc_workspace_projects_only_bounded_rows_and_retains_known_empty_cache()
    {
        var data = Directory.CreateDirectory(Path.Combine(root, "inspection")).FullName;
        var mod = Directory.CreateDirectory(Path.Combine(data, "mod")).FullName;
        await using var ipc = StartIpc(data);
        var session = await InitializeIpc(ipc);
        Assert.Contains("workspace.inspect", session.GetProperty("capabilities").EnumerateArray().Select(c => c.GetString()));
        var before = File.ReadAllBytes(StoreFile);
        var timestamp = File.GetLastWriteTimeUtc(StoreFile);
        async Task<JsonElement> Inspect(bool refresh)
        {
            await ipc.SendAsync(JsonSerializer.Serialize(new { jsonrpc = "2.0", id = 80, method = "workspace.inspect",
                @params = new { gameId = "stellaris", refresh } }));
            var response = await ipc.ReceiveAsync();
            Assert.Equal(80, response.GetProperty("id").GetInt32());
            Assert.DoesNotContain(data, response.ToString());
            return response.GetProperty("result");
        }

        await ipc.SendAsync("""{"jsonrpc":"2.0","id":9,"method":"workspace.inspect","params":{"gameId":"bogus","refresh":true}}""");
        AssertError(await ipc.ReceiveAsync(), -32602, 9);
        await ipc.SendAsync("""{"jsonrpc":"2.0","id":10,"method":"workspace.inspect","params":{"gameId":null,"refresh":true}}""");
        AssertError(await ipc.ReceiveAsync(), -32602, 10);
        var initial = await Inspect(false);
        Assert.Equal(JsonValueKind.Null, initial.GetProperty("discovery").ValueKind);
        Assert.True(initial.GetProperty("configuration").GetProperty("dataOverride").GetBoolean());
        var empty = (await Inspect(true)).GetProperty("discovery");
        Assert.True(empty.GetProperty("authoritative").GetBoolean());
        Assert.Equal(0, empty.GetProperty("total").GetInt32());
        var offline = Path.Combine(data, "offline");
        Directory.Move(mod, offline);
        var cached = await Inspect(true);
        Assert.Equal("ExpectedSourceMissing", cached.GetProperty("lockReason").GetString());
        Assert.True(cached.GetProperty("discovery").GetProperty("cached").GetBoolean());
        Assert.Equal(initial.GetProperty("workspaceId").GetGuid(), cached.GetProperty("workspaceId").GetGuid());
        Directory.Move(offline, mod);
        Assert.Equal(before, File.ReadAllBytes(StoreFile));
        Assert.Equal(timestamp, File.GetLastWriteTimeUtc(StoreFile));
        await StopIpc(ipc);

        for (var index = 0; index < 70; index++)
            File.WriteAllText(Path.Combine(mod, index + ".mod"), $"name=\"Fixture {index}\"\npath=\"mod/fixture\"\n");
        await using var reopened = StartIpc(data);
        await InitializeIpc(reopened);
        await reopened.SendAsync("""{"jsonrpc":"2.0","id":11,"method":"workspace.inspect","params":{"gameId":"stellaris","refresh":true}}""");
        var fresh = (await reopened.ReceiveAsync()).GetProperty("result");
        Assert.NotEqual(initial.GetProperty("workspaceId").GetGuid(), fresh.GetProperty("workspaceId").GetGuid());
        Assert.Equal(70, fresh.GetProperty("discovery").GetProperty("total").GetInt32());
        Assert.Equal(50, fresh.GetProperty("discovery").GetProperty("preview").GetArrayLength());
        async Task<JsonElement> Query(string search, long? revision = null, int offset = 0)
        {
            await reopened.SendAsync(JsonSerializer.Serialize(new
            {
                jsonrpc = "2.0", id = 12, method = "mods.page",
                @params = new { workspaceId = fresh.GetProperty("workspaceId"), revision = revision ?? fresh.GetProperty("revision").GetInt64(),
                    gameId = fresh.GetProperty("gameId"), search, sort = "name", descending = false, offset, limit = 10 }
            }));
            return await reopened.ReceiveAsync();
        }

        var last = (await Query("", offset: 60)).GetProperty("result").GetProperty("rows");
        Assert.Equal(10, last.GetArrayLength());
        var match = (await Query("  FiXtUrE 69  ")).GetProperty("result");
        Assert.Equal(1, match.GetProperty("filtered").GetInt32());
        var id = match.GetProperty("rows")[0].GetProperty("id").GetString();
        Assert.Contains(last.EnumerateArray(), row => row.GetProperty("id").GetString() == id);
        Assert.Equal(2, (await Query("Fixture 69||Fixture 68")).GetProperty("result").GetProperty("filtered").GetInt32());
        Assert.Equal(0, (await Query("nothing here")).GetProperty("result").GetProperty("filtered").GetInt32());
        AssertError(await Query("", revision: 999), -32018, 12);
        AssertError(await Query("", offset: 70), -32602, 12);
        AssertError(await Query("selected:yes"), -32020, 12);
        Assert.Equal(70, Directory.GetFiles(mod).Length);
        Assert.Equal(before, File.ReadAllBytes(StoreFile));
        await StopIpc(reopened);
    }

    // The generated irony-mod is no longer a source (#120), so a first use without it is a normal empty list.
    [Theory]
    [InlineData("vic3")]
    [InlineData("eu5")]
    public async Task Ipc_game_without_descriptor_files_needs_no_generated_directory(string game)
    {
        var data = Directory.CreateDirectory(Path.Combine(root, "json-data")).FullName;
        await using var ipc = StartIpc(data, game);
        await InitializeIpc(ipc);
        async Task<JsonElement> Call(string method, object args)
        {
            await ipc.SendAsync(JsonSerializer.Serialize(new { jsonrpc = "2.0", id = 8, method, @params = args }));
            return (await ipc.ReceiveAsync()).GetProperty("result");
        }
        var snapshot = await Call("workspace.inspect", new { gameId = game, refresh = true });
        Assert.True(snapshot.GetProperty("discovery").GetProperty("authoritative").GetBoolean());
        Assert.Equal(JsonValueKind.Null, snapshot.GetProperty("lockReason").ValueKind);
        Assert.Equal("missing", snapshot.GetProperty("configuration").GetProperty("sources").GetProperty("descriptors").GetString());
        Assert.Empty(Directory.GetFileSystemEntries(data));

        var metadata = Directory.CreateDirectory(Path.Combine(data, "mod", "first", ".metadata")).FullName;
        File.WriteAllText(Path.Combine(metadata, "metadata.json"), """{"name":"First","id":"","version":"1"}""");
        var result = await Call("mods.discover", new { gameId = game });
        Assert.True(result.GetProperty("authoritative").GetBoolean());
        Assert.False(result.GetProperty("locked").GetBoolean());
        Assert.Equal("First", Assert.Single(result.GetProperty("mods").EnumerateArray()).GetProperty("name").GetString());
        Assert.Equal(["mod"], Directory.GetFileSystemEntries(data).Select(Path.GetFileName));
        await StopIpc(ipc);
    }

    // The profile is as an earlier build left it: irony-mod keys, order and an alias. Steam registers
    // only Workshop folders that exist at start, so a lost one shows as missing members and not as a lock.
    [Fact]
    public async Task Ipc_earlier_profile_resolves_without_generated_descriptors_and_keeps_lost_workshop_members()
    {
        var data = Directory.CreateDirectory(Path.Combine(root, "upgrade-data")).FullName;
        var legacy = Directory.CreateDirectory(Path.Combine(root, "upgrade-legacy")).FullName;
        var workshop = Path.Combine(root, "ipc-steam", "steamapps", "workshop", "content", "529340");
        foreach (var (folder, name) in new[] { (Path.Combine(workshop, "123"), "Alpha"), (Path.Combine(data, "mod", "beta"), "Beta") })
        {
            Directory.CreateDirectory(Path.Combine(folder, ".metadata"));
            File.WriteAllText(Path.Combine(folder, ".metadata", "metadata.json"), JsonSerializer.Serialize(new { name, id = "", version = "1" }));
        }
        File.WriteAllText(Path.Combine(legacy, "Database_1.28.json"), JsonSerializer.Serialize(new object[]
        {
            new { Type = "IronyModManager.Models.Preferences", Name = "Preferences", Value = new { Game = "Victoria3", Locale = "en" } },
            new { Type = "IEnumerable<IronyModManager.Models.GameSettings>", Name = "GameSettings", Value = new[] { new { Type = "Victoria3", UserDirectory = data } } },
            new { Type = "IEnumerable<IronyModManager.Storage.ModAlias>", Name = "ModAliases",
                Value = new[] { new { Game = "Victoria3", DescriptorFile = "irony-mod/ugc_123.json", NameOverride = "My alias" } } },
            new { Type = "IEnumerable<IronyModManager.Models.ModCollection>", Name = "ModCollection", Value = new[] { new { Name = "Order", Game = "Victoria3",
                IsSelected = true, PatchModEnabled = false, Mods = new[] { "irony-mod/beta.json", "irony-mod/ugc_123.json" }, ModNames = new[] { "Beta", "Alpha" },
                ModPaths = new[] { Path.Combine(data, "mod", "beta"), Path.Combine(workshop, "123") } } } }
        }));
        async Task<string[]> Members(bool migrate = false)
        {
            await using var ipc = StartIpc(legacyRoot: legacy);
            if (migrate)
            {
                var plan = await InspectOnboarding(ipc);
                await CompleteOnboarding(ipc, plan, "migrate", plan.GetProperty("token").GetString(), "en", "light");
            }
            await InitializeIpc(ipc);
            async Task<JsonElement> Call(string method, object args)
            {
                await ipc.SendAsync(JsonSerializer.Serialize(new { jsonrpc = "2.0", id = 8, method, @params = args }));
                return (await ipc.ReceiveAsync()).GetProperty("result");
            }
            var context = (await Call("game.context", new { })).GetProperty("context");
            var gameId = context.GetProperty("activeGameId").GetString();
            var scan = await Call("workspace.inspect", new { gameId, refresh = true });
            Assert.True(scan.GetProperty("discovery").GetProperty("authoritative").GetBoolean());
            Assert.Equal(JsonValueKind.Null, scan.GetProperty("lockReason").ValueKind);
            var page = await Call("collections.page", new { workspaceId = scan.GetProperty("workspaceId"), gameId, stamp = context.GetProperty("stamp"),
                scan = scan.GetProperty("revision"), revision = (string)null, collectionId = (string)null, catalogOffset = 0, search = "", sort = "order",
                descending = false, offset = 0, limit = 80, installedIds = Array.Empty<string>() });
            await StopIpc(ipc);
            return [.. page.GetProperty("rows").EnumerateArray().Select(r => $"{r.GetProperty("name")}/{r.GetProperty("alias")}/{r.GetProperty("availability")}")];
        }
        Assert.Equal(["Beta//available", "Alpha/My alias/available"], await Members(true));
        Directory.Move(workshop, workshop + "-offline");
        Assert.Equal(["Beta//available", "Alpha/My alias/missing"], await Members());
        Directory.Move(workshop + "-offline", workshop);
        Assert.Equal(["Beta//available", "Alpha/My alias/available"], await Members());
        Assert.False(Directory.Exists(Path.Combine(data, "irony-mod")));
    }

    // V1 registers only Workshop folders that exist at start. Steam's own list of a lost library adds no source and no lock.
    // A Stellaris descriptor that names a path on an unavailable disk is a separate case and still locks.
    [Theory]
    [InlineData("Victoria3", 529340)]
    [InlineData("EuropaUniversalisV", 3450310)]
    [InlineData("Stellaris", 281990)]
    public async Task Ipc_steam_library_lost_before_start_does_not_lock(string type, int app)
    {
        var data = Directory.CreateDirectory(Path.Combine(root, "library-data")).FullName;
        Directory.CreateDirectory(Path.Combine(data, "mod"));
        // --game-data removes the Workshop sources, so the folder comes from the profile.
        var legacy = Directory.CreateDirectory(Path.Combine(root, "library-legacy")).FullName;
        File.WriteAllText(Path.Combine(legacy, "Database_1.28.json"), JsonSerializer.Serialize(new object[]
        {
            new { Type = "IronyModManager.Models.Preferences", Name = "Preferences", Value = new { Game = type, Locale = "en" } },
            new { Type = "IEnumerable<IronyModManager.Models.GameSettings>", Name = "GameSettings", Value = new[] { new { Type = type, UserDirectory = data } } },
            new { Type = "IEnumerable<IronyModManager.Models.ModCollection>", Name = "ModCollection", Value = Array.Empty<object>() }
        }));
        var lost = Path.Combine(root, "disk", "library");
        File.WriteAllText(Path.Combine(Directory.CreateDirectory(Path.Combine(root, "ipc-steam", "config")).FullName, "libraryfolders.vdf"),
            $"\"libraryfolders\" {{ \"1\" {{ \"path\" {JsonSerializer.Serialize(lost)} \"apps\" {{ \"{app}\" \"1\" }} }} }}");
        await using var ipc = StartIpc(legacyRoot: legacy);
        var plan = await InspectOnboarding(ipc);
        await CompleteOnboarding(ipc, plan, "migrate", plan.GetProperty("token").GetString(), "en", "light");
        await InitializeIpc(ipc);
        async Task<JsonElement> Call(string method, object args)
        {
            await ipc.SendAsync(JsonSerializer.Serialize(new { jsonrpc = "2.0", id = 8, method, @params = args }));
            return (await ipc.ReceiveAsync()).GetProperty("result");
        }
        var game = (await Call("game.context", new { })).GetProperty("context").GetProperty("activeGameId").GetString();
        var snapshot = await Call("workspace.inspect", new { gameId = game, refresh = true });
        Assert.True(snapshot.GetProperty("discovery").GetProperty("authoritative").GetBoolean());
        Assert.Equal(JsonValueKind.Null, snapshot.GetProperty("lockReason").ValueKind);
        await StopIpc(ipc);
    }

    [Fact]
    public async Task Ipc_missing_descriptor_directory_still_locks_a_descriptor_game()
    {
        var data = Directory.CreateDirectory(Path.Combine(root, "stellaris-data")).FullName;
        await using var ipc = StartIpc(data);
        await InitializeIpc(ipc);
        await ipc.SendAsync("""{"jsonrpc":"2.0","id":8,"method":"mods.discover","params":{"gameId":"stellaris"}}""");
        var result = (await ipc.ReceiveAsync()).GetProperty("result");
        Assert.False(result.GetProperty("authoritative").GetBoolean());
        Assert.True(result.GetProperty("locked").GetBoolean());
        Assert.Empty(Directory.GetFileSystemEntries(data));
        await StopIpc(ipc);
    }
}

public sealed class IpcProtocolTests : EngineProcess
{
    [Fact]
    public async Task Ipc_refreshes_mod_folders_of_a_game_without_descriptor_files()
    {
        var data = Directory.CreateDirectory(Path.Combine(root, "victoria-data")).FullName;
        void Mod(string leaf)
        {
            var folder = Directory.CreateDirectory(Path.Combine(data, "mod", leaf, ".metadata")).FullName;
            File.WriteAllText(Path.Combine(folder, "metadata.json"), $$"""{"name":"{{leaf}}","id":"","version":"1"}""");
        }
        Mod("first");
        await using var ipc = StartIpc(data, "vic3");
        await InitializeIpc(ipc);
        async Task<JsonElement> Reply(string method, object args)
        {
            await ipc.SendAsync(JsonSerializer.Serialize(new { jsonrpc = "2.0", id = 7, method, @params = args }));
            return await ipc.ReceiveAsync();
        }
        async Task<JsonElement> Call(string method, object args) {
            var reply = await Reply(method, args);
            Assert.True(reply.TryGetProperty("result", out var result), method + ": " + reply);
            return result;
        }
        var methods = (await Call("session.describe", new { })).GetProperty("capabilities").EnumerateArray().Select(m => m.GetString()).ToArray();
        Assert.All(new[] { "mods.refresh.v1", "mods.refresh.result.v1", "workspace.descriptorFiles.v1" }, name => Assert.Contains(name, methods));

        var context = (await Call("game.context", new { })).GetProperty("context");
        var selection = await Call("game.select", new { stamp = context.GetProperty("stamp"), gameId = "Vic3" });
        Assert.True(selection.GetProperty("status").GetString() == "changed", selection.GetRawText());
        var scan = await Call("workspace.inspect", new { gameId = "Vic3", refresh = true });
        Assert.True(scan.GetProperty("discovery").GetProperty("authoritative").GetBoolean());
        Assert.False(scan.GetProperty("configuration").GetProperty("descriptorFiles").GetBoolean());
        context = (await Call("game.context", new { })).GetProperty("context");
        Assert.Equal("Vic3", context.GetProperty("activeGameId").GetString());
        var workspaceId = scan.GetProperty("workspaceId");
        var stamp = context.GetProperty("stamp");
        var revision = scan.GetProperty("revision");
        var page = await Call("collections.page", new { workspaceId, gameId = "Vic3", stamp, scan = revision, revision = (string)null,
            collectionId = (string)null, catalogOffset = 0, search = "", sort = "order", descending = false, offset = 0, limit = 80, installedIds = Array.Empty<string>() });
        var target = new { workspaceId, gameId = "Vic3", stamp, scan = revision, revision = page.GetProperty("revision"),
            installedId = (string)null, collectionId = (string)null, position = (int?)null };
        var review = await Call("mods.reload.review.v1", new { target, search = "", count = 1 });
        Assert.Equal(JsonValueKind.Null, review.GetProperty("reload").ValueKind);
        var ticket = review.GetProperty("refresh").GetProperty("ticket");
        var attempt = Guid.NewGuid();
        Assert.Equal("unsupported", (await Call("mods.reload.plan.v1", new { ticket, attempt, action = "reloadAll" })).GetProperty("status").GetString());
        Mod("second");

        var command = new { ticket, attempt, action = "refreshAll" };
        Assert.Equal("unconfirmed", (await Call("mods.refresh.result.v1", command)).GetProperty("status").GetString());
        var report = await Call("mods.refresh.v1", command);
        Assert.Equal("refreshed", report.GetProperty("status").GetString());
        // A lost reply is confirmed without a second scan.
        Assert.Equal(report.GetRawText(), (await Call("mods.refresh.v1", command)).GetRawText());
        Assert.Equal(report.GetRawText(), (await Call("mods.refresh.result.v1", command)).GetRawText());
        Assert.Equal("stale", (await Call("mods.refresh.v1", new { ticket, attempt = Guid.NewGuid(), action = "refreshAll" })).GetProperty("status").GetString());
        scan = await Call("workspace.inspect", new { gameId = "Vic3", refresh = true });
        Assert.Equal(2, scan.GetProperty("discovery").GetProperty("total").GetInt32());
        Assert.False(Directory.Exists(Path.Combine(data, "irony-mod")));
        await StopIpc(ipc);
    }

    [Fact]
    public async Task Ipc_correlates_pipelined_requests_and_cancels_a_queued_request()
    {
        await using var ipc = StartIpc();
        await ipc.SendAsync(
            """{"jsonrpc":"2.0","id":1,"method":"session.initialize","params":{"protocolVersion":{"major":1,"minor":0}}}""",
            """{"jsonrpc":"2.0","id":"cancel-me","method":"games.list"}""",
            """{"jsonrpc":"2.0","method":"$/cancelRequest","params":{"id":"cancel-me"}}""",
            """{"jsonrpc":"2.0","id":42,"method":"games.list"}""",
            """{"jsonrpc":"2.0","id":"42","method":"engine.info"}""",
            """{"jsonrpc":"2.0","method":"unhandled.notification"}""");
        var replies = new Dictionary<string, JsonElement>();
        for (var index = 0; index < 4; index++)
        {
            var reply = await ipc.ReceiveAsync();
            replies.Add(reply.GetProperty("id").GetRawText(), reply);
        }

        Assert.True(replies["1"].TryGetProperty("result", out _));
        Assert.Equal(-32800, replies["\"cancel-me\""].GetProperty("error").GetProperty("code").GetInt32());
        Assert.Contains(replies["42"].GetProperty("result").EnumerateArray(),
            game => string.Equals(game.GetProperty("id").GetString(), "stellaris", StringComparison.OrdinalIgnoreCase));
        Assert.Equal("IronyModManager.Headless", replies["\"42\""].GetProperty("result").GetProperty("name").GetString());
        await StopIpc(ipc);
    }

    [Fact]
    public async Task Ipc_reports_JSON_and_parameter_errors_and_remains_usable()
    {
        await using var ipc = StartIpc();
        await InitializeIpc(ipc);
        await ipc.SendAsync(
            "{broken",
            """{"id":2,"method":"games.list","jsonrpc":"1.0"}""",
            """{"jsonrpc":"2.0","id":3,"method":"not.a.method"}""",
            """{"jsonrpc":"2.0","id":4,"method":"mods.discover","params":{"gameId":"stellaris","path":"untrusted"}}""",
            """{"jsonrpc":"2.0","id":5,"method":"mods.discover","params":{"gameId":[]}}""",
            """{"jsonrpc":"2.0","id":6,"method":"session.shutdown","params":[] }""",
            """{"jsonrpc":"2.0","id":7,"method":"mods.discover","params":{"gameId":"unknown"}}""",
            """{"jsonrpc":"2.0","id":8,"method":"games.list"}""");
        var errors = new Dictionary<string, int>();
        var sawGames = false;
        for (var index = 0; index < 8; index++)
        {
            var response = await ipc.ReceiveAsync();
            if (response.TryGetProperty("error", out var error))
                errors.Add(response.GetProperty("id").GetRawText() + ":" + error.GetProperty("code").GetInt32(), 1);
            else
                sawGames = response.GetProperty("id").GetInt32() == 8 && response.GetProperty("result").GetArrayLength() > 0;
        }
        Assert.Equal(new[] { "3:-32601", "4:-32602", "5:-32602", "6:-32602", "7:-32602", "null:-32600", "null:-32700" },
            errors.Keys.Order(StringComparer.Ordinal));
        Assert.True(sawGames);
        await StopIpc(ipc);
    }

    [Theory]
    [InlineData("Content-Length: nope\r\n\r\n", -32001, false)]
    [InlineData("Content-Length: 5\r\nContent-Length: 5\r\n\r\n", -32001, false)]
    [InlineData("Content-Length: 1048577\r\n\r\n", -32002, false)]
    [InlineData("Content-Length: 9\r\n\r\n{}", -32001, true)]
    public async Task Ipc_fatal_framing_errors_close_the_session_and_log_only_to_stderr(string wire, int code, bool closeInput)
    {
        await using var ipc = StartIpc();
        await ipc.SendBytesAsync(Encoding.ASCII.GetBytes(wire));
        if (closeInput)
            ipc.CloseInput();
        AssertError(await ipc.ReceiveAsync(), code, null);
        Assert.Equal(1, await ipc.WaitForExitAsync());
        Assert.Contains("IPC framing error", await ipc.Diagnostics);
        await ipc.AssertOutputClosedAsync();
        Assert.False(Directory.Exists(Profile));
    }

    [Fact]
    public async Task Ipc_invalid_utf8_is_a_parse_error_and_header_size_is_bounded()
    {
        await using var ipc = StartIpc();
        await ipc.SendBytesAsync([.. Encoding.ASCII.GetBytes("Content-Length: 2\r\n\r\n"), 0xC3, 0x28]);
        AssertError(await ipc.ReceiveAsync(), -32700, null);
        await ipc.SendBytesAsync(Encoding.ASCII.GetBytes(new string('x', 1024)));
        AssertError(await ipc.ReceiveAsync(), -32001, null);
        Assert.Equal(1, await ipc.WaitForExitAsync());
        await ipc.AssertOutputClosedAsync();
    }

    [Fact]
    public async Task Ipc_keeps_engine_failure_diagnostics_out_of_the_response()
    {
        using (var cli = ReadSuccessfulResult(await Run("games")))
            Assert.True(cli.RootElement.GetProperty("safetyInterceptor").GetBoolean());
        var marker = "sensitive-store-contents";
        File.WriteAllText(StoreFile, marker);

        await using var ipc = StartIpc();
        await ipc.SendAsync("""{"jsonrpc":"2.0","id":1,"method":"session.initialize","params":{"protocolVersion":{"major":1,"minor":0}}}""");
        var response = await ipc.ReceiveAsync();
        AssertError(response, -32017, 1);
        Assert.DoesNotContain(marker, response.GetRawText());
        Assert.DoesNotContain(StoreFile, response.ToString());
        var data = response.GetProperty("error").GetProperty("data");
        Assert.Single(data.EnumerateObject());
        Assert.Equal("unreadable", data.GetProperty("state").GetString());

        await StopIpc(ipc);
        Assert.Contains("IPC engine operation failed", await ipc.Diagnostics);
        Assert.Contains("IPC engine operation failed", ReadLog("Error"));
        Assert.Equal(marker, File.ReadAllText(StoreFile));
    }

    [Fact]
    public async Task Ipc_EOF_releases_the_profile_without_waiting_for_a_shutdown_request()
    {
        await using var ipc = StartIpc();
        await InitializeIpc(ipc);
        ipc.CloseInput();
        Assert.Equal(0, await ipc.WaitForExitAsync());
        await ipc.AssertOutputClosedAsync();
        using var cli = ReadSuccessfulResult(await Run("games"));
        Assert.True(cli.RootElement.GetProperty("safetyInterceptor").GetBoolean());
    }

    [Fact]
    public async Task Ipc_selects_locale_after_validation_and_restores_it_after_shutdown()
    {
        await using (var ipc = StartIpc())
        {
            var initialized = await InitializeIpc(ipc);
            Assert.Contains("preferences.locale.set", initialized.GetProperty("capabilities").EnumerateArray().Select(value => value.GetString()));
            var original = await ReadIpcLocale(ipc);
            Assert.Equal("en", original.GetProperty("locale").GetString());
            var revision = original.GetProperty("catalogRevision").GetString();
            Assert.Equal(64, revision.Length);
            Assert.Equal(7, original.GetProperty("supportedLocales").GetArrayLength());
            await ipc.SendAsync(CreateLocaleRequest(31, "de", "obsolete"));
            AssertError(await ipc.ReceiveAsync(), -32015, 31);
            await ipc.SendAsync(CreateLocaleRequest(32, "ja", revision));
            AssertError(await ipc.ReceiveAsync(), -32602, 32);
            Assert.Equal("en", (await ReadIpcLocale(ipc)).GetProperty("locale").GetString());

            await ipc.SendAsync(CreateLocaleRequest(33, "de", revision));
            var changed = (await ipc.ReceiveAsync()).GetProperty("result");
            Assert.Equal("de", changed.GetProperty("locale").GetString());
            Assert.Equal("de", changed.GetProperty("uiCulture").GetString());
            await ipc.SendAsync("""{"jsonrpc":"2.0","id":34,"method":"games.list"}""");
            var games = (await ipc.ReceiveAsync()).GetProperty("result");
            Assert.Contains(games.EnumerateArray(), game => string.Equals(game.GetProperty("id").GetString(), "stellaris", StringComparison.OrdinalIgnoreCase));
            Assert.Equal("de", (await ReadIpcLocale(ipc)).GetProperty("uiCulture").GetString());
            await StopIpc(ipc);
        }

        var olderStore = JsonNode.Parse(File.ReadAllText(StoreFile)).AsObject();
        var olderPreferences = olderStore["items"].AsArray().Single(item => (string)item["Name"] == "Preferences")["Value"].AsObject();
        olderPreferences.Remove("Appearance");
        File.WriteAllText(StoreFile, olderStore.ToJsonString());
        await using var reopened = StartIpc();
        await InitializeIpc(reopened);
        var restored = await ReadIpcLocale(reopened);
        Assert.Equal("de", restored.GetProperty("locale").GetString());
        Assert.Equal("de", restored.GetProperty("uiCulture").GetString());
        await StopIpc(reopened);
    }

    [Theory]
    [InlineData("light")]
    [InlineData("dark")]
    [InlineData("system")]
    public async Task Ipc_saves_the_appearance_and_restores_it_after_restart(string appearance)
    {
        await using (var ipc = StartIpc())
        {
            var initialized = await InitializeIpc(ipc);
            Assert.Contains("preferences.appearance.set", initialized.GetProperty("capabilities").EnumerateArray().Select(value => value.GetString()));
            Assert.Null(await ReadAppearance(ipc));
            await ipc.SendAsync("""{"jsonrpc":"2.0","id":31,"method":"preferences.appearance.set","params":{"appearance":"Dark"}}""");
            AssertError(await ipc.ReceiveAsync(), -32602, 31);
            await ipc.SendAsync("""{"jsonrpc":"2.0","id":32,"method":"preferences.appearance.set","params":{}}""");
            AssertError(await ipc.ReceiveAsync(), -32602, 32);
            Assert.Null(await ReadAppearance(ipc));

            var path = StoreFile;
            var before = File.ReadAllBytes(path);
            // Same obstruction as the locale test below.
            if (OperatingSystem.IsWindows())
                File.SetAttributes(path, FileAttributes.ReadOnly);
            else
            {
                File.Move(path, path + ".saved");
                Directory.CreateDirectory(path);
            }
            try
            {
                await ipc.SendAsync(CreateAppearanceRequest(33, appearance));
                var failed = await ipc.ReceiveAsync();
                AssertError(failed, -32014, 33);
                if (OperatingSystem.IsWindows())
                    Assert.Equal("denied", failed.GetProperty("error").GetProperty("data").GetProperty("problem").GetString());
                Assert.Null(await ReadAppearance(ipc));
            }
            finally
            {
                if (OperatingSystem.IsWindows())
                    File.SetAttributes(path, FileAttributes.Normal);
                else
                {
                    Directory.Delete(path);
                    File.Move(path + ".saved", path);
                }
            }
            Assert.Equal(before, File.ReadAllBytes(path));

            await ipc.SendAsync(CreateAppearanceRequest(34, appearance));
            Assert.Equal(appearance, (await ipc.ReceiveAsync()).GetProperty("result").GetProperty("appearance").GetString());
            await StopIpc(ipc);
        }

        await using var reopened = StartIpc();
        await InitializeIpc(reopened);
        Assert.Equal(appearance, await ReadAppearance(reopened));
        await StopIpc(reopened);
    }

    private static string CreateAppearanceRequest(int id, string appearance) =>
        JsonSerializer.Serialize(new { jsonrpc = "2.0", id, method = "preferences.appearance.set", @params = new { appearance } });

    private static async Task<string> ReadAppearance(IpcChild ipc)
    {
        await ipc.SendAsync("""{"jsonrpc":"2.0","id":30,"method":"preferences.appearance.get"}""");
        return (await ipc.ReceiveAsync()).GetProperty("result").GetProperty("appearance").GetString();
    }

    [Fact]
    public async Task Ipc_locale_retry_after_repeated_write_failures_survives_process_restart()
    {
        await using (var ipc = StartIpc())
        {
            await InitializeIpc(ipc);
            var original = await ReadIpcLocale(ipc);
            Assert.Equal("en", original.GetProperty("locale").GetString());
            var revision = original.GetProperty("catalogRevision").GetString();
            var path = StoreFile;
            var before = File.ReadAllBytes(path);
            // Windows rejects replacement of a read-only file. Unix checks the
            // parent directory instead, so obstruct the destination name there.
            if (OperatingSystem.IsWindows())
                File.SetAttributes(path, FileAttributes.ReadOnly);
            else
            {
                File.Move(path, path + ".saved");
                Directory.CreateDirectory(path);
            }
            try
            {
                foreach (var id in new[] { 31, 32 })
                {
                    await ipc.SendAsync(CreateLocaleRequest(id, "de", revision));
                    AssertError(await ipc.ReceiveAsync(), -32014, id);
                    var current = await ReadIpcLocale(ipc);
                    Assert.Equal("en", current.GetProperty("locale").GetString());
                    Assert.Equal("en", current.GetProperty("uiCulture").GetString());
                }
            }
            finally
            {
                if (OperatingSystem.IsWindows())
                    File.SetAttributes(path, FileAttributes.Normal);
                else
                {
                    Directory.Delete(path);
                    File.Move(path + ".saved", path);
                }
            }

            Assert.Equal(before, File.ReadAllBytes(path));
            await ipc.SendAsync(CreateLocaleRequest(33, "de", revision));
            var changed = (await ipc.ReceiveAsync()).GetProperty("result");
            Assert.Equal("de", changed.GetProperty("locale").GetString());
            Assert.Equal("de", changed.GetProperty("uiCulture").GetString());
            var items = JsonNode.Parse(File.ReadAllText(path))["items"].AsArray();
            Assert.Equal("de", (string)items.Single(item => (string)item["Name"] == "Preferences")["Value"]["Locale"]);
            await StopIpc(ipc);
        }

        await using var reopened = StartIpc();
        await InitializeIpc(reopened);
        var restored = await ReadIpcLocale(reopened);
        Assert.Equal("de", restored.GetProperty("locale").GetString());
        Assert.Equal("de", restored.GetProperty("uiCulture").GetString());
        await StopIpc(reopened);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Interrupted_delete_recovers_only_on_authorized_open_after_game_registration(bool committed)
    {
        using (ReadSuccessfulResult(await Run("games"))) { }
        var data = Directory.CreateDirectory(Path.Combine(root, "fixture-game"));
        var mod = data.CreateSubdirectory("mod");
        var token = Guid.NewGuid();
        var id = new string('A', 64);
        const string key = "IronyModManager_Frontier";
        var journal = Path.Combine(Profile, "collection-work.json");
        var owner = Guid.NewGuid();
        var binding = new PhysicalRoot(data.FullName, PatchCompatibility.DirectoryId(data.FullName), mod.FullName, PatchCompatibility.DirectoryId(mod.FullName));
        var stage = mod.CreateSubdirectory(".irony-stage-" + token.ToString("N"));
        var marker = JsonSerializer.SerializeToUtf8Bytes(new { Token = token, Game = "Stellaris", Root = mod.FullName,
            Key = key, Id = id, Delete = true, Owner = owner, RootId = binding.Id, OwnerTransaction = token, DirectoryId = PatchCompatibility.DirectoryId(stage.FullName) });
        File.WriteAllBytes(journal, marker);
        File.WriteAllText(Path.Combine(stage.FullName, "payload"), "original");
        var authority = new PatchOwnership();
        using (authority.Acquire([binding]))
        {
            var slot = new OwnershipSlot(binding, key, owner, null);
            authority.Reserve(slot, token);
            PatchOwnership.Create(Path.Combine(stage.FullName, PatchCompatibility.EmbeddedFile), authority.Marker);
            authority.Commit(slot, token);
        }
        using var fresh = JsonDocument.Parse(File.ReadAllBytes(StoreFile));
        object[] rows = committed ? [] : [new { Game = "Stellaris", Name = "Frontier", CollectionId = id,
            PatchDirectoryName = key, OwnershipId = owner, OwnershipRoot = binding.Id, Members = Array.Empty<object>() }];
        File.WriteAllText(StoreFile, JsonSerializer.Serialize(new
        {
            identity = "irony-v2", schema = 4, migrationReceipt = fresh.RootElement.GetProperty("migrationReceipt"),
            collectionCommit = committed ? Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(marker)) : null,
            items = new object[]
            {
                new { Type = "IronyModManager.Models.Preferences", Name = "Preferences", Value = new { Game = "Stellaris" } },
                new { Type = "IEnumerable<IronyModManager.Models.GameSettings>", Name = "GameSettings",
                    Value = new[] { new { Type = "Stellaris", UserDirectory = data.FullName } } },
                new { Type = "IEnumerable<IronyModManager.Models.ModCollection>", Name = "ModCollection", Value = rows }
            }
        }));
        var bytes = File.ReadAllBytes(StoreFile);
        await using var ipc = StartIpc();
        Assert.Equal("existing", (await InspectOnboarding(ipc)).GetProperty("kind").GetString());
        Assert.True(File.Exists(journal) && Directory.Exists(stage.FullName));
        await InitializeIpc(ipc);
        await StopIpc(ipc);
        Assert.False(File.Exists(journal));
        Assert.False(Directory.Exists(stage.FullName));
        Assert.Equal(bytes, File.ReadAllBytes(StoreFile));
        var live = Path.Combine(mod.FullName, key);
        Assert.Equal(!committed, Directory.Exists(live));
        if (!committed) Assert.Equal("original", File.ReadAllText(Path.Combine(live, "payload")));
    }

    [Fact]
    public async Task Schema_two_requires_review_and_migrates_once_before_use()
    {
        using (ReadSuccessfulResult(await Run("games"))) { }
        const string original = """
            {"identity":"irony-v2","schema":2,"items":[
              {"Type":"IEnumerable<IronyModManager.Models.ModCollection>","Name":"ModCollection","Value":[
               {"Game":"Future","Name":"2024-01-01T10:00:00Z","IsSelected":true,"Mods":["a","a"],
                "ModNames":[null,"Second","surplus"],"ModPaths":["old"],"ModIds":[null,{"SteamId":123}]},
               {"Game":"Future","Name":"Two Words","Mods":[],"ModNames":null,"ModPaths":null,"ModIds":null,"PatchModEnabled":false}]}]}
            """;
        File.WriteAllText(StoreFile, original);
        await using var ipc = StartIpc();
        var plan = await InspectOnboarding(ipc);
        Assert.Equal("upgrade", plan.GetProperty("kind").GetString());
        var token = plan.GetProperty("token").GetString();
        Assert.Equal(original, File.ReadAllText(StoreFile));
        async Task<JsonElement> Open(string upgradeToken)
        {
            await ipc.SendAsync(JsonSerializer.Serialize(new { jsonrpc = "2.0", id = 81, method = "session.initialize",
                @params = new { protocolVersion = new { major = 1, minor = 0 }, upgradeToken } }));
            return await ipc.ReceiveAsync();
        }
        AssertError(await Open(null), -32017, 81);
        Assert.Equal(original, File.ReadAllText(StoreFile));
        File.AppendAllText(StoreFile, " ");
        AssertError(await Open(token), -32017, 81);
        Assert.Equal(original + " ", File.ReadAllText(StoreFile));
        var refreshed = await InspectOnboarding(ipc);
        Assert.True((await Open(refreshed.GetProperty("token").GetString())).TryGetProperty("result", out _));
        await StopIpc(ipc);
        Assert.Equal(original + " ", File.ReadAllText(Assert.Single(Directory.GetFiles(Profile, "*.schema2.bak"))));
        var bytes = File.ReadAllBytes(StoreFile);
        using var upgraded = JsonDocument.Parse(bytes);
        Assert.Equal(4, upgraded.RootElement.GetProperty("schema").GetInt32());
        var rows = ItemsByName(upgraded.RootElement.GetProperty("items"))["ModCollection"];
        Assert.Equal("2024-01-01T10:00:00Z", rows[0].GetProperty("Name").GetString());
        Assert.Equal("IronyModManager_Two_Words", rows[1].GetProperty("PatchDirectoryName").GetString());
        Assert.NotEqual(rows[0].GetProperty("CollectionId").GetString(), rows[1].GetProperty("CollectionId").GetString());
        Assert.False(rows[0].TryGetProperty("Mods", out _));
        Assert.Equal(["a", "a"], Column(rows[0], 1, "Descriptor").Select(x => x.GetString()));
        Assert.Equal([null, "Second", "surplus"], Column(rows[0], 2, "Name").Select(x => x.GetString()));
        Assert.Equal(["old"], Column(rows[0], 4, "Path").Select(x => x.GetString()));
        var ids = Column(rows[0], 8, "Source").ToArray();
        Assert.Equal(JsonValueKind.Null, ids[0].ValueKind);
        Assert.Equal(123, ids[1].GetProperty("SteamId").GetInt64());
        await using var reopened = StartIpc();
        Assert.Equal("existing", (await InspectOnboarding(reopened)).GetProperty("kind").GetString());
        await InitializeIpc(reopened);
        await StopIpc(reopened);
        Assert.Equal(bytes, File.ReadAllBytes(StoreFile));
    }
}
