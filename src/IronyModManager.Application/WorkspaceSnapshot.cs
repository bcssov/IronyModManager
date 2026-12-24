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
    string Installation, bool HasArguments, DiscoverySources Sources, bool CanRefresh, bool DescriptorFiles);

public sealed record WorkspaceDiscovery(bool Authoritative, bool Cached, int Total, string[] Preview, bool Synchronizing = false, int? DuplicateNames = null);

public sealed partial class GameWorkspace
{
    private readonly Guid workspaceId = Guid.NewGuid();
    private long revision;

    // A null inspection is identity-only. Never scan games just to restore the picker.
    public async Task<WorkspaceSnapshot> InspectAsync(string gameId, bool refresh, DiscoveryRoot root, CancellationToken token, bool recheck = false, long? replacing = null,
        string preparationStamp = null, Action beginCommit = null)
    {
        token.ThrowIfCancellationRequested();
        GameCatalog catalog;
        long observation;
        long generation;
        lock (selectionLock)
        {
            if (replacing != null && installed?.Revision != replacing)
                throw new DiscoveryException("expired", "Retired recovery.");
            catalog = ObserveCatalog(root);
            if (beginCommit != null && (!requireAdmission || !refresh || recheck || replacing != null ||
                string.IsNullOrEmpty(gameId) || Context(root, out var selectedGame, catalog).Stamp != preparationStamp ||
                selectedGame?.Abrv != gameId))
                throw new DiscoveryException("expired", "Workspace preparation superseded.");
            observation = ++revision;
            if (refresh || installed != null && (!installed.IsGame(gameId) || installed.Root != root))
            {
                RetireSources();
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
        // A committed configuration change can prepare its new source while the
        // exact configuration lock is current. The following scan cannot unlock it.
        var configurationLock = beginCommit != null ? safety.GetLock(game) : null;
        if (configurationLock != null && safety.IsCurrentRevalidation(game, configurationLock))
            recheck = true;

        // Only an explicit active-game command may bootstrap. A root lost during
        // this session must still surface as missing, not as a new empty catalog.
        if (beginCommit != null && eligible && sources is { Data: "available", Descriptors: "missing" })
        {
            bool first;
            lock (selectionLock)
                first = !cacheSources.TryGetValue(game.Type, out var previous) || previous != SourceKey(game);
            if (first)
            {
                void Authorize()
                {
                    lock (selectionLock)
                    {
                        token.ThrowIfCancellationRequested();
                        if (generation != inspectionGeneration || Context(root, out var current).Stamp != preparationStamp ||
                            current?.Abrv != gameId)
                            throw new DiscoveryException("expired", "Workspace preparation superseded.");
                        ApplyRoot(current, root);
                        if (SourceKey(current) != SourceKey(game))
                            throw new DiscoveryException("expired", "Sources changed.");
                        beginCommit();
                    }
                }

                await mods.PrepareStandardDirectoryAsync(game, catalogProfile, configurationLock, Authorize);
                sources = mods.InspectSources(game);
            }
        }
        var executable = game.ExecutableLocation;
        var launch = entry.SteamLaunch ? "steam" : string.IsNullOrWhiteSpace(executable) ? "unset" :
            !Path.IsPathFullyQualified(executable) || executable.IndexOfAny(Path.GetInvalidPathChars()) >= 0 ? "invalid" :
            File.Exists(executable) ? "available" : "missing";
        var installation = launch is "available" or "missing" ? Path.GetDirectoryName(executable) : game.BaseSteamGameDirectory;
        var location = string.IsNullOrWhiteSpace(installation) ? "unset" : !Path.IsPathFullyQualified(installation) ? "invalid" :
            Directory.Exists(installation) ? "available" : "missing";
        var configuration = new WorkspaceConfiguration(entry.HasSettings, overridden, launch, location,
            !string.IsNullOrWhiteSpace(game.LaunchArguments), sources, eligible, game.HasDescriptorFiles);

        token.ThrowIfCancellationRequested();
        WorkspaceDiscovery discovery = null;
        InstalledModsResult scanned = null;
        if (refresh && eligible)
        {
            PrepareDiscovery(game);
            var result = scanned = catalogProfile != null
                ? await mods.InspectCatalogAsync(game, catalogProfile, recheck, token)
                : recheck ? await mods.RecheckSourcesAsync(game) : await mods.RefreshInstalledModsReadOnlyAsync(game);
            token.ThrowIfCancellationRequested();
            // The service returns a materialized collection. Bound both the row count
            // and the escaped UTF-16 input independently of the size of that collection.
            var preview = result.Mods.Take(50).Select(mod =>
            {
                var label = string.IsNullOrWhiteSpace(mod.Name) ? mod.DescriptorFile ?? string.Empty : mod.Name;
                if (label.Length <= 256) return label;
                return label[..(char.IsHighSurrogate(label[254]) ? 254 : 255)] + "…";
            }).ToArray();
            discovery = new(result.IsAuthoritative, result.FromCache, result.Mods.Count(), preview,
                DuplicateNames: result.IsAuthoritative && !result.FromCache && result.DuplicateNames.Length > 0
                    ? result.DuplicateNames[^1].Group : null);
        }

        var reason = safety.GetLock(game)?.Reason.ToString();
        token.ThrowIfCancellationRequested();
        lock (selectionLock)
        {
            if (generation != inspectionGeneration) throw new DiscoveryException("expired", "Superseded reconciliation.");
            if (scanned != null)
            {
                if (scanned.IsAuthoritative || scanned.FromCache)
                {
                    working?.ApplyAliases(scanned.Mods);
                    installed = new InstalledDataset(game, observation, scanned, discovery.Total, reason, mods, root, SourceKey(game));
                }
                if (requireAdmission && active == game.Abrv)
                {
                    var current = Context(root, out var selected);
                    if (selected?.Abrv != game.Abrv) throw new DiscoveryException("expired", "Game changed.");
                    ApplyRoot(selected, root);
                    if (SourceKey(selected) != SourceKey(game)) throw new DiscoveryException("expired", "Sources changed.");
                    // A moved or restored data folder keeps its patches. The saved rows change, so read them again,
                    // but only after pending edits are durable. Members stay the same, and so does their Undo history.
                    var accepted = scanned.IsAuthoritative && reason == null && root == null && catalogProfile != null &&
                        !recoveryRequired && Drain() && collections.AcceptMovedPatches(selected, catalogProfile);
                    if (library?.Stamp != current.Stamp || accepted)
                    {
                        if (library?.Stamp != current.Stamp) history.Clear();
                        if (accepted)
                        {
                            // The profile already changed. A cancelled or failed read must not keep the old rows.
                            library = null;
                            projection = null;
                        }
                        library = ReadLibrary(current.Stamp, root, accepted ? CancellationToken.None : token);
                    }
                    if (library.Active != null)
                        projection = Resolve(library.Active, installed, scanned.IsAuthoritative ? "current" : "cached", token);
                    token.ThrowIfCancellationRequested();
                    reconciling = !scanned.IsAuthoritative && reason == null;
                }
                if (replacing != null)
                {
                    replacement = new(workspaceId, observation, active, selection, game.Abrv, configuration, reason, discovery);
                    Inventory = new(workspaceId, observation, ++sequence, new(0, 0, 0, false, !scanned.IsAuthoritative, 0, 0, 0, 0, 0, 0), true);
                    InventoryChanged?.Invoke();
                }
                if (scanned.IsAuthoritative) StartSources(installed, scanned.Census, game.Abrv, replacing != null);
            }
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
