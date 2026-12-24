using System;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using IronyModManager.Headless.Ipc;
using Xunit;

namespace IronyModManager.Headless.Tests;

public sealed class DurableCommandProcessTests : EngineProcess
{
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void Last_checkpoint_orders_cancellation_and_commit(bool cancelFirst)
    {
        using var work = new PendingRequest(new("onboarding.complete", null, "n:45", default));
        var token = work.Token;
        if (cancelFirst)
        {
            work.Cancel();
            Assert.Throws<OperationCanceledException>(work.BeginCommit);
        }
        else
        {
            work.BeginCommit();
            work.Cancel();
        }
        work.Cancel();
        Assert.Equal(cancelFirst, token.IsCancellationRequested);
        work.Dispose();
        work.Cancel(); // Intake can still hold a reference after removal.
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Ipc_staging_cancellation_abandons_temporary_work_and_queued_mutations(bool eof)
    {
        await using var ipc = StartIpc();
        var plan = await InspectOnboarding(ipc);
        await ipc.SendAsync(OnboardingRequest(plan, "fresh", null, "hr", "dark"));
        await WaitUntil(() => Directory.GetDirectories(root, ".irony-v2-migration-*").Length > 0);

        var revision = plan.GetProperty("catalogRevision").GetString();
        var queued = Enumerable.Range(100, 14).Select(id => CreateLocaleRequest(id, "de", revision))
            .Append(OnboardingRequest(plan, "fresh", null, "de", "light", id: 114));
        await ipc.SendAsync([.. queued, CreateLocaleRequest(115, "de", revision)]);
        AssertError(await ipc.ReceiveAsync(), -32003, 115);
        if (eof)
        {
            ipc.CloseInput();
            Assert.Equal(0, await ipc.WaitForExitAsync());
            await ipc.AssertOutputClosedAsync();
        }
        else
        {
            await ipc.SendAsync([.. Enumerable.Range(100, 15).Select(CancelRequest), CancelRequest(45), CancelRequest(45)]);
            AssertError(await ipc.ReceiveAsync(), -32800, 45);
            for (var id = 100; id < 115; id++)
                AssertError(await ipc.ReceiveAsync(), -32800, id);
        }
        Assert.False(Directory.Exists(Profile));
        Assert.Empty(Directory.GetDirectories(root, ".irony-v2-migration-*"));
        if (!eof)
        {
            Assert.Equal("Completed", await CompleteOnboarding(ipc, plan, "fresh", null, "hr", "dark"));
            await InitializeIpc(ipc);
            Assert.Equal("hr", (await ReadIpcLocale(ipc)).GetProperty("locale").GetString());
            await StopIpc(ipc);
        }
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public async Task Ipc_publication_survives_late_cancellation_or_unconsumed_reply(bool import, bool disconnect)
    {
        var legacy = NewDirectory("legacy");
        var source = Path.Combine(legacy, "Database_1.28.json");
        if (import)
            WriteExecutionFixture(source, "Before", "2026-01-01T00:00:00Z");
        var original = import ? HashFile(source) : null;
        await using (var ipc = StartIpc(legacyRoot: legacy))
        {
            var plan = await InspectOnboarding(ipc);
            var token = import ? plan.GetProperty("token").GetString() : null;
            var request = OnboardingRequest(plan, import ? "migrate" : "fresh", token, "hr", "dark");
            if (import)
            {
                await ipc.SendAsync(request);
                await WaitUntil(() => Directory.GetDirectories(root, ".irony-v2-migration-*").Length > 0);
                await ipc.SendAsync(CancelRequest(45));
                AssertError(await ipc.ReceiveAsync(), -32800, 45);
                Assert.False(Directory.Exists(Profile));
                Assert.Empty(Directory.GetDirectories(root, ".irony-v2-migration-*"));
            }
            await ipc.SendAsync(request);
            await WaitUntil(() => Directory.Exists(Profile));
            if (disconnect)
            {
                ipc.CloseInput();
                Assert.Equal(0, await ipc.WaitForExitAsync());
            }
            else
            {
                await ipc.SendAsync(CancelRequest(45), CancelRequest(45));
                var response = await ipc.ReceiveAsync();
                Assert.Equal(45, response.GetProperty("id").GetInt32());
                Assert.Equal("Completed", response.GetProperty("result").GetProperty("code").GetString());
                await InitializeIpc(ipc);
                Assert.Equal("hr", (await ReadIpcLocale(ipc)).GetProperty("locale").GetString());
                await StopIpc(ipc);
            }
        }
        Assert.Empty(Directory.GetDirectories(root, ".irony-v2-migration-*"));
        Assert.Equal(import, File.Exists(Path.Combine(Profile, "legacy-migration.json")));
        using var marker = JsonDocument.Parse(File.ReadAllText(Path.Combine(Profile, "onboarding.json")));
        Assert.Equal(import ? "migrated" : "fresh", marker.RootElement.GetProperty("mode").GetString());
        if (import)
            Assert.Equal(original, HashFile(source));

        await using var reopened = StartIpc();
        Assert.Equal("valid", (await InspectOnboarding(reopened)).GetProperty("destination").GetString());
        await InitializeIpc(reopened);
        Assert.Equal("hr", (await ReadIpcLocale(reopened)).GetProperty("locale").GetString());
        await reopened.SendAsync("""{"jsonrpc":"2.0","id":43,"method":"preferences.appearance.get"}""");
        Assert.Equal("dark", (await reopened.ReceiveAsync()).GetProperty("result").GetProperty("appearance").GetString());
        await StopIpc(reopened);
    }

    [Fact]
    public async Task Ipc_locale_commit_survives_late_cancellation_and_EOF()
    {
        await using (var ipc = StartIpc())
        {
            await InitializeIpc(ipc);
            var revision = (await ReadIpcLocale(ipc)).GetProperty("catalogRevision").GetString();
            var path = StoreFile;
            var before = File.ReadAllBytes(path);
            await ipc.SendAsync(CreateLocaleRequest(31, "de", revision));
            await WaitUntil(() =>
            {
                using var file = File.Open(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
                var current = new byte[before.Length];
                return file.Length != before.Length || file.Read(current) != current.Length || !current.SequenceEqual(before);
            });
            await ipc.SendAsync(CancelRequest(31));
            var response = await ipc.ReceiveAsync();
            Assert.Equal("de", response.GetProperty("result").GetProperty("uiCulture").GetString());
            Assert.Equal("de", (await ReadIpcLocale(ipc)).GetProperty("locale").GetString());
            ipc.CloseInput();
            Assert.Equal(0, await ipc.WaitForExitAsync());
        }
        await using var reopened = StartIpc();
        await InitializeIpc(reopened);
        Assert.Equal("de", (await ReadIpcLocale(reopened)).GetProperty("locale").GetString());
        await StopIpc(reopened);
    }

    private string CancelRequest(int id) =>
        JsonSerializer.Serialize(new { jsonrpc = "2.0", method = "$/cancelRequest", @params = new { id } });

    private async Task WaitUntil(Func<bool> ready)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(20));
        while (!ready())
            await Task.Delay(1, timeout.Token);
    }
}
