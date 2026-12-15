using System;
using System.Linq;
using System.Threading;
using IronyModManager.Models.Common;
using IronyModManager.Services.Common;

namespace IronyModManager.Application;

public sealed record ReportScope(Guid WorkspaceId, string GameId, Guid Revision, long Scan, Guid? Inspection);

public sealed partial class GameWorkspace
{
    private bool ReportCurrent(ReportScope scope, DiscoveryRoot root, out IGame game)
    {
        game = null;
        if (scope == null || scope.WorkspaceId != workspaceId || reconciling || recoveryRequired ||
            scope.Scan <= 0 || installed?.Revision != scope.Scan || library?.Revision != scope.Revision ||
            !installed.Authoritative || installed.LockReason != null || library.Root != root ||
            Context(root, out game).Stamp != library.Stamp || game?.Abrv != scope.GameId || safety.IsLocked(game))
            return false;
        ApplyRoot(game, root);
        return installed.Sources == SourceKey(game) && (scope.Inspection == null ||
            projection?.Inspection == scope.Inspection && projection.Scan == scope.Scan && library.Active?.Info.Id == projection.Id);
    }

    public bool CanPublishReport(ReportScope scope, DiscoveryRoot root)
    {
        lock (selectionLock) return ReportCurrent(scope, root, out _);
    }

    public ReportResult MakeReport(ReportScope scope, DiscoveryRoot root, string operation, byte[] input,
        Action<string> phase, CancellationToken token)
    {
        IGame game;
        IModCollection active;
        CollectionMember[] members;
        InstalledDataset dataset;
        ReportResult stale = new("stale", [], null, []);
        lock (selectionLock)
        {
            if (!ReportCurrent(scope, root, out game)) return stale;
            dataset = installed;
            active = scope.Inspection == null ? null : library.Active.Model;
            members = active == null ? [] : projection.Rows.Select(r => new CollectionMember(r.Mod, r.Availability == "ambiguous")).ToArray();
        }
        var plan = dataset.Plan;
        var check = operation != "game" && active != null;
        phase("scope");
        if (check && plan?.MatchesCatalog(game, dataset.Mods, token) != true) return stale;
        var report = mods.ContentReport(game, active, members, plan, operation, input, phase, token);
        token.ThrowIfCancellationRequested();
        if (check && plan?.MatchesCatalog(game, dataset.Mods, token) != true) return stale;
        return CanPublishReport(scope, root) ? report : stale;
    }
}
