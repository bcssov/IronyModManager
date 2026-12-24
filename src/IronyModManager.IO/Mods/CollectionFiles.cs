using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using IronyModManager.IO.Common;
using IronyModManager.IO.Common.Mods;
using IronyModManager.IO.Common.Readers;

namespace IronyModManager.IO.Mods;

public partial class ModCollectionExporter
{
    private const long PayloadLimit = 64L << 30;
    private const int ManifestLimit = 16 << 20;
    private const string Assets = Common.Constants.ModExportPath;
    private const string Manifest = Common.Constants.ExportedModContentId;
    private readonly CollectionDialects dialects = new();

    public PortableOrder Inspect(string file, string database, CancellationToken token)
    {
        if (!Path.IsPathFullyQualified(file)) throw new InvalidDataException();
        var guard = new PatchCompatibility();
        using var input = guard.OpenReportInput(file);
        if (input.Length is <= 0 or > PayloadLimit) throw new InvalidDataException();
        var digest = Digest(input, token);
        var head = new byte[16];
        input.ReadAtLeast(head, head.Length, false);
        input.Position = 0;
        PortableOrder result;
        if (head[0] == 'P' && head[1] == 'K') result = Scan(input, null, null, token);
        else if (head.AsSpan().SequenceEqual("SQLite format 3\0"u8))
        {
            if (database == null) throw new InvalidDataException();
            if (input.Length > 512L << 20 || PatchOwnership.Exists(file + "-journal", false)) throw new InvalidDataException();
            var folder = Directory.CreateTempSubdirectory("irony-playset-");
            try
            {
                var copy = Path.Combine(folder.FullName, "snapshot.sqlite");
                void Snapshot(Stream original, string target, string expected)
                {
                    using var output = new FileStream(target, FileMode.CreateNew, FileAccess.ReadWrite);
                    original.Position = 0;
                    original.CopyTo(output);
                    if (Digest(output, token) != expected) throw new IOException();
                }
                Snapshot(input, copy, digest);
                var wal = file + "-wal";
                using var side = PatchOwnership.Exists(wal, false) ? guard.OpenReportInput(wal) : null;
                if (side?.Length > 512L << 20) throw new InvalidDataException();
                var evidence = side == null ? null : Digest(side, token);
                if (side != null) Snapshot(side, copy + "-wal", evidence);
                result = dialects.Database(copy, database == "beta", token);
                if (Digest(input, token) != digest || PatchOwnership.Exists(file + "-journal", false) ||
                    (side == null ? PatchOwnership.Exists(wal, false) : Digest(side, token) != evidence)) throw new IOException();
                if (side != null) guard.CheckReportInput(side, wal);
                digest += evidence;
            }
            finally { folder.Delete(true); }
            digest += Convert.ToHexString(SHA256.HashData(System.Text.Json.JsonSerializer.SerializeToUtf8Bytes(result)));
        }
        else
        {
            if (input.Length > ManifestLimit) throw new InvalidDataException();
            result = dialects.External(Decode(input));
        }
        guard.CheckReportInput(input, file);
        var id = new SourceIdentity().Observe(file, false);
        return result with { Digest = id + digest };
    }

    private string Decode(Stream input)
    {
        input.Position = 0;
        using var reader = new StreamReader(input, new UTF8Encoding(false, true), true, leaveOpen: true);
        return reader.ReadToEnd();
    }

    private string Digest(Stream input, CancellationToken token)
    {
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        input.Position = 0;
        var buffer = new byte[131072];
        int n;
        while ((n = input.Read(buffer)) > 0)
        {
            token.ThrowIfCancellationRequested();
            hash.AppendData(buffer, 0, n);
        }
        input.Position = 0;
        return Convert.ToHexString(hash.GetHashAndReset());
    }

    private string SafeName(string key)
    {
        var parts = key.Replace('\\','/').Split('/');
        if (key.Length > 2048 || parts.Length > 96) throw new InvalidDataException();
        foreach (var part in parts)
        {
            var stem = part.Split('.')[0].TrimEnd().ToUpperInvariant();
            if (part.Length is 0 or > 255 || part.EndsWith('.') || part.EndsWith(' ') ||
                part.Any(char.IsControl) || part.IndexOfAny([':', '*', '?', '"', '<', '>', '|']) >= 0 ||
                stem is "CON" or "AUX" or "PRN" or "NUL" or "CONIN$" or "CONOUT$" ||
                stem.Length == 4 && (stem.StartsWith("COM") || stem.StartsWith("LPT")) && "0123456789¹²³".Contains(stem[3]) ||
                part.StartsWith(".irony-", StringComparison.OrdinalIgnoreCase) || PatchCompatibility.IsReserved(part))
                throw new InvalidDataException();
        }
        return string.Join('/', parts);
    }

    private PortableOrder Scan(Stream input, string patch, string mods, CancellationToken token)
    {
        using var zip = new ZipArchive(input, ZipArchiveMode.Read, true, Encoding.UTF8);
        if (zip.Entries.Count is 0 or > 150000) throw new InvalidDataException();
        var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var parents = new Dictionary<string,string>(StringComparer.OrdinalIgnoreCase);
        var files = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var bundles = new HashSet<string>(StringComparer.Ordinal);
        var archives = new Dictionary<string,string[]>();
        long metadata = 0;
        long bytes = 0, assets = 0, chars = 0;
        var hasPatch = false;
        var marker = false;
        PortableOrder order = null;
        var buffer = new byte[131072];
        foreach (var entry in zip.Entries)
        {
            token.ThrowIfCancellationRequested();
            var dir = entry.FullName.EndsWith('/');
            var key = dir ? entry.FullName[..^1] : entry.FullName;
            var kind = (entry.ExternalAttributes >> 16) & 0xF000;
            if (kind != 0 && kind != (dir ? 0x4000 : 0x8000) ||
                (entry.ExternalAttributes & (int)(FileAttributes.ReparsePoint | FileAttributes.Device)) != 0 ||
                dir && entry.Length != 0 || entry.Length > 16L << 30 ||
                (chars += key.Length) > 16000000) throw new InvalidDataException();
            var control = key == PatchCompatibility.EmbeddedFile;
            key = control ? key : SafeName(key);
            var normalized = key.Normalize();
            if (!names.Add(normalized) || !dir && parents.ContainsKey(normalized)) throw new InvalidDataException();
            for (var i = 0; i < key.Length; i++)
            {
                if (key[i] != '/' && (!dir || i != key.Length-1)) continue;
                var parent = key[..(key[i] == '/' ? i : i+1)];
                var identity = parent.Normalize();
                if (files.Contains(identity) || parents.TryGetValue(identity, out var previous) && previous != parent)
                    throw new InvalidDataException();
                parents[identity] = parent;
            }
            if (dir)
            {
                if (control || key.Equals(Manifest,StringComparison.OrdinalIgnoreCase)) throw new InvalidDataException();
                continue;
            }
            files.Add(normalized);
            var manifest = key.Equals(Manifest, StringComparison.OrdinalIgnoreCase);
            if (manifest && (entry.FullName != Manifest || entry.Length > ManifestLimit) ||
                control && entry.Length > 1024) throw new InvalidDataException();
            var asset = key.StartsWith(Assets + "/", StringComparison.Ordinal);
            if (!asset && key.Split('/')[0].Equals(Assets,StringComparison.OrdinalIgnoreCase)) throw new InvalidDataException();
            if (control) marker = true;
            if (asset)
            {
                key = key[(Assets.Length+1)..];
                if (key != Shared.Constants.ModNamePrefixOverride) bundles.Add(key.Split('/')[0]);
                assets += entry.Length;
            }
            else if (!manifest && !control)
            {
                hasPatch = true;
                bytes += entry.Length;
            }
            if (bytes + assets > PayloadLimit) throw new InvalidDataException();
            using var archive = asset && !key.Contains('/') && IsArchivedMod(key)
                ? new FileStream(Path.Combine(Path.GetTempPath(), Path.GetRandomFileName()), FileMode.CreateNew,
                    FileAccess.ReadWrite, FileShare.None, 131072, FileOptions.DeleteOnClose) : null;
            using var source = entry.Open();
            using var memory = manifest || control ? new MemoryStream() : null;
            var folder = asset ? mods : patch;
            using var output = memory == null && folder != null ? CreateEntry(folder, key) : null;
            var length = 0L;
            var crc = uint.MaxValue;
            int n;
            while ((n = source.Read(buffer)) > 0)
            {
                token.ThrowIfCancellationRequested();
                if ((length += n) > entry.Length) throw new InvalidDataException();
                for (var j = 0; j < n; j++) crc = crcTable[(crc ^ buffer[j]) & 255] ^ (crc >> 8);
                memory?.Write(buffer, 0, n);
                output?.Write(buffer, 0, n);
                archive?.Write(buffer, 0, n);
            }
            if (length != entry.Length || ~crc != entry.Crc32) throw new InvalidDataException();
            output?.Flush(true);
            if (manifest) order = dialects.Manifest(Decode(memory));
            if (archive != null)
            {
                archive.Position = 0;
                InspectDetachedPatchArchive(archive);
                archive.Position = 0;
                using (var inner = new ZipArchive(archive, ZipArchiveMode.Read, true))
                    if (inner.Entries.Count > 150000) throw new InvalidDataException();
                archive.Position = 0;
                // Workshop archives often store descriptor.mod with BZip2, which ZipArchive cannot read.
                using var packed = Ionic.Zip.ZipFile.Read(archive);
                var descriptor = packed.FirstOrDefault(e => e.FileName.Equals("descriptor.mod",StringComparison.OrdinalIgnoreCase))
                    ?? packed.FirstOrDefault(e => e.FileName.EndsWith(".mod",StringComparison.OrdinalIgnoreCase));
                if (descriptor == null) continue;
                var size = descriptor.UncompressedSize;
                if (size > 1048576 || (metadata += size) > ManifestLimit) throw new InvalidDataException();
                using var descriptorStream = descriptor.OpenReader();
                using var bounded = new MemoryStream();
                int read;
                while ((read = descriptorStream.Read(buffer)) != 0)
                {
                    if (bounded.Length + read > size) throw new InvalidDataException();
                    bounded.Write(buffer,0,read);
                }
                bounded.Position = 0;
                using var text = new StreamReader(bounded, Encoding.UTF8, true);
                var lines = new List<string>();
                while (text.ReadLine() is { } line)
                {
                    if (lines.Count > 50000) throw new InvalidDataException();
                    lines.Add(line);
                }
                archives.Add(key, lines.ToArray());
            }
        }
        if (order?.Format == "native" && order.Members.Any(m => m.Bundle != null) &&
            !bundles.SetEquals(order.Members.Select(m => m.Bundle).Where(key => key != null))) throw new InvalidDataException();
        // An archive can hold no mod at all when none of them existed during the export, in v1 too.
        if (order == null || order.Members.Any(m => m.Bundle != null && !bundles.Contains(m.Bundle)))
            throw new InvalidDataException();
        NativeFormat.Inspect(input);
        return order with { Patch = hasPatch || marker, PatchBytes = bytes, ModBytes = assets, Bundles = bundles.Order(StringComparer.Ordinal).ToArray(), ArchiveDescriptors = archives };
    }

    private readonly uint[] crcTable = Enumerable.Range(0,256).Select(i =>
    {
        var value = (uint)i;
        for (var j=0; j<8; j++) value = (value >> 1) ^ ((value & 1) == 1 ? 0xedb88320u : 0);
        return value;
    }).ToArray();

    private FileStream CreateEntry(string root, string key)
    {
        var file = Path.GetFullPath(Path.Combine(root, key));
        if (!file.StartsWith(root + Path.DirectorySeparatorChar, StringComparison.Ordinal)) throw new InvalidDataException();
        var current = root;
        foreach (var part in key.Split('/').SkipLast(1))
        {
            current = Path.Combine(current, part);
            if (!PatchOwnership.Exists(current,true)) Directory.CreateDirectory(current);
            if (!PatchOwnership.Exists(current,true)) throw new IOException();
        }
        return new FileStream(file, FileMode.CreateNew, FileAccess.Write, FileShare.None);
    }

    public void Unpack(string file, PortableOrder reviewed, string patch, string mods, CancellationToken token)
    {
        var guard = new PatchCompatibility();
        using var input = guard.OpenReportInput(file);
        string Evidence() => new SourceIdentity().Observe(file, false) + Digest(input, token);
        if (Evidence() != reviewed.Digest) throw new InvalidDataException();
        Scan(input, patch, mods, token);
        guard.CheckReportInput(input, file);
        if (Evidence() != reviewed.Digest) throw new InvalidDataException();
    }

    public void Write(Stream destination, PortableOrder order, string patch, IEnumerable<PortableAsset> assets, CancellationToken token)
    {
        if (order.Format is "launcher" or "launcherOld")
        {
            dialects.Launcher(destination, order);
            return;
        }
        var guard = new PatchCompatibility();
        var buffer = new byte[131072];
        using (var zip = new ZipArchive(destination, ZipArchiveMode.Create, true, Encoding.UTF8))
        {
            using (var output = zip.CreateEntry(Manifest).Open()) dialects.WriteManifest(output, order);
            void Add(string path, string name)
            {
                token.ThrowIfCancellationRequested();
                using var input = guard.OpenReportInput(path);
                using var output = zip.CreateEntry(SafeName(name), CompressionLevel.Fastest).Open();
                var time = File.GetLastWriteTimeUtc(path);
                int n;
                while ((n = input.Read(buffer)) > 0)
                {
                    token.ThrowIfCancellationRequested();
                    if (input.Position > 16L << 30 || destination.Position > PayloadLimit) throw new InvalidDataException();
                    output.Write(buffer, 0, n);
                }
                guard.CheckReportInput(input, path);
                if (File.GetLastWriteTimeUtc(path) != time) throw new IOException();
            }
            if (patch != null)
            {
                using (var marker = zip.CreateEntry(PatchCompatibility.EmbeddedFile).Open()) marker.Write(NativeFormat.Marker);
                foreach (var path in NativeFormat.PatchFiles(patch)) Add(path, Path.GetRelativePath(patch, path));
            }
            if (order.Format == "whole")
            {
                using (var prefix = zip.CreateEntry(Assets + "/" + Shared.Constants.ModNamePrefixOverride).Open())
                    prefix.Write(Encoding.UTF8.GetBytes("(" + order.Name + ") "));
                foreach (var asset in assets)
                {
                    guard.CheckReportRoot(asset.Path, false);
                    if (File.Exists(asset.Path)) Add(PatchCompatibility.Physical(asset.Path), Assets + "/" + asset.Key);
                    else foreach (var file in NativeFormat.ModFiles(asset.Path))
                        Add(PatchCompatibility.Physical(file), Assets + "/" + asset.Key + "/" + Path.GetRelativePath(asset.Path, file));
                }
            }
        }
        destination.Position = 0;
        Scan(destination, null, null, token);
    }
}
