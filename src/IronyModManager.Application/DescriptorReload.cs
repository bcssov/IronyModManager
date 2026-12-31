using System;
using System.Text.Json.Serialization;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using IronyModManager.Models.Common;
using IronyModManager.Services.Common;

namespace IronyModManager.Application;

public sealed record ReloadReview(DescriptorReview Menu, DescriptorOffer Reload,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] DescriptorOffer Refresh = null);
public sealed record ReloadReport(DescriptorCommand Command, string Status, Guid? Confirmation = null,
    int Delete = 0, int Create = 0, int Update = 0, int WithoutReplacement = 0, int Deleted = 0, int Created = 0,
    int Updated = 0, int Unchanged = 0, string Problem = null,
    [property: System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)] InstallNote Note = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] LostMods Lost = null);

public sealed partial class GameWorkspace
{
    private sealed record ReloadAuthority(AttributeReview Scope, string Action = null, string Evidence = null);
    private ReloadAuthority reloadReview;

    private static LostMods Lost(ReloadEffects effects)
    {
        static string[] Names(IMod[] mods) => mods.Take(128).Select(MissingName).ToArray();
        var complete = effects.Status is "complete" or "missing";
        if (!complete && effects.Lost == null) return null;
        IMod[] lost = effects.Lost ?? [], unwritten = effects.Unwritten ?? [];
        return new(Names(lost), lost.Length, Names(unwritten), unwritten.Length, complete);
    }

    private bool ReloadContext(ModTargetQuery query, DiscoveryRoot root)
    {
        var context = Context(root, out var game);
        if (reconciling || installed is not { Authoritative: true, LockReason: null, Plan: not null } ||
            query.WorkspaceId != workspaceId || game?.Abrv != query.GameId || query.Stamp != context.Stamp ||
            library?.Revision != query.Revision || library.Stamp != query.Stamp || library.Root != root ||
            installed.Revision != query.Scan || safety.IsLocked(game)) return false;
        RequireCurrentSources(installed, game, root);
        return true;
    }

    public ReloadReview ReviewReload(DescriptorQuery request, DiscoveryRoot root, CancellationToken token)
    {
        if (request?.Target == null || request.Target.CollectionId != null || request.Target.Position != null ||
            request.Search is null or { Length: > 256 } || request.Count < 0)
            throw new DiscoveryException("invalid", "Invalid descriptor target.");
        lock (selectionLock)
        {
            reloadReview = null;
            reviewedAlias = null;
            attributeReview = null;
            refreshReview = null;
            var menu = request.Target.InstalledId == null ? null : ReviewAttributes(request, root, token);
            Context(root, out var game);
            if (game?.HasDescriptorFiles == false) return new(menu, null, OfferRefresh(request.Target, root));
            var scope = ReloadContext(request.Target, root) ? installed.Scope(request, true) : null;
            if (scope != null) reloadReview = new(scope);
            return new(menu, scope?.Offer);
        }
    }

    public async Task<ReloadReport> ReloadAsync(DescriptorCommand command, DiscoveryRoot root, bool execute,
        Action<string> progress, CancellationToken token)
    {
        if (command == null || command.Ticket == Guid.Empty || command.Attempt == Guid.Empty ||
            command.Action is not ("check" or "reload" or "reloadAll"))
            throw new DiscoveryException("invalid", "Invalid descriptor operation.");
        ReloadReport report;
        ModTargetQuery query;
        lock (selectionLock)
        {
            Context(root, out var selected);
            if (selected?.HasDescriptorFiles == false) return new(command, "unsupported");
            var review = reloadReview;
            var prior = review?.Scope;
            if (prior?.Offer.Ticket != command.Ticket || execute != (review.Evidence != null) ||
                execute && command.Action != review.Action) return new(command, "stale");
            reloadReview = null;
            reviewedAlias = null;
            attributeReview = null;
            query = prior.Query.Target;
            if (!ReloadContext(query, root)) return new(command, "stale");
            var now = installed.Scope(prior.Query, true);
            if (now == null || now.Filter != prior.Filter || !ReferenceEquals(now.Row, prior.Row) ||
                !prior.Matches.SequenceEqual(now.Matches, System.Collections.Generic.ReferenceEqualityComparer.Instance) ||
                command.Action == "reload" && !now.Offer.Single ||
                command.Action == "reloadAll" && (!prior.Offer.Bulk || !now.Offer.Bulk)) return new(command, "stale");

            progress("planning");
            var generation = installed;
            if (execute) reconciling = true;
            var result = installed.Reload(prior, command.Action, review.Evidence,
                () => installed == generation, progress, token);
            Guid? next = null;
            if (!execute && result.Status == "planned")
            {
                next = Guid.NewGuid();
                reloadReview = new(prior with { Offer = prior.Offer with { Ticket = next.Value } }, command.Action, result.Evidence);
            }
            report = new(command, result.Status, next, result.Delete, result.Create, result.Update,
                result.WithoutReplacement, result.Deleted, result.Created, result.Updated, result.Unchanged, result.Problem, result.Note, Lost(result));
            if (!execute) return report;
        }

        // Cancellation cannot abandon the physical readback or resurrect the old scan.
        progress("reconciling");
        try
        {
            var snapshot = await InspectAsync(query.GameId, true, root, CancellationToken.None, replacing: query.Scan);
            if (snapshot.Discovery?.Authoritative == true) return report;
        }
        catch (Exception ex) when (ex is not OutOfMemoryException) { }
        return report with { Status = "recovery" };
    }

    private sealed partial class InstalledDataset
    {
        public ReloadEffects Reload(AttributeReview prior, string action, string evidence, Func<bool> current,
            Action<string> progress, CancellationToken token) =>
            service.ReloadDescriptors(game, Plan, Mods.ToArray(), action switch
            {
                "reload" => [prior.Row], "reloadAll" => prior.Matches, _ => []
            }, evidence, current, progress, token);
    }
}
