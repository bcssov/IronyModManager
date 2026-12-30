using System;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading.Tasks;
using Xunit;

namespace IronyModManager.Headless.Tests;

public sealed class OwnershipProcessTests : EngineProcess
{
    [Fact]
    public async Task Offline_review_expires_when_losing_candidate_changes_and_refuses_v2_before_arbitration()
    {
        var source = NewDirectory("legacy");
        var data = NewDirectory("data");
        var file = Path.Combine(source, "Database_1.28.json");
        WriteExecutionFixture(file, "Primary", "2026-03-01T00:00:00Z", data);
        WriteExecutionFixture(file + ".tmp", "Old", "2026-01-01T00:00:00Z", data);
        var original = HashFile(file);
        await using var ipc = StartIpc(legacyRoot: source);
        var plan = await InspectOnboarding(ipc);
        Assert.Equal("legacy", plan.GetProperty("kind").GetString());
        WriteExecutionFixture(file + ".tmp", "Different", "2026-01-01T00:00:00Z", data);
        Assert.Equal("SourceChanged", await CompleteOnboarding(ipc, plan, "migrate", plan.GetProperty("token").GetString(), "en", "dark"));
        File.WriteAllText(file + ".tmp", """{"identity":"irony-v2","schema":999,"identity":"v1"} trailing""");
        var refused = await InspectOnboarding(ipc);
        Assert.Equal("unavailableLegacy", refused.GetProperty("kind").GetString());
        Assert.False(Directory.Exists(Profile));
        Assert.Equal(original, HashFile(file));
        await StopIpc(ipc);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Offline_migration_claims_only_present_patches_and_preserves_receipt(bool physical)
    {
        var source = NewDirectory("legacy");
        var data = NewDirectory("data");
        var mod = Directory.CreateDirectory(Path.Combine(data, "mod")).FullName;
        const string leaf = "IronyModManager_Frontier";
        var patch = Path.Combine(mod, leaf);
        var control = Path.Combine(mod, ".irony-ownership-v1");
        var slot = Path.Combine(control, leaf, "owner.json");
        var marker = Path.Combine(patch, ".irony-patch.json");
        if (physical) Directory.CreateDirectory(patch);
        var file = Path.Combine(source, "Database_1.28.json");
        WriteExecutionFixture(file, "Frontier", "2026-01-01T00:00:00Z", data);
        var before = HashFile(file);
        await using var ipc = StartIpc(legacyRoot: source);
        var review = await InspectOnboarding(ipc);
        Assert.Equal("legacy", review.GetProperty("kind").GetString());
        Assert.Equal(physical ? 1 : 0, review.GetProperty("patches").GetInt32());
        Assert.False(File.Exists(marker));
        Assert.False(Directory.Exists(control));
        Assert.Equal("Completed", await CompleteOnboarding(ipc, review, "migrate", review.GetProperty("token").GetString(), "hr", "light"));
        Assert.Equal(before, HashFile(file));
        Assert.Equal(physical, File.Exists(marker));
        Assert.Equal(physical, File.Exists(slot));
        Assert.False(File.Exists(Path.Combine(control, "pending.json")));
        Assert.False(File.Exists(Path.Combine(root, ".irony-v2-migration.pending.json")));
        using var published = JsonDocument.Parse(File.ReadAllBytes(StoreFile));
        var receipt = published.RootElement.GetProperty("migrationReceipt");
        Assert.Equal(review.GetProperty("token").GetString(), receipt.GetProperty("planDigest").GetString());
        Assert.Equal("v1", receipt.GetProperty("sourceKind").GetString());
        var row = ItemsByName(published.RootElement.GetProperty("items"))["ModCollection"][0];
        Assert.False(row.GetProperty("PatchModEnabled").GetBoolean());
        if (physical)
        {
            using var sidecar = JsonDocument.Parse(File.ReadAllBytes(slot));
            Assert.Equal(row.GetProperty("OwnershipId").GetGuid(), sidecar.RootElement.GetProperty("ownershipId").GetGuid());
            Assert.Equal(receipt.GetProperty("transactionId").GetGuid(), sidecar.RootElement.GetProperty("transactionId").GetGuid());
            Assert.Equal("committed", sidecar.RootElement.GetProperty("state").GetString());
            Assert.Single(Directory.GetFiles(patch));
        }
        await InitializeIpc(ipc);
        await ipc.SendAsync(CreateLocaleRequest(605, "de", review.GetProperty("catalogRevision").GetString()));
        Assert.True((await ipc.ReceiveAsync()).TryGetProperty("result", out _));
        await StopIpc(ipc);
        using var saved = JsonDocument.Parse(File.ReadAllBytes(StoreFile));
        Assert.Equal(receipt.GetRawText(), saved.RootElement.GetProperty("migrationReceipt").GetRawText());
        if (!physical) Directory.CreateDirectory(patch);
        await using var restart = StartIpc(legacyRoot: source);
        Assert.Equal("existing", (await InspectOnboarding(restart)).GetProperty("kind").GetString());
        await InitializeIpc(restart);
        Assert.Equal(physical, File.Exists(marker));

        // The patch that came with the v1 profile is switched on and deleted like any other.
        // A folder that Irony never proved to be the patch of this collection stays.
        if (!physical) File.WriteAllText(Path.Combine(patch, "keep.txt"), "mine");
        else File.WriteAllText(Path.Combine(patch, "state.irony"), "v1");
        async Task<JsonElement> Call(string method, object parameters)
        {
            await restart.SendAsync(JsonSerializer.Serialize(new { jsonrpc = "2.0", id = 701, method, @params = parameters }));
            var reply = await restart.ReceiveAsync();
            // The installed mods are still being compared.
            for (var i = 0; i < 100 && reply.TryGetProperty("error", out var error) && error.GetProperty("code").GetInt32() == -32018; i++)
            {
                await Task.Delay(50);
                await restart.SendAsync(JsonSerializer.Serialize(new { jsonrpc = "2.0", id = 701, method, @params = parameters }));
                reply = await restart.ReceiveAsync();
            }
            Assert.True(reply.TryGetProperty("result", out var result), reply.GetRawText());
            return result.Clone();
        }
        var gameId = (await Call("games.list", new { })).EnumerateArray().Single(g => g.GetProperty("name").GetString() == "Stellaris").GetProperty("id").GetString();
        var context = (await Call("game.context", new { })).GetProperty("context");
        if (context.GetProperty("activeGameId").GetString() != gameId)
        {
            await Call("game.select", new { stamp = context.GetProperty("stamp"), gameId });
            context = (await Call("game.context", new { })).GetProperty("context");
        }
        await Call("workspace.inspect", new { gameId, refresh = true });
        async Task<JsonElement> Page() => await Call("collections.page", new { workspaceId = context.GetProperty("workspaceId"), stamp = context.GetProperty("stamp"),
            gameId, scan = 0, revision = (string)null, collectionId = (string)null, catalogOffset = 0, search = "", sort = "order",
            descending = false, offset = 0, limit = 80, installedIds = Array.Empty<string>() });
        async Task<string> Edit(string operation)
        {
            var page = await Page();
            var id = page.GetProperty("active").GetProperty("id");
            return (await Call("collections.edit", new { attempt = Guid.NewGuid(), workspaceId = context.GetProperty("workspaceId"), stamp = context.GetProperty("stamp"),
                gameId, revision = page.GetProperty("revision"), activeId = id, collectionId = id, operation, name = (string)null }))
                .GetProperty("status").GetString();
        }
        Assert.True((await Page()).GetProperty("patch").GetBoolean());
        Assert.Equal("changed", await Edit("patchOn"));
        Assert.True((await Page()).GetProperty("active").GetProperty("patchEnabled").GetBoolean());
        Assert.Equal(physical ? "changed" : "mismatch", await Edit("patchDelete"));
        Assert.Equal(!physical, Directory.Exists(patch));
        Assert.Equal(!physical, (await Page()).TryGetProperty("patch", out _));
        await StopIpc(restart);
        Assert.Equal(before, HashFile(file));
    }

    [Fact]
    public async Task Schema_three_enrollment_preserves_ids_and_blocks_pending_collection_work()
    {
        using (ReadSuccessfulResult(await Run("games"))) { }
        var original = JsonNode.Parse(File.ReadAllText(StoreFile));
        original["schema"] = 3;
        original.AsObject().Remove("migrationReceipt");
        var id = new string('A', 64);
        original["items"] = JsonSerializer.SerializeToNode(new[] { new
        {
            Type = "IEnumerable<IronyModManager.Models.ModCollection>", Name = "ModCollection",
            Value = new[] { new { Name = "Renamed", Game = "Future", CollectionId = id,
                PatchDirectoryName = "IronyModManager_Original", Members = Array.Empty<object>() } }
        } });
        File.WriteAllText(StoreFile, original.ToJsonString());
        var old = HashFile(StoreFile);
        var journal = Path.Combine(Profile, "collection-work.json");
        File.WriteAllText(journal, "pending");
        await using var ipc = StartIpc();
        Assert.Equal("blocked", (await InspectOnboarding(ipc)).GetProperty("kind").GetString());
        Assert.Equal("pending", File.ReadAllText(journal));
        Assert.Equal(old, HashFile(StoreFile));
        File.Delete(journal);
        var review = await InspectOnboarding(ipc);
        Assert.Equal("upgrade", review.GetProperty("kind").GetString());
        Assert.Equal(old, HashFile(StoreFile));
        await ipc.SendAsync(JsonSerializer.Serialize(new { jsonrpc = "2.0", id = 23, method = "session.initialize",
            @params = new { protocolVersion = new { major = 1, minor = 0 }, upgradeToken = review.GetProperty("token").GetString() } }));
        Assert.True((await ipc.ReceiveAsync()).TryGetProperty("result", out _));
        await StopIpc(ipc);
        Assert.Equal(old, HashFile(Directory.GetFiles(Profile, "*.schema3.bak").Single()));
        using var published = JsonDocument.Parse(File.ReadAllBytes(StoreFile));
        Assert.Equal("schema3", published.RootElement.GetProperty("migrationReceipt").GetProperty("sourceKind").GetString());
        var row = ItemsByName(published.RootElement.GetProperty("items"))["ModCollection"][0];
        Assert.Equal(id, row.GetProperty("CollectionId").GetString());
        Assert.Equal("IronyModManager_Original", row.GetProperty("PatchDirectoryName").GetString());
    }
}
