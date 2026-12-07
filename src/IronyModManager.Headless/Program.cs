using System;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading.Tasks;
using Castle.DynamicProxy;
using IronyModManager.Headless.Migration;
using IronyModManager.Localization;
using IronyModManager.Models.Common;
using IronyModManager.Services.Common;
using IronyModManager.Shared;
using IronyModManager.Storage.Common;

namespace IronyModManager.Headless;

internal sealed class Program
{
    private const string Usage = "Usage: IronyModManager.Headless [--help | --version | games [--profile-root PATH] [--steam-root PATH] | discover-mods GAME GAME-DATA [--profile-root PATH] [--steam-root PATH] | " + MigrationPreviewCommand.Usage + " | " + ProfileMigrationCommand.Usage + "]";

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
            using var host = new EngineHost(profilePath, command.SteamRoot);

            var gameService = host.Get<IGameService>();
            var modService = host.Get<IModService>();
            var safety = host.Get<IGameStateSafetyService>();
            host.Get<IStorageProvider>();
            host.Get<IModPatchCollectionService>();
            var localization = host.Get<ILocalizationManager>();
            var games = gameService.Get().ToArray();
            var hasSafetyInterceptor = modService is IProxyTargetAccessor proxy && proxy.GetInterceptors()
                .Any(interceptor => interceptor.GetType().FullName == "IronyModManager.Services.GameStateSafetyInterceptor");
            if (!hasSafetyInterceptor)
            {
                throw new InvalidOperationException("The game-state safety interceptor was not composed.");
            }

            var engines = new
            {
                game = ProxyUtil.GetUnproxiedType(gameService).FullName,
                mods = ProxyUtil.GetUnproxiedType(modService).FullName,
                safety = ProxyUtil.GetUnproxiedType(safety).FullName
            };

            if (command.Game == null)
            {
                Console.WriteLine(JsonSerializer.Serialize(new
                {
                    profilePath,
                    engines,
                    safetyInterceptor = hasSafetyInterceptor,
                    localizedTitle = localization.GetResource("en", "App.Title"),
                    games = games.Select(game => new { game.Abrv, game.Name })
                }));
                return 0;
            }

            var selected = games.SingleOrDefault(game => game.Abrv.Equals(command.Game, StringComparison.OrdinalIgnoreCase))
                ?? throw new ArgumentException($"Unsupported game '{command.Game}'. Run 'games' for registered IDs.");
            selected.UserDirectory = command.GameData;
            selected.CustomModDirectory = string.Empty;
            selected.WorkshopDirectory = [];

            // Refresh can initialize a generated descriptor directory for some games. This CLI only reads existing inputs.
            if (selected.ModDescriptorType != ModDescriptorType.DescriptorMod &&
                !Directory.Exists(Path.Combine(selected.UserDirectory, Shared.Constants.JsonModDirectory)))
            {
                throw new ArgumentException("Read-only discovery requires an existing generated descriptor directory.");
            }

            var result = await modService.RefreshInstalledModsAsync(selected);
            Console.WriteLine(JsonSerializer.Serialize(new
            {
                profilePath,
                engines,
                safetyInterceptor = hasSafetyInterceptor,
                game = selected.Abrv,
                authoritative = result.IsAuthoritative,
                locked = safety.IsLocked(selected),
                mods = result.Mods.Select(mod => new { mod.Name, mod.DescriptorFile })
            }));
            return result.IsAuthoritative ? 0 : 1;
        }
        catch (Exception ex)
        {
            Console.Error.WriteLine(ex);
            return 1;
        }
    }

    private static Command Parse(string[] args)
    {
        if (args[0] != "games" && (args[0] != "discover-mods" || args.Length < 3))
        {
            throw new ArgumentException(Usage);
        }

        var discoversMods = args[0] == "discover-mods";
        var profileRoot = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        string steamRoot = null;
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
                    steamRoot = RequireAbsolutePath(args[index + 1]);
                    if (!Directory.Exists(steamRoot))
                    {
                        throw new DirectoryNotFoundException(steamRoot);
                    }
                    break;
                default:
                    throw new ArgumentException(Usage);
            }
        }

        return new Command(RequireAbsolutePath(profileRoot), steamRoot, discoversMods ? args[1] : null,
            discoversMods ? RequireAbsolutePath(args[2]) : null);
    }

    private static string RequireAbsolutePath(string path)
    {
        if (!Path.IsPathFullyQualified(path))
        {
            throw new ArgumentException($"An absolute path is required: '{path}'.");
        }

        return Path.GetFullPath(path);
    }

    private sealed record Command(string ProfileRoot, string SteamRoot, string Game, string GameData);
}
