using System.IO;
using System.Text;
using System.Text.Json;
using System.Threading.Tasks;
using Xunit;

namespace IronyModManager.Headless.Tests;

public sealed partial class EngineProcessTests
{
    [Theory]
    [InlineData("light")]
    [InlineData("dark")]
    [InlineData("system")]
    public async Task Publishes_fresh_profile_with_validated_choices_and_reopens_it(string appearance)
    {
        await using (var ipc = StartIpc())
        {
            var plan = await InspectOnboarding(ipc);
            Assert.Equal("fresh", plan.GetProperty("kind").GetString());
            Assert.False(Directory.Exists(Profile));
            Assert.Equal("CatalogMismatch", await CompleteOnboarding(ipc, plan, "fresh", null, "fr", appearance, "old"));
            Assert.Equal("InvalidPreferences", await CompleteOnboarding(ipc, plan, "fresh", null, "ja", appearance));
            Assert.False(Directory.Exists(Profile));
            Assert.Equal("Completed", await CompleteOnboarding(ipc, plan, "fresh", null, "fr", appearance));
            Assert.Equal("existing", (await InspectOnboarding(ipc)).GetProperty("kind").GetString());
            Assert.True(File.Exists(Path.Combine(Profile, "onboarding.json")));
            Assert.False(File.Exists(Path.Combine(Profile, "legacy-migration.json")));
            await StopIpc(ipc);
        }
        await using var reopened = StartIpc();
        await InitializeIpc(reopened);
        Assert.Equal("fr", (await ReadIpcLocale(reopened)).GetProperty("locale").GetString());
        await reopened.SendAsync("""{"jsonrpc":"2.0","id":43,"method":"preferences.appearance.get"}""");
        Assert.Equal(appearance, (await reopened.ReceiveAsync()).GetProperty("result").GetProperty("appearance").GetString());
        await StopIpc(reopened);
    }

    [Fact]
    public async Task Revalidates_legacy_snapshot_and_atomically_saves_overrides_before_publication()
    {
        var legacy = Directory.CreateDirectory(Path.Combine(root, "legacy")).FullName;
        var file = Path.Combine(legacy, "Database_1.28.json");
        WriteExecutionFixture(file, "Before", "2026-01-01T00:00:00Z", theme: "MaterialDark", locale: "de-DE");
        await using var ipc = StartIpc(legacyRoot: legacy);
        var plan = await InspectOnboarding(ipc);
        Assert.Equal("legacy", plan.GetProperty("kind").GetString());
        Assert.Equal(1, plan.GetProperty("collections").GetInt32());
        Assert.Equal("de", plan.GetProperty("preferences").GetProperty("locale").GetString());
        Assert.Equal("dark", plan.GetProperty("preferences").GetProperty("appearance").GetString());
        WriteExecutionFixture(file, "After", "2026-01-02T00:00:00Z", theme: "MaterialDark", locale: "de-DE");
        var sourceHash = HashFile(file);
        Assert.Equal("SourceChanged", await CompleteOnboarding(ipc, plan, "migrate", plan.GetProperty("token").GetString(), "hr", "light"));
        Assert.False(Directory.Exists(Profile));
        var refreshed = await InspectOnboarding(ipc);
        Assert.Equal("Completed", await CompleteOnboarding(ipc, refreshed, "migrate", refreshed.GetProperty("token").GetString(), "hr", "light"));
        Assert.Equal(sourceHash, HashFile(file));
        Assert.True(File.Exists(Path.Combine(Profile, "legacy-migration.json")));
        Assert.True(File.Exists(Path.Combine(Profile, "onboarding.json")));
        Assert.Equal("DestinationExists", await CompleteOnboarding(ipc, refreshed, "migrate", refreshed.GetProperty("token").GetString(), "de", "dark"));
        await InitializeIpc(ipc);
        Assert.Equal("hr", (await ReadIpcLocale(ipc)).GetProperty("locale").GetString());
        await StopIpc(ipc);
    }

    [Fact]
    public async Task Closing_preview_leaves_destination_unopened_and_existing_profile_bypasses_setup()
    {
        await using (var preview = StartIpc())
        {
            Assert.Equal("fresh", (await InspectOnboarding(preview)).GetProperty("kind").GetString());
            await StopIpc(preview);
        }
        Assert.False(Directory.Exists(Profile));
        using var created = ReadSuccessfulResult(await Run("games"));
        await using var ipc = StartIpc();
        Assert.Equal("existing", (await InspectOnboarding(ipc)).GetProperty("kind").GetString());
        Assert.False(File.Exists(Path.Combine(Profile, "onboarding.json")));
        await StopIpc(ipc);
    }

    [Fact]
    public async Task Starting_fresh_never_publishes_inside_the_legacy_source()
    {
        var file = Path.Combine(root, "Database_1.28.json");
        WriteExecutionFixture(file, "Original", "2026-01-01T00:00:00Z");
        var sourceHash = HashFile(file);
        await using var ipc = StartIpc(legacyRoot: root);
        var plan = await InspectOnboarding(ipc);
        Assert.Equal("legacy", plan.GetProperty("kind").GetString());
        Assert.Equal("UnsafeDestination", await CompleteOnboarding(ipc, plan, "fresh", null, "en", "system"));
        Assert.False(Directory.Exists(Profile));
        Assert.Equal(sourceHash, HashFile(file));
        await StopIpc(ipc);
    }

    [Fact]
    public async Task Preinitialization_logging_is_outside_legacy_and_v2_profiles()
    {
        var legacy = Directory.CreateDirectory(Path.Combine(root, "legacy-logging")).FullName;
        var file = Path.Combine(legacy, "Database_1.28.json");
        WriteExecutionFixture(file, "Original", "2026-01-01T00:00:00Z");
        var originalHash = HashFile(file);
        var gameData = Directory.CreateDirectory(Path.Combine(root, "logging-game")).FullName;
        await using var ipc = StartIpc(gameData, profileParent: legacy, legacyRoot: legacy);
        var plan = await InspectOnboarding(ipc);
        Assert.Equal("legacy", plan.GetProperty("kind").GetString());
        Assert.Equal("UnsafeDestination", await CompleteOnboarding(ipc, plan, "fresh", null, "en", "system"));

        await ipc.SendBytesAsync(Encoding.ASCII.GetBytes(new string('x', 1024)));
        AssertError(await ipc.ReceiveAsync(), -32001, null);
        Assert.Equal(1, await ipc.WaitForExitAsync());
        await ipc.AssertOutputClosedAsync();
        Assert.Contains("IPC framing error", ReadLog("Error"));
        Assert.Equal(file, Assert.Single(Directory.GetFileSystemEntries(legacy)));
        Assert.Equal(originalHash, HashFile(file));
        Assert.False(Directory.Exists(Profile));
        Assert.Empty(Directory.GetFileSystemEntries(gameData));
    }

    private async Task<JsonElement> InspectOnboarding(IpcChild ipc)
    {
        await ipc.SendAsync("""{"jsonrpc":"2.0","id":44,"method":"onboarding.inspect"}""");
        return (await ipc.ReceiveAsync()).GetProperty("result");
    }

    private async Task<string> CompleteOnboarding(IpcChild ipc, JsonElement plan, string mode, string token,
        string locale, string appearance, string revision = null)
    {
        await ipc.SendAsync(OnboardingRequest(plan, mode, token, locale, appearance, revision));
        var response = await ipc.ReceiveAsync();
        Assert.True(response.TryGetProperty("result", out var result), response.GetRawText());
        return result.GetProperty("code").GetString();
    }

    private string OnboardingRequest(JsonElement plan, string mode, string token, string locale, string appearance,
        string revision = null, int id = 45) =>
        JsonSerializer.Serialize(new
        {
            jsonrpc = "2.0", id, method = "onboarding.complete",
            @params = new { mode, token, catalogRevision = revision ?? plan.GetProperty("catalogRevision").GetString(), locale, appearance }
        });
}
