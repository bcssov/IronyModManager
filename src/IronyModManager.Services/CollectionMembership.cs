using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using IronyModManager.Models.Common;
using IronyModManager.Services.Common;
using NaturalSort.Extension;

namespace IronyModManager.Services;

public partial class ModCollectionService
{
    public virtual StoredMember CreateMember(IMod mod, MemberFields fields)
    {
        var row = new StoredMember { Fields = fields, Descriptor = mod.DescriptorFile };
        if (fields.HasFlag(MemberFields.Name)) row.Name = mod.Name;
        if (fields.HasFlag(MemberFields.Path)) row.Path = mod.FullPath;
        if (fields.HasFlag(MemberFields.Source) && mod.RemoteId.HasValue && mod.Source != ModSource.Local)
        {
            row.Source = GetModelInstance<IModCollectionSourceInfo>();
            if (mod.Source == ModSource.Steam) row.Source.SteamId = mod.RemoteId;
            else if (mod.Source == ModSource.Paradox) row.Source.ParadoxId = mod.RemoteId;
        }
        return row;
    }

    public virtual CollectionEditOutcome ChangeMembership(IModCollection reviewed, IReadOnlyList<(IMod Mod, bool Included)> additions,
        IReadOnlyList<int> positions, Func<bool> isCurrent, Action beginCommit, CancellationToken token, int? destination = null,
            IReadOnlyList<string> names = null, bool descending = false,
            IReadOnlyList<StoredMember> restore = null, bool filterWide = false, IWorkingCollections working = null, IModCollection[] snapshot = null)
    {
        lock (serviceLock)
        {
            token.ThrowIfCancellationRequested();
            var game = GameService.GetSelected();
            if (game == null || game.Type != reviewed.Game) return new("stale");
            if (gameStateSafetyService?.IsLocked(game) != false) return new("blocked", Reason: "locked");
            if (restore != null ? names != null || destination.HasValue || positions.Count != 0 || additions.Count != 0 :
                names != null ? destination.HasValue || positions.Count != 0 || additions.Count != 0 :
                destination.HasValue && positions.Count == 0 || positions.Count > 0 && additions.Count > 0 ||
                !filterWide && positions.Count == 0 && additions.Count == 0 ||
                !filterWide && (positions.Count > 80 || additions.Count > 80))
                return new("blocked");

            var all = working == null ? StorageProvider.GetModCollections().ToList() :
                snapshot.Select(c => c.CollectionId == reviewed.CollectionId ? Mapper.Map<IModCollection>(c) : c).ToList();
            var catalog = all.Where(c => c.Game == game.Type)
                .OrderBy(c => c.Name, StringComparer.OrdinalIgnoreCase.WithNaturalSort()).ToArray();
            var active = catalog.Where(c => c.IsSelected).Take(2).ToArray();
            if (active.Length != 1) return new("stale");
            var draft = active[0];
            if (draft.CollectionId != reviewed.CollectionId || draft.OwnershipId != reviewed.OwnershipId ||
                draft.Name != reviewed.Name || draft.PatchDirectoryName != reviewed.PatchDirectoryName ||
                draft.OwnershipRoot != reviewed.OwnershipRoot ||
                !draft.Members.SequenceEqual(reviewed.Members, StoredMember.ContentComparer)) return new("stale");

            var rows = draft.Members;
            var count = rows.TakeWhile(r => r.Fields.HasFlag(MemberFields.Descriptor)).Count();
            var changed = true;
            List<StoredMember> next = null;
            if (restore != null) next = restore.ToList();
            else if (names != null)
            {
                if (names.Count != count) return new("stale");
                var range = Enumerable.Range(0, count);
                var order = descending ? range.OrderByDescending(i => names[i], StringComparer.OrdinalIgnoreCase) :
                    range.OrderBy(i => names[i], StringComparer.OrdinalIgnoreCase);
                next = order.Select(i => rows[i]).Concat(rows.Skip(count)).ToList();
            }
            else if (positions.Count > 0 || filterWide && additions.Count == 0)
            {
                if (positions.Any(p => p < 1 || p > count) || positions.Distinct().Count() != positions.Count)
                    return new("stale");
                if (destination is int start)
                {
                    if (start < 1 || start > count - positions.Count + 1) return new("stale");
                    // Only the descriptor prefix participates. Reuse entire slots, including absent/null metadata.
                    var selected = positions.ToHashSet();
                    var block = positions.Order().Select(p => rows[p - 1]).ToArray();
                    next = rows.Where((_, i) => !selected.Contains(i + 1)).ToList();
                    next.InsertRange(start - 1, block);
                }
                else
                {
                    var removed = positions.ToHashSet();
                    next = rows.Where((_, i) => !removed.Contains(i + 1)).ToList();
                }
            }
            else
            {
                if (additions.Select(item => item.Mod).Any(m => m == null || m.Game != game.Type || m.IsVirtual || !m.IsValid ||
                    string.IsNullOrWhiteSpace(m.DescriptorFile))) return new("blocked", Reason: "mod");
                var descriptors = rows.Take(count).Select(r => r.Descriptor).ToHashSet(StringComparer.OrdinalIgnoreCase);
                var added = new List<StoredMember>(additions.Count);
            var keys = new ModKeys();
            // Copies can share a legacy key, so a stored row with this key may name another copy.
            // The inspected projection already decided inclusion by resolving every stored row.
            var chosen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                foreach (var (mod, included) in additions)
                {
                    token.ThrowIfCancellationRequested();
                    if (included || !(keys.IsSourceKey(mod.DescriptorFile) ? chosen : descriptors).Add(mod.DescriptorFile)) continue;
                    // Each historical column is a prefix. Preserve gaps and insert before any metadata-only tail.
                    var fields = count == 0 ? MemberFields.Descriptor | MemberFields.Name | MemberFields.Path | MemberFields.Source
                        : rows[count - 1].Fields;
                    added.Add(CreateMember(mod, fields));
                }
                changed = added.Count > 0;
                rows.InsertRange(count, added);
            }

            if (next != null)
            {
                for (var i = 1; i < next.Count; i++)
                {
                    if ((next[i - 1].Fields & next[i].Fields) != next[i].Fields) return new("metadataGap");
                }
                changed = !rows.SequenceEqual(next, StoredMember.ContentComparer);
                if (changed) draft.Members = next;
            }

            if (!isCurrent() || GameService.GetSelected()?.Type != game.Type) return new("stale");
            if (gameStateSafetyService.IsLocked(game)) return new("blocked", Reason: "locked");
            token.ThrowIfCancellationRequested();
            if (!changed) return new("unchanged");
            beginCommit();
            if (working != null)
            {
                working.Accept(draft);
                return new("changed", catalog);
            }
            try
            {
                return StorageProvider.SetModCollections(all) ? new("changed", catalog) : new("failed");
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                return new("failed");
            }
        }
    }
}
