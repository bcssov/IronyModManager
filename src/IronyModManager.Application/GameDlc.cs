using System;
using System.Threading;
using IronyModManager.Models.Common;
using IronyModManager.Services.Common;

namespace IronyModManager.Application;

public sealed record DlcRequest(Guid WorkspaceId, string GameId, long Scan, Guid? Ticket, bool[] Enabled);
public sealed record DlcResult(string Status, Guid? Ticket = null, DlcRow[] Rows = null,
    [property: System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingDefault)] bool Locked = false);

public sealed partial class GameWorkspace
{
    private (Guid Id, string Evidence, long Scan) dlcReview;

    public DlcResult Dlc(DlcRequest request, DiscoveryRoot root, string profile, Action commit, CancellationToken token)
    {
        lock (selectionLock)
        {
            IGame game = null;
            bool Current() => library != null && ReportCurrent(new ReportScope(workspaceId, request.GameId,
                library.Revision, request.Scan, null), root, out game);
            if (request.WorkspaceId != workspaceId || !Current() ||
                request.Enabled != null && (request.Ticket != dlcReview.Id || request.Scan != dlcReview.Scan) ||
                request.Enabled == null && request.Ticket != null) return new("stale");
            var expected = request.Enabled == null ? null : dlcReview.Evidence;
            dlcReview = default;
            var review = mods.ReviewDlc(game, profile, expected, request.Enabled, Current, commit, token);
            if (review.Rows == null) return new(review.Status, Locked: review.Locked);
            dlcReview = (Guid.NewGuid(), review.Evidence, request.Scan);
            return new(review.Status, dlcReview.Id, review.Rows);
        }
    }
}
