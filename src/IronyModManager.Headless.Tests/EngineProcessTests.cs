using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Xml.Linq;
using System.Threading;
using System.Threading.Tasks;
using Xunit;

namespace IronyModManager.Headless.Tests;

public sealed partial class EngineProcessTests : IDisposable
{
    private readonly string root = Directory.CreateTempSubdirectory("irony-v2-test-").FullName;

    private string DiagnosticsRoot => Path.Combine(root, "diagnostics");

    private string Logs => Path.Combine(DiagnosticsRoot, "IronyModManager-v2-Logs");

    private string Profile => Path.Combine(root, "IronyModManager-v2");

    private string HostDirectory => Path.Combine(AppContext.BaseDirectory, "headless");

    private string StoreFile => Assert.Single(Directory.GetFiles(Profile, "irony-v2-*.json"));

    [Fact]
    public async Task Discovers_local_mod_with_real_services_and_only_opens_v2_storage()
    {
        const string legacy = """[{"Type":"v1-data-must-not-be-loaded","Name":"legacy","Value":42}]""";
        var legacyPath = Path.Combine(root, "Database_1.28.json");
        File.WriteAllText(legacyPath, legacy);
        var legacyInProfile = Path.Combine(Directory.CreateDirectory(Profile).FullName, "Database_1.28.json");
        File.WriteAllText(legacyInProfile, legacy);

        var gameData = Path.Combine(root, "game");
        var modDirectory = Directory.CreateDirectory(Path.Combine(gameData, "mod"));
        Directory.CreateDirectory(Path.Combine(modDirectory.FullName, "fixture"));
        var descriptor = Path.Combine(modDirectory.FullName, "fixture.mod");
        const string descriptorText = "name=\"Headless fixture\"\npath=\"mod/fixture\"\nversion=\"1\"\n";
        File.WriteAllText(descriptor, descriptorText);

        var run = await Run("discover-mods", "stellaris", gameData);
        using var result = ReadSuccessfulResult(run);
        var data = result.RootElement;
        Assert.Equal(Profile, data.GetProperty("profilePath").GetString());
        Assert.True(data.GetProperty("authoritative").GetBoolean());
        Assert.False(data.GetProperty("locked").GetBoolean());
        Assert.True(data.GetProperty("safetyInterceptor").GetBoolean());
        Assert.Equal("IronyModManager.Services.GameService", data.GetProperty("engines").GetProperty("game").GetString());
        Assert.Equal("IronyModManager.Services.ModService", data.GetProperty("engines").GetProperty("mods").GetString());
        Assert.Equal("IronyModManager.Services.GameStateSafetyService", data.GetProperty("engines").GetProperty("safety").GetString());
        var mod = Assert.Single(data.GetProperty("mods").EnumerateArray());
        Assert.Equal("Headless fixture", mod.GetProperty("Name").GetString());
        Assert.Equal("mod/fixture.mod", mod.GetProperty("DescriptorFile").GetString());

        Assert.Equal(legacy, File.ReadAllText(legacyPath));
        Assert.Equal(legacy, File.ReadAllText(legacyInProfile));
        Assert.Equal(descriptorText, File.ReadAllText(descriptor));
        Assert.Single(Directory.GetFiles(gameData, "*", SearchOption.AllDirectories));
        using var store = JsonDocument.Parse(File.ReadAllText(StoreFile));
        Assert.Equal("irony-v2", store.RootElement.GetProperty("identity").GetString());
        Assert.Equal(4, store.RootElement.GetProperty("schema").GetInt32());
        Assert.Equal(JsonValueKind.Array, store.RootElement.GetProperty("items").ValueKind);

        // A second process can reopen the same profile after the first one has disposed its lock and container.
        var restart = await Run("games");
        using var restarted = ReadSuccessfulResult(restart);
        Assert.Contains(restarted.RootElement.GetProperty("games").EnumerateArray(), game => string.Equals(game.GetProperty("Abrv").GetString(), "stellaris", StringComparison.OrdinalIgnoreCase));
        Assert.StartsWith("Irony Mod Manager", restarted.RootElement.GetProperty("localizedTitle").GetString());
    }

    [Theory]
    [InlineData("""{"identity":"irony-v1","schema":2,"items":[]}""")]
    [InlineData("""{"identity":"irony-v2","schema":1,"items":[]}""")]
    [InlineData("""{"identity":"irony-v2","schema":4,"items":[]}""")]
    public async Task Rejects_an_incompatible_store_without_overwriting_it(string incompatible)
    {
        using var initialized = ReadSuccessfulResult(await Run("games"));
        var store = StoreFile;
        File.WriteAllText(store, incompatible);

        var run = await Run("games");
        Assert.NotEqual(0, run.ExitCode);
        Assert.Contains("not a supported Irony v2 store", run.Error);
        Assert.Equal(incompatible, File.ReadAllText(store));
    }

    [Fact]
    public async Task Missing_discovery_source_is_non_authoritative_and_locks_the_game()
    {
        var gameData = Directory.CreateDirectory(Path.Combine(root, "missing-mod-directory")).FullName;
        var run = await Run("discover-mods", "stellaris", gameData);
        Assert.Equal(1, run.ExitCode);
        using var result = JsonDocument.Parse(run.Output);
        Assert.False(result.RootElement.GetProperty("authoritative").GetBoolean());
        Assert.True(result.RootElement.GetProperty("locked").GetBoolean());
        Assert.Empty(Directory.GetFileSystemEntries(gameData));
    }

    [Theory]
    [InlineData(false, "publicKey")]
    [InlineData(true, "application execution has been stopped due to security reasons")]
    public async Task Rejects_a_candidate_without_the_trusted_module_identity(bool hasForeignSignature, string expectedError)
    {
        var copy = CopyHost();
        var untrusted = hasForeignSignature
            ? Path.Combine(HostDirectory, "Newtonsoft.Json.dll")
            : typeof(EngineProcessTests).Assembly.Location;
        File.Copy(untrusted, Path.Combine(copy, "IronyModManager.Untrusted.dll"));
        var run = await RunFrom(copy, ["games"]);
        Assert.NotEqual(0, run.ExitCode);
        Assert.Contains(expectedError, run.Error);
        Assert.Contains("ValidateAssemblies", run.Error);
        Assert.Contains("ValidateAssemblies", ReadLog("Fatal"));
        Assert.Empty(Directory.GetFiles(Profile, "irony-v2-*.json"));
    }

    [Fact]
    public void Runtime_manifest_has_no_desktop_presentation_dependencies()
    {
        using var manifest = JsonDocument.Parse(File.ReadAllText(Path.Combine(HostDirectory, "IronyModManager.Headless.deps.json")));
        var libraryNames = manifest.RootElement.GetProperty("libraries").EnumerateObject()
            .Select(package => package.Name.Split('/')[0]);
        Assert.DoesNotContain(libraryNames, IsDesktopDependency);
        var binaries = Directory.EnumerateFiles(HostDirectory, "*.dll", SearchOption.AllDirectories)
            .Select(Path.GetFileNameWithoutExtension);
        Assert.DoesNotContain(binaries, IsDesktopDependency);
    }

    [Fact]
    public async Task Legacy_plugin_directory_is_not_part_of_module_discovery()
    {
        var copy = CopyHost();
        var legacyDirectory = Directory.CreateDirectory(Path.Combine(copy, "Plugins", "external"));
        File.WriteAllText(Path.Combine(legacyDirectory.FullName, "IronyModManager.External.dll"), "not an assembly");

        using var result = ReadSuccessfulResult(await RunFrom(copy, ["games"]));
        Assert.Contains(result.RootElement.GetProperty("games").EnumerateArray(),
            game => string.Equals(game.GetProperty("Abrv").GetString(), "stellaris", StringComparison.OrdinalIgnoreCase));
    }


    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Missing_or_invalid_NLog_config_keeps_CLI_output_and_stderr_diagnostics(bool invalid)
    {
        var copy = CopyHost();
        var config = Path.Combine(copy, "nlog.config");
        if (invalid)
        {
            File.WriteAllText(config, "<nlog");
        }
        else
        {
            File.Delete(config);
        }

        using var games = ReadSuccessfulResult(await RunFrom(copy, ["games"]));
        Assert.True(games.RootElement.GetProperty("safetyInterceptor").GetBoolean());
        var failed = await RunCommand(copy, ["invalid-command"]);
        Assert.Equal(1, failed.ExitCode);
        Assert.Empty(failed.Output);
        Assert.Contains("Using stderr only", failed.Error);
        Assert.Contains("ArgumentException", failed.Error);
        Assert.False(Directory.Exists(Logs));
    }

    [Fact]
    public async Task Unavailable_log_directory_preserves_CLI_failure_contract()
    {
        File.WriteAllText(DiagnosticsRoot, "not a directory");
        var failure = await RunCommand(HostDirectory, ["invalid-command"]);
        Assert.Equal(1, failure.ExitCode);
        Assert.Empty(failure.Output);
        Assert.Contains("ArgumentException", failure.Error);
        Assert.Equal("not a directory", File.ReadAllText(DiagnosticsRoot));
        Assert.False(Directory.Exists(Profile));
    }

    [Fact]
    public async Task Packaged_NLog_target_writes_dated_logs_from_concurrent_engine_processes()
    {
        var config = XDocument.Load(Path.Combine(HostDirectory, "nlog.config"));
        var file = Assert.Single(config.Descendants(), element => (string)element.Attribute("name") == "engineFile");
        Assert.Equal("10", (string)file.Attribute("maxArchiveDays"));
        Assert.Equal("false", (string)file.Attribute("keepFileOpen"));
        Assert.Contains("${date:format=yyyy-MM-dd}_${level}.log", (string)file.Attribute("fileName"));
        Assert.All(config.Descendants().Where(element => element.Name.LocalName == "logger"),
            rule => Assert.Equal("Error", (string)rule.Attribute("minLevel")));

        var oldDate = DateTime.Now.AddDays(-14);
        var expiredLog = Path.Combine(Directory.CreateDirectory(Logs).FullName, $"{oldDate:yyyy-MM-dd}_Fatal.log");
        if (OperatingSystem.IsWindows())
        {
            File.WriteAllText(expiredLog, "Expired diagnostic fixture");
            File.SetCreationTime(expiredLog, oldDate);
            File.SetLastWriteTime(expiredLog, oldDate);
        }

        var runs = await Task.WhenAll(RunCommand(HostDirectory, ["games", "--profile-root", "first-relative-path"]),
            RunCommand(HostDirectory, ["games", "--profile-root", "second-relative-path"]));
        Assert.All(runs, run =>
        {
            Assert.Equal(1, run.ExitCode);
            Assert.Empty(run.Output);
#if DEBUG
            Assert.Contains("Engine logging initialized.", run.Error);
#else
            Assert.DoesNotContain("Engine logging initialized.", run.Error);
#endif
        });
#if DEBUG
        if (OperatingSystem.IsWindows())
        {
            Assert.True(File.Exists(expiredLog));
        }
#else
        Assert.False(File.Exists(expiredLog));
#endif
        var log = ReadLog("Fatal");
        Assert.Contains("first-relative-path", log);
        Assert.Contains("second-relative-path", log);
        Assert.Contains("System.ArgumentException", log);
        Assert.Contains("Version:", log);
        Assert.Contains("Runtime Identifier:", log);
        Assert.DoesNotContain("Engine logging initialized.", log);
        Assert.Matches(@"(?m)^\d{4}-\d{2}-\d{2} \d{2}:\d{2}:\d{2}", log);
        Assert.False(Directory.Exists(Profile));
    }

    private string ReadLog(string level)
    {
        var files = Directory.GetFiles(Logs, $"????-??-??_{level}.log");
        Assert.NotEmpty(files);
        return string.Join(Environment.NewLine, files.Select(File.ReadAllText));
    }

    private string CopyHost()
    {
        var copy = Directory.CreateDirectory(Path.Combine(root, "host-copy")).FullName;
        foreach (var file in Directory.EnumerateFiles(HostDirectory, "*", SearchOption.AllDirectories))
        {
            var destination = Path.Combine(copy, Path.GetRelativePath(HostDirectory, file));
            Directory.CreateDirectory(Path.GetDirectoryName(destination)!);
            File.Copy(file, destination);
        }
        return copy;
    }

    private bool IsDesktopDependency(string name) =>
        name.Contains("Avalonia", StringComparison.OrdinalIgnoreCase) ||
        name.Contains("ReactiveUI", StringComparison.OrdinalIgnoreCase) ||
        name is "IronyModManager" or "IronyModManager.Platform" or "IronyModManager.Common" or "Splat" or "Splat.Core";

    private JsonDocument ReadSuccessfulResult(ProcessResult run)
    {
        Assert.True(run.ExitCode == 0, $"Engine exit {run.ExitCode}: {run.Error}");
        return JsonDocument.Parse(run.Output);
    }

    private Task<ProcessResult> Run(params string[] args) => RunFrom(HostDirectory, args);

    private async Task<ProcessResult> RunFrom(string hostDirectory, IReadOnlyList<string> args)
    {
        var steam = Directory.CreateDirectory(Path.Combine(root, "steam")).FullName;
        return await RunCommand(hostDirectory, [.. args, "--profile-root", root, "--steam-root", steam]);
    }

    private async Task<ProcessResult> RunCommand(string hostDirectory, IReadOnlyList<string> args,
        Func<Process, CancellationToken, Task> whileRunning = null)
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

        if (args.FirstOrDefault() == "migrate-profile")
        {
            startInfo.ArgumentList.Add("--steam-root");
            // The engine ignores a Steam folder that does not exist and looks for the installed one.
            startInfo.ArgumentList.Add(Directory.CreateDirectory(Path.Combine(root, "fixture-steam")).FullName);
        }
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

    public void Dispose() => Directory.Delete(root, recursive: true);

    private sealed record ProcessResult(int ExitCode, string Output, string Error);
}
