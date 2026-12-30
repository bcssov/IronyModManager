using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text.Json.Serialization;
using System.Threading;
using IronyModManager.Models.Common;
using IronyModManager.Services.Common;

namespace IronyModManager.Application;

public sealed record CollectionSelection(
    [property: JsonRequired] Guid WorkspaceId,
    [property: JsonRequired] string Stamp,
    [property: JsonRequired] string GameId,
    [property: JsonRequired] Guid Revision,
    [property: JsonRequired] string ActiveId,
    [property: JsonRequired] string CollectionId);

public sealed record CollectionSelectionResult(CollectionSelection Command, string Status, Guid? Revision = null, string ActiveId = null);

public sealed record CollectionQuery(
    [property: JsonRequired] Guid WorkspaceId,
    [property: JsonRequired] string Stamp,
    [property: JsonRequired] string GameId,
    [property: JsonRequired] long Scan,
    [property: JsonRequired] Guid? Revision,
    [property: JsonRequired] string CollectionId,
    [property: JsonRequired] int CatalogOffset,
    [property: JsonRequired] string Search,
    [property: JsonRequired] string Sort,
    [property: JsonRequired] bool Descending,
    [property: JsonRequired] int Offset,
    [property: JsonRequired] int Limit,
    [property: JsonRequired] string[] InstalledIds,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] int? Anchor = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)] bool Find = false);

public sealed record CollectionInfo(string Id, string Name, int Count, bool Selected, bool PatchEnabled, bool Collision);

public sealed record CatalogQuery([property: JsonRequired] Guid WorkspaceId, [property: JsonRequired] string Stamp,
    [property: JsonRequired] string GameId, [property: JsonRequired] Guid Revision, [property: JsonRequired] int Offset);

/// <summary>One bounded part of all collections of the game.</summary>
public sealed record CatalogPart(Guid Revision, int Offset, int Count, CollectionInfo[] Choices);

public sealed record MemberRow(int Position, string Descriptor, string Name, string Alias, string Version,
    string Source, string RemoteId, string InstalledId, string Availability,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)] bool Match = false,
    // Only a known result. It is checked in the background and never while a list is read.
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string Achievement = null);

public sealed record CollectionPage(Guid WorkspaceId, string Stamp, string GameId, long Scan, Guid Revision,
    string Selection, CollectionInfo Active, CollectionInfo Inspected, int CatalogOffset, int Count, CollectionInfo[] Choices,
    int Offset, int Filtered, MemberRow[] Rows, string[] Included, string Authority, string LockReason,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string NameOrder, bool CanUndo = false, bool CanRedo = false, bool CanDeselectAll = false,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string Coverage = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] Guid? Inspection = null,
    bool HashCollection = false, bool HashGame = false, int MergeModes = 0, bool Generated = false,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string MergedFolder = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)] int MergedMods = 0,
    // The folder is not verified here.
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)] bool Patch = false,
    // The patches of deleted collections, for all games. -1 when the history cannot be read.
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)] int Kept = 0,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] KeptOffer Offer = null);

public sealed partial class GameWorkspace
{
    // One profile owner. Only guarded profile commands change the catalog. Discard on game transitions.
    private Library library;
    private Projection projection;
    private sealed record Entry(CollectionInfo Info, IModCollection Model);
    // A folder on a disk that does not answer can take long to look for, and every page needs the answer.
    // A new scan or a changed collection asks again.
    private (Guid Revision, long Scan, string Id, bool Exists)? patchAnswer;
    private bool HasPatch(IGame game, IModCollection row, long scan)
    {
        if (patchAnswer is not { } known || known.Revision != library.Revision || known.Scan != scan || known.Id != row.CollectionId)
            patchAnswer = known = (library.Revision, scan, row.CollectionId, collections.PatchExists(game, row));
        return known.Exists;
    }

    private sealed record Library(Guid Revision, string Stamp, DiscoveryRoot Root, Entry[] Entries, Entry Active, string Selection);
    private sealed record Occurrence(int Position, string Descriptor, IMod Mod, string Id, string Availability);

    public CollectionSelectionResult SelectCollection(CollectionSelection command, DiscoveryRoot root, Action beginCommit)
    {
        if (command.WorkspaceId == Guid.Empty || command.Revision == Guid.Empty || !ValidId(command.Stamp) ||
            command.GameId is not { Length: > 0 and <= 64 } || !ValidId(command.CollectionId) ||
            command.ActiveId != null && !ValidId(command.ActiveId))
            throw new DiscoveryException("invalid", "Invalid collection selection.");

        lock (selectionLock)
        {
            if (reconciling) return new(command, "stale");
            var context = Context(root, out var game);
            if (game == null || workspaceId != command.WorkspaceId || game.Abrv != command.GameId ||
                context.Stamp != command.Stamp || library?.Stamp != command.Stamp ||
                library.Revision != command.Revision || library.Active?.Info.Id != command.ActiveId)
                return new(command, "stale");

            if (!Drain()) return new(command, "failed");
            var entries = library.Entries;
            var target = Array.FindIndex(entries, e => e.Info.Id == command.CollectionId);
            if (target < 0) return new(command, "unknown");
            if (library.Active == entries[target])
                return new(command, "unchanged", library.Revision, command.CollectionId);

            var next = entries.Select((e, i) => e with { Info = e.Info with { Selected = i == target } }).ToArray();
            var updated = new Library(Guid.NewGuid(), command.Stamp, root, next, next[target], "active");
            try
            {
                if (!collections.SelectStoredCollection(game.Type, entries.Select(e => (e.Info.Id, e.Model.Name, e.Info.Selected)).ToArray(), target, beginCommit))
                {
                    library = null;
                    projection = null;
                    return new(command, "stale");
                }
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                return new(command, "failed");
            }

            // Only the selection flags changed. Keep the resolved occurrences and installed scan.
            history.Clear();
            foreach (var entry in next) entry.Model.IsSelected = entry.Info.Selected;
            library = updated;
            return new(command, "changed", updated.Revision, command.CollectionId);
        }
    }

    public CollectionPage BrowseCollections(CollectionQuery query, DiscoveryRoot root, CancellationToken token, bool complete = false)
    {
        token.ThrowIfCancellationRequested();
        if (query == null || query.WorkspaceId == Guid.Empty || query.GameId is not { Length: > 0 and <= 64 } ||
            !ValidId(query.Stamp) || query.Scan < 0 || query.CatalogOffset < -1 ||
            query.Anchor is <= 0 || query.Anchor != null && query.Revision == null || query.Offset < 0 || query.Limit is < 1 or > 80 || query.Search is null or { Length: > 256 } ||
            query.Sort is not ("order" or "name") || query.InstalledIds is null or { Length: > 80 } ||
            query.InstalledIds.Any(id => !ValidId(id)) || query.InstalledIds.Distinct(StringComparer.Ordinal).Count() != query.InstalledIds.Length ||
            query.CollectionId != null && !ValidId(query.CollectionId))
            throw new DiscoveryException("invalid", "Invalid collection query.");

        lock (selectionLock)
        {
            var capture = OperationTiming.Start();
            var context = Context(root, out var game);
            if (workspaceId != query.WorkspaceId || game == null || game.Abrv != query.GameId || context.Stamp != query.Stamp ||
                query.Scan != 0 && (installed?.Revision != query.Scan || !installed.IsGame(query.GameId)))
                throw new DiscoveryException("expired", "Workspace changed.");

            if (query.Scan != 0) RequireCurrentSources(installed, game, root);

            if (library?.Stamp != query.Stamp)
            {
                library = ReadLibrary(query.Stamp, root, token);
                history.Keep(library.Active?.Info.Id);
                projection = null;
            }
            if (query.Revision != null && query.Revision != library.Revision)
                throw new DiscoveryException("expired", "Collection revision changed.");

            OperationTiming.End("context", capture);
            var entries = library.Entries;
            var target = query.CollectionId == null ? library.Active :
                entries.FirstOrDefault(e => e.Info.Id == query.CollectionId) ??
                throw new DiscoveryException("unknown", "Unknown collection.");
            var start = query.CatalogOffset < 0 ? Math.Max(0, Array.IndexOf(entries, target)) / 80 * 80 : query.CatalogOffset;
            if (start > 0 && start >= entries.Length) throw new DiscoveryException("invalid", "Invalid catalog window.");
            var dataset = query.Scan == 0 ? null : installed;
            var authority = dataset == null ? "unknown" : dataset.Authoritative ? "current" : "cached";
            var restriction = safety.GetLock(game)?.Reason.ToString();
            HashSet<int> hits = null;
            Occurrence[] ordered = [];
            string[] included = [];
            if (target == null) projection = null;
            else
            {
                if (projection?.Id != target.Info.Id || projection.Scan != query.Scan)
                    projection = Resolve(target, dataset, authority, token);
                // Search locates occurrences in the complete editable order. Legacy page
                // consumers can still explicitly request a filtered projection.
                if (query.Find && !string.IsNullOrWhiteSpace(query.Search))
                    hits = projection.Order(query with { Sort = "order", Descending = false }, mods, dataset, restriction, token)
                        .Select(row => row.Position).ToHashSet();
                ordered = projection.Order(query.Find ? query with { Search = "" } : query, mods, dataset, restriction, token);
                included = complete ? projection.Included.ToArray() : query.InstalledIds.Where(projection.Included.Contains).ToArray();
            }
            var offset = query.Offset;
            if (query.Anchor is int anchor)
            {
                var index = Array.FindIndex(ordered, row => row.Position == anchor);
                if (index < 0) throw new DiscoveryException("invalid", "Unknown order anchor.");
                offset = index / query.Limit * query.Limit;
            }
            if (offset > 0 && offset >= ordered.Length)
                throw new DiscoveryException("invalid", "Invalid collection window.");
            var mapping = OperationTiming.Start();
            var rows = ordered.Skip(offset).Take(complete ? ordered.Length : query.Limit).Select(o => new MemberRow(o.Position,
                Display(o.Descriptor, 512), Display(o.Mod.Name), Display(o.Mod.NameOverride), Display(o.Mod.Version, 64),
                o.Mod.Source.ToString(), o.Mod.RemoteId?.ToString(CultureInfo.InvariantCulture), o.Id, o.Availability, hits?.Contains(o.Position) == true,
                restriction == null && dataset?.KnownAchievement(o.Mod) is { } achievement ? achievement.ToString() : null)).ToArray();
            token.ThrowIfCancellationRequested();
            OperationTiming.End("map", mapping, rows.Length);
            var nameOrder = target != null && target == library.Active && authority == "current" && restriction == null
                ? projection.RecognizeOrder(token) : null;
            token.ThrowIfCancellationRequested();
            // As in v1, a merged mod whose folder is gone needs no question. Only merges of v2 have a record.
            var folder = target != null && target == library.Active ? collections.FindMergedFolder(game, target.Model) : null;
            var merged = folder != null;
            var recorded = merged && catalogProfile != null &&
                File.Exists(Path.Combine(catalogProfile,"merged-" + target.Model.OwnershipId.ToString("N") + ".json"));
            return new(workspaceId, query.Stamp, query.GameId, query.Scan, library.Revision, library.Selection,
                Detail(library.Active), Detail(target), start, entries.Length, entries.Skip(start).Take(80).Select(e => e.Info).ToArray(),
                offset, ordered.Length, rows, included, authority, restriction, nameOrder,
                target != null && target == library.Active && history.CanUndo,
                target != null && target == library.Active && history.CanRedo,
                target != null && target == library.Active && authority == "current" && restriction == null &&
                projection.Included.Count > 0,
                target != null && !string.IsNullOrWhiteSpace(query.Search) && mods.QueryContainsAchievements(query.Search)
                    ? restriction != null || dataset == null ? "incomplete" : dataset.Coverage() : null,
                target != null && target == library.Active && authority == "current" && restriction == null ? projection.Inspection : null,
                target != null && target == library.Active && projection.Rows.Any(r => !r.Mod.IsVirtual),
                System.IO.File.Exists(game.ExecutableLocation),
            target != null && target == library.Active && authority == "current" && restriction == null &&
            projection.Rows.Any(r=>!r.Mod.IsVirtual) ? (int)game.SupportedMergeTypes : 0,
            merged && recorded, merged && !recorded ? folder : null,
            merged && !recorded ? CountMergedMods(folder) : 0,
            target != null && HasPatch(game, target.Model, query.Scan), CountKept(root),
            target != null && target.Info.Id == keptOffer?.Collection ? keptOffer : null);
        }
    }

    public CatalogPart ReadCatalog(CatalogQuery query, DiscoveryRoot root, CancellationToken token)
    {
        if (query == null || query.WorkspaceId == Guid.Empty || query.Revision == Guid.Empty || !ValidId(query.Stamp) || query.Offset < 0 ||
            query.GameId is not { Length: > 0 and <= 64 }) throw new DiscoveryException("invalid", "Invalid catalog query.");
        lock (selectionLock)
        {
            token.ThrowIfCancellationRequested();
            var context = Context(root, out var game);
            if (workspaceId != query.WorkspaceId || game?.Abrv != query.GameId || context.Stamp != query.Stamp || library?.Revision != query.Revision)
                throw new DiscoveryException("expired", "Collections changed.");
            return new(library.Revision, query.Offset, library.Entries.Length, [.. library.Entries.Skip(query.Offset).Take(250).Select(e => e.Info)]);
        }
    }

    private (InstalledDataset Mods, string Folder, int Count) mergedMods;

    // Every path is resolved on the disk, so one list is counted once.
    private int CountMergedMods(string folder)
    {
        if (installed == null) return 0;
        if (mergedMods.Mods != installed || mergedMods.Folder != folder)
            mergedMods = (installed, folder, collections.CountMods(folder, installed.Mods));
        return mergedMods.Count;
    }

    // Only the two context labels can expand beyond the bounded picker previews.
    private CollectionInfo Detail(Entry entry) => entry?.Model.Name.Length > 256
        ? entry.Info with { Name = Display(entry.Model.Name, 8192) } : entry?.Info;

    private static bool ValidId(string id) => id is { Length: 64 } && id.All(char.IsAsciiHexDigitUpper);

    private static string Display(string value, int limit = 256) => value == null || value.Length <= limit ? value :
        value[..(char.IsHighSurrogate(value[limit - 2]) ? limit - 2 : limit - 1)] + "…";

    private Library ReadLibrary(string stamp, DiscoveryRoot root, CancellationToken token)
    {
        var all = collections.GetAll()?.ToArray() ?? throw new DiscoveryException("unavailable", "Collection state unavailable.");
        return BuildLibrary(all, stamp, root, token);
    }

    private Library BuildLibrary(IModCollection[] all, string stamp, DiscoveryRoot root, CancellationToken token)
    {
        var groups = all.ToLookup(c => c.Name, StringComparer.OrdinalIgnoreCase);
        var entries = all.Select((c, i) =>
        {
            token.ThrowIfCancellationRequested();
            var collision = groups[c.Name].Skip(1).Any();
            var id = c.CollectionId;
            return new Entry(new(id, Display(c.Name), c.Mods?.Count() ?? 0, c.IsSelected, c.PatchModEnabled, collision), c);
        }).ToArray();
        var selected = entries.Where(e => e.Info.Selected).Take(2).ToArray();
        return new(Guid.NewGuid(), stamp, root, entries, selected.Length == 1 ? selected[0] : null,
            selected.Length == 1 ? "active" : selected.Length > 1 ? "ambiguous" : entries.Length == 0 ? "empty" : "unset");
    }

    private Projection Resolve(Entry entry, InstalledDataset dataset, string authority, CancellationToken token)
    {
        var start = OperationTiming.Start();
        var members = mods.InspectMembers(dataset?.Mods ?? [], entry.Model, token);
        working?.ApplyAliases(members.Where(m => m.Mod.IsVirtual).Select(m => m.Mod));
        OperationTiming.End("resolve", start, members.Count);
        var identities = OperationTiming.Start();
        var included = new HashSet<string>(StringComparer.Ordinal);
        var rows = (entry.Model.Mods ?? []).Select((descriptor, index) =>
        {
            token.ThrowIfCancellationRequested();
            var member = members[index];
            var mod = member.Mod;
            var id = mod.IsVirtual ? null : DescriptorId(entry.Model.Game, mod.DescriptorFile);
            if (id != null) included.Add(id);
            var state = member.Ambiguous ? "ambiguous" : mod.IsVirtual ? authority == "current" ? "missing" : "unknown" :
                authority == "cached" ? "cached" : mod.IsValid ? "available" : "invalid";
            return new Occurrence(index + 1, descriptor, mod, id, state);
        }).ToArray();
        OperationTiming.End("identities", identities);
        return new(entry.Info.Id, dataset?.Revision ?? 0, rows, included);
    }

    private sealed record Projection(string Id, long Scan, Occurrence[] Rows, HashSet<string> Included)
    {
        public Guid Inspection { get; } = Guid.NewGuid();
        private string nameOrder;

        public string RecognizeOrder(CancellationToken token)
        {
            if (nameOrder != null) return nameOrder;
            if (Rows.Length < 2) return "custom";
            var asc = true;
            var desc = true;
            var previous = Rows[0].Mod.Name;
            for (var i = 1; i < Rows.Length && (asc || desc); i++)
            {
                token.ThrowIfCancellationRequested();
                var current = Rows[i].Mod.Name;
                var cmp = StringComparer.OrdinalIgnoreCase.Compare(previous, current);
                asc &= cmp <= 0;
                desc &= cmp >= 0;
                previous = current;
            }
            token.ThrowIfCancellationRequested();
            return nameOrder = asc ? "asc" : desc ? "desc" : "custom";
        }

        private (string Search, string Sort, bool Descending, string Locale, string Restriction) last;
        private Occurrence[] ordered;

        public Occurrence[] Order(CollectionQuery query, IModService service, InstalledDataset dataset, string restriction, CancellationToken token)
        {
            var key = (query.Search, query.Sort, query.Descending, CultureInfo.CurrentUICulture.Name, restriction);
            if (ordered != null && key == last && (string.IsNullOrWhiteSpace(query.Search) || !service.QueryContainsAchievements(query.Search))) return ordered;
            IEnumerable<Occurrence> matches = Rows;
            if (!string.IsNullOrWhiteSpace(query.Search))
            {
                AchievementStatus Achievement(IMod mod)
                {
                    token.ThrowIfCancellationRequested();
                    return restriction == null && dataset != null ? dataset.Achievement(mod, token) : mod.AchievementStatus;
                }
                IMod Candidate(Occurrence occurrence)
                {
                    token.ThrowIfCancellationRequested();
                    return occurrence.Mod;
                }
                var found = service.FilterMembers(Rows.Select(Candidate), query.Search, Achievement)
                    .ToHashSet(ReferenceEqualityComparer.Instance);
                matches = Rows.Where(o => found.Contains(Candidate(o)));
            }
            token.ThrowIfCancellationRequested();
            string Name(Occurrence occurrence)
            {
                token.ThrowIfCancellationRequested();
                return occurrence.Mod.Name;
            }
            if (query.Sort == "name")
                matches = (query.Descending ? matches.OrderByDescending(Name, StringComparer.OrdinalIgnoreCase) :
                    matches.OrderBy(Name, StringComparer.OrdinalIgnoreCase)).ThenBy(o => o.Position);
            else if (query.Descending) matches = matches.Reverse();
            var result = matches as Occurrence[] ?? matches.ToArray();
            token.ThrowIfCancellationRequested();
            last = key;
            return ordered = result;
        }
    }
}
