using System;
using System.Linq;
using System.Text.Json.Serialization;
using System.Threading;
using IronyModManager.Models.Common;
using IronyModManager.Services.Common;

namespace IronyModManager.Application;

public sealed record ModTargetQuery(
    [property: JsonRequired] Guid WorkspaceId,
    [property: JsonRequired] string Stamp,
    [property: JsonRequired] string GameId,
    [property: JsonRequired] long Scan,
    [property: JsonRequired] Guid Revision,
    [property: JsonRequired] string InstalledId,
    [property: JsonRequired] string CollectionId,
    [property: JsonRequired] int? Position);

public sealed record ModTargetReply(ModTargetQuery Query, ModTargets Targets);

public sealed record AliasOffer(Guid Ticket, string Name, string Value);
public sealed record AliasReview(ModTargetReply Native, AliasOffer Alias);
public sealed record AliasEdit([property: JsonRequired] Guid Attempt, [property: JsonRequired] Guid Ticket,
    [property: JsonRequired] string Value);
public sealed record AliasResult(AliasEdit Command, string Status);

public sealed partial class GameWorkspace
{
    private sealed record ReviewedAlias(Guid Ticket, ModTargetQuery Query, IMod Mod, Projection Projection, long Working);
    private ReviewedAlias reviewedAlias;

    public AliasReview ReviewMod(ModTargetQuery query, DiscoveryRoot root, CancellationToken token)
    {
        lock (selectionLock)
        {
            reloadReview = null;
            attributeReview = null;
            refreshReview = null;
            reviewedAlias = null;
            var reply = ResolveTargets(query, root, token, out var mod, out var eligible);
            if (!eligible) return new(reply, null);
            var ticket = Guid.NewGuid();
            reviewedAlias = new(ticket, query, mod, projection, working.Status.Working);
            return new(reply, new(ticket, Display(mod.Name, 512) ?? "", mod.NameOverride ?? ""));
        }
    }

    public AliasResult EditAlias(AliasEdit edit, DiscoveryRoot root, Action beginCommit, CancellationToken token)
    {
        if (edit == null || edit.Attempt == Guid.Empty || edit.Ticket == Guid.Empty || edit.Value is null or { Length: > 65536 })
            throw new DiscoveryException("invalid", "Invalid alias command.");
        lock (selectionLock)
        {
            var review = reviewedAlias;
            if (review?.Ticket != edit.Ticket) return new(edit, "stale");
            reviewedAlias = null;
            if (review.Working != working.Status.Working || !ReferenceEquals(review.Projection, projection))
                return new(edit, "stale");
            try
            {
                ResolveTargets(review.Query, root, token, out var mod, out var eligible);
                if (!ReferenceEquals(mod, review.Mod)) return new(edit, "stale");
                if (!eligible) return new(edit, "blocked");
                token.ThrowIfCancellationRequested();
                var status = working.Alias(mod, installed?.Mods.Where(m => m.Game == mod.Game) ?? [], edit.Value, beginCommit);
                if (status == "changed")
                {
                    installed.Rename(mod);
                    // A missing member can share a key with an installed copy, or hold the alias that copy inherits.
                    var shown = installed.Mods.Where(m => m.Game == mod.Game).Select(m => (Mod: m, Alias: m.NameOverride)).ToArray();
                    working.ApplyAliases(shown.Select(s => s.Mod).Concat(projection?.Rows.Select(r => r.Mod) ?? []).ToHashSet<IMod>(System.Collections.Generic.ReferenceEqualityComparer.Instance));
                    foreach (var (changed, _) in shown.Where(s => s.Mod.NameOverride != s.Alias)) installed.Rename(changed);
                    if (projection != null)
                    {
                        projection = new Projection(projection.Id, projection.Scan, projection.Rows, projection.Included);
                    }
                }
                return new(edit, status);
            }
            catch (DiscoveryException) { return new(edit, "stale"); }
        }
    }

    public ModTargetReply ResolveTargets(ModTargetQuery query, DiscoveryRoot root, CancellationToken token) =>
        ResolveTargets(query, root, token, out _, out _);

    private ModTargetReply ResolveTargets(ModTargetQuery query, DiscoveryRoot root, CancellationToken token, out IMod mod, out bool eligible)
    {
        if (query == null || query.WorkspaceId == Guid.Empty || query.Revision == Guid.Empty ||
            !ValidId(query.Stamp) || query.GameId is null or { Length: 0 or > 64 } || query.Scan < 0 ||
            (query.CollectionId == null
                ? !ValidId(query.InstalledId) || query.Position != null || query.Scan == 0
                : !ValidId(query.CollectionId) || query.Position is null or < 1 || query.InstalledId != null))
            throw new DiscoveryException("invalid", "Invalid row target.");

        lock (selectionLock)
        {
            token.ThrowIfCancellationRequested();
            var context = Context(root, out var game);
            if (reconciling || query.WorkspaceId != workspaceId || game?.Abrv != query.GameId || query.Stamp != context.Stamp ||
                library?.Revision != query.Revision || library.Stamp != query.Stamp || library.Root != root ||
                (installed?.Revision ?? 0) != query.Scan)
                throw new DiscoveryException("expired", "Row context changed.");

            if (installed != null) RequireCurrentSources(installed, game, root);
            eligible = false;
            if (query.CollectionId != null)
            {
                if (projection?.Id != query.CollectionId || projection.Scan != query.Scan ||
                    query.Position > projection.Rows.Length)
                    throw new DiscoveryException("expired", "Member changed.");
                var occurrence = projection.Rows[query.Position.Value - 1];
                mod = occurrence.Availability == "ambiguous" ? null : occurrence.Mod;
            }
            else
            {
                mod = installed.ReviewedRow(query.InstalledId);
            }

            if (mod == null || mod.Game != game.Type)
                throw new DiscoveryException("unavailable", "Row unavailable.");
            var live = installed is { Authoritative: true, LockReason: null } && !safety.IsLocked(game) && installed.Live(mod);
            eligible = (live || (!mod.IsValid || mod.IsVirtual) && installed is { Authoritative: true, LockReason: null } && !safety.IsLocked(game))
                && working != null && (query.CollectionId != null || mod.RemoteId.HasValue)
                && mod.NameOverride?.Length is not > 65536 && working.CanAlias(mod);
            var targets = mods.ResolveTargets(game, mod, query.CollectionId != null, live);
            token.ThrowIfCancellationRequested();
            return new(query, targets);
        }
    }
}
