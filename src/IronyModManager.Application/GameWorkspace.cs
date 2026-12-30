using System;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using IronyModManager.Models.Common;
using IronyModManager.Services.Common;

namespace IronyModManager.Application;

public sealed record ActiveGameContext(string GameId, string GameType, bool HasAbsoluteDataDirectory, bool Locked);

public enum GameSelectionStatus
{
    Changed,
    Unchanged,
    UnknownGame,
    SelectionFailed
}

public sealed record GameSelectionResult(GameSelectionStatus Status, ActiveGameContext ActiveGame);

public sealed record DiscoveryRoot(string Game, string Directory);

public sealed record ModDiscovery(string Game, bool Authoritative, bool Locked, IMod[] Mods);

public sealed class DiscoveryException(string code, string message) : ArgumentException(message)
{
    public string Code { get; } = code;
}

/// <summary>Coordinates the game workspace for one application host.</summary>
public sealed partial class GameWorkspace(IGameService games, IModService mods, IGameStateSafetyService safety, IModCollectionService collections)
{
    private readonly Lock selectionLock = new();

    public IGame[] GetGames()
    {
        lock (selectionLock)
        {
            // games.list and mods.discover must observe the same effective catalog
            // as workspace.inspect, including the host's diagnostic root in its stamp.
            return library == null ? games.Get().ToArray()
                : ObserveCatalog(library.Root).Games.Select(entry => entry.Game).ToArray();
        }
    }

    public ActiveGameContext GetActiveGame()
    {
        lock (selectionLock)
        {
            if (library == null) return Describe(games.GetSelected());
            Context(library.Root, out var game);
            return Describe(game);
        }
    }

    /// <summary>
    /// The log of errors that the selected game writes, or null. V1 always looks in the default folder.
    /// V2 looks in the data folder that is set for the game. Only a real log file is named.
    /// </summary>
    public string FindErrorLog()
    {
        lock (selectionLock)
        {
            IGame game;
            if (library == null) game = games.GetSelected();
            else Context(library.Root, out game);
            if (string.IsNullOrWhiteSpace(game?.UserDirectory)) return null;
            try
            {
                var file = new FileInfo(Path.Combine(game.UserDirectory, Shared.Constants.GamesTypes.LogLocation));
                return file.Exists && file.LinkTarget == null && file.Extension.Equals(".log", StringComparison.OrdinalIgnoreCase)
                    ? file.FullName : null;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return null; }
        }
    }

    public GameSelectionResult SelectGame(string gameId)
    {
        lock (selectionLock)
        {
            var available = GetGames();
            var requested = FindGame(available, gameId);
            var active = games.GetSelected();
            if (requested == null)
            {
                return new(GameSelectionStatus.UnknownGame, Describe(active));
            }
            if (requested.Type == active?.Type)
            {
                return new(GameSelectionStatus.Unchanged, Describe(active));
            }

            // The service mutates the supplied models before saving. Always observe the
            // actual preference through the service instead of publishing those models.
            // The legacy service can persist settings before the preference. Retire
            // reviewed commands even if the second write throws or returns false.
            RetireGameContext();
            history.Clear();
            InvalidateInstalled();
            var saved = games.SetSelected(available, requested);
            active = games.GetSelected();
            return new(saved && active?.Type == requested.Type
                ? GameSelectionStatus.Changed
                : GameSelectionStatus.SelectionFailed, Describe(active));
        }
    }

    public async Task<ModDiscovery> DiscoverModsAsync(string gameId, DiscoveryRoot root, CancellationToken cancellationToken)
    {
        var selected = FindGame(GetGames(), gameId)
            ?? throw new DiscoveryException("unknownGame", $"Unsupported game '{gameId}'. Run 'games' for registered IDs.");
        ApplyRoot(selected, root);
        if (!HasAbsoluteDataDirectory(selected))
        {
            throw new DiscoveryException("gameDirectoryUnavailable", "The game does not have an absolute data directory.");
        }
        cancellationToken.ThrowIfCancellationRequested();
        if (requireAdmission)
        {
            var current = await InspectAsync(selected.Abrv, true, root, cancellationToken);
            lock (selectionLock)
            {
                if (installed == null && current.Discovery is { Authoritative: false })
                    return new(selected.Abrv, false, safety.IsLocked(selected), []);
                if (installed?.Revision != current.Revision) throw new DiscoveryException("unavailable", "Discovery unavailable.");
                return new(selected.Abrv, installed.Authoritative, safety.IsLocked(selected), installed.Mods.ToArray());
            }
        }
        InvalidateInstalled();
        PrepareDiscovery(selected);
        var result = await mods.RefreshInstalledModsReadOnlyAsync(selected);
        cancellationToken.ThrowIfCancellationRequested();
        return new(selected.Abrv, result.IsAuthoritative, safety.IsLocked(selected), result.Mods.ToArray());
    }

    private ActiveGameContext Describe(IGame game)
    {
        return game == null
            ? null
            : new(game.Abrv, game.Type, HasAbsoluteDataDirectory(game), safety.IsLocked(game));
    }

    private static IGame FindGame(IGame[] available, string gameId) =>
        available.SingleOrDefault(game => game.Abrv.Equals(gameId, StringComparison.OrdinalIgnoreCase));

    private static bool HasAbsoluteDataDirectory(IGame game) =>
        !string.IsNullOrEmpty(game.UserDirectory) && Path.IsPathFullyQualified(game.UserDirectory);
}
