using System;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Serialization;
using IronyModManager.Models.Common;
using IronyModManager.Services.Common;

namespace IronyModManager.Application;

public sealed record GameDraft([property: JsonRequired] string Executable, [property: JsonRequired] string Data,
    [property: JsonRequired] string Custom, [property: JsonRequired] string Arguments,
    [property: JsonRequired] bool CloseAfterLaunch, [property: JsonRequired] bool RefreshDescriptors);

public sealed record GameContext(Guid WorkspaceId, string Stamp, string ActiveGameId, string Selection,
    GameDraft Draft, GameDraft Effective, GameDraft Defaults, string OverrideDirectory, string Installation);

public sealed record GameOutcome(string Status, GameContext Context, GameDraft Candidate = null, bool Rescan = false, string Problem = null);

public sealed partial class GameWorkspace
{
    private long transition;

    public GameOutcome ReadContext(DiscoveryRoot root, string folder = null, string expected = null, bool dataPicker = false)
    {
        lock (selectionLock)
        {
            var context = Context(root, out var game);
            if (folder == null) return new("ok", context);
            if (context.Stamp != expected) return new("stale", context);
            if (game == null || !Absolute(folder) || !Directory.Exists(folder)) return new("invalid", context);
            if (dataPicker)
            {
                return new("ok", context, context.Draft with { Data = DataFolder(folder) });
            }
            var candidate = games.GetGameSettingsFromJson(game, folder);
            if (candidate == null) return new("invalid", context);
            return new("ok", context, context.Draft with
            {
                Executable = candidate.ExecutableLocation ?? "",
                Data = candidate.UserDirectory ?? "",
                Arguments = candidate.LaunchArguments ?? ""
            });
        }
    }

    public GameOutcome ChangeGame(string stamp, string gameId, GameDraft draft, DiscoveryRoot root, Action beginCommit,
        bool pickedData = false, bool askCustom = false, string fill = null)
    {
        lock (selectionLock)
        {
            var before = Context(root, out var active);
            if (before.Stamp != stamp) return new("stale", before);
            if (string.IsNullOrWhiteSpace(gameId) || gameId.Length > 64) return new("invalid", before);

            if (!Drain()) return new("failed", before, Problem: "pending");
            var selecting = draft == null;
            var target = selecting ? games.GetWorkspaceGames().Games.SingleOrDefault(x => x.Game.Abrv == gameId)?.Game : active;
            if (target == null || target.Abrv != gameId) return new("invalid", before);
            var sources = SourceKey(target);
            if (selecting)
            {
                if (before.ActiveGameId == gameId) return new("unchanged", before);
            }
            else
            {
                if (pickedData && Absolute(draft.Data)) draft = draft with { Data = DataFolder(draft.Data) };
                draft = Fill(draft, before, target, fill);
                if (draft == before.Draft) return new("unchanged", before);
                // Saved arguments need a saved executable. As in v1, store the detected one with them.
                if (draft.Executable == "" && !string.IsNullOrEmpty(draft.Arguments) &&
                    (draft.Arguments != before.Draft.Arguments || before.Draft.Executable != ""))
                    draft = draft with { Executable = before.Defaults.Executable };
                if (!Valid(draft, before) || draft.RefreshDescriptors && !target.HasDescriptorFiles) return new("invalid", before);
                if (askCustom && draft.Custom != before.Draft.Custom && MayHoldFiles(before.Draft.Custom)) return new("confirm", before);
                // The effective model is detached. Never persist diagnostic root overrides.
                target.ExecutableLocation = draft.Executable;
                target.UserDirectory = draft.Data;
                target.CustomModDirectory = draft.Custom;
                target.LaunchArguments = draft.Arguments;
                target.CloseAppAfterGameLaunch = draft.CloseAfterLaunch;
                // An imported value stays stored but has no effect without descriptor files.
                if (target.HasDescriptorFiles) target.RefreshDescriptors = draft.RefreshDescriptors;
            }

            beginCommit();
            bool saved;
            try
            {
                saved = selecting ? games.SaveActivePreference(target) : games.SaveConfiguration(target);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                var current = Context(root, out _);
                return new(current.Stamp == before.Stamp ? "failed" : "unconfirmed", current, Problem: ex.SaveProblem());
            }
            if (!saved)
            {
                var current = Context(root, out _);
                return new(current.Stamp == before.Stamp ? "failed" : "unconfirmed", current);
            }

            RetireGameContext();
            if (selecting) history.Clear();
            // Compare the folders in use. A different executable can bring another launcher data folder,
            // and an explicit path can equal the automatic one.
            // If they cannot be read back, assume a change unless the draft rules it out.
            GameContext after = null;
            var sourcesChanged = !selecting && (draft.Data != before.Draft.Data || draft.Custom != before.Draft.Custom ||
                draft.Data == "" && draft.Executable != before.Draft.Executable);
            try
            {
                after = Context(root, out var configured);
                sourcesChanged = !selecting && (configured?.Type != target.Type || SourceKey(configured) != sources);
            }
            finally
            {
                if (selecting || sourcesChanged) InvalidateInstalled();
                if (sourcesChanged)
                {
                    mods.InvalidateInstalledMods(target);
                    // As in v1, a changed folder replaces any earlier lock. Only the complete check of the new
                    // folders can release this one.
                    changedFolders[target.Type] = safety.BeginRevalidation(target, "Workspace sources changed");
                }
            }

            return new(after.ActiveGameId == gameId && (selecting || after.Draft == draft) ? "changed" : "unconfirmed", after, Rescan: selecting || sourcesChanged);
        }
    }

    // As in v1, choosing the mod folder itself means the data folder above it.
    private string DataFolder(string folder)
    {
        var path = Path.TrimEndingDirectorySeparator(folder);
        return Path.GetFileName(path) is IronyModManager.Shared.Constants.ModDirectory or IronyModManager.Shared.Constants.JsonModDirectory
            ? Path.GetDirectoryName(path) : path;
    }

    // As in v1, a chosen executable brings its launch options when they are empty and keeps the data folder in use.
    // Resetting the options returns to those of the executable, also when Irony found no installation itself.
    private GameDraft Fill(GameDraft draft, GameContext before, IGame game, string fill)
    {
        if (fill is not ("executable" or "arguments") || !Absolute(draft.Executable)) return draft;
        string arguments;
        try
        {
            game.ExecutableLocation = draft.Executable;
            arguments = games.GetDefaultGameSettings(game).LaunchArguments ?? "";
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // The launcher settings of that executable cannot be read, so it has no known options.
            arguments = "";
        }

        if (fill == "arguments") return draft with { Arguments = arguments };
        return draft with
        {
            Arguments = string.IsNullOrEmpty(draft.Arguments) ? arguments : draft.Arguments,
            Data = string.IsNullOrEmpty(draft.Data) ? before.Effective.Data : draft.Data
        };
    }

    // Irony does not move the mods of the previous custom folder. As in v1, only an existing folder with a file
    // matters. A folder that cannot be read may hold some.
    private bool MayHoldFiles(string folder)
    {
        if (string.IsNullOrWhiteSpace(folder)) return false;
        try
        {
            // Directory.Exists is also false for a folder without access.
            if (!File.GetAttributes(folder).HasFlag(FileAttributes.Directory)) return false;
        }
        catch (Exception ex) when (ex is FileNotFoundException or DirectoryNotFoundException)
        {
            return false;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Security.SecurityException or ArgumentException)
        {
            return true;
        }
        try
        {
            return Directory.EnumerateFiles(folder, "*", new EnumerationOptions
            {
                RecurseSubdirectories = true, IgnoreInaccessible = false, AttributesToSkip = 0
            }).Any();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Security.SecurityException or ArgumentException)
        {
            return true;
        }
    }

    private void RetireGameContext()
    {
        transition++;
        library = null;
        projection = null;
    }

    // Snapshot and installed reads can also observe a launcher-derived context change.
    private GameCatalog ObserveCatalog(DiscoveryRoot root)
    {
        var catalog = games.GetWorkspaceGames();
        if (library != null) Context(root, out _, catalog);
        return catalog;
    }

    private GameContext Context(DiscoveryRoot root, out IGame game, GameCatalog catalog = null)
    {
        catalog ??= games.GetWorkspaceGames();
        var entry = catalog.Games.SingleOrDefault(e => e.Game.IsSelected);
        game = entry?.Game;
        var saved = entry?.Saved;
        var draft = game == null ? null : new GameDraft(saved?.ExecutableLocation ?? "", saved?.UserDirectory ?? "",
            saved?.CustomModDirectory ?? "", saved?.LaunchArguments ?? "", saved?.CloseAppAfterGameLaunch ?? true,
            saved?.RefreshDescriptors == true && game.HasDescriptorFiles);
        var effective = game == null ? null : new GameDraft(game.ExecutableLocation ?? "", game.UserDirectory ?? "",
            game.CustomModDirectory ?? "", game.LaunchArguments ?? "", game.CloseAppAfterGameLaunch, game.RefreshDescriptors && game.HasDescriptorFiles);
        var defaults = game == null ? null : games.RegisteredDefaults(game);
        var reset = defaults == null ? null : new GameDraft(defaults.ExecutableLocation ?? "", defaults.UserDirectory ?? "", "", defaults.LaunchArguments ?? "", true, false);
        var stamp = Convert.ToHexString(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(
            new { workspaceId, transition, catalog.SavedGame, draft, effective, reset, root })));
        // Retire selection intent on an observed external A-B-A context transition too.
        if (library != null && library.Stamp != stamp)
        {
            if (!Drain()) throw new DiscoveryException("unavailable", "Working state pending.");
            library = null;
            projection = null;
        }
        return new(workspaceId, stamp, game?.Abrv, game != null ? "active" : string.IsNullOrEmpty(catalog.SavedGame) ? "unset" : "unknown",
            draft, effective, reset, game != null && game.Abrv.Equals(root?.Game, StringComparison.OrdinalIgnoreCase) ? root.Directory : null,
            game?.BaseSteamGameDirectory);
    }

    private bool Valid(GameDraft draft, GameContext context)
    {
        var old = context.Draft;
        if (draft.Arguments is null or { Length: > 4096 } || draft.Arguments.Any(char.IsControl)) return false;
        if (draft.Executable != old.Executable && draft.Executable != "" &&
            (!Absolute(draft.Executable) || Directory.Exists(draft.Executable))) return false;
        if (draft.Executable == "" && draft.Arguments != "" &&
            (draft.Arguments != old.Arguments || old.Executable != "")) return false;
        return DirectoryCandidate(draft.Data, old.Data) && DirectoryCandidate(draft.Custom, old.Custom);
    }

    private bool DirectoryCandidate(string value, string old) =>
        value == old || value == "" || Absolute(value) && !File.Exists(value);

    private bool Absolute(string path)
    {
        if (path is not { Length: > 0 and <= 4096 } || !Path.IsPathFullyQualified(path) ||
            path.Any(char.IsControl) || path.IndexOfAny(Path.GetInvalidPathChars()) >= 0) return false;
        if (OperatingSystem.IsWindows() && (path.IndexOfAny(['*', '?']) >= 0 || path.IndexOf(':', 2) >= 0)) return false;
        try { _ = Path.GetFullPath(path); return true; }
        catch (Exception ex) when (ex is ArgumentException or IOException or NotSupportedException) { return false; }
    }
}
