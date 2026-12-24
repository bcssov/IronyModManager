#if !FUNCTIONAL_TEST
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Threading.Tasks;
using Xunit;
using Xunit.Abstractions;
using Xunit.Sdk;

[assembly: TestFramework("IronyModManager.TestIsolation.IsolatedFramework", ThisAssembly.AssemblyName)]

namespace IronyModManager.TestIsolation;

// Compiled into every test project by Directory.Build.props, so a new test is isolated without doing anything.
// Child processes inherit the environment. Windows resolves Documents and both app data folders through USERPROFILE.
internal static class DisposableFolders
{
    private static readonly string[] redirected = ["USERPROFILE", "HOME", "APPDATA", "LOCALAPPDATA"];

    public static string Root { get; private set; }
    public static string[] Real { get; private set; }
    public static string[] Before { get; private set; }

    [ModuleInitializer]
    internal static void Redirect()
    {
        Real = Current();
        Before = Observe();
        Root = Directory.CreateTempSubdirectory("irony-tests-").FullName;
        // Also after a run that only lists tests or fails right here.
        AppDomain.CurrentDomain.ProcessExit += (_, _) => Remove();
        foreach (var name in redirected.Take(2)) Environment.SetEnvironmentVariable(name, Root);
        Environment.SetEnvironmentVariable("APPDATA", Folder("AppData", "Roaming"));
        Environment.SetEnvironmentVariable("LOCALAPPDATA", Folder("AppData", "Local"));
        foreach (var name in new[] { "XDG_CONFIG_HOME", "XDG_DATA_HOME", "XDG_DOCUMENTS_DIR" }) Environment.SetEnvironmentVariable(name, null);
        if (!OperatingSystem.IsWindows())
        {
            Folder(".config");
            Folder(".local", "share");
        }
        // Steam comes from the registry, and Documents can have a fixed path there. Neither follows the user folder.
        Environment.SetEnvironmentVariable("IRONY_STEAM_ROOT", Folder("steam"));
        Environment.SetEnvironmentVariable("IRONY_GAME_DATA_PARENT", Folder("Documents", "Paradox Interactive"));
        Environment.SetEnvironmentVariable("IRONY_ENGINE_DIAGNOSTICS_ROOT", Folder("logs"));
        Environment.SetEnvironmentVariable("IRONY_LEGACY_PROFILE_ROOT", Path.Combine(Root, "no-legacy-profile"));
        // Failing here fails every test of the assembly before the first one starts.
        if (Resolve().FirstOrDefault(path => !Inside(path)) is { } leak)
            throw new InvalidOperationException("The tests would use a real folder: " + leak);
    }

    // Taken from the environment. Windows remembers the first answer for a process, so asking it here would undo the redirection.
    private static string[] Current()
    {
        var home = Environment.GetEnvironmentVariable(OperatingSystem.IsWindows() ? "USERPROFILE" : "HOME") ?? Path.GetTempPath();
        string Get(string windows, string unix, params string[] parts) =>
            Environment.GetEnvironmentVariable(OperatingSystem.IsWindows() ? windows : unix) is { Length: > 0 } path ? path : Path.Combine([home, .. parts]);
        return OperatingSystem.IsWindows()
            ? [Path.Combine(home, "Documents"), Get("LOCALAPPDATA", null, "AppData", "Local"), Get("APPDATA", null, "AppData", "Roaming")]
            : [Path.Combine(home, "Documents"), Get(null, "XDG_DATA_HOME", ".local", "share"), Get(null, "XDG_CONFIG_HOME", ".config")];
    }

    private static string Folder(params string[] parts) => Directory.CreateDirectory(Path.Combine([Root, .. parts])).FullName;

    // The folders where the engine looks for games, settings, logs and its migration lock.
    public static string[] Resolve() =>
    [
        Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments, Environment.SpecialFolderOption.DoNotVerify),
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData, Environment.SpecialFolderOption.DoNotVerify),
        Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData, Environment.SpecialFolderOption.DoNotVerify)
    ];

    public static bool Inside(string path) => Path.GetFullPath(path).StartsWith(Root + Path.DirectorySeparatorChar,
        OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal);

    // Reads names, sizes and times only, of the files directly in the few real folders where Irony itself writes.
    public static string[] Observe()
    {
        var folders = new List<string>
        {
            Path.Combine(Real[1], "IronyModManager-v2"), Path.Combine(Real[1], "IronyModManager-v2-Logs"),
            Path.Combine(Real[1], ".irony-v1-m"), Path.Combine(Real[2], "Mario", "IronyModManager")
        };
        foreach (var parent in new[] { Real[0], Real[1] }.Select(path => Path.Combine(path, "Paradox Interactive")).Where(Directory.Exists))
            foreach (var game in Directory.GetDirectories(parent))
                folders.AddRange([game, Path.Combine(game, "mod"), Path.Combine(game, "irony-mod"), Path.Combine(game, ".irony-game-v1"),
                    Path.Combine(game, "mod", ".irony-ownership-v1")]);
        return [.. folders.SelectMany(Describe)];
    }

    private static string[] Describe(string path)
    {
        try
        {
            var folder = new DirectoryInfo(path);
            if (!folder.Exists) return [path + " absent"];
            return [$"{path} {folder.LastWriteTimeUtc:O} {folder.EnumerateFileSystemInfos().Count()}",
                .. folder.EnumerateFiles().Select(file => $"{file.FullName} {file.Length} {file.LastWriteTimeUtc:O}")];
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return [path + " unreadable"]; }
    }

    private static void Remove()
    {
        try { Directory.Delete(Root, true); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
    }
}

public sealed class IsolatedFramework(IMessageSink sink) : XunitTestFramework(sink)
{
    protected override ITestFrameworkExecutor CreateExecutor(AssemblyName assemblyName) =>
        new Executor(assemblyName, SourceInformationProvider, DiagnosticMessageSink);

    private sealed class Executor(AssemblyName name, ISourceInformationProvider sources, IMessageSink sink)
        : XunitTestFrameworkExecutor(name, sources, sink)
    {
        protected override async void RunTestCases(IEnumerable<IXunitTestCase> cases, IMessageSink messages, ITestFrameworkExecutionOptions options)
        {
            using var runner = new Runner(TestAssembly, cases, DiagnosticMessageSink, messages, options);
            await runner.RunAsync();
        }
    }

    private sealed class Runner(ITestAssembly assembly, IEnumerable<IXunitTestCase> cases, IMessageSink diagnostics, IMessageSink messages,
        ITestFrameworkExecutionOptions options) : XunitTestAssemblyRunner(assembly, cases, diagnostics, messages, options)
    {
        // Catches a test that names a real folder itself. It must fail the run even if every test passed.
        protected override async Task BeforeTestAssemblyFinishedAsync()
        {
            var changed = DisposableFolders.Observe().Except(DisposableFolders.Before).ToArray();
            await base.BeforeTestAssemblyFinishedAsync();
            if (changed.Length > 0)
                Aggregator.Add(new InvalidOperationException("A real folder changed during the tests. If Irony or a game was not running, a test did it: " +
                    string.Join("; ", changed)));
        }
    }
}

public sealed class FolderIsolationTests(ITestOutputHelper output)
{
    [Fact]
    public void Uses_only_disposable_folders()
    {
        var folders = DisposableFolders.Resolve().Concat(new[] { "IRONY_STEAM_ROOT", "IRONY_GAME_DATA_PARENT",
            "IRONY_ENGINE_DIAGNOSTICS_ROOT", "IRONY_LEGACY_PROFILE_ROOT" }.Select(Environment.GetEnvironmentVariable));
        Assert.All(folders, path =>
        {
            output.WriteLine(path);
            Assert.True(DisposableFolders.Inside(path), path);
        });
        Assert.DoesNotContain(DisposableFolders.Real, DisposableFolders.Inside);
    }
}
#endif
