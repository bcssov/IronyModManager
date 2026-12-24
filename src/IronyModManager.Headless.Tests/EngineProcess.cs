using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;
using Xunit;

namespace IronyModManager.Headless.Tests;

// Starts engine processes with their own folders. Each derived class runs in parallel with the others.
public abstract class EngineProcess : IAsyncLifetime, IDisposable
{
    // Migration locks the whole user account. Windows finds the lock through the user folder, so tests with their own
    // folder can run at the same time. Elsewhere it is in the real home folder and the tests take turns.
    private static readonly SemaphoreSlim account = new(1);
    private protected readonly string root = Directory.CreateTempSubdirectory("irony-v2-test-").FullName;
    private readonly List<string> homes = [];
    private string defaultHome;

    Task IAsyncLifetime.InitializeAsync() => OperatingSystem.IsWindows() ? Task.CompletedTask : account.WaitAsync();

    Task IAsyncLifetime.DisposeAsync()
    {
        if (!OperatingSystem.IsWindows()) account.Release();
        return Task.CompletedTask;
    }

    public void Dispose()
    {
        foreach (var path in homes.Append(root)) Delete(path);
    }

    // On a busy computer Windows keeps the files of a stopped process open for a moment after it reports the exit.
    private static void Delete(string path)
    {
        for (var clock = Stopwatch.StartNew(); ; Thread.Sleep(20))
        {
            try
            {
                Directory.Delete(path, recursive: true);
                return;
            }
            catch (IOException) when (clock.Elapsed < TimeSpan.FromSeconds(5)) { }
        }
    }

    // A folder of its own for each user account that a test needs. It is outside the root, which tests compare.
    private protected string NewHome()
    {
        var home = Directory.CreateTempSubdirectory("irony-v2-home-").FullName;
        foreach (var name in new[] { "Documents", "AppData/Local", "AppData/Roaming" }) Directory.CreateDirectory(Path.Combine(home, name));
        lock (homes) homes.Add(home);
        return home;
    }

    private string DefaultHome
    {
        get
        {
            lock (homes) return defaultHome ??= NewHome();
        }
    }

    private static void UseHome(ProcessStartInfo process, string home)
    {
        if (!OperatingSystem.IsWindows()) return;
        process.Environment["USERPROFILE"] = home;
        process.Environment["LOCALAPPDATA"] = Path.Combine(home, "AppData", "Local");
        process.Environment["APPDATA"] = Path.Combine(home, "AppData", "Roaming");
    }

    private protected string DiagnosticsRoot => Path.Combine(root, "diagnostics");

    private protected string Logs => Path.Combine(DiagnosticsRoot, "IronyModManager-v2-Logs");

    private protected string Profile => Path.Combine(root, "IronyModManager-v2");

    private protected string HostDirectory => Path.Combine(AppContext.BaseDirectory, "headless");

    private protected string StoreFile => Assert.Single(Directory.GetFiles(Profile, "irony-v2-*.json"));

    private protected string ReadLog(string level)
    {
        var files = Directory.GetFiles(Logs, $"????-??-??_{level}.log");
        Assert.NotEmpty(files);
        return string.Join(Environment.NewLine, files.Select(File.ReadAllText));
    }

    private protected JsonDocument ReadSuccessfulResult(ProcessResult run)
    {
        Assert.True(run.ExitCode == 0, $"Engine exit {run.ExitCode}: {run.Error}");
        return JsonDocument.Parse(run.Output);
    }

    private protected Task<ProcessResult> Run(params string[] args) => RunFrom(HostDirectory, args);

    private protected async Task<ProcessResult> RunFrom(string hostDirectory, IReadOnlyList<string> args)
    {
        var steam = Directory.CreateDirectory(Path.Combine(root, "steam")).FullName;
        return await RunCommand(hostDirectory, [.. args, "--profile-root", root, "--steam-root", steam]);
    }

    private protected async Task<ProcessResult> RunCommand(string hostDirectory, IReadOnlyList<string> args,
        Func<Process, CancellationToken, Task> whileRunning = null, string home = null)
    {
        var startInfo = new ProcessStartInfo(Environment.GetEnvironmentVariable("DOTNET_HOST_PATH") ?? "dotnet")
        {
            WorkingDirectory = root,
            UseShellExecute = false,
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            CreateNoWindow = true
        };
        startInfo.ArgumentList.Add(Path.Combine(hostDirectory, "IronyModManager.Headless.dll"));
        foreach (var arg in args)
        {
            startInfo.ArgumentList.Add(arg);
        }

        if (args.FirstOrDefault() == "migrate-profile" && !args.Contains("--steam-root"))
        {
            startInfo.ArgumentList.Add("--steam-root");
            startInfo.ArgumentList.Add(Directory.CreateDirectory(Path.Combine(root, "fixture-steam")).FullName);
        }
        UseHome(startInfo, home ?? DefaultHome);
        startInfo.Environment["IRONY_GAME_DATA_PARENT"] = Path.Combine(root, "fixture-games");
        startInfo.Environment["IRONY_ENGINE_DIAGNOSTICS_ROOT"] = DiagnosticsRoot;
        using var process = Process.Start(startInfo)!;
        var output = process.StandardOutput.ReadToEndAsync();
        async Task<string> ReadDiagnostics()
        {
            var lines = new System.Text.StringBuilder();
            while (await process.StandardError.ReadLineAsync() is { } line)
            {
                lines.AppendLine(line);
                if (line.StartsWith("{\"review\":", StringComparison.Ordinal))
                {
                    using var review = JsonDocument.Parse(line);
                    await process.StandardInput.WriteLineAsync(review.RootElement.GetProperty("review").GetString());
                }
            }
            return lines.ToString();
        }
        var error = ReadDiagnostics();
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(30));
        try
        {
            if (whileRunning != null)
            {
                await whileRunning(process, timeout.Token);
            }
            await process.WaitForExitAsync(timeout.Token);
            return new ProcessResult(process.ExitCode, await output, await error);
        }
        finally
        {
            if (!process.HasExited)
            {
                process.Kill(entireProcessTree: true);
                await process.WaitForExitAsync();
            }
        }
    }

    private protected sealed record ProcessResult(int ExitCode, string Output, string Error);

    private protected async Task<JsonElement> ReadIpcLocale(IpcChild ipc)
    {
        await ipc.SendAsync("""{"jsonrpc":"2.0","id":30,"method":"preferences.locale.get"}""");
        return (await ipc.ReceiveAsync()).GetProperty("result");
    }

    private protected string CreateLocaleRequest(int id, string locale, string catalogRevision) =>
        JsonSerializer.Serialize(new { jsonrpc = "2.0", id, method = "preferences.locale.set", @params = new { locale, catalogRevision } });

    private protected async Task<JsonElement> InitializeIpc(IpcChild ipc)
    {
        await ipc.SendAsync("""{"jsonrpc":"2.0","id":"init","method":"session.initialize","params":{"protocolVersion":{"major":1,"minor":0}}}""");
        var response = await ipc.ReceiveAsync();
        Assert.Equal("init", response.GetProperty("id").GetString());
        return response.GetProperty("result");
    }

    private protected async Task StopIpc(IpcChild ipc)
    {
        await ipc.SendAsync("""{"jsonrpc":"2.0","id":"bye","method":"session.shutdown"}""");
        var response = await ipc.ReceiveAsync();
        Assert.Equal("bye", response.GetProperty("id").GetString());
        Assert.Equal(JsonValueKind.Null, response.GetProperty("result").ValueKind);
        // Keep stdin open until the process exits, so EOF cannot be the cause.
        Assert.Equal(0, await ipc.WaitForExitAsync());
        await ipc.AssertOutputClosedAsync();
    }

    private protected void AssertError(JsonElement response, int code, int? id)
    {
        Assert.Equal("2.0", response.GetProperty("jsonrpc").GetString());
        if (id.HasValue)
            Assert.Equal(id.Value, response.GetProperty("id").GetInt32());
        else
            Assert.Equal(JsonValueKind.Null, response.GetProperty("id").ValueKind);
        Assert.Equal(code, response.GetProperty("error").GetProperty("code").GetInt32());
        Assert.False(response.TryGetProperty("result", out _));
    }

    private protected IpcChild StartIpc(string data = null, string game = "stellaris", string profileParent = null, string legacyRoot = null)
    {
        var steam = Directory.CreateDirectory(Path.Combine(root, "ipc-steam")).FullName;
        var startInfo = new ProcessStartInfo(Environment.GetEnvironmentVariable("DOTNET_HOST_PATH") ?? "dotnet")
        {
            WorkingDirectory = root,
            UseShellExecute = false,
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            CreateNoWindow = true
        };
        string[] args = [Path.Combine(HostDirectory, "IronyModManager.Headless.dll"), "ipc",
            "--profile-root", profileParent ?? root, "--steam-root", steam];
        foreach (var argument in data == null ? args : [.. args, "--game-data", game, data])
            startInfo.ArgumentList.Add(argument);
        UseHome(startInfo, DefaultHome);
        startInfo.Environment["IRONY_GAME_DATA_PARENT"] = Path.Combine(root, "fixture-games");
        startInfo.Environment["IRONY_ENGINE_DIAGNOSTICS_ROOT"] = DiagnosticsRoot;
        startInfo.Environment["IRONY_LEGACY_PROFILE_ROOT"] = legacyRoot ?? Path.Combine(root, "no-legacy-profile");
        return new IpcChild(Process.Start(startInfo)!);
    }

    private protected string[] SnapshotTree() =>
        Directory.EnumerateFiles(root, "*", SearchOption.AllDirectories)
            .Select(file => Path.GetRelativePath(root, file) + ":" + Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(file))))
            .Order(StringComparer.Ordinal).ToArray();

    private protected async Task<JsonElement> InspectOnboarding(IpcChild ipc)
    {
        await ipc.SendAsync("""{"jsonrpc":"2.0","id":44,"method":"onboarding.inspect"}""");
        return (await ipc.ReceiveAsync()).GetProperty("result");
    }

    private protected async Task<string> CompleteOnboarding(IpcChild ipc, JsonElement plan, string mode, string token,
        string locale, string appearance, string revision = null)
    {
        await ipc.SendAsync(OnboardingRequest(plan, mode, token, locale, appearance, revision));
        var response = await ipc.ReceiveAsync();
        Assert.True(response.TryGetProperty("result", out var result), response.GetRawText());
        return result.GetProperty("code").GetString();
    }

    private protected string OnboardingRequest(JsonElement plan, string mode, string token, string locale, string appearance,
        string revision = null, int id = 45) =>
        JsonSerializer.Serialize(new
        {
            jsonrpc = "2.0", id, method = "onboarding.complete",
            @params = new { mode, token, catalogRevision = revision ?? plan.GetProperty("catalogRevision").GetString(), locale, appearance }
        });

    private protected JsonArray IdentityRows(JsonNode items, string entry) =>
        items.AsArray().Single(item => (string)item["Name"] == entry)["Value"].AsArray();

    private protected async Task AssertIdentitySession(IpcChild ipc)
    {
        await InitializeIpc(ipc);
        Assert.Equal("hr", (await ReadIpcLocale(ipc)).GetProperty("locale").GetString());
        await ipc.SendAsync("""{"jsonrpc":"2.0","id":53,"method":"games.list"}""");
        var games = (await ipc.ReceiveAsync()).GetProperty("result");
        Assert.Contains(games.EnumerateArray(), game => string.Equals(game.GetProperty("id").GetString(), "stellaris", StringComparison.OrdinalIgnoreCase));
        await StopIpc(ipc);
    }

    private protected string NewDirectory(string relative) => Directory.CreateDirectory(Path.Combine(root, relative)).FullName;

    private protected string HashFile(string path) => Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(path)));

    private protected async Task<string> MigrationToken(string source, string schema)
    {
        using var result = ReadSuccessfulResult(await RunCommand(HostDirectory, ["migration-preview", source, "--schema", schema]));
        return result.RootElement.GetProperty("snapshotToken").GetString()!;
    }

    private protected Task<ProcessResult> Migrate(string source, string parent, string schema, string token, bool confirmed = true,
        Func<Process, CancellationToken, Task> whileRunning = null, string home = null)
    {
        string[] arguments = ["migrate-profile", source, "--schema", schema, "--profile-root", parent, "--expect", token];
        return RunCommand(HostDirectory, confirmed ? [.. arguments, "--confirm"] : arguments, whileRunning, home);
    }

    private protected JsonDocument ReadPublishedStore(string final) =>
        JsonDocument.Parse(File.ReadAllText(Assert.Single(Directory.GetFiles(final, "irony-v2-*.json"))));

    private protected JsonDocument ReadMigrationResult(ProcessResult run, string code)
    {
        Assert.Equal(1, run.ExitCode);
        var result = JsonDocument.Parse(run.Output);
        Assert.True(code.Equals(result.RootElement.GetProperty("code").GetString(), StringComparison.OrdinalIgnoreCase),
            result.RootElement.ToString());
        return result;
    }

    private protected Dictionary<string, JsonElement> ItemsByName(JsonElement items) => items.EnumerateArray()
        .ToDictionary(item => item.GetProperty("Name").GetString()!, item => item.GetProperty("Value"));

    private protected IEnumerable<JsonElement> Column(JsonElement collection, int bit, string key) =>
        collection.GetProperty("Members").EnumerateArray().Where(slot => (slot.GetProperty("Fields").GetInt32() & bit) != 0)
            .Select(slot => slot.GetProperty(key));

    private protected void WriteExecutionFixture(string path, string name, string date, string gameProfile = null, string theme = "Retired Theme", string locale = "en")
    {
        var items = new[]
        {
            new { Type = "IEnumerable<IronyModManager.Models.ModCollection>", Name = "ModCollection",
                Value = (object)new[] { new { Name = name, Game = "Stellaris", IsSelected = true, PatchModEnabled = false,
                    Mods = new[] { "mod/unavailable.mod", "mod/second.mod" }, MergedFolderName = "preserved-merge" } } },
            new { Type = "IEnumerable<IronyModManager.Storage.ModAlias>", Name = "ModAliases",
                Value = (object)new[] { new { Game = "Stellaris", DescriptorFile = "mod/unavailable.mod", NameOverride = "Example alias" } } },
            new { Type = "IEnumerable<IronyModManager.Models.GameSettings>", Name = "GameSettings",
                Value = (object)new[] { new { Type = "Stellaris", UserDirectory = gameProfile, LaunchArguments = "-example" } } },
            new { Type = "IronyModManager.Models.Preferences", Name = "Preferences",
                Value = (object)new { Locale = locale, Theme = theme, ConflictSolverLanguages = new[] { "l_french" }, ConflictSolverLanguagesSet = true, ExternalEditorParameters = "deferred" } },
            new { Type = "InternalStorageDateId", Name = "InternalStorageDateId", Value = (object)date }
        };
        File.WriteAllText(path, JsonSerializer.Serialize(items));
    }

    private protected sealed class IpcChild : IAsyncDisposable
    {
        private readonly Process process;
        private readonly Stream input;
        private readonly Stream output;
        private readonly CancellationTokenSource timeout = new(TimeSpan.FromSeconds(30));

        public IpcChild(Process process)
        {
            this.process = process;
            input = process.StandardInput.BaseStream;
            output = process.StandardOutput.BaseStream;
            Diagnostics = process.StandardError.ReadToEndAsync();
        }

        public Task<string> Diagnostics { get; }

        public Task SendAsync(params string[] json) => SendBytesAsync(json.SelectMany(Frame).ToArray());

        public async Task SendFragmentedAsync(string json)
        {
            var frame = Frame(json);
            // Split the CR/LF delimiter and one multibyte character.
            var delimiter = Array.IndexOf(frame, (byte)'\r');
            var unicode = Array.FindIndex(frame, value => value >= 0x80);
            var positions = new[] { 1, delimiter + 1, delimiter + 3, unicode + 1, frame.Length };
            var start = 0;
            foreach (var end in positions)
            {
                await input.WriteAsync(frame.AsMemory(start, end - start), timeout.Token);
                await input.FlushAsync(timeout.Token);
                await Task.Delay(8, timeout.Token);
                start = end;
            }
        }

        public async Task SendBytesAsync(byte[] frame)
        {
            await input.WriteAsync(frame, timeout.Token);
            await input.FlushAsync(timeout.Token);
        }

        public async Task<JsonElement> ReceiveAsync()
        {
            var header = new byte[1024];
            for (var index = 0; index < header.Length; index++)
            {
                await output.ReadExactlyAsync(header.AsMemory(index, 1), timeout.Token);
                if (index >= 3 && header.AsSpan(index - 3, 4).SequenceEqual("\r\n\r\n"u8))
                {
                    var line = Encoding.ASCII.GetString(header, 0, index - 3);
                    Assert.StartsWith("Content-Length: ", line);
                    var length = int.Parse(line.AsSpan("Content-Length: ".Length), CultureInfo.InvariantCulture);
                    Assert.InRange(length, 1, 1024 * 1024);
                    var bytes = new byte[length];
                    await output.ReadExactlyAsync(bytes, timeout.Token);
                    using var document = JsonDocument.Parse(bytes);
                    return document.RootElement.Clone();
                }
            }

            throw new InvalidDataException("IPC stdout contained bytes outside a frame.");
        }

        public void CloseInput() => process.StandardInput.Close();

        public async Task<int> WaitForExitAsync()
        {
            await process.WaitForExitAsync(timeout.Token);
            return process.ExitCode;
        }

        public async Task AssertOutputClosedAsync()
        {
            Assert.Equal(0, await output.ReadAsync(new byte[1], timeout.Token));
        }

        private byte[] Frame(string json)
        {
            var bytes = Encoding.UTF8.GetBytes(json);
            return [.. Encoding.ASCII.GetBytes($"Content-Length: {bytes.Length}\r\n\r\n"), .. bytes];
        }

        public async ValueTask DisposeAsync()
        {
            if (!process.HasExited)
            {
                process.Kill(entireProcessTree: true);
                await process.WaitForExitAsync();
            }
            timeout.Dispose();
            process.Dispose();
        }
    }

    private protected async Task<JsonElement> DescribeSession(IpcChild ipc)
    {
        await ipc.SendAsync("""{"jsonrpc":"2.0","id":8,"method":"session.describe"}""");
        var response = await ipc.ReceiveAsync();
        Assert.Equal(8, response.GetProperty("id").GetInt32());
        return response.GetProperty("result");
    }

    private protected async Task OpenPublishedProfile(string parent)
    {
        var steam = NewDirectory("disposable-steam");
        using var gameList = ReadSuccessfulResult(await RunCommand(HostDirectory, ["games", "--profile-root", parent, "--steam-root", steam]));
        Assert.True(gameList.RootElement.GetProperty("safetyInterceptor").GetBoolean());
    }

    private protected string OptionalString(JsonElement item, string key) =>
        item.ValueKind == JsonValueKind.Object && item.TryGetProperty(key, out var value) ? value.GetString() : null;

    private protected string[] Strings(JsonElement item, string key) =>
        item.TryGetProperty(key, out var value) && value.ValueKind == JsonValueKind.Array
            ? value.EnumerateArray().Select(entry => entry.GetString()).ToArray() : [];

    private protected bool? OptionalBoolean(JsonElement item, string key) =>
        item.ValueKind == JsonValueKind.Object && item.TryGetProperty(key, out var value) &&
        value.ValueKind != JsonValueKind.Null ? value.GetBoolean() : null;
}
