using System;
using System.Threading;
using System.Threading.Tasks;

namespace IronyModManager.Application;

public sealed record RefreshReport(DescriptorCommand Command, string Status);

public sealed partial class GameWorkspace
{
    private sealed record RefreshAuthority(ModTargetQuery Query, DescriptorOffer Offer);
    private RefreshAuthority refreshReview;

    // Both actions read every source again. A copy that appears elsewhere can change any row's key,
    // so a partial read could publish a list that no complete scan would produce.
    private DescriptorOffer OfferRefresh(ModTargetQuery query, DiscoveryRoot root)
    {
        refreshReview = !ReloadContext(query, root) ? null :
            new(query, new(Guid.NewGuid(), query.InstalledId != null, true));
        return refreshReview?.Offer;
    }

    // Reads the mod folders, rebuilds the catalog and publishes the installed list.
    // It takes no lease, writes no game or mod file and never releases a lock.
    public async Task<RefreshReport> RefreshSourcesAsync(DescriptorCommand command, DiscoveryRoot root, CancellationToken token)
    {
        if (command == null || command.Ticket == Guid.Empty || command.Attempt == Guid.Empty ||
            command.Action is not ("refresh" or "refreshAll"))
            throw new DiscoveryException("invalid", "Invalid refresh operation.");
        ModTargetQuery query;
        lock (selectionLock)
        {
            Context(root, out var game);
            if (game?.HasDescriptorFiles == true) return new(command, "unsupported");
            var review = refreshReview;
            if (review?.Offer.Ticket != command.Ticket || command.Action == "refresh" && !review.Offer.Single)
                return new(command, "stale");
            refreshReview = null;
            reviewedAlias = null;
            query = review.Query;
            try
            {
                if (!ReloadContext(query, root)) return new(command, "stale");
            }
            catch (DiscoveryException) { return new(command, "stale"); }
            token.ThrowIfCancellationRequested();
        }

        try
        {
            // Cancellation cannot leave the workspace without a published list.
            var snapshot = await InspectAsync(query.GameId, true, root, CancellationToken.None, replacing: query.Scan);
            return new(command, snapshot.Discovery?.Authoritative == true ? "refreshed" : "unavailable");
        }
        catch (DiscoveryException) { return new(command, "stale"); }
    }
}
