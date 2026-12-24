using IronyModManager.Application;
using System;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading;
using IronyModManager.Headless.Ipc;
using System.Threading.Tasks;
using IronyModManager.Headless.Migration;

namespace IronyModManager.Headless;

internal sealed class Program
{
    private const string Usage = "Usage: IronyModManager.Headless [--help | --version | games [--profile-root PATH] [--steam-root PATH] | discover-mods GAME GAME-DATA [--profile-root PATH] [--steam-root PATH] | " + MigrationPreviewCommand.Usage + " | " + ProfileMigrationCommand.Usage + " | " + IpcCommand.Usage + "]";

    public static async Task<int> Main(string[] args)
    {
        if (args.Length == 0 || args is ["--help"])
        {
            Console.WriteLine(Usage);
            return 0;
        }

        if (args is ["--version"])
        {
            Console.WriteLine(ThisAssembly.AssemblyInformationalVersion);
            return 0;
        }

        var ipc = args[0] == "ipc";
        using var protocolOutput = ipc ? Console.OpenStandardOutput() : null;
        if (ipc)
        {
            Console.SetOut(Console.Error);
        }
        using var logging = new EngineLogging(ipc);

        try
        {
            if (args[0] == "migration-preview")
            {
                return new MigrationPreviewCommand().Execute(args[1..]);
            }

            if (args[0] == "migrate-profile")
            {
                return new ProfileMigrationCommand().Execute(args[1..]);
            }

            var command = Parse(args);
            var profilePath = Path.Combine(command.ProfileRoot, ProfileMigration.ProfileDirectoryName);
            if (ipc)
            {
                return await new IpcCommand().RunAsync(protocolOutput, profilePath, command.SteamRoot, command.DiscoveryRoot);
            }

            using var host = new EngineHost(profilePath, command.SteamRoot);
            var operations = new EngineOperations(host);
            var types = operations.ServiceTypes;
            var engines = new { game = types.Game, mods = types.Mods, safety = types.Safety };
            var hasSafetyInterceptor = operations.SafetyInterceptor;
            if (command.Game == null)
            {
                Console.WriteLine(JsonSerializer.Serialize(new
                {
                    profilePath,
                    engines,
                    safetyInterceptor = hasSafetyInterceptor,
                    localizedTitle = operations.LocalizedTitle,
                    games = operations.Workspace.GetGames().Select(game => new { game.Abrv, game.Name })
                }));
                return 0;
            }

            var result = await operations.Workspace.DiscoverModsAsync(command.Game, command.DiscoveryRoot, CancellationToken.None);
            Console.WriteLine(JsonSerializer.Serialize(new
            {
                profilePath,
                engines,
                safetyInterceptor = hasSafetyInterceptor,
                game = result.Game,
                authoritative = result.Authoritative,
                locked = result.Locked,
                mods = result.Mods.Select(mod => new { mod.Name, mod.DescriptorFile })
            }));
            return result.Authoritative ? 0 : 1;
        }
        catch (Exception ex)
        {
            new EngineLogger().Fatal(ex, ipc ? "IPC engine startup or shutdown failed: " + ex.GetType().Name : ex.Message);
            return 1;
        }
    }

    private static Command Parse(string[] args)
    {
        if (args[0] is not ("games" or "ipc") && (args[0] != "discover-mods" || args.Length < 3))
        {
            throw new ArgumentException(Usage);
        }

        var discoversMods = args[0] == "discover-mods";
        var profileRoot = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        string steamRoot = null;
        var root = discoversMods ? new DiscoveryRoot(args[1], RequireAbsolutePath(args[2])) : null;
        for (var index = discoversMods ? 3 : 1; index < args.Length; index += 2)
        {
            if (index + 1 >= args.Length)
            {
                throw new ArgumentException(Usage);
            }

            switch (args[index])
            {
                case "--profile-root":
                    profileRoot = RequireAbsolutePath(args[index + 1]);
                    break;
                case "--steam-root":
                    steamRoot = RequireSteamRoot(args[index + 1]);
                    break;
                case "--game-data" when args[0] == "ipc" && root == null && index + 2 < args.Length:
                    root = new DiscoveryRoot(args[index + 1], RequireAbsolutePath(args[index + 2]));
                    index++;
                    break;
                default:
                    throw new ArgumentException(Usage);
            }
        }

        return new Command(RequireAbsolutePath(profileRoot), steamRoot, discoversMods ? args[1] : null,
            root);
    }

    // A missing folder must not silently become the installed Steam.
    internal static string RequireSteamRoot(string path)
    {
        var steamRoot = RequireAbsolutePath(path);
        if (!Directory.Exists(steamRoot))
        {
            throw new DirectoryNotFoundException(steamRoot);
        }

        return steamRoot;
    }

    private static string RequireAbsolutePath(string path)
    {
        if (!Path.IsPathFullyQualified(path))
        {
            throw new ArgumentException($"An absolute path is required: '{path}'.");
        }

        return Path.GetFullPath(path);
    }

    private sealed record Command(string ProfileRoot, string SteamRoot, string Game, DiscoveryRoot DiscoveryRoot);
}
