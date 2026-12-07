using System;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Castle.DynamicProxy;
using IronyModManager.Localization;
using IronyModManager.Models.Common;
using IronyModManager.Services.Common;
using IronyModManager.Storage.Common;

namespace IronyModManager.Headless;

internal sealed record DiscoveryRoot(string Game, string Directory);
internal sealed record ModDiscovery(string Game, bool Authoritative, bool Locked, IMod[] Mods);

internal sealed class EngineOperations
{
    private readonly IGameService games;
    private readonly IModService mods;
    private readonly IGameStateSafetyService safety;
    private readonly ILocalizationManager localization;

    public EngineOperations(EngineHost host)
    {
        games = host.Get<IGameService>();
        mods = host.Get<IModService>();
        safety = host.Get<IGameStateSafetyService>();
        host.Get<IStorageProvider>();
        host.Get<IModPatchCollectionService>();
        localization = host.Get<ILocalizationManager>();
        SafetyInterceptor = mods is IProxyTargetAccessor proxy && proxy.GetInterceptors()
            .Any(interceptor => interceptor.GetType().FullName == "IronyModManager.Services.GameStateSafetyInterceptor");
        if (!SafetyInterceptor)
        {
            throw new InvalidOperationException("The game-state safety interceptor was not composed.");
        }
    }

    public bool SafetyInterceptor { get; }

    public (string Game, string Mods, string Safety) ServiceTypes =>
        (ProxyUtil.GetUnproxiedType(games).FullName, ProxyUtil.GetUnproxiedType(mods).FullName,
            ProxyUtil.GetUnproxiedType(safety).FullName);

    public string LocalizedTitle => localization.GetResource("en", "App.Title");

    public IGame[] GetGames() => games.Get().ToArray();

    public async Task<ModDiscovery> DiscoverModsAsync(string gameId, DiscoveryRoot root, CancellationToken cancellationToken,
        bool requireExistingGeneratedDirectory = false)
    {
        var selected = GetGames().SingleOrDefault(game => game.Abrv.Equals(gameId, StringComparison.OrdinalIgnoreCase))
            ?? throw new DiscoveryException("unknownGame", $"Unsupported game '{gameId}'. Run 'games' for registered IDs.");
        if (root != null && selected.Abrv.Equals(root.Game, StringComparison.OrdinalIgnoreCase))
        {
            selected.UserDirectory = root.Directory;
            selected.CustomModDirectory = string.Empty;
            selected.WorkshopDirectory = [];
        }

        if (string.IsNullOrEmpty(selected.UserDirectory) || !Path.IsPathFullyQualified(selected.UserDirectory))
        {
            throw new DiscoveryException("gameDirectoryUnavailable", "The game does not have an absolute data directory.");
        }

        // Preserve the standalone CLI error when its generated descriptor directory is absent.
        if (requireExistingGeneratedDirectory && selected.ModDescriptorType != ModDescriptorType.DescriptorMod &&
            !Directory.Exists(Path.Combine(selected.UserDirectory, Shared.Constants.JsonModDirectory)))
        {
            throw new DiscoveryException("gameDirectoryUnavailable", "Read-only discovery requires an existing generated descriptor directory.");
        }

        cancellationToken.ThrowIfCancellationRequested();
        var result = await mods.RefreshInstalledModsReadOnlyAsync(selected);
        cancellationToken.ThrowIfCancellationRequested();
        return new(selected.Abrv, result.IsAuthoritative, safety.IsLocked(selected), result.Mods.ToArray());
    }
}

internal sealed class DiscoveryException(string code, string message) : ArgumentException(message)
{
    public string Code { get; } = code;
}
