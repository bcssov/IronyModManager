using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using IronyModManager.Models.Common;
using IronyModManager.Services.Common;

namespace IronyModManager.Application;

public sealed partial class GameWorkspace
{
    // The locks of changed folders whose check has not started yet, by game.
    private readonly Dictionary<string, GameStateLockInfo> changedFolders = new(StringComparer.OrdinalIgnoreCase);

    // Each folder change gets one check. A recheck, a returned source or another scan never unlocks the game.
    private GameStateLockInfo TakeFolderCheck(IGame game, GameStateLockInfo current)
    {
        lock (selectionLock)
        {
            if (catalogProfile == null || !changedFolders.Remove(game.Type, out var check)) return null;
            return ReferenceEquals(check, current) && safety.IsCurrentRevalidation(game, check) ? check : null;
        }
    }

    // Order as in v1: check the sources, register missing mods, scan everything. After a folder change the caller
    // reconciles the collections and then releases the lock. A failure replaces the lock with its real reason.
    // Without a folder change there is no lock to release. A mod that fails is named, and the rest goes on.
    private async Task<(InstalledModsResult Scan, bool Refused, InstallNote Note)> RegisterModsAsync(IGame game, DiscoveryRoot root, GameStateLockInfo check,
        long generation, string stamp, Action beginCommit, CancellationToken token)
    {
        var scan = await mods.InspectCatalogAsync(game, catalogProfile, true, token, check);
        if (!scan.IsAuthoritative || check == null && safety.IsLocked(game)) return (scan, false, null);
        var refused = false;
        InstallNote note = null;
        if (game.HasDescriptorFiles)
        {
            ReloadEffects effects;
            var locked = false;
            lock (selectionLock)
            {
                bool Current() => generation == inspectionGeneration;
                if (!Current() || Context(root, out var active).Stamp != stamp || active?.Type != game.Type)
                    throw new DiscoveryException("expired", "Folder check superseded.");
                ReloadEffects Install(string evidence) => mods.ReloadDescriptors(game, scan.Census, scan.Mods.ToArray(), [], evidence,
                    Current, _ => { }, token, revalidationLock: check);
                effects = Install(null);
                if (effects.Status == "planned" && effects.Create + effects.Update == 0 && effects.AccessFailure == null)
                    return (Finish(scan), false, check == null ? Quiet(effects.Note) : effects.Note);
                if (effects.Status == "planned" && effects.Create + effects.Update > 0)
                {
                    beginCommit();
                    effects = Install(effects.Evidence);
                }
                locked = check == null && LockRefusingFolder(game, effects);
            }

            token.ThrowIfCancellationRequested();
            if (check != null && effects.AccessFailure is { } reason)
            {
                safety.LockRevalidationFailure(game, check, reason,
                    reason == GameStateLockReason.WriteAccessFailure ? game.UserDirectory : "Read mod sources");
                return (scan, false, null);
            }

            if (locked)
                return (await mods.InspectCatalogAsync(game, catalogProfile, true, token), false, null);
            if (effects.Status == "planned") return (Finish(scan), false, Quiet(effects.Note));

            // Every other refusal needs a decision of the user, and a restart would unlock the game too.
            refused = effects.Status != "complete";
            note = effects.Note;
            scan = await mods.InspectCatalogAsync(game, catalogProfile, true, token, check);
        }

        // A lock that the second scan found says more than the installation that it stopped.
        return (Finish(scan), refused, note);

        InstalledModsResult Finish(InstalledModsResult result)
        {
            if (check != null && result.IsAuthoritative && !result.Census.RootsCurrent(game))
                safety.LockRevalidationFailure(game, check, GameStateLockReason.DiscoveryUnavailable, "Mod sources changed during the check");
            return result;
        }
    }

    // As in v1, a mod folder that cannot be written locks the game. One descriptor that cannot be written does not.
    private bool LockRefusingFolder(IGame game, ReloadEffects effects)
    {
        if (effects.AccessFailure != GameStateLockReason.WriteAccessFailure || mods.RefusingModFolder(game) is not { } folder) return false;
        safety.Lock(game, GameStateLockReason.WriteAccessFailure, folder);
        return true;
    }

    // Mods in several folders are no news while nothing was written, or every start would report them again.
    private static InstallNote Quiet(InstallNote note) =>
        note == null || note.Reason == null && note.Skipped == null && note.Invalid == null ? null
            : note with { Duplicates = [], DuplicateCount = 0 };
}
