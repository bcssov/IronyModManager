using System;
using System.Collections.Generic;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using IronyModManager.Models.Common;
using IronyModManager.Services.Common;

namespace IronyModManager.Application;

public sealed record ClipboardRequest(Guid Inspection, Guid Revision, string Operation, string Text, Guid? Ticket, int Offset);
public sealed record ClipboardLine(int? From, int? To, string Name, string Descriptor, string State, bool Historical, bool Repeat, string Canonical);
public sealed record ClipboardReply(string Status, string Text = null, Guid? Ticket = null, bool Applicable = false,
    int Offset = 0, int Total = 0, int Imported = 0, int Added = 0, int Removed = 0, int Moved = 0,
    int Historical = 0, int Repeated = 0, int Unknown = 0, int Ambiguous = 0, ClipboardLine[] Rows = null);

public sealed partial class GameWorkspace
{
    // One finite review per workspace. The ticket references immutable input decisions, never renderer-provided members.
    private sealed record ClipboardPlan(Guid Ticket, Guid Revision, Guid Inspection, long Scan, long Started,
        byte[] Digest, List<StoredMember> Next, ClipboardLine[] Lines, ClipboardReply Summary)
    {
        public bool Applicable => Summary.Applicable;
    }

    private ClipboardPlan clipboardPlan;
    private const int ClipboardLimit = 150_000;
    private const int ClipboardLines = 10_000;
    private const string Separator = " || ";

    private bool PlanCurrent(ClipboardPlan plan) => library?.Revision == plan.Revision && projection?.Inspection == plan.Inspection &&
        installed?.Revision == plan.Scan && Environment.TickCount64 - plan.Started < 600_000;

    public ClipboardReply Clipboard(ClipboardRequest request, DiscoveryRoot root, CancellationToken token)
    {
        lock (selectionLock)
        {
            if (reconciling || recoveryRequired || library?.Active == null || library.Root != root ||
                library.Revision != request.Revision || projection?.Inspection != request.Inspection ||
                projection.Id != library.Active.Info.Id || installed?.Revision != projection.Scan ||
                !installed.Authoritative || installed.LockReason != null || Context(root, out var game).Stamp != library?.Stamp ||
                game == null || safety.IsLocked(game)) return new("stale");
            ApplyRoot(game, root);
            if (installed.Sources != SourceKey(game)) return new("stale");
            if (request.Operation == "discard" && clipboardPlan != null && request.Ticket == clipboardPlan.Ticket)
            {
                clipboardPlan = null;
                return new("discarded");
            }
            if (request.Operation == "page")
            {
                if (clipboardPlan is not { } current || !PlanCurrent(current) || request.Ticket != current.Ticket ||
                    request.Text != null || request.Offset < 0 || request.Offset >= current.Lines.Length) return new("stale");
                return Page(current, request.Offset);
            }
            if (request.Offset != 0 || request.Ticket != null) return new("invalid");
            if (request.Operation is "copyOrder" or "copyMetadata" && request.Text == null)
            {
                var start = OperationTiming.Start();
                var bytes = GC.GetAllocatedBytesForCurrentThread();
                var reply = ExportOrder(request.Operation == "copyMetadata", token);
                OperationTiming.End(request.Operation, start, GC.GetAllocatedBytesForCurrentThread() - bytes);
                return reply;
            }
            if (request.Operation != "preview") return new("invalid");
            clipboardPlan = null;
            if (request.Text is not { Length: > 0 and <= ClipboardLimit } text || projection.Rows.Length > ClipboardLines)
                return new("invalid");
            var stage = OperationTiming.Start();
            var allocated = GC.GetAllocatedBytesForCurrentThread();
            var names = ParseOrder(text);
            OperationTiming.End("clipboardParse", stage, GC.GetAllocatedBytesForCurrentThread() - allocated);
            if (names == null || names.Count == 0) return new("invalid");
            stage = OperationTiming.Start();
            allocated = GC.GetAllocatedBytesForCurrentThread();
            var plan = PlanOrder(names, text, token);
            OperationTiming.End("clipboardPlan", stage, GC.GetAllocatedBytesForCurrentThread() - allocated);
            if (plan == null) return new("invalid");
            clipboardPlan = plan;
            return Page(plan, 0);
        }
    }

    private ClipboardReply Page(ClipboardPlan plan, int offset) =>
        plan.Summary with { Offset = offset, Rows = plan.Lines.Skip(offset).Take(32).ToArray() };

    private string Canonical(Occurrence row)
    {
        var member = library.Active.Model.Members[row.Position - 1];
        return row.Mod.IsVirtual ? member.Name : row.Mod.Name;
    }

    private ClipboardReply ExportOrder(bool metadata, CancellationToken token)
    {
        if (projection.Rows.Length is 0 or > ClipboardLines) return new("invalid");
        var output = new StringBuilder();
        foreach (var row in projection.Rows)
        {
            token.ThrowIfCancellationRequested();
            var name = Canonical(row);
            if (!Field(name)) return new("invalid");
            output.Append(name);
            if (metadata)
            {
                var version = row.Mod.Version;
                if (!string.IsNullOrWhiteSpace(version))
                {
                    if (!Field(version)) return new("invalid");
                    output.Append(Separator).Append(version);
                }
                var url = mods.BuildModUrl(row.Mod);
                if (!string.IsNullOrWhiteSpace(url)) output.Append(Separator).Append(url);
            }
            output.AppendLine();
            if (output.Length > ClipboardLimit) return new("invalid");
        }
        return new("copied", output.ToString());
    }

    private bool Field(string value) => value is { Length: > 0 and <= 1024 } && !string.IsNullOrWhiteSpace(value) &&
        !value.Any(c => char.IsControl(c) || c is '\u2028' or '\u2029') && !value.Contains(Separator, StringComparison.Ordinal);

    private sealed record Input(string Name, string Raw, string Url);

    private List<Input> ParseOrder(string text)
    {
        var names = new List<Input>();
        if (text.IndexOfAny(['\u2028', '\u2029', '\u0085']) >= 0) return null;
        var count = 0;
        foreach (var line in text.AsSpan().EnumerateLines())
        {
            if (++count > ClipboardLines + 1 || line.Length > 3072) return null;
            if (line.IsWhiteSpace()) continue;
            // Legacy paste accepts tab indentation. Keep significant ordinary spaces for exact names.
            var raw = line.Contains('\t') ? line.Trim().ToString() : line.ToString();
            var fields = raw.Split(Separator, StringSplitOptions.None);
            if (fields.Length > 3 || fields.Any(f => !Field(f)) || names.Count >= ClipboardLines) return null;
            string url = null;
            if (fields.Length == 3 || fields.Length == 2 && fields[1].Contains("://", StringComparison.Ordinal))
            {
                url = fields[^1].Trim();
                if (!Uri.TryCreate(url, UriKind.Absolute, out var uri) || uri.Scheme != Uri.UriSchemeHttps ||
                    fields.Length == 3 && fields[1].Contains("://", StringComparison.Ordinal)) return null;
            }
            names.Add(new(fields[0], raw, url));
        }
        return names;
    }

    private ClipboardPlan PlanOrder(List<Input> names, string text, CancellationToken token)
    {
        var current = library.Active.Model.Members;
        var old = projection.Rows;
        var catalogs = installed.Mods.ToArray();
        var byDescriptor = catalogs.ToLookup(m => m.DescriptorFile, StringComparer.OrdinalIgnoreCase);
        var installedNames = catalogs.ToLookup(m => m.Name, StringComparer.Ordinal);
        var placeholders = old.Where(r => r.Descriptor == null && r.Mod.IsVirtual && !string.IsNullOrWhiteSpace(Canonical(r)))
            .GroupBy(Canonical, StringComparer.Ordinal).ToDictionary(g => g.Key, g => new Queue<Occurrence>(g), StringComparer.Ordinal);
        var existing = old.Where(r => r.Descriptor != null && !string.IsNullOrWhiteSpace(Canonical(r))).ToLookup(Canonical, StringComparer.Ordinal);
        var choices = installedNames.Select(g => g.Key).Concat(existing.Select(g => g.Key))
            .Where(n => !string.IsNullOrWhiteSpace(n)).Distinct(StringComparer.Ordinal)
            .ToLookup(n => n, StringComparer.OrdinalIgnoreCase);
        // A supplied URL must match our generated value within the canonical name.
        // Plain and metadata lines share one queue per identity, even in mixed input.
        var installedUrls = catalogs.ToLookup(m => (m.Name, Url: mods.BuildModUrl(m)));
        var queues = new Dictionary<(string Name, string Url), Queue<Occurrence>>();
        var conflicts = new HashSet<(string Name, string Url)>();
        foreach (var group in existing)
        {
            foreach (var bucket in group.GroupBy(r => mods.BuildModUrl(r.Mod), StringComparer.Ordinal))
            {
                var identity = (group.Key, bucket.Key);
                queues.Add(identity, new(bucket));
                if (bucket.Any(r => r.Availability == "ambiguous") ||
                    bucket.Select(r => r.Id ?? r.Descriptor).Distinct(StringComparer.Ordinal).Skip(1).Any())
                    conflicts.Add(identity);
            }
        }
        var urls = installedUrls.Select(g => g.Key).Concat(queues.Keys).Distinct().ToLookup(k => k.Name, k => k.Url, StringComparer.Ordinal);

        var lines = new List<ClipboardLine>();
        var next = new List<StoredMember>();
        var fields = old.Length == 0 ? MemberFields.Descriptor | MemberFields.Name | MemberFields.Path | MemberFields.Source
            : current[old.Length - 1].Fields;
        var used = new HashSet<int>();
        var seen = new HashSet<(string Name, string Url)>();
        for (var index = 0; index < names.Count; index++)
        {
            token.ThrowIfCancellationRequested();
            var input = names[index].Name;
            var key = installedNames.Contains(input) || existing.Contains(input) ? input : input.Trim();
            var folded = choices[key];
            var exact = installedNames.Contains(key) || existing.Contains(key);
            var raw = names[index].Raw;
            var ambiguous = !exact && folded.Skip(1).Any() ||
                raw != input && (choices.Contains(raw) || choices.Contains(raw.Trim()) ||
                    raw.IndexOf(Separator, StringComparison.Ordinal) != raw.LastIndexOf(Separator, StringComparison.Ordinal) &&
                    choices.Contains(raw[..raw.LastIndexOf(Separator, StringComparison.Ordinal)]));
            if (!exact && !ambiguous) key = folded.FirstOrDefault() ?? key;
            var url = names[index].Url;
            if (url == null && urls[key].Skip(1).Any()) ambiguous = true;
            var identity = (key, url ?? urls[key].FirstOrDefault());
            var repeat = !seen.Add(identity);
            var candidates = installedUrls[identity];
            var mod = candidates.FirstOrDefault();
            var queue = queues.GetValueOrDefault(identity);
            if (url != null && mod == null && queue == null && urls.Contains(key)) ambiguous = true;
            var prior = queue?.Count > 0 ? queue.Peek() : null;
            var descriptor = prior?.Descriptor ?? mod?.DescriptorFile;
            if (descriptor?.Length > 1024 || key.Length > 1024) return null;
            string state;
            int? from = null;
            if (ambiguous || conflicts.Contains(identity) || candidates.Skip(1).Any() ||
                mod != null && (string.IsNullOrWhiteSpace(mod.DescriptorFile) || byDescriptor[mod.DescriptorFile].Skip(1).Any() ||
                    prior != null && prior.Id == null))
                state = "ambiguous";
            else if (prior != null)
            {
                queue.Dequeue();
                from = prior.Position;
                used.Add(prior.Position);
                next.Add(current[prior.Position - 1]);
                state = from == index + 1 ? "same" : "move";
            }
            else if (mod == null || mod.IsVirtual || !mod.IsValid || mod.Game != library.Active.Model.Game)
                state = "unknown";
            else
            {
                next.Add(collections.CreateMember(mod, fields));
                state = "add";
            }
            var placeholder = state is "unknown" or "ambiguous";
            if (placeholder)
            {
                // A present, null descriptor occupies one schema-4 slot without a physical binding.
                descriptor = null;
                if (placeholders.TryGetValue(input, out var saved) && saved.TryDequeue(out var unbound))
                {
                    from = unbound.Position;
                    used.Add(unbound.Position);
                    next.Add(current[unbound.Position - 1]);
                }
                else next.Add(new StoredMember { Fields = fields | MemberFields.Name, Name = input });
            }
            lines.Add(new(from, index + 1, input, descriptor, state,
                placeholder || prior?.Mod.IsVirtual == true, repeat, placeholder ? input : key));
        }
        foreach (var row in old.Where(r => !used.Contains(r.Position)))
        {
            var name = Canonical(row) ?? string.Empty;
            if (name.Length > 1024 || row.Descriptor?.Length > 1024) return null;
            lines.Add(new(row.Position, null, name, row.Descriptor, "remove", row.Mod.IsVirtual, false, name));
        }
        // Legacy sparse name columns must be aligned for the reader to see placeholders.
        // Never mutate a stored slot shared with the working collection or history.
        if (lines.Any(l => l.State is "unknown" or "ambiguous") && !fields.HasFlag(MemberFields.Name))
        {
            for (var i = 0; i < next.Count; i++)
            {
                var slot = next[i];
                if (slot.Fields.HasFlag(MemberFields.Name)) continue;
                next[i] = new StoredMember
                {
                    Fields = slot.Fields | MemberFields.Name, Name = lines[i].Canonical,
                    Descriptor = slot.Descriptor, Path = slot.Path, Source = slot.Source
                };
            }
        }
        next.AddRange(current.Skip(old.Length));
        var ticket = Guid.NewGuid();
        var applicable = next.Count == names.Count + current.Count - old.Length;
        for (var i = 1; applicable && i < next.Count; i++)
            if ((next[i - 1].Fields & next[i].Fields) != next[i].Fields) return null;
        var summary = new ClipboardReply("preview", Ticket: ticket, Applicable: applicable, Total: lines.Count,
            Imported: names.Count, Added: names.Count - used.Count, Removed: old.Length - used.Count,
            Moved: lines.Count(l => l.From.HasValue && l.To.HasValue && l.From != l.To), Historical: lines.Count(l => l.Historical),
            Repeated: lines.Count(l => l.Repeat), Unknown: lines.Count(l => l.State == "unknown"),
            Ambiguous: lines.Count(l => l.State == "ambiguous"));
        return new(ticket, library.Revision, projection.Inspection, projection.Scan, Environment.TickCount64,
            SHA256.HashData(Encoding.UTF8.GetBytes(text)), next,
            summary.Unknown + summary.Ambiguous == 0 ? lines.ToArray() : lines.Where(l => l.State is "unknown" or "ambiguous")
                .Concat(lines.Where(l => l.State is not ("unknown" or "ambiguous"))).ToArray(), summary);
    }
}
