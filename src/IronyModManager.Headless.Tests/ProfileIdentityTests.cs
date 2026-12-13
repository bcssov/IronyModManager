using System;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading.Tasks;
using Xunit;

namespace IronyModManager.Headless.Tests;

public sealed partial class EngineProcessTests
{
    [Theory]
    [InlineData("GameSettings", "Type", "missing")]
    [InlineData("GameSettings", "Type", null)]
    [InlineData("GameSettings", "Type", "")]
    [InlineData("GameSettings", "Type", " \t ")]
    [InlineData("ModAliases", "Game", null)]
    [InlineData("ModAliases", "DescriptorFile", " ")]
    [InlineData("ModCollection", "Game", "missing")]
    [InlineData("ModCollection", "Name", "")]
    [InlineData("ModCollection", "Mods", null)]
    public async Task Invalid_identity_blocks_the_entire_selected_snapshot(string entry, string field, string value)
    {
        var source = NewDirectory("legacy");
        var parent = NewDirectory("target");
        var file = Path.Combine(source, "Database_1.28.json");
        var game = NewDirectory("game");
        File.WriteAllText(Path.Combine(game, "launcher-v2.sqlite"), "preserve");
        WriteExecutionFixture(file, "Original", "2026-01-01T00:00:00Z", game);
        var token = await MigrationToken(source, "1.28");
        WriteExecutionFixture(file + ".tmp", "Newer", "2026-02-01T00:00:00Z", game);
        var items = JsonNode.Parse(File.ReadAllText(file + ".tmp"));
        var rows = IdentityRows(items, entry);
        var invalid = rows[0].DeepClone();
        if (value == "missing")
            invalid.AsObject().Remove(field);
        else if (field == "Mods")
            invalid[field][1] = null;
        else
            invalid[field] = value;
        rows.Add(invalid);
        File.WriteAllText(file + ".tmp", items.ToJsonString());
        var before = SnapshotTree();

        var run = await RunCommand(HostDirectory, ["migration-preview", source]);
        Assert.Equal(1, run.ExitCode);
        using var preview = JsonDocument.Parse(run.Output);
        var result = preview.RootElement;
        Assert.Equal("unreadable", result.GetProperty("status").GetString());
        Assert.Equal(JsonValueKind.Null, result.GetProperty("profile").ValueKind);
        Assert.Equal(JsonValueKind.Null, result.GetProperty("snapshotToken").ValueKind);
        AssertProblem(result.GetProperty("invalidIdentity"), entry + "." + field, 2);
        using var rejection = ReadMigrationResult(await Migrate(source, parent, "1.28", token), "InvalidIdentity");
        Assert.Empty(Directory.GetFileSystemEntries(parent));
        Assert.Equal(before, SnapshotTree());
    }

    [Fact]
    public async Task Identity_rejection_survives_restart_then_corrected_source_migrates_without_filtering_unknown_games()
    {
        var source = NewDirectory("legacy");
        var file = Path.Combine(source, "Database_1.28.json");
        WriteExecutionFixture(file, "Keep", "2026-01-01T00:00:00Z");
        var old = await MigrationToken(source, "1.28");
        var items = JsonNode.Parse(File.ReadAllText(file));
        var games = IdentityRows(items, "GameSettings");
        games[0].AsObject().Remove("Type");
        File.WriteAllText(file, items.ToJsonString());
        var hash = HashFile(file);
        for (var attempt = 0; attempt < 2; attempt++)
        {
            await using var ipc = StartIpc(legacyRoot: source);
            var plan = await InspectOnboarding(ipc);
            Assert.Equal("unavailableLegacy", plan.GetProperty("kind").GetString());
            AssertProblem(plan.GetProperty("invalidIdentity"), "GameSettings.Type", 1);
            Assert.Equal(JsonValueKind.Null, plan.GetProperty("token").ValueKind);
            Assert.Equal("InvalidIdentity", await CompleteOnboarding(ipc, plan, "migrate", old, "hr", "light"));
            Assert.False(Directory.Exists(Profile));
            Assert.Equal(hash, HashFile(file));
            await StopIpc(ipc);
        }

        games[0]["Type"] = "Stellaris";
        games.Add(new JsonObject { ["Type"] = "Future Game" });
        File.WriteAllText(file, items.ToJsonString());
        hash = HashFile(file);
        await using var corrected = StartIpc(legacyRoot: source);
        var review = await InspectOnboarding(corrected);
        Assert.Equal("SourceChanged", await CompleteOnboarding(corrected, review, "migrate", old, "hr", "light"));
        Assert.False(Directory.Exists(Profile));
        Assert.Equal("Completed", await CompleteOnboarding(corrected, review, "migrate", review.GetProperty("token").GetString(), "hr", "light"));
        await AssertIdentitySession(corrected);
        await using var restarted = StartIpc(legacyRoot: source);
        await AssertIdentitySession(restarted);
        Assert.Equal(hash, HashFile(file));
        using var store = ReadPublishedStore(Profile);
        var saved = ItemsByName(store.RootElement.GetProperty("items"));
        Assert.Equal(new[] { "Stellaris", "Future Game" }, saved["GameSettings"].EnumerateArray().Select(g => g.GetProperty("Type").GetString()));
        Assert.Equal(new[] { "mod/unavailable.mod", "mod/second.mod" }, Column(saved["ModCollection"][0], 1, "Descriptor").Select(e => e.GetString()));
        Assert.Equal("Example alias", saved["ModAliases"][0].GetProperty("NameOverride").GetString());
        Assert.False(saved["ModCollection"][0].GetProperty("PatchModEnabled").GetBoolean());
    }

    [Fact]
    public async Task Published_identity_failure_releases_lock_and_allows_separate_recovery_without_replacing_data()
    {
        var source = NewDirectory("backup");
        var file = Path.Combine(source, "Database_1.28.json");
        WriteExecutionFixture(file, "Keep", "2026-01-01T00:00:00Z");
        var hash = HashFile(file);
        await using var first = StartIpc(legacyRoot: source);
        var review = await InspectOnboarding(first);
        Assert.Equal("Completed", await CompleteOnboarding(first, review, "migrate", review.GetProperty("token").GetString(), "de", "dark"));
        await StopIpc(first);

        var store = JsonNode.Parse(File.ReadAllText(StoreFile));
        IdentityRows(store["items"], "GameSettings")[0].AsObject().Remove("Type");
        File.WriteAllText(StoreFile, store.ToJsonString());
        var original = Directory.GetFiles(Profile).ToDictionary(path => path, HashFile);
        for (var attempt = 0; attempt < 2; attempt++)
        {
            await using var ipc = StartIpc(legacyRoot: source);
            var blocked = await InspectOnboarding(ipc);
            Assert.Equal("blocked", blocked.GetProperty("kind").GetString());
            Assert.Equal("invalidIdentity", blocked.GetProperty("destination").GetString());
            AssertProblem(blocked.GetProperty("invalidIdentity"), "GameSettings.Type", 1);
            await ipc.SendAsync("""{"jsonrpc":"2.0","id":51,"method":"session.initialize","params":{"protocolVersion":{"major":1,"minor":0}}}""");
            var error = await ipc.ReceiveAsync();
            AssertError(error, -32016, 51);
            AssertProblem(error.GetProperty("error").GetProperty("data"), "GameSettings.Type", 1);
            Assert.DoesNotContain(root, error.ToString());
            await ipc.SendAsync("""{"jsonrpc":"2.0","id":52,"method":"games.list"}""");
            AssertError(await ipc.ReceiveAsync(), -32011, 52);
            using (File.Open(Path.Combine(Profile, "profile.lock"), FileMode.Open, FileAccess.ReadWrite, FileShare.None)) { }
            await StopIpc(ipc);
        }

        var recovery = NewDirectory("separate");
        await using var retry = StartIpc(profileParent: recovery, legacyRoot: source);
        var plan = await InspectOnboarding(retry);
        Assert.Equal("Completed", await CompleteOnboarding(retry, plan, "migrate", plan.GetProperty("token").GetString(), "hr", "light"));
        await AssertIdentitySession(retry);
        await using var reopened = StartIpc(profileParent: recovery, legacyRoot: source);
        await AssertIdentitySession(reopened);
        Assert.Equal(hash, HashFile(file));
        Assert.Equal(original, Directory.GetFiles(Profile).ToDictionary(path => path, HashFile));
    }

    private JsonArray IdentityRows(JsonNode items, string entry) =>
        items.AsArray().Single(item => (string)item["Name"] == entry)["Value"].AsArray();

    private void AssertProblem(JsonElement problem, string field, int row)
    {
        Assert.Equal(field, problem.GetProperty("field").GetString());
        Assert.Equal(row, problem.GetProperty("row").GetInt32());
    }

    private async Task AssertIdentitySession(IpcChild ipc)
    {
        await InitializeIpc(ipc);
        Assert.Equal("hr", (await ReadIpcLocale(ipc)).GetProperty("locale").GetString());
        await ipc.SendAsync("""{"jsonrpc":"2.0","id":53,"method":"games.list"}""");
        var games = (await ipc.ReceiveAsync()).GetProperty("result");
        Assert.Contains(games.EnumerateArray(), game => string.Equals(game.GetProperty("id").GetString(), "stellaris", StringComparison.OrdinalIgnoreCase));
        await StopIpc(ipc);
    }
}
