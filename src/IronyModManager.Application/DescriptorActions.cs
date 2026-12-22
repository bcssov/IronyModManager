using System;
using System.Globalization;
using System.Linq;
using System.Text.Json.Serialization;
using System.Threading;
using IronyModManager.Models.Common;
using IronyModManager.Services.Common;

namespace IronyModManager.Application;

public sealed record DescriptorQuery([property: JsonRequired] ModTargetQuery Target,
    [property: JsonRequired] string Search, [property: JsonRequired] int Count);
public sealed record DescriptorOffer(Guid Ticket, bool Single, bool Bulk);
public sealed record DescriptorReview(AliasReview Review, DescriptorOffer Offer);
public sealed record DescriptorCommand([property: JsonRequired] Guid Attempt,
    [property: JsonRequired] Guid Ticket, [property: JsonRequired] string Action);
public sealed record DescriptorProblem(string Id, string Reason);
public sealed record DescriptorReport(DescriptorCommand Command, string Status, int Changed = 0, int Unchanged = 0,
    int Ineligible = 0, int Missing = 0, int Refused = 0, int Failed = 0, int Cancelled = 0, int Uncertain = 0,
    DescriptorProblem[] Problems = null);

public sealed partial class GameWorkspace
{
    private sealed record AttributeReview(DescriptorQuery Query, DescriptorOffer Offer, Guid Filter, IMod Row, IMod[] Matches);
    private AttributeReview attributeReview;

    public DescriptorReview ReviewAttributes(DescriptorQuery request, DiscoveryRoot root, CancellationToken token)
    {
        if (request?.Target?.InstalledId == null || request.Search is null or { Length: > 256 } || request.Count < 1)
            throw new DiscoveryException("invalid", "Invalid descriptor review.");
        lock (selectionLock)
        {
            var review = ReviewMod(request.Target, root, token);
            Context(root, out var game);
            if (installed is { Authoritative: true, LockReason: null, Plan: not null } && game?.HasDescriptorFiles == true && !safety.IsLocked(game))
                attributeReview = installed.Scope(request);
            return new(review, attributeReview?.Offer);
        }
    }

    public DescriptorReport ChangeAttributes(DescriptorCommand command, DiscoveryRoot root, CancellationToken token)
    {
        if (command == null || command.Attempt == Guid.Empty || command.Ticket == Guid.Empty ||
            command.Action is not ("lock" or "unlock" or "lockAll" or "unlockAll"))
            throw new DiscoveryException("invalid", "Invalid descriptor command.");
        lock (selectionLock)
        {
            Context(root, out var selected);
            if (selected?.HasDescriptorFiles == false) return new(command, "unsupported");
            var review = attributeReview;
            if (review?.Offer.Ticket != command.Ticket) return new(command, "stale");
            attributeReview = null;
            reviewedAlias = null;
            try
            {
                ResolveTargets(review.Query.Target, root, token, out var row, out _);
                Context(root, out var game);
                if (!ReferenceEquals(row, review.Row) || safety.IsLocked(game) || !installed.Authoritative ||
                    installed.LockReason != null || reconciling) return new(command, "stale");
                return installed.Execute(review, command, () => !reconciling && installed?.Revision == review.Query.Target.Scan, token);
            }
            catch (DiscoveryException) { return new(command, "stale"); }
        }
    }

    private sealed partial class InstalledDataset
    {
        public AttributeReview Scope(DescriptorQuery request, bool reload = false)
        {
            lock (queryLock)
            {
                var row = request.Target.InstalledId == null ? null : ReviewedRow(request.Target.InstalledId);
                if (row == null && (!reload || request.Target.InstalledId != null) || ordered == null || aliasFilterDirty || last.Locale != CultureInfo.CurrentUICulture.Name ||
                    last.Library != null && last.Library != request.Target.Revision) return null;
                var matches = ordered;
                if (request.Search != last.Search)
                {
                    // Same narrow local shortcut as InstalledView. Complex filters must already
                    // have an authoritative full result, never widen to the unfiltered snapshot.
                    var text = request.Search.Trim();
                    if (last.Search != "" || text.Length >= 19 || text.Any(c => !char.IsAsciiLetterOrDigit(c) && c != ' ') ||
                        text.Length != 0 && ordered.Any(m => !Plain(m.Name) || !Plain(m.NameOverride))) return null;
                    bool Plain(string s) => s == null || s.Length < 256 && s.All(char.IsAscii);
                    bool Has(string s) => s?.Contains(text, StringComparison.OrdinalIgnoreCase) == true;
                    var numeric = text.All(char.IsAsciiDigit);
                    matches = ordered.Where(m => text.Length == 0 || Has(m.Name) || Has(m.NameOverride) ||
                        numeric && Has(m.RemoteId?.ToString(CultureInfo.InvariantCulture))).ToArray();
                }
                if (matches.Length != request.Count || row != null && !matches.Any(m => ReferenceEquals(m, row))) return null;
                if (reload)
                {
                    var all = matches.Length > 0 && (!achievementSearch || finished && !incomplete) &&
                        matches.All(m => Identity(m) != null && !m.IsVirtual);
                    return new(request, new(Guid.NewGuid(), row != null && !row.IsVirtual, all), filterId, row, matches);
                }
                var single = service.AllowsAttribute(game, row);
                var bulk = (!achievementSearch || finished && !incomplete) && matches.All(m => Identity(m) != null && !m.IsVirtual)
                    && matches.Any(m => service.AllowsAttribute(game, m));
                return !single && !bulk ? null : new(request, new(Guid.NewGuid(), single, bulk), filterId, row, matches);
            }
        }

        public DescriptorReport Execute(AttributeReview prior, DescriptorCommand command, Func<bool> current, CancellationToken token)
        {
            lock (queryLock)
            {
                var bulk = command.Action is "lockAll" or "unlockAll";
                var latest = Scope(prior.Query);
                if (latest == null || latest.Filter != prior.Filter ||
                    (bulk ? !prior.Offer.Bulk || !latest.Offer.Bulk : !prior.Offer.Single || !latest.Offer.Single) ||
                    !prior.Matches.SequenceEqual(latest.Matches, System.Collections.Generic.ReferenceEqualityComparer.Instance))
                    return new(command, "stale");
                var effects = service.ChangeAttributes(game, Plan, bulk ? prior.Matches : [prior.Row],
                    command.Action is "lock" or "lockAll", current, token);
                foreach (var effect in effects)
                {
                    if (effect.Locked is not bool actual || effect.Mod.IsLocked == actual) continue;
                    effect.Mod.IsLocked = actual;
                    published.Remove(effect.Mod);
                }
                int Count(string status) => effects.Count(e => e.Status == status);
                var problems = effects.Where(e => e.Status is not ("changed" or "unchanged" or "ineligible"))
                    .Take(20).Select(e => new DescriptorProblem(Identity(e.Mod), e.Status)).ToArray();
                return new(command, "complete", Count("changed"), Count("unchanged"), Count("ineligible"), Count("missing"),
                    Count("refused"), Count("failed"), Count("cancelled"), Count("uncertain"), problems);
            }
        }
    }
}
