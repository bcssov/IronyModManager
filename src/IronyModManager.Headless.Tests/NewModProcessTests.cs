using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading.Tasks;
using Xunit;

namespace IronyModManager.Headless.Tests;

// New mods are added by the real process before it answers (#130).
public sealed class NewModProcessTests : EngineProcess
{
    private static async Task<JsonElement> Call(IpcChild ipc, string method, object parameters)
    {
        await ipc.SendAsync(JsonSerializer.Serialize(new { jsonrpc = "2.0", id = 7, method, @params = parameters }));
        var reply = await ipc.ReceiveAsync();
        Assert.True(reply.TryGetProperty("result", out var result), reply.GetRawText());
        return result;
    }

    private static async Task<string> Stamp(IpcChild ipc) =>
        (await Call(ipc, "game.context", new { })).GetProperty("context").GetProperty("stamp").GetString();

    private static async Task<JsonElement> Prepare(IpcChild ipc, string gameId) =>
        await Call(ipc, "workspace.prepare.v1", new { gameId, stamp = await Stamp(ipc) });

    private static async Task Select(IpcChild ipc, string gameId) =>
        await Call(ipc, "game.select", new { gameId, stamp = await Stamp(ipc) });

    private static async Task Use(IpcChild ipc, string gameId, string data)
    {
        await Select(ipc, gameId);
        var draft = new { executable = "", data, custom = "", arguments = "", closeAfterLaunch = true, refreshDescriptors = false };
        var saved = await Call(ipc, "game.configure", new { gameId, stamp = await Stamp(ipc), draft, pickedData = true, askCustom = true });
        Assert.Equal("changed", saved.GetProperty("status").GetString());
        await Prepare(ipc, gameId);
    }

    private string Data(string name) => Directory.CreateDirectory(Path.Combine(root, name, "mod")).Parent!.FullName;

    private static void Add(string data, string leaf)
    {
        var folder = Directory.CreateDirectory(Path.Combine(data, "mod", leaf)).FullName;
        File.WriteAllText(Path.Combine(folder, "descriptor.mod"), $"name=\"{leaf}\"\nversion=\"1\"\n");
    }

    private static string[] Files(string data) => [.. Directory.GetFiles(Path.Combine(data, "mod"), "*.mod").Select(Path.GetFileName).Order(StringComparer.Ordinal)];

    private static int Total(JsonElement snapshot) => snapshot.GetProperty("discovery").GetProperty("total").GetInt32();

    [Fact]
    public async Task Another_game_gets_its_new_mods_when_it_is_selected_and_not_when_it_is_looked_at()
    {
        var (first, second) = (Data("first"), Data("second"));
        await using var ipc = StartIpc(null);
        await InitializeIpc(ipc);
        await Use(ipc, "Stellaris", first);
        await Use(ipc, "HOI4", second);
        Add(first, "one");
        Add(second, "two");

        Assert.Equal(0, Total(await Call(ipc, "workspace.inspect", new { gameId = "Stellaris", refresh = true })));
        Assert.Empty(Files(first));
        Assert.Empty(Files(second));

        await Select(ipc, "Stellaris");
        var snapshot = await Prepare(ipc, "Stellaris");
        Assert.Equal(1, Total(snapshot));
        Assert.True(snapshot.GetProperty("discovery").GetProperty("authoritative").GetBoolean());
        Assert.Equal(["one.mod"], Files(first));
        Assert.Empty(Files(second));

        // After a change of the collection the desktop asks for the same check with the scan on the screen.
        var scan = snapshot.GetProperty("revision").GetInt64();
        async Task<string> Register(long number) => (await Call(ipc, "mods.register.v1", new { workspaceId = snapshot.GetProperty("workspaceId").GetGuid(),
            stamp = await Stamp(ipc), gameId = "Stellaris", scan = number })).GetProperty("status").GetString();
        Assert.Equal("unchanged", await Register(scan));
        Assert.Equal("stale", await Register(scan + 1));
        Add(first, "three");
        Assert.Equal("changed", await Register(scan));
        Assert.Equal(["one.mod", "three.mod"], Files(first));
        Assert.Equal("stale", await Register(scan));
        Assert.Empty(Files(second));
        await StopIpc(ipc);
    }

    // The mod folder of the new game takes no files. It is locked as at the start, and its list stays.
    [Fact]
    public async Task Another_game_without_write_permission_is_locked_when_it_is_selected()
    {
        if (!OperatingSystem.IsWindows()) return;
        var (first, second) = (Data("first"), Data("second"));
        await using var ipc = StartIpc(null);
        await InitializeIpc(ipc);
        await Use(ipc, "Stellaris", first);
        Add(first, "one");
        await Prepare(ipc, "Stellaris");
        await Use(ipc, "HOI4", second);
        Add(first, "two");
        var folder = new DirectoryInfo(Path.Combine(first, "mod"));
        var rule = new System.Security.AccessControl.FileSystemAccessRule(Environment.UserName,
            System.Security.AccessControl.FileSystemRights.CreateFiles, System.Security.AccessControl.AccessControlType.Deny);
        var security = folder.GetAccessControl();
        security.AddAccessRule(rule);
        folder.SetAccessControl(security);
        try
        {
            await Select(ipc, "Stellaris");
            var snapshot = await Prepare(ipc, "Stellaris");
            Assert.Equal("WriteAccessFailure", snapshot.GetProperty("lockReason").GetString());
            Assert.Equal(1, Total(snapshot));
            Assert.Equal(["one.mod"], Files(first));
            // The other game is not concerned.
            await Select(ipc, "HOI4");
            Assert.Equal(JsonValueKind.Null, (await Prepare(ipc, "HOI4")).GetProperty("lockReason").ValueKind);
        }
        finally
        {
            security.RemoveAccessRule(rule);
            folder.SetAccessControl(security);
        }
        await StopIpc(ipc);
    }

    // The process ends while it writes. Each file is complete or missing, and the next start finishes the work.
    [Fact]
    public async Task A_start_after_an_interrupted_installation_adds_the_rest()
    {
        const int count = 400;
        var data = Data("first");
        await using (var ipc = StartIpc(null))
        {
            await InitializeIpc(ipc);
            await Use(ipc, "Stellaris", data);
            for (var i = 0; i < count; i++) Add(data, $"mod{i:000}");
            await ipc.SendAsync(JsonSerializer.Serialize(new { jsonrpc = "2.0", id = 8, method = "workspace.prepare.v1",
                @params = new { gameId = "Stellaris", stamp = await Stamp(ipc) } }));
            for (var clock = Stopwatch.StartNew(); Files(data).Length < 5;)
            {
                Assert.True(clock.Elapsed < TimeSpan.FromSeconds(20));
                await Task.Delay(1);
            }
        }
        Assert.InRange(Files(data).Length, 5, count - 1);

        await using var next = StartIpc(null);
        await InitializeIpc(next);
        var snapshot = await Prepare(next, "Stellaris");
        Assert.Equal(JsonValueKind.Null, snapshot.GetProperty("lockReason").ValueKind);
        Assert.Equal((count, count), (Total(snapshot), Files(data).Length));
        Assert.All(Files(data), file => Assert.Contains($"name=\"{Path.GetFileNameWithoutExtension(file)}\"", File.ReadAllText(Path.Combine(data, "mod", file))));
        await StopIpc(next);
    }
}
