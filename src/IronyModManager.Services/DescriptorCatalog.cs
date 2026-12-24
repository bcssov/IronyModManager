using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text.Json;
using System.Threading;
using IronyModManager.IO.Common.Readers;
using IronyModManager.Models.Common;
using IronyModManager.Storage.Common;
using IronyModManager.Shared;

namespace IronyModManager.Services;

// Only the read-only workspace projection uses these fields. Descriptor writes,
// Apply and solver must still read their complete domain input.
internal sealed class DescriptorCatalog(IStorageProvider storage, IGame game, string profile,
    Func<IMod> create, CancellationToken token)
{
    private sealed record Entry(string File, long Size, DateTime? Modified, string Digest,
        string Name, string Version, string FileName, long? Id, ModSource Source, bool Locked,
        string Descriptor, string Path, bool Valid, string ModVersion, bool VersionFallback);
    private sealed record Snapshot(string Key, string Checksum, Entry[] Rows);

    private readonly ConcurrentDictionary<string, Entry> next = new(StringComparer.Ordinal);
    private Dictionary<string, Entry> previous;
    private readonly string key = Convert.ToHexString(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(new
    {
        // Rows of games without descriptor files now come from their sources. Other games keep their key:
        // an existing catalog proves that the mod folder was seen, and the key also names the file inventory.
        Format = game.HasDescriptorFiles ? 1 : 2, Parser = 1, game.Type, game.UserDirectory, game.ModDescriptorType, game.CustomModDirectory,
        game.WorkshopDirectory, game.SteamAppId, game.BaseSteamGameDirectory, game.LinuxProtonVersion
    })));

    private string Hash<T>(T value) => Convert.ToHexString(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(value)));

    public string Scope => key;
    public string Profile => profile;
    public CancellationToken Token => token;
    public ConcurrentDictionary<IMod, PhysicalSource> Sources { get; } = new(System.Collections.Generic.ReferenceEqualityComparer.Instance);

    public ConcurrentDictionary<IMod, DescriptorProof> Proofs { get; } = new(System.Collections.Generic.ReferenceEqualityComparer.Instance);

    public void Bind(IReader reader, IMod mod)
    {
        mod.IsValid = false;
        mod.FullPath = string.Empty;
        if (string.IsNullOrWhiteSpace(mod.FileName)) mod.FileName = string.Empty;
        var (path, observed) = new DescriptorBinding().Resolve(reader, game, mod, token);
        mod.FullPath = path;
        if (observed?.Present == true)
        {
            mod.IsValid = true;
            Sources[mod] = observed;
        }
    }

    public void Restart()
    {
        token.ThrowIfCancellationRequested();
        next.Clear();
        Sources.Clear();
        Proofs.Clear();
    }

    // Includes ignored patch and empty files. A previously unseen descriptor
    // must not silently join a reviewed full-filter operation.
    public Dictionary<string, DescriptorProof> RegisteredProofs { get; private set; }
    public string[] RegisteredNames { get; private set; } = [];

    public void Confirm(IEnumerable<IFileInfo> current, IEnumerable<IFileInfo> initial)
    {
        token.ThrowIfCancellationRequested();
        var basis = initial.ToDictionary(x => x.FileName, StringComparer.Ordinal);
        RegisteredProofs = basis.ToDictionary(p => p.Key, p => p.Value.DescriptorProof, StringComparer.Ordinal);
        RegisteredNames = basis.Keys.Order(StringComparer.Ordinal).ToArray();
        foreach (var item in current)
            if (!basis.Remove(item.FileName, out var before) || before.ContentSHA != item.ContentSHA ||
                before.DescriptorProof != item.DescriptorProof || before.Size != item.Size || before.IsReadOnly != item.IsReadOnly)
                throw new IOException("Descriptors changed during reconciliation.");
        if (basis.Count != 0) throw new IOException("Descriptor disappeared during reconciliation.");
    }

    public bool Load()
    {
        try
        {
            var bytes = storage.ReadCatalog(profile, key);
            if (bytes == null) return false;
            var data = JsonSerializer.Deserialize<Snapshot>(bytes);
            if (data?.Key != key || data.Rows == null || data.Checksum != Hash(data.Rows) ||
                data.Rows.Any(e => e?.File == null || e.Name == null || e.Descriptor == null || !Enum.IsDefined(e.Source))) return false;
            previous = data.Rows.ToDictionary(e => e.File, StringComparer.Ordinal);
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException or ArgumentException)
        {
            return false;
        }
    }

    private IMod Restore(Entry e)
    {
        var mod = create();
        mod.Game = game.Type;
        mod.Name = e.Name;
        mod.Version = e.Version;
        mod.ModVersion = e.ModVersion;
        mod.VersionFallback = e.VersionFallback;
        mod.FileName = e.FileName;
        mod.RemoteId = e.Id;
        mod.Source = e.Source;
        mod.DescriptorFile = e.Descriptor;
        mod.IsLocked = e.Locked;
        return mod;
    }

    public IMod[] Preview()
    {
        if (previous == null) return null;
        var aliases = new ModAliases(storage.GetModAliases().Where(a => string.Equals(a.Game, game.Type, StringComparison.OrdinalIgnoreCase)),
            previous.Values.Select(e => e.Descriptor));
        return previous.Values.Select(e =>
        {
            token.ThrowIfCancellationRequested();
            var mod = Restore(e);
            mod.FullPath = e.Path;
            mod.IsValid = e.Valid;
            mod.NameOverride = aliases.Find(e.Descriptor)?.NameOverride;
            return mod;
        }).ToArray();
    }

    public IMod Parse(IFileInfo file, Func<IMod> parse, out string digest)
    {
        token.ThrowIfCancellationRequested();
        digest = Hash(file.Content);
        // Re-run live path resolution, source classification, validity, lock and
        // alias projection even on hits. Never reuse archive achievement results.
        return previous != null && previous.TryGetValue(file.FileName, out var item) &&
            item.Size == file.Size && item.Digest == digest ? Restore(item) : parse();
    }

    public void Observe(IFileInfo file, string digest, IMod mod)
    {
        if (file.DescriptorProof != null) Proofs[mod] = file.DescriptorProof;
        next[file.FileName] = new(file.FileName, file.Size, file.LastModified, digest, mod.Name, mod.Version,
            mod.FileName, mod.RemoteId, mod.Source, mod.IsLocked, mod.DescriptorFile, mod.FullPath, mod.IsValid, mod.ModVersion, mod.VersionFallback);
    }

    public void Publish()
    {
        token.ThrowIfCancellationRequested();
        if (previous != null && next.Count == previous.Count && next.All(e => previous.GetValueOrDefault(e.Key) == e.Value)) return;
        var rows = next.Values.OrderBy(e => e.File, StringComparer.Ordinal).ToArray();
        var bytes = JsonSerializer.SerializeToUtf8Bytes(new Snapshot(key, Hash(rows), rows));
        token.ThrowIfCancellationRequested();
        try { storage.WriteCatalog(profile, key, bytes); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // Cache write failure cannot invalidate a verified live scan.
        }
    }
}

internal sealed class DescriptorBinding
{
    // A working link is read as v1 does and identified by its target. A broken link stays an error.
    internal PhysicalSource Observe(IReader reader, IGame game, string path)
    {
        var observed = reader.ProbeModSource(path);
        // v1 lists a registration whose path does not exist for it as an invalid mod. Content that exists but cannot be read still locks.
        return game.HasDescriptorFiles && observed.Kind is SourceKind.Unavailable or SourceKind.Denied or SourceKind.Ambiguous &&
            !File.Exists(path) && !Directory.Exists(path) ? new(SourceKind.Absent) : observed;
    }

    internal (string Path, PhysicalSource Probe) Resolve(IReader reader, IGame game, IMod mod, CancellationToken token)
    {
        if (string.IsNullOrWhiteSpace(mod.FileName)) return (string.Empty, null);
        var absolute = Path.IsPathFullyQualified(mod.FileName);
        var candidates = absolute ? new[] { mod.FileName } :
            new[] { game.CustomModDirectory, game.UserDirectory }.Concat(game.WorkshopDirectory ?? [])
                .Where(x => !string.IsNullOrWhiteSpace(x)).Select(x => Path.Combine(x, mod.FileName));
        foreach (var path in candidates.Distinct(StringComparer.Ordinal))
        {
            token.ThrowIfCancellationRequested();
            var normalized = path.StandardizeDirectorySeparator();
            var observed = Observe(reader, game, normalized);
            observed.RequireKnown();
            if (absolute || observed.Kind != SourceKind.Absent)
            {
                return (normalized, observed);
            }
        }
        return (string.Empty, null);
    }
}
