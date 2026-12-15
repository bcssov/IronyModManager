using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using IronyModManager.Services.Common;

namespace IronyModManager.Services;

internal sealed class ReportComparison
{
    private readonly StringBuilder details = new();
    public int Ambiguous { get; private set; }
    public int Changed { get; private set; }
    public int Missing { get; private set; }
    public int Extra { get; private set; }
    public int MissingGroups { get; private set; }
    public int ExtraGroups { get; private set; }
    public bool Different => Changed + Missing + Extra + MissingGroups + ExtraGroups > 0;
    public byte[] Content => Encoding.UTF8.GetBytes(details.ToString());

    public void Note(string sign, string name, string file = "", string hashes = "")
    {
        details.Append(sign).Append(' ').Append(name).Append('\t').Append(file).Append('\t').AppendLine(hashes);
        if (details.Length > ReportCodec.Limit / 3) throw new InvalidDataException();
    }

    public void Compare(List<ReportGroup> current, List<ReportGroup> expected, HashSet<string> unavailable, CancellationToken token, HashSet<int> unavailableTypes = null)
    {
        var actual = current.ToLookup(g => (g.ReportType, g.Name));
        var input = expected.ToLookup(g => (g.ReportType, g.Name));
        foreach (var key in actual.Select(g => g.Key).Union(input.Select(g => g.Key)))
        {
            token.ThrowIfCancellationRequested();
            var name = key.Name;
            if (unavailableTypes?.Contains(key.ReportType) == true)
            {
                Note("!", name);
                continue;
            }
            var partial = key.ReportType == 0 && unavailable.Contains(name);
            if (partial && !actual.Contains(key)) continue;
            var left = actual[key].ToArray();
            var right = input[key].ToArray();
            if (!partial && (left.Length == 0 || right.Length == 0))
            {
                MissingGroups += right.Length;
                ExtraGroups += left.Length;
                Note(left.Length == 0 ? "-[]" : "+[]", name, Math.Max(left.Length, right.Length).ToString());
                continue;
            }
            if (partial || left.Length > 1 || right.Length > 1)
            {
                // A legacy name cannot identify one of several different registrations.
                // Compare exact multisets, never join an arbitrary pair by position.
                var remaining = right.GroupBy(Fingerprint).ToDictionary(g => g.Key, g => g.Count());
                var different = left.Length != right.Length;
                foreach (var group in left)
                {
                    token.ThrowIfCancellationRequested();
                    var fingerprint = Fingerprint(group);
                    if (!remaining.TryGetValue(fingerprint, out var n) || n == 0) different = true;
                    else remaining[fingerprint] = n - 1;
                }
                if (!partial) MissingGroups += Math.Max(0, right.Length - left.Length);
                ExtraGroups += Math.Max(0, left.Length - right.Length);
                Ambiguous++;
                Note(different ? "?≠" : "?=", name, $"{right.Length} → {left.Length}");
                continue;
            }
            var a = left[0].Reports.ToLookup(f => f.File);
            var b = right[0].Reports.ToLookup(f => f.File);
            foreach (var file in a.Select(g => g.Key).Union(b.Select(g => g.Key)))
            {
                token.ThrowIfCancellationRequested();
                if (a[file].Skip(1).Any() || b[file].Skip(1).Any())
                {
                    Ambiguous++;
                    Note("?", name, file);
                    continue;
                }
                var now = a[file].FirstOrDefault()?.Hash;
                var old = b[file].FirstOrDefault()?.Hash;
                if (now == old) continue;
                if (now == null) Missing++;
                else if (old == null) Extra++;
                else Changed++;
                Note(now == null ? "-" : old == null ? "+" : "≠", name, file, $"{old} → {now}");
            }
        }
    }

    private string Fingerprint(ReportGroup group) => string.Join('\n', group.Reports.OrderBy(f => f.File, StringComparer.Ordinal)
        .ThenBy(f => f.Hash, StringComparer.Ordinal).Select(f => f.Hash + f.File));
}
