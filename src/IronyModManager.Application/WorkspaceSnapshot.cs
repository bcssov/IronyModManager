using System;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using IronyModManager.Models.Common;
using IronyModManager.Services.Common;

namespace IronyModManager.Application;

public sealed record WorkspaceSnapshot(Guid WorkspaceId, long Revision, string ActiveGameId, string Selection,
    string GameId, WorkspaceConfiguration Configuration, string LockReason, WorkspaceDiscovery Discovery);

public sealed record WorkspaceConfiguration(bool HasSettings, bool DataOverride, string Executable,
    string Installation, bool HasArguments, DiscoverySources Sources, bool CanRefresh);

public sealed record WorkspaceDiscovery(bool Authoritative, bool Cached, int Total, string[] Preview, bool Synchronizing = false);

public sealed partial class GameWorkspace
{
    private readonly System.Collections.Generic.HashSet<string> openedCatalogs = new();
    private readonly Guid workspaceId = Guid.NewGuid();
    private long revision;

    // A null inspection is identity-only. Never scan games just to restore the picker.
    public async Task<WorkspaceSnapshot> InspectAsync(string gameId, bool refresh, DiscoveryRoot root, CancellationToken token, bool recheck = false)
    {
        token.ThrowIfCancellationRequested();
        GameCatalog catalog;
        long observation;
        long generation;
        lock (selectionLock)
        {
            catalog = ObserveCatalog(root);
            observation = ++revision;
            if (refresh || installed != null && (!installed.IsGame(gameId) || installed.Root != root))
            {
                installed = null;
                projection = null;
            }
            generation = ++inspectionGeneration;
        }

        var active = catalog.Games.FirstOrDefault(entry => entry.Game.IsSelected)?.Game.Abrv;
        var selection = active != null ? "active" : string.IsNullOrEmpty(catalog.SavedGame) ? "unset" : "unknown";
        token.ThrowIfCancellationRequested();
        if (gameId == null && !refresh)
        {
            return new(workspaceId, observation, active, selection, null, null, null, null);
        }

        var entry = catalog.Games.SingleOrDefault(item => item.Game.Abrv.Equals(gameId, StringComparison.OrdinalIgnoreCase))
            ?? throw new DiscoveryException("unknownGame", "Unknown inspection target.");
        var game = entry.Game;
        var overridden = ApplyRoot(game, root);
        var sources = mods.InspectSources(game);
        var eligible = sources.Data is "available" or "missing" or "unavailable" &&
            sources.Custom != "invalid" && sources.Workshop != "invalid";
        var executable = game.ExecutableLocation;
        var launch = entry.SteamLaunch ? "steam" : string.IsNullOrWhiteSpace(executable) ? "unset" :
            !Path.IsPathFullyQualified(executable) || executable.IndexOfAny(Path.GetInvalidPathChars()) >= 0 ? "invalid" :
            File.Exists(executable) ? "available" : "missing";
        var installation = launch is "available" or "missing" ? Path.GetDirectoryName(executable) : game.BaseSteamGameDirectory;
        var location = string.IsNullOrWhiteSpace(installation) ? "unset" : !Path.IsPathFullyQualified(installation) ? "invalid" :
            Directory.Exists(installation) ? "available" : "missing";
        var configuration = new WorkspaceConfiguration(entry.HasSettings, overridden, launch, location,
            !string.IsNullOrWhiteSpace(game.LaunchArguments), sources, eligible);

        token.ThrowIfCancellationRequested();
        WorkspaceDiscovery discovery = null;
        InstalledModsResult scanned = null;
        if (refresh && eligible)
        {
            PrepareDiscovery(game);
            bool warm;
            lock (selectionLock) warm = catalogProfile != null && !recheck && openedCatalogs.Add(SourceKey(game));
            var result = scanned = recheck ? await mods.RecheckSourcesAsync(game) :
                catalogProfile == null ? await mods.RefreshInstalledModsReadOnlyAsync(game) :
                await mods.InspectCatalogAsync(game, catalogProfile, warm, token);
            token.ThrowIfCancellationRequested();
            // The service returns a materialized collection. Bound both the row count
            // and the escaped UTF-16 input independently of the size of that collection.
            var preview = result.Mods.Take(50).Select(mod =>
            {
                var label = string.IsNullOrWhiteSpace(mod.Name) ? mod.DescriptorFile ?? string.Empty : mod.Name;
                if (label.Length <= 256) return label;
                return label[..(char.IsHighSurrogate(label[254]) ? 254 : 255)] + "…";
            }).ToArray();
            discovery = new(result.IsAuthoritative, result.FromCache, result.Mods.Count(), preview, warm && result.FromCache);
        }

        var reason = safety.GetLock(game)?.Reason.ToString();
        token.ThrowIfCancellationRequested();
        lock (selectionLock)
        {
            if (generation == inspectionGeneration && scanned != null && (scanned.IsAuthoritative || scanned.FromCache))
                installed = new InstalledDataset(game, observation, scanned, discovery.Total, reason, mods, root, SourceKey(game));
        }
        return new(workspaceId, observation, active, selection, game.Abrv, configuration, reason, discovery);
    }

    private bool ApplyRoot(IGame game, DiscoveryRoot root)
    {
        if (root == null || !game.Abrv.Equals(root.Game, StringComparison.OrdinalIgnoreCase)) return false;
        game.UserDirectory = root.Directory;
        game.CustomModDirectory = string.Empty;
        game.WorkshopDirectory = [];
        return true;
    }
}
