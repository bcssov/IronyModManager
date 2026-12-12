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

public sealed record InstalledQuery(Guid WorkspaceId, long Revision, string GameId, string Search, string Sort, bool Descending, int Offset, int Limit);

public sealed record InstalledRow(string Id, string Descriptor, string Name, string Alias, string Version,
    string Source, string RemoteId, bool Valid, bool Locked, string Achievement);

public sealed record InstalledPage(Guid WorkspaceId, long Revision, string GameId, int Offset, int Total, int Filtered,
    bool Authoritative, bool Cached, string LockReason, InstalledRow[] Rows);

public sealed partial class GameWorkspace
{
    private InstalledDataset installed;
    private long inspectionGeneration;

    private void InvalidateInstalled()
    {
        lock (selectionLock)
        {
            installed = null;
            inspectionGeneration++;
        }
    }

    public InstalledPage BrowseInstalled(InstalledQuery query, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        if (query == null || query.WorkspaceId == Guid.Empty || query.Revision < 1 || string.IsNullOrWhiteSpace(query.GameId)
            || query.GameId.Length > 64 || query.Search is null or { Length: > 256 } || query.Sort is not ("name" or "version")
            || query.Offset < 0 || query.Limit is < 1 or > 80)
            throw new DiscoveryException("invalid", "Invalid installed mod query.");

        InstalledDataset dataset;
        lock (selectionLock)
        {
            dataset = installed;
            if (query.WorkspaceId != workspaceId || dataset != null && !dataset.Matches(query))
                throw new DiscoveryException("expired", "Discovery changed.");
            if (dataset == null)
                throw new DiscoveryException("unavailable", "Discovery is unavailable.");
        }

        var page = dataset.Query(query, token);
        lock (selectionLock)
        {
            token.ThrowIfCancellationRequested();
            if (dataset != installed)
                throw new DiscoveryException("expired", "Discovery changed.");
            return page;
        }
    }

    // One discovery result, one replaceable ordering of references, no retained DTO pages.
    private sealed class InstalledDataset(IGame game, long generation, InstalledModsResult result, int total,
        string lockReason, IModService service)
    {
        private readonly Lock queryLock = new();
        private readonly Dictionary<IMod, AchievementStatus> achievements = new(ReferenceEqualityComparer.Instance);
        private HashSet<string> collisions;
        private (string Search, string Sort, bool Descending, string Locale) last;
        private IMod[] ordered;

        public bool IsGame(string id) => game.Abrv.Equals(id, StringComparison.OrdinalIgnoreCase);

        public bool Matches(InstalledQuery query) => generation == query.Revision && game.Abrv == query.GameId;

        public InstalledPage Query(InstalledQuery query, CancellationToken token)
        {
            AchievementStatus Achievement(IMod mod)
            {
                token.ThrowIfCancellationRequested();
                if (mod.AchievementStatus != AchievementStatus.NotEvaluated || !result.IsAuthoritative || lockReason != null)
                    return mod.AchievementStatus;
                if (!achievements.TryGetValue(mod, out var value))
                    achievements[mod] = value = service.InspectAchievements(game, mod);
                return value;
            }

            lock (queryLock)
            {
                token.ThrowIfCancellationRequested();
                collisions ??= FindCollisions(token);
                var key = (query.Search, query.Sort, query.Descending, CultureInfo.CurrentUICulture.Name);
                if (ordered == null || last != key)
                {
                    var matches = string.IsNullOrWhiteSpace(query.Search) ? result.Mods :
                        service.FilterInstalledMods(result.Mods, query.Search, Achievement)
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
                    ordered = index;
                    last = key;
                }
                if (query.Offset > 0 && query.Offset >= ordered.Length)
                    throw new DiscoveryException("invalid", "Page outside results.");

                var rows = new InstalledRow[Math.Min(query.Limit, ordered.Length - query.Offset)];
                for (var i = 0; i < rows.Length; i++)
                {
                    var mod = ordered[i + query.Offset];
                    var descriptor = mod.DescriptorFile;
                    var id = string.IsNullOrWhiteSpace(descriptor) || collisions.Contains(descriptor) ? null :
                        Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(game.Type.ToUpperInvariant() + "\0" + descriptor.ToUpperInvariant())));
                    rows[i] = new(id, Label(descriptor, 512), Label(mod.Name, 256), Label(mod.NameOverride, 256),
                        Label(mod.Version, 64), mod.Source.ToString(), mod.RemoteId?.ToString(CultureInfo.InvariantCulture),
                        mod.IsValid, mod.IsLocked, Achievement(mod).ToString());
                }
                return new(query.WorkspaceId, generation, game.Abrv, query.Offset, total, ordered.Length,
                    result.IsAuthoritative, result.FromCache, lockReason, rows);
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
