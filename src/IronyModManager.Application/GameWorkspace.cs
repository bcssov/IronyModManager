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
public sealed class GameWorkspace(IGameService games, IModService mods, IGameStateSafetyService safety)
{
    private readonly Lock selectionLock = new();

    public IGame[] GetGames()
    {
        lock (selectionLock)
        {
            return games.Get().ToArray();
        }
    }

    public ActiveGameContext GetActiveGame()
    {
        lock (selectionLock)
        {
            return Describe(games.GetSelected());
        }
    }

    public GameSelectionResult SelectGame(string gameId)
    {
        lock (selectionLock)
        {
            var available = games.Get().ToArray();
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
            var saved = games.SetSelected(available, requested);
            active = games.GetSelected();
            return new(saved && active?.Type == requested.Type
                ? GameSelectionStatus.Changed
                : GameSelectionStatus.SelectionFailed, Describe(active));
        }
    }

    public async Task<ModDiscovery> DiscoverModsAsync(string gameId, DiscoveryRoot root, CancellationToken cancellationToken,
        bool requireExistingGeneratedDirectory = false)
    {
        var selected = FindGame(GetGames(), gameId)
            ?? throw new DiscoveryException("unknownGame", $"Unsupported game '{gameId}'. Run 'games' for registered IDs.");
        if (root != null && selected.Abrv.Equals(root.Game, StringComparison.OrdinalIgnoreCase))
        {
            selected.UserDirectory = root.Directory;
            selected.CustomModDirectory = string.Empty;
            selected.WorkshopDirectory = [];
        }
        if (!HasAbsoluteDataDirectory(selected))
        {
            throw new DiscoveryException("gameDirectoryUnavailable", "The game does not have an absolute data directory.");
        }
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
