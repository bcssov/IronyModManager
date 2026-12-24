using System.IO;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading.Tasks;
using Xunit;

namespace IronyModManager.Headless.Tests;

public sealed class DestinationProcessTests : EngineProcess
{
    [Theory]
    [InlineData("empty", "occupied")]
    [InlineData("unrelated", "occupied")]
    [InlineData("marker", "occupied")]
    [InlineData("invalid", "unreadable")]
    [InlineData("null-list", "unreadable")]
    public async Task Destination_collision_never_bootstraps_an_unusable_directory(string fixture, string state)
    {
        await using var ipc = StartIpc();
        var plan = await InspectOnboarding(ipc);
        Assert.Equal("absent", plan.GetProperty("destination").GetString());
        Assert.False(Directory.Exists(Profile));
        Directory.CreateDirectory(Profile);
        switch (fixture)
        {
            case "unrelated":
                File.WriteAllText(Path.Combine(Profile, "private.txt"), "keep");
                break;
            case "marker":
                File.WriteAllText(Path.Combine(Profile, "onboarding.json"), """{"format":1,"mode":"fresh"}""");
                break;
            case "invalid":
                File.WriteAllText(Path.Combine(Profile, "irony-v2-Database.json"), "broken");
                break;
            case "null-list":
                Directory.Delete(Profile);
                await PublishCompetitor();
                var store = JsonNode.Parse(File.ReadAllText(StoreFile));
                store["items"].AsArray().Single(row => (string)row["Name"] == "GameSettings")["Value"] = null;
                File.WriteAllText(StoreFile, store.ToJsonString());
                break;
        }

        var before = Directory.GetFiles(Profile).ToDictionary(path => path, HashFile);
        Assert.Equal("DestinationExists", await CompleteOnboarding(ipc, plan, "fresh", null, "hr", "dark"));
        var blocked = await InspectOnboarding(ipc);
        Assert.Equal("blocked", blocked.GetProperty("kind").GetString());
        Assert.Equal(state, blocked.GetProperty("destination").GetString());
        await AssertDestinationError(ipc, state);
        await StopIpc(ipc);

        await using var restart = StartIpc();
        await AssertDestinationError(restart, state);
        Assert.Equal(state, (await InspectOnboarding(restart)).GetProperty("destination").GetString());
        Assert.Equal(before, Directory.GetFiles(Profile).ToDictionary(path => path, HashFile));
        Directory.Move(Profile, Path.Combine(root, "preserved"));
        var eligible = await InspectOnboarding(restart);
        Assert.Equal("fresh", eligible.GetProperty("kind").GetString());
        Assert.Equal("Completed", await CompleteOnboarding(restart, eligible, "fresh", null, "hr", "dark"));
        await AssertIdentitySession(restart);
    }

    [Fact]
    public async Task Destination_conflict_respects_lock_and_competitor_preferences()
    {
        await using var ipc = StartIpc();
        var initial = await InspectOnboarding(ipc);
        await PublishCompetitor();
        var original = HashFile(StoreFile);
        var marker = HashFile(Path.Combine(Profile, "onboarding.json"));
        using (File.Open(Path.Combine(Profile, "profile.lock"), FileMode.Open, FileAccess.ReadWrite, FileShare.None))
        {
            Assert.Equal("DestinationExists", await CompleteOnboarding(ipc, initial, "fresh", null, "hr", "dark"));
            var locked = await InspectOnboarding(ipc);
            Assert.Equal("locked", locked.GetProperty("destination").GetString());
            await AssertDestinationError(ipc, "locked");
        }

        var available = await InspectOnboarding(ipc);
        Assert.Equal("valid", available.GetProperty("destination").GetString());
        Assert.Equal("existing", available.GetProperty("kind").GetString());
        await InitializeIpc(ipc);
        Assert.Equal("de", (await ReadIpcLocale(ipc)).GetProperty("locale").GetString());
        await ipc.SendAsync("""{"jsonrpc":"2.0","id":43,"method":"preferences.appearance.get"}""");
        Assert.Equal("light", (await ipc.ReceiveAsync()).GetProperty("result").GetProperty("appearance").GetString());
        await StopIpc(ipc);
        Assert.Equal(original, HashFile(StoreFile));
        Assert.Equal(marker, HashFile(Path.Combine(Profile, "onboarding.json")));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Destination_handoff_refuses_replacement_after_publication_or_markerless_inspection(bool publish)
    {
        await using var ipc = StartIpc();
        if (publish)
        {
            var plan = await InspectOnboarding(ipc);
            Assert.Equal("Completed", await CompleteOnboarding(ipc, plan, "fresh", null, "hr", "dark"));
        }
        else
        {
            await PublishCompetitor();
            File.Delete(Path.Combine(Profile, "onboarding.json"));
            File.Delete(Path.Combine(Profile, "profile.lock"));
            Assert.Equal("valid", (await InspectOnboarding(ipc)).GetProperty("destination").GetString());
            Assert.Equal(StoreFile, Assert.Single(Directory.GetFiles(Profile)));
        }

        var path = StoreFile;
        File.AppendAllText(path, " ");
        var replaced = HashFile(path);
        await AssertDestinationError(ipc, "changed");
        Assert.Equal(replaced, HashFile(path));
        Assert.Equal("valid", (await InspectOnboarding(ipc)).GetProperty("destination").GetString());
        await InitializeIpc(ipc);
        Assert.Equal(publish ? "hr" : "de", (await ReadIpcLocale(ipc)).GetProperty("locale").GetString());
        await StopIpc(ipc);
    }

    private async Task PublishCompetitor()
    {
        await using var other = StartIpc();
        var plan = await InspectOnboarding(other);
        Assert.Equal("Completed", await CompleteOnboarding(other, plan, "fresh", null, "de", "light"));
        await StopIpc(other);
    }

    private async Task AssertDestinationError(IpcChild ipc, string state)
    {
        await ipc.SendAsync("""{"jsonrpc":"2.0","id":51,"method":"session.initialize","params":{"protocolVersion":{"major":1,"minor":0}}}""");
        var response = await ipc.ReceiveAsync();
        AssertError(response, -32017, 51);
        Assert.Equal(state, response.GetProperty("error").GetProperty("data").GetProperty("state").GetString());
        Assert.DoesNotContain(root, response.ToString());
    }
}
