using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text.Json;
using System.Threading;
using IronyModManager.Models.Common;
using IronyModManager.Storage.Common;

namespace IronyModManager.Storage;

/// <summary>One exclusive transaction per census. Segment files are immutable after sealing.</summary>
public sealed class SourceInventory : ISourceInventory
{
    private const int Target = 8 << 20, Maximum = 96 << 20, ManifestLimit = 32 << 20;
    private sealed record Part(Guid Segment, long Offset, int Length);
    private sealed record Entry(string Binding, Guid Generation, int Reader, int Encoding,
        int Count, string Digest, Part[] Parts);
    private sealed record Index(int Format, string Scope, Guid Generation, Guid Parent, Dictionary<string, Entry> Entries);
    private sealed record Envelope(Index Index, string Digest);
    private sealed record Answer(Guid Generation, AchievementStatus Status);
    private sealed record Results(Guid Basis, AchievementCompatibilitySchema Rules, Dictionary<string, Answer> Rows);
    private sealed record AchievementFile(Results Results, string Digest);
    private readonly Dictionary<string, Answer> previous = [];
    private readonly Dictionary<string, Entry> entries = new(StringComparer.Ordinal);
    private readonly Dictionary<string, Answer> answers = new(StringComparer.Ordinal);
    private readonly string directory, scope;
    private readonly AchievementCompatibilitySchema schema;
    private readonly FileStream lease;
    private readonly Lock sync = new();
    private Guid basis, segment;
    private FileStream output;
    private long written, retired;
    private bool changed, finished;
    private string before;

    public SourceInventory(string profile, string key, AchievementCompatibilitySchema rules)
    {
        if (!Valid(key)) throw new ArgumentException(nameof(key));
        scope = key;
        schema = rules;
        var root = Path.Combine(profile, "source-inventory-v1");
        directory = Path.Combine(root, key);
        foreach (var path in new[] { root, directory })
        {
            if (new DirectoryInfo(path).LinkTarget != null) throw new IOException("Linked cache directory.");
            Directory.CreateDirectory(path);
        }
        lease = new FileStream(Owned("writer.lock"), FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None);
        try
        {
            var index = Load();
            if (index == null) return;
            basis = index.Generation;
            foreach (var (id, entry) in index.Entries)
                if (Valid(id) && ValidEntry(entry)) entries[id] = entry;
                else changed = true;
            LoadAchievements();
        }
        catch { lease.Dispose(); throw; }
    }

    private void LoadAchievements()
    {
        try
        {
            if (Metadata("achievements.json") is not { } bytes) return;
            var evidence = JsonSerializer.Deserialize<AchievementFile>(bytes);
            if (evidence?.Results is not { Rows.Count: <= 50000 } result ||
                result.Basis != basis || result.Rules != schema ||
                evidence.Digest != Hash(JsonSerializer.SerializeToUtf8Bytes(result))) return;
            foreach (var (id, answer) in result.Rows)
                if (answer is { Status: AchievementStatus.Compatible or AchievementStatus.NotCompatible } &&
                    entries.GetValueOrDefault(id)?.Generation == answer.Generation) previous[id] = answer;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException) { }
    }

    public Guid? Generation(string id) { lock (sync) return entries.GetValueOrDefault(id)?.Generation; }

    public AchievementStatus? LastKnown(string id, string binding)
    {
        lock (sync) return entries.GetValueOrDefault(id)?.Binding == binding ? previous.GetValueOrDefault(id)?.Status : null;
    }

    public void Classify(string id, string binding, AchievementStatus status)
    {
        lock (sync)
        {
            if (!entries.TryGetValue(id, out var item) || item.Binding != binding) throw new InvalidDataException();
            if (status is AchievementStatus.Compatible or AchievementStatus.NotCompatible)
                answers[id] = new(item.Generation, status);
            else answers.Remove(id);
        }
    }

    private bool Valid(string value) => value is { Length: 64 } && value.All(char.IsAsciiHexDigitUpper);

    private bool ValidEntry(Entry entry) => entry is { Reader: 1, Encoding: 1, Count: >= 0 and <= 500000,
        Parts.Length: > 0 and <= 13 } && Valid(entry.Binding) && Valid(entry.Digest) && entry.Generation != Guid.Empty &&
        entry.Parts.All(p => p is { Offset: >= 0 and < Target, Length: > 0 and <= Target } &&
            p.Segment != Guid.Empty && p.Offset + p.Length <= Target) && entry.Parts.Sum(p => (long)p.Length) <= Maximum;

    private string Owned(string name)
    {
        var path = Path.Combine(directory, name);
        if (new DirectoryInfo(directory).LinkTarget != null || Directory.GetParent(directory).LinkTarget != null ||
            new FileInfo(path).LinkTarget != null) throw new IOException("Linked inventory artifact.");
        return path;
    }

    private string Hash(byte[] bytes) => Convert.ToHexString(SHA256.HashData(bytes));
    private byte[] Metadata(string name)
    {
        var path = Owned(name);
        if (new FileInfo(path) is not { Exists: true, Length: <= ManifestLimit }) return null;
        using var stream = File.OpenRead(path);
        if (stream.Length > ManifestLimit) return null;
        var buffer = new byte[stream.Length];
        stream.ReadExactly(buffer);
        return buffer;
    }

    private Index Load()
    {
        var bytes = Metadata("manifest.json");
        before = bytes == null ? null : Hash(bytes);
        if (bytes == null) return null;
        try
        {
            var envelope = JsonSerializer.Deserialize<Envelope>(bytes);
            return envelope?.Index is { Format: 1, Entries.Count: <= 50000 } index &&
                index.Scope == scope && index.Generation != Guid.Empty &&
                envelope.Digest == Hash(JsonSerializer.SerializeToUtf8Bytes(index)) ? index : null;
        }
        catch (JsonException) { return null; }
    }

    public InventoryStatistics Statistics
    {
        get { lock (sync) return new(written, retired, entries.Count, entries.Values.SelectMany(e => e.Parts).Select(p => p.Segment).Distinct().Count()); }
    }

    public string[] Read(string id, string binding) => LoadList(id, binding, null);

    private string[] LoadList(string id, string binding, byte[] identical)
    {
        lock (sync)
        {
            ObjectDisposedException.ThrowIf(lease.SafeFileHandle.IsClosed, this);
            if (!entries.TryGetValue(id, out var entry) || entry.Binding != binding) return null;
            try
            {
                var buffer = new byte[entry.Parts.Sum(p => p.Length)];
                var offset = 0;
                foreach (var part in entry.Parts)
                {
                    if (part.Segment == segment) output?.Flush();
                    using var file = File.OpenRead(Owned($"{part.Segment:N}.seg"));
                    if (file.Length > Target || file.Length < part.Offset + part.Length) return null;
                    file.Position = part.Offset;
                    file.ReadExactly(buffer.AsSpan(offset, part.Length));
                    offset += part.Length;
                }
                if (identical != null) return buffer.AsSpan().SequenceEqual(identical) ? [] : null;
                if (Digest(buffer) != entry.Digest) return null;
                var json = new Utf8JsonReader(buffer);
                if (!json.Read() || json.TokenType != JsonTokenType.StartArray) return null;
                for (int i = 0; i < entry.Count; i++)
                    if (!json.Read() || json.TokenType != JsonTokenType.String || json.ValueSpan.Length > 196608) return null;
                if (!json.Read() || json.TokenType != JsonTokenType.EndArray || json.Read()) return null;
                var names = JsonSerializer.Deserialize<string[]>(buffer);
                if (names?.Length != entry.Count) return null;
                long size = 0;
                for (int i = 0; i < names.Length; i++)
                    if (names[i] is null or { Length: > 32768 } || (size += names[i].Length) > 16000000 ||
                        i > 0 && string.CompareOrdinal(names[i - 1], names[i]) > 0) return null;
                return names;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException) { return null; }
        }
    }

    private string Digest(byte[] bytes)
    {
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        hash.AppendData("reader1-ordinal-json1\0"u8);
        hash.AppendData(bytes);
        return Convert.ToHexString(hash.GetHashAndReset());
    }

    private Part[] Append(ReadOnlySpan<byte> bytes)
    {
        var parts = new List<Part>();
        while (!bytes.IsEmpty)
        {
            if (output == null)
            {
                segment = Guid.NewGuid();
                output = new(Owned($"{segment:N}.seg"), FileMode.CreateNew, FileAccess.Write, FileShare.Read);
            }
            int count = Math.Min(bytes.Length, Target - (int)output.Position);
            parts.Add(new(segment, output.Position, count));
            output.Write(bytes[..count]);
            written += count;
            bytes = bytes[count..];
            if (output.Position == Target) Seal();
        }
        changed = true;
        return parts.ToArray();
    }

    private void Seal()
    {
        if (output == null) return;
        try { output.Flush(true); }
        finally { output.Dispose(); output = null; }
    }

    public InventoryDifference Observe(string id, string binding, string[] sorted, AchievementStatus status)
    {
        lock (sync)
        {
            if (finished || !Valid(id) || !Valid(binding) || sorted.Length > 500000) throw new InvalidDataException();
            var bytes = JsonSerializer.SerializeToUtf8Bytes(sorted);
            if (bytes.Length > Maximum) throw new InvalidDataException();
            var digest = Digest(bytes);
            entries.TryGetValue(id, out var old);
            var same = old?.Digest == digest && old.Count == sorted.Length;
            var prior = old == null ? null : LoadList(id, old.Binding, same ? bytes : null);
            var reuse = same && prior != null;
            var entry = reuse ? old with { Binding = binding } :
                new Entry(binding, Guid.NewGuid(), 1, 1, sorted.Length, digest, Append(bytes));
            if (entry != old) changed = true;
            entries[id] = entry;
            if (status is AchievementStatus.Compatible or AchievementStatus.NotCompatible)
                answers[id] = new(entry.Generation, status);
            else answers.Remove(id);
            if (reuse) return new(0, 0, true);
            prior ??= [];
            int left = 0, right = 0, equal = 0;
            while (left < prior.Length && right < sorted.Length)
            {
                var comparison = string.CompareOrdinal(prior[left], sorted[right]);
                if (comparison == 0) equal++;
                if (comparison <= 0) left++;
                if (comparison >= 0) right++;
            }
            return new(sorted.Length - equal, prior.Length - equal, false);
        }
    }

    // Repack at most one segment per transaction. Split records stay pinned as a unit.
    private void Compact(CancellationToken token)
    {
        foreach (var group in entries.Where(e => e.Value.Parts.Length == 1)
            .GroupBy(e => e.Value.Parts[0].Segment))
        {
            var segmentFile = new FileInfo(Owned($"{group.Key:N}.seg"));
            if (!segmentFile.Exists || segmentFile.Length < 65536 ||
                group.Sum(x => x.Value.Parts[0].Length) * 2 >= segmentFile.Length ||
                entries.Values.Any(e => e.Parts.Length > 1 && e.Parts.Any(p => p.Segment == group.Key))) continue;
            foreach (var (id, entry) in group)
            {
                token.ThrowIfCancellationRequested();
                if (Read(id, entry.Binding) is { } rows)
                    entries[id] = entry with { Parts = Append(JsonSerializer.SerializeToUtf8Bytes(rows)) };
            }
            break;
        }
    }

    private void Replace(string name, byte[] bytes, CancellationToken token)
    {
        if (bytes.Length > ManifestLimit) throw new InvalidDataException();
        var staging = Owned($"{Guid.NewGuid():N}.tmp");
        using (var stream = new FileStream(staging, FileMode.CreateNew, FileAccess.Write, FileShare.None))
        {
            stream.Write(bytes);
            stream.Flush(true);
        }
        token.ThrowIfCancellationRequested();
        File.Move(staging, Owned(name), true);
        written += bytes.Length;
    }

    public void Publish(IReadOnlySet<string> retained, CancellationToken token)
    {
        lock (sync)
        {
            if (finished) throw new InvalidOperationException();
            finished = true;
            foreach (var key in entries.Keys.Where(id => !retained.Contains(id)).ToArray())
                changed |= entries.Remove(key);
            Seal();
            if (changed) Compact(token);
            Seal();
            if (changed || basis == Guid.Empty)
            {
                var next = new Index(1, scope, Guid.NewGuid(), basis, entries);
                if (entries.Count > 50000 || entries.Values.Any(e => !ValidEntry(e))) throw new InvalidDataException();
                var bytes = JsonSerializer.SerializeToUtf8Bytes(new Envelope(next, Hash(JsonSerializer.SerializeToUtf8Bytes(next))));
                var current = Metadata("manifest.json");
                if (before != (current == null ? null : Hash(current))) throw new IOException("Inventory basis changed.");
                Replace("manifest.json", bytes, token);
                basis = next.Generation;
            }

            var results = new Results(basis, schema, answers.OrderBy(e => e.Key, StringComparer.Ordinal).ToDictionary());
            var encoded = JsonSerializer.SerializeToUtf8Bytes(new AchievementFile(results, Hash(JsonSerializer.SerializeToUtf8Bytes(results))));
            if (!encoded.AsSpan().SequenceEqual(Metadata("achievements.json"))) Replace("achievements.json", encoded, token);

            var reachable = entries.Values.SelectMany(e => e.Parts).Select(p => p.Segment).ToHashSet();
            int budget = 128;
            foreach (var path in Directory.EnumerateFiles(directory))
            {
                token.ThrowIfCancellationRequested();
                if (Path.GetExtension(path) is not (".seg" or ".tmp") ||
                    !Guid.TryParseExact(Path.GetFileNameWithoutExtension(path), "N", out var id) || reachable.Contains(id)) continue;
                var file = new FileInfo(Owned(Path.GetFileName(path)));
                retired += file.Length;
                file.Delete();
                if (--budget == 0) break;
            }
        }
    }

    public void Dispose()
    {
        lock (sync)
        {
            try { output?.Dispose(); }
            finally { lease.Dispose(); }
        }
    }
}
