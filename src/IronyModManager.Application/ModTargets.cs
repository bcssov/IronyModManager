using System;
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

public sealed partial class GameWorkspace
{
    public ModTargetReply ResolveTargets(ModTargetQuery query, DiscoveryRoot root, CancellationToken token)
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
            IMod mod;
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
            var targets = mods.ResolveTargets(game, mod, query.CollectionId != null, live);
            token.ThrowIfCancellationRequested();
            return new(query, targets);
        }
    }
}
