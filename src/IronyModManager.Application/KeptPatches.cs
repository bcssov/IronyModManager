using System;
using System.IO;
using System.Linq;
using System.Text.Json.Serialization;
using IronyModManager.Models.Common;
using IronyModManager.Services.Common;

namespace IronyModManager.Application;

/// <summary>The question whether a collection takes over the patch of a deleted one with the same name.</summary>
public sealed record KeptOffer(Guid Id, [property: JsonIgnore] string Collection, KeptPatch[] Patches);

/// <summary>Ready with the patches, or unreadable with the file that holds them.</summary>
public sealed record KeptList(string Status, KeptPatch[] Patches,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string Detail = null);

public sealed record KeptDeletion(string Status,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string Reason = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string Detail = null);

// The patches of deleted collections. The question belongs to the collection that got the name, so a refresh of the page keeps it.
public sealed partial class GameWorkspace
{
    private KeptOffer keptOffer;
    // Every page needs the number, but only a few commands change it.
    private int? keptCount;

    private int CountKept(DiscoveryRoot root) => catalogProfile == null || root != null ? 0 :
        keptCount ??= collections.CountKeptPatches(catalogProfile);

    private void OfferKept(IGame game, string profile, DiscoveryRoot root, string id)
    {
        keptCount = null;
        keptOffer = null;
        if (id == null || root != null || recoveryRequired) return;
        var found = collections.FindKeptPatches(game, profile, id);
        if (found is { Length: > 0 }) keptOffer = new(Guid.NewGuid(), id, found);
    }

    public KeptList ListKept(string profile)
    {
        lock (selectionLock)
        {
            keptCount = null;
            try { return new("ready", collections.GetKeptPatches(profile)); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException)
            {
                return new("unreadable", [], ex.Cause().Detail);
            }
        }
    }

    public KeptDeletion DeleteKept(string profile, string id, string folder, DiscoveryRoot root, Action beginCommit)
    {
        if (!ValidId(id) || folder is not ("found" or "missing" or "foreign" or "earlier" or "unknown"))
            throw new DiscoveryException("invalid", "Invalid kept patch.");
        lock (selectionLock)
        {
            if (root != null || recoveryRequired) return new("unavailable");
            var result = collections.DeleteKeptPatch(profile, id, folder, beginCommit);
            keptCount = null;
            if (keptOffer?.Patches.Any(p => p.Id == id) == true) keptOffer = null;
            return new(result.Status, result.Reason, result.Detail);
        }
    }
}
