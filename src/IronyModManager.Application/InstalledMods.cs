using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using IronyModManager.Models.Common;
using IronyModManager.Services.Common;

namespace IronyModManager.Application;

public sealed record NameQuery(Guid WorkspaceId, string GameId, long Revision, int Offset);
public sealed record NameParticipant(int Group, string Descriptor, string Name, string Source, string RemoteId, bool Valid);
public sealed record NamePage(NameQuery Query, int Total, NameParticipant[] Rows);

public sealed record InstalledQuery(Guid WorkspaceId, long Revision, string GameId, string Search, string Sort, bool Descending, int Offset, int Limit, string Mode = null, Guid? Library = null);

public sealed record InstalledRow(string Id, string Descriptor, string Name, string Alias, string Version,
    string Source, string RemoteId, bool Valid, bool Locked, string Achievement, int? NameRank = null, int? VersionRank = null, int? Tie = null);

public sealed record InstalledPage(Guid WorkspaceId, long Revision, string GameId, int Offset, int Total, int Filtered,
    bool Authoritative, bool Cached, string LockReason, InstalledRow[] Rows, Guid? FilterId = null, string Header = null, string Coverage = null);

public sealed partial class GameWorkspace
{
    public NamePage InspectNames(NameQuery query)
    {
        lock (selectionLock)
        {
            if (query == null || query.WorkspaceId != workspaceId || installed == null ||
                query.Revision != installed.Revision || string.IsNullOrEmpty(query.GameId) || !installed.IsGame(query.GameId))
                throw new DiscoveryException("expired", "Discovery changed.");
            return installed.Names(query);
        }
    }

    private static string DescriptorId(string game, string descriptor) =>
        Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(game.ToUpperInvariant() + "\0" + descriptor.ToUpperInvariant())));

    // The service fallback is keyed by game. Keep its provenance even when the displayed scan is retired.
    private readonly Dictionary<string, string> cacheSources = new(StringComparer.Ordinal);

    private string SourceKey(IGame game) => System.Text.Json.JsonSerializer.Serialize(new
    {
        game.Type, game.UserDirectory, game.ModDescriptorType, game.WorkshopDirectory, game.CustomModDirectory,
        game.SteamAppId, game.BaseSteamGameDirectory, game.LinuxProtonVersion
    });

    private void PrepareDiscovery(IGame game)
    {
        lock (selectionLock)
        {
            var key = SourceKey(game);
            if (cacheSources.TryGetValue(game.Type, out var previous) && previous != key)
                mods.InvalidateInstalledMods(game);
            cacheSources[game.Type] = key;
        }
    }

    private void RequireCurrentSources(InstalledDataset dataset, IGame current, DiscoveryRoot root)
    {
        if (current != null)
        {
            ApplyRoot(current, root);
            if (dataset.Sources == SourceKey(current) && dataset.LockReason == safety.GetLock(current)?.Reason.ToString())
            {
                if (dataset.UpdateRules(current) is { } plan)
                    StartSources(dataset, plan, current.Abrv, replacement != null);
                return;
            }
        }
        InvalidateInstalled();
        throw new DiscoveryException("expired", "Discovery sources changed.");
    }

    private InstalledDataset installed;
    private long inspectionGeneration;

    private void InvalidateInstalled()
    {
        lock (selectionLock)
        {
            RetireSources();
            inspectionGeneration++;
        }
    }

    public InstalledPage BrowseInstalled(InstalledQuery query, CancellationToken token, bool complete = false)
    {
        token.ThrowIfCancellationRequested();
        if (query == null || query.WorkspaceId == Guid.Empty || query.Revision < 1 || string.IsNullOrWhiteSpace(query.GameId)
            || query.GameId.Length > 64 || query.Search is null or { Length: > 256 } || query.Sort is not ("name" or "version")
            || query.Mode is not (null or "browse" or "evaluate") || query.Mode == "evaluate" && query.Limit > 4 ||
            query.Library != null && query.Mode == null || query.Offset < 0 || query.Limit is < 1 or > 80)
            throw new DiscoveryException("invalid", "Invalid installed mod query.");

        InstalledDataset dataset;
        lock (selectionLock)
        {
            dataset = installed;
            if (query.WorkspaceId != workspaceId || dataset != null && !dataset.Matches(query))
                throw new DiscoveryException("expired", "Discovery changed.");
            if (dataset == null)
                throw new DiscoveryException("unavailable", "Discovery is unavailable.");
            RequireCurrentSources(dataset, ObserveCatalog(dataset.Root).Games.FirstOrDefault(e => dataset.IsGame(e.Game.Abrv))?.Game, dataset.Root);
        }

        Projection active = null;
        if (query.Library != null)
        {
            lock (selectionLock)
            {
                if (library?.Revision != query.Library || library.Active == null || dataset != installed)
                    throw new DiscoveryException("expired", "Collection changed.");
                if (projection?.Id == library.Active.Info.Id && projection.Scan == dataset.Revision) active = projection;
                else throw new DiscoveryException("expired", "Collection not reviewed.");
            }
        }
        var page = dataset.Query(query, token, active, complete);
        lock (selectionLock)
        {
            token.ThrowIfCancellationRequested();
            if (dataset != installed || active != null && library?.Revision != query.Library)
                throw new DiscoveryException("expired", "Discovery changed.");
            return page;
        }
    }

    // One immutable row per source in this scan. Ordering, filter and membership remain per query.
    private sealed partial class InstalledDataset(IGame game, long generation, InstalledModsResult result, int total,
        string lockReason, IModService service, DiscoveryRoot root, string sources)
    {
        private readonly Lock queryLock = new();
        private readonly Dictionary<IMod, AchievementStatus> achievements = new(ReferenceEqualityComparer.Instance);
        private readonly Dictionary<IMod, InstalledRow> published = new(ReferenceEqualityComparer.Instance);
        private HashSet<string> collisions;
        private (string Search, string Sort, bool Descending, string Locale, Guid? Library) last;
        private Guid filterId;
        private string header;
        private IMod[] ordered;
        private Dictionary<IMod, (int Name, int Version)> ranks;
        private Dictionary<IMod, int> ties;

        // Equal keys retain the same descriptor/path tie order in both directions.
        private void PrepareRanks(CancellationToken token)
        {
            if (ranks != null) return;
            var index = new Dictionary<IMod, (int, int)>(ReferenceEqualityComparer.Instance);
            IMod prior = null;
            var group = 0;
            foreach (var m in result.Mods.OrderBy(m => m.Name, StringComparer.OrdinalIgnoreCase))
            {
                token.ThrowIfCancellationRequested();
                if (prior == null || !StringComparer.OrdinalIgnoreCase.Equals(prior.Name, m.Name)) group++;
                index[m] = (group, 0);
                prior = m;
            }
            group = 0;
            prior = null;
            foreach (var m in result.Mods.OrderBy(m => m.VersionData))
            {
                token.ThrowIfCancellationRequested();
                if (prior == null || Comparer<Shared.Version>.Default.Compare(prior.VersionData, m.VersionData) != 0) group++;
                index[m] = (index[m].Item1, group);
                prior = m;
            }
            var tie = new Dictionary<IMod, int>(ReferenceEqualityComparer.Instance);
            foreach (var m in result.Mods.OrderBy(m => m.DescriptorFile, StringComparer.OrdinalIgnoreCase)
                .ThenBy(m => m.DescriptorFile, StringComparer.Ordinal).ThenBy(m => m.FullPath, StringComparer.Ordinal)
                .ThenBy(m => m.RemoteId)) tie[m] = tie.Count;
            ties = tie;
            ranks = index;
        }
        private Dictionary<string, IMod> window = [];

        public void Rename(IMod changed)
        {
            lock (queryLock)
            {
                foreach (var mod in Mods)
                {
                    if (!string.Equals(mod.DescriptorFile, changed.DescriptorFile, StringComparison.OrdinalIgnoreCase)) continue;
                    mod.NameOverride = changed.NameOverride;
                    published.Remove(mod);
                }
                // Name sorting uses canonical names. Only search membership can change.
                aliasFilterDirty = !string.IsNullOrWhiteSpace(last.Search);
            }
        }

        public IMod ReviewedRow(string id)
        {
            lock (queryLock) return window.GetValueOrDefault(id);
        }

        public DiscoveryRoot Root => root;
        public string Sources => sources;
        public string LockReason => lockReason;
        public bool IsGame(string id) => game.Abrv.Equals(id, StringComparison.OrdinalIgnoreCase);

        // Keep this read independent of the installed filter, selection and mutation tickets.
        public NamePage Names(NameQuery query)
        {
            var entries = result.DuplicateNames;
            if (!result.IsAuthoritative || result.FromCache || query.Offset < 0 || query.Offset >= entries.Length)
                throw new DiscoveryException("expired", "No current registration group.");
            var rows = entries.Skip(query.Offset).Take(48).Select(entry =>
                new NameParticipant(entry.Group, entry.Mod.DescriptorFile, Label(entry.Mod.Name, 256),
                    entry.Mod.Source.ToString(), entry.Mod.RemoteId?.ToString(CultureInfo.InvariantCulture), entry.Mod.IsValid));
            return new(query, entries.Length, rows.ToArray());
        }

        public bool Matches(InstalledQuery query) => generation == query.Revision && game.Abrv == query.GameId;

        public long Revision => generation;
        public IEnumerable<IMod> Mods => result.Mods;
        public bool Authoritative => result.IsAuthoritative;

        private bool aliasFilterDirty;
        private bool incomplete;
        private bool finished = result.Census == null;
        private bool achievementSearch;
        public long Changes { get; private set; }

        public ISourceCensus Plan { get; private set; } = result.Census;

        public ISourceCensus UpdateRules(IGame current)
        {
            var next = Plan?.WithRules(current);
            if (next == Plan) return null;
            lock (queryLock)
            {
                Plan = next;
                finished = incomplete = false;
                achievements.Clear();
                published.Clear();
                if (achievementSearch) { ordered = null; filterId = Guid.Empty; }
                return next;
            }
        }

        public string Coverage()
        {
            lock (queryLock)
            {
                if (!finished) Plan?.PrioritizeCoverage();
                return !finished ? "pending" : incomplete ? "incomplete" : null;
            }
        }

        public bool Live(IMod mod) => result.Census?.IsCurrent(mod) ?? true;

        public void Apply(SourceObservation update)
        {
            lock (queryLock)
            {
                foreach (var mod in update.References)
                {
                    achievements[mod] = update.Status;
                    if (update.State is "absent" or "unavailable")
                    {
                        mod.IsValid = false;
                        published.Remove(mod);
                    }
                }
                incomplete |= update.State != "verified" || update.Status is not
                    (AchievementStatus.Compatible or AchievementStatus.NotCompatible);
                Changes++;
                if (achievementSearch) { ordered = null; filterId = Guid.Empty; }
            }
        }

        public void Finish(bool failed)
        {
            lock (queryLock)
            {
                if (finished && !failed) return;
                finished = true;
                incomplete |= failed;
                Changes++;
                if (achievementSearch) { ordered = null; filterId = Guid.Empty; }
            }
        }

        /// <summary>The finished result of a check, or nothing. Never starts one.</summary>
        public AchievementStatus? KnownAchievement(IMod mod)
        {
            lock (queryLock)
            {
                var status = mod.IsVirtual ? mod.AchievementStatus : achievements.GetValueOrDefault(mod, mod.AchievementStatus);
                return status is AchievementStatus.Compatible or AchievementStatus.NotCompatible ? status : null;
            }
        }

        public AchievementStatus Achievement(IMod mod, CancellationToken token)
        {
            token.ThrowIfCancellationRequested();
            lock (queryLock)
            {
                if (mod.IsVirtual || mod.AchievementStatus != AchievementStatus.NotEvaluated || !result.IsAuthoritative || lockReason != null)
                    return mod.AchievementStatus;
                if (result.Census != null) return achievements.GetValueOrDefault(mod, AchievementStatus.NotEvaluated);
                if (!achievements.TryGetValue(mod, out var value))
                    achievements[mod] = value = service.InspectAchievements(game, mod);
                return value;
            }
        }

        private string Identity(IMod mod) => published.TryGetValue(mod, out var row) ? row.Id : string.IsNullOrWhiteSpace(mod.DescriptorFile) || collisions.Contains(mod.DescriptorFile)
            ? null : DescriptorId(game.Type, mod.DescriptorFile);

        public (IMod Mod, string Id)[] Reviewed(Guid filter, Guid revision, CancellationToken token)
        {
            lock (queryLock)
            {
                if (aliasFilterDirty || ordered == null || achievementSearch && (!finished || incomplete) || filterId != filter || last.Library != revision || last.Locale != CultureInfo.CurrentUICulture.Name ||
                    header is null or "empty") return null;
                return ordered.Where(m => m.IsValid && !m.IsVirtual).Select(m =>
                {
                    token.ThrowIfCancellationRequested();
                    return (m, Identity(m));
                }).ToArray();
            }
        }

        public InstalledPage Query(InstalledQuery query, CancellationToken token, Projection active, bool complete)
        {
            lock (queryLock)
            {
                token.ThrowIfCancellationRequested();
                collisions ??= FindCollisions(token);
                var key = (query.Search, query.Sort, query.Descending, CultureInfo.CurrentUICulture.Name, query.Library);
                if (aliasFilterDirty || ordered == null || last != key)
                {
                    achievementSearch = !string.IsNullOrWhiteSpace(query.Search) && service.QueryContainsAchievements(query.Search);
                    if (achievementSearch && !finished) Plan?.PrioritizeCoverage();
                    var matches = string.IsNullOrWhiteSpace(query.Search) ? result.Mods :
                        active != null ? service.FilterActiveMods(result.Mods, query.Search, mod => Achievement(mod, token),
                        mod => active.Included.Contains(Identity(mod))) :
                        service.FilterInstalledMods(result.Mods, query.Search, mod => Achievement(mod, token))
                        ?? throw new DiscoveryException("membership", "Collection membership unavailable.");
                    token.ThrowIfCancellationRequested();
                    var sorted = query.Sort == "version"
                        ? (query.Descending ? matches.OrderByDescending(m => m.VersionData) : matches.OrderBy(m => m.VersionData))
                        : (query.Descending ? matches.OrderByDescending(m => m.Name, StringComparer.OrdinalIgnoreCase)
                            : matches.OrderBy(m => m.Name, StringComparer.OrdinalIgnoreCase));
                    var index = sorted.ThenBy(m => m.DescriptorFile, StringComparer.OrdinalIgnoreCase)
                        .ThenBy(m => m.DescriptorFile, StringComparer.Ordinal)
                        .ThenBy(m => m.FullPath, StringComparer.Ordinal).ThenBy(m => m.RemoteId).ToArray();
                    token.ThrowIfCancellationRequested();
                    var valid = 0;
                    var included = 0;
                    var ambiguous = false;
                    if (active != null)
                    {
                        foreach (var m in index)
                        {
                            token.ThrowIfCancellationRequested();
                            if (!m.IsValid || m.IsVirtual) continue;
                            valid++;
                            var id = Identity(m);
                            if (id == null) ambiguous = true;
                            else if (active.Included.Contains(id)) included++;
                        }
                    }
                    header = active == null ? null : ambiguous || achievementSearch && (!finished || incomplete) ? "unavailable" : valid == 0 ? "empty" :
                        included == 0 ? "none" : included == valid ? "all" : "mixed";
                    if (!aliasFilterDirty || ordered == null || last != key || !ordered.SequenceEqual(index, ReferenceEqualityComparer.Instance))
                    filterId = Guid.NewGuid();
                aliasFilterDirty = false;
                    ordered = index;
                    last = key;
                }
                if (query.Offset > 0 && query.Offset >= ordered.Length)
                    throw new DiscoveryException("invalid", "Page outside results.");

                if (complete) PrepareRanks(token);
                var reviewed = query.Mode == "evaluate" ? null : new Dictionary<string, IMod>();
                var rows = new InstalledRow[complete ? ordered.Length : Math.Min(query.Limit, ordered.Length - query.Offset)];
                for (var i = 0; i < rows.Length; i++)
                {
                    token.ThrowIfCancellationRequested();
                    var mod = ordered[i + query.Offset];
                    if (complete && query.Mode == "browse" && published.TryGetValue(mod, out var cached))
                    {
                        if (achievements.TryGetValue(mod, out var status) && cached.Achievement != status.ToString())
                            published[mod] = cached = cached with { Achievement = status.ToString() };
                        rows[i] = cached;
                        if (cached.Id != null) reviewed[cached.Id] = mod;
                        continue;
                    }
                    var descriptor = mod.DescriptorFile;
                    var id = string.IsNullOrWhiteSpace(descriptor) || collisions.Contains(descriptor) ? null :
                        DescriptorId(game.Type, descriptor);
                    if (id != null && reviewed != null) reviewed[id] = mod;
                    rows[i] = new(id, Label(descriptor, 512), Label(mod.Name, 256), Label(mod.NameOverride, 256),
                        Label(mod.Version, 64), mod.Source.ToString(), mod.RemoteId?.ToString(CultureInfo.InvariantCulture),
                        mod.IsValid, mod.IsLocked, (query.Mode == "browse" ? achievements.GetValueOrDefault(mod, mod.AchievementStatus)
                            : Achievement(mod, token)).ToString(), complete ? ranks[mod].Name : null, complete ? ranks[mod].Version : null, complete ? ties[mod] : null);
                    if (complete && query.Mode == "browse") published[mod] = rows[i];
                }
                if (reviewed != null) window = reviewed;
                return new(query.WorkspaceId, generation, game.Abrv, query.Offset, total, ordered.Length,
                    result.IsAuthoritative, result.FromCache, lockReason, rows, active == null ? null : filterId, header,
                    achievementSearch ? Coverage() : null);
            }
        }

        private HashSet<string> FindCollisions(CancellationToken token)
        {
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var duplicates = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var mod in result.Mods)
            {
                token.ThrowIfCancellationRequested();
                if (!seen.Add(mod.DescriptorFile)) duplicates.Add(mod.DescriptorFile);
            }
            return duplicates;
        }

        private string Label(string value, int limit)
        {
            if (string.IsNullOrWhiteSpace(value)) return null;
            if (value.Length <= limit) return value;
            return value[..(char.IsHighSurrogate(value[limit - 2]) ? limit - 2 : limit - 1)] + "…";
        }
    }
}
