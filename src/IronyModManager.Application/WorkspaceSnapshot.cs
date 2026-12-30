using System;
using System.IO;
using System.Linq;
using System.Text.Json.Serialization;
using System.Threading;
using System.Threading.Tasks;
using IronyModManager.Models.Common;
using IronyModManager.Services.Common;

namespace IronyModManager.Application;

public sealed record WorkspaceSnapshot(Guid WorkspaceId, long Revision, string ActiveGameId, string Selection,
    string GameId, WorkspaceConfiguration Configuration, string LockReason, WorkspaceDiscovery Discovery,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string LockFolder = null,
    // Only when the data folder of the game does not exist: "new" for a game that Irony has never read, otherwise "known".
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string DataFolder = null,
    // The game is not locked, but its new or changed mods could not be registered automatically.
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)] bool InstallRefused = false,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] InstallNote InstallNote = null,
    // The files that this game can export and import.
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string[] FileFormats = null);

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
        var check = beginCommit != null && refresh && eligible ? TakeFolderCheck(game, configurationLock) : null;
        // The start, another game and Refresh add new mods first, as in v1. A locked game writes nothing.
        var register = check != null || beginCommit != null && refresh && eligible && configurationLock == null &&
            catalogProfile != null && game.HasDescriptorFiles;
        // Before the scan, because it can remove a registration that a crash or another program left.
        if (beginCommit != null && refresh && eligible && configurationLock == null && catalogProfile != null && !overridden)
        {
            collections.SettleKeptPatches(game, catalogProfile);
            keptCount = null;
        }
        var refused = false;
        InstallNote note = null;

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
        string dataFolder = null;
        if (refresh && eligible)
        {
            PrepareDiscovery(game);
            if (register)
                (scanned, refused, note) = await RegisterModsAsync(game, root, check, generation, preparationStamp, beginCommit, token);
            var result = scanned = register ? scanned : catalogProfile != null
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

        var restriction = safety.GetLock(game);
        token.ThrowIfCancellationRequested();
        lock (selectionLock)
        {
            if (generation != inspectionGeneration) throw new DiscoveryException("expired", "Superseded reconciliation.");
            // The lock of a finished check is released only after the collections are reconciled. The reconciliation
            // waits for pending saves, so it must not run inside the safety service, which those saves can ask too.
            var finishing = check != null && ReferenceEquals(restriction, check) && scanned is { IsAuthoritative: true };
            Publish(finishing ? null : restriction?.Reason.ToString());
            if (finishing && !safety.CompleteRevalidation(game, check))
                Publish((restriction = safety.GetLock(game))?.Reason.ToString());
            else if (finishing) restriction = null;
            if (restriction?.Reason == GameStateLockReason.ExpectedSourceMissing && scanned != null && active == game.Abrv &&
                restriction.Folder == game.UserDirectory)
                // A saved catalog proves an earlier read. A collection can also come from v1 or from another computer.
                dataFolder = !scanned.FromCache && library is { Entries.Length: 0 } ? "new" : "known";
        }
        return new(workspaceId, observation, active, selection, game.Abrv, configuration, restriction?.Reason.ToString(), discovery,
            restriction?.Folder, dataFolder, refused && restriction == null, restriction == null ? note : null,
            ((ICollectionFileService)collections).ListFormats(game));

        void Publish(string reason)
        {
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
                    var settled = scanned.IsAuthoritative && reason == null && root == null && catalogProfile != null &&
                        !recoveryRequired && Drain();
                    var accepted = settled && collections.AcceptMovedPatches(selected, catalogProfile, check);
                    if (settled) LinkPatches(selected, check);
                    if (library?.Stamp != current.Stamp || accepted)
                    {
                        if (accepted)
                        {
                            // The profile already changed. A cancelled or failed read must not keep the old rows.
                            library = null;
                            projection = null;
                        }
                        library = ReadLibrary(current.Stamp, root, accepted ? CancellationToken.None : token);
                        history.Keep(library.Active?.Info.Id);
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
