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

    // Order as in v1: check the sources, register missing mods, scan everything. The caller reconciles the
    // collections and then releases the lock. A failure replaces the lock with its real reason.
    private async Task<(InstalledModsResult Scan, bool Refused, InstallNote Note)> CheckFoldersAsync(IGame game, DiscoveryRoot root, GameStateLockInfo check,
        long generation, string stamp, Action beginCommit, CancellationToken token)
    {
        var scan = await mods.InspectCatalogAsync(game, catalogProfile, true, token, check);
        if (!scan.IsAuthoritative) return (scan, false, null);
        var refused = false;
        InstallNote note = null;
        if (game.HasDescriptorFiles)
        {
            ReloadEffects effects;
            lock (selectionLock)
            {
                bool Current() => generation == inspectionGeneration;
                if (!Current() || Context(root, out var active).Stamp != stamp || active?.Type != game.Type)
                    throw new DiscoveryException("expired", "Folder check superseded.");
                ReloadEffects Install(string evidence) => mods.ReloadDescriptors(game, scan.Census, scan.Mods.ToArray(), [], evidence,
                    Current, _ => { }, token, revalidationLock: check);
                effects = Install(null);
                if (effects.Status == "planned" && effects.Create + effects.Update == 0) return (Finish(scan), false, effects.Note);
                if (effects.Status == "planned")
                {
                    beginCommit();
                    effects = Install(effects.Evidence);
                }
            }

            token.ThrowIfCancellationRequested();
            if (effects.AccessFailure is { } reason)
            {
                safety.LockRevalidationFailure(game, check, reason,
                    reason == GameStateLockReason.WriteAccessFailure ? game.UserDirectory : "Read mod sources");
                return (scan, false, null);
            }

            // Every other refusal needs a decision of the user, and a restart would unlock the game too.
            refused = effects.Status != "complete";
            note = effects.Note;
            scan = await mods.InspectCatalogAsync(game, catalogProfile, true, token, check);
        }

        return (Finish(scan), refused, note);

        InstalledModsResult Finish(InstalledModsResult result)
        {
            if (result.IsAuthoritative && !result.Census.RootsCurrent(game))
                safety.LockRevalidationFailure(game, check, GameStateLockReason.DiscoveryUnavailable, "Mod sources changed during the check");
            return result;
        }
    }
}
