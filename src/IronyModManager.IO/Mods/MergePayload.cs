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
using IronyModManager.IO.Readers;

namespace IronyModManager.IO.Mods;

public partial class ModCollectionExporter : IMergePayload
{
    // One source and one output archive at a time, independent of the number of entries.
    public MergeEvidence Generate(MergeInput[] inputs, string[] prefixes, string destination, CancellationToken token)
    {
        var guard = new PatchCompatibility();
        var bytes = new byte[131072];
        using var proof = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        void Record(params object[] values) => proof.AppendData(System.Text.Json.JsonSerializer.SerializeToUtf8Bytes(values));
        var winners = new Dictionary<string, string>(OperatingSystem.IsWindows() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal);
        long total = 0, characters = 0;
        var count = 0;
        var replacements = inputs.SelectMany((item,index) => item.Replace.Select(prefix => (prefix,index))).Reverse().ToArray();
        for (var index = 0; index < inputs.Length; index++)
        {
            token.ThrowIfCancellationRequested();
            var source = inputs[index];
            var path = source.Path;
            guard.CheckReportRoot(path,source.Patch);
            // A linked source is read at its target. A patch must be a real folder.
            var origin = source.Patch ? path : PatchCompatibility.Physical(path);
            var directory = Directory.Exists(origin);
            var identity = new SourceIdentity().Observe(origin,directory);
            Record(path,identity,source.Archive,source.Replace);
            var seen = new HashSet<string>(directory && !OperatingSystem.IsWindows() ? StringComparer.Ordinal : StringComparer.OrdinalIgnoreCase);
            var archive = source.Archive;
            using var target = archive == null || destination == null ? null : CreateEntry(destination,SafeName(archive));
            using var zip = target == null ? null : new ZipArchive(target,ZipArchiveMode.Create,true,Encoding.UTF8);

            void Read(string relative, long length, Func<Stream> open, uint? crc = null)
            {
                token.ThrowIfCancellationRequested();
                var key = SafeName(relative);
                if (!seen.Add(key) || ++count > 2000000 || (characters += key.Length) > 96000000) throw new InvalidDataException();
                var local = key.Replace('/',Path.DirectorySeparatorChar);
                if (!prefixes.Any(prefix => local.StartsWith(prefix,StringComparison.OrdinalIgnoreCase))) return;
                if (archive == null && replacements.FirstOrDefault(x => local.StartsWith(x.prefix,StringComparison.OrdinalIgnoreCase)).index > index) return;
                if (length < 0 || length > (16L << 30) || (total += length) > (512L << 30)) throw new InvalidDataException();
                if (destination != null && archive == null && winners.ContainsKey(key))
                    File.Delete(Path.Combine(destination,key));
                using var input = open();
                using var output = destination == null ? null : zip == null ? (Stream)CreateEntry(destination,key) :
                    zip.CreateEntry(key,CompressionLevel.Optimal).Open();
                using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
                long actual = 0;
                var checksum = uint.MaxValue;
                int n;
                while ((n = input.Read(bytes)) > 0)
                {
                    token.ThrowIfCancellationRequested();
                    if ((actual += n) > length) throw new InvalidDataException();
                    if (crc.HasValue) for (var j = 0; j < n; j++) checksum = crcTable[(checksum ^ bytes[j]) & 255] ^ (checksum >> 8);
                    hash.AppendData(bytes,0,n);
                    output?.Write(bytes,0,n);
                }
                if (actual != length || crc.HasValue && ~checksum != crc) throw new InvalidDataException();
                var digest = Convert.ToHexString(hash.GetHashAndReset());
                Record(key,digest);
                winners[key] = digest;
            }
            if (directory)
            {
                void Walk(SourceFolder folder,int depth)
                {
                    if (depth > 96) throw new InvalidDataException();
                    foreach (var item in new DirectoryInfo(folder.Path).EnumerateFileSystemInfos().OrderBy(i => i.Name,StringComparer.Ordinal))
                    {
                        token.ThrowIfCancellationRequested();
                        var linked = PatchCompatibility.IsLink(item);
                        if (linked && source.Patch) throw new IOException();
                        if (source.Patch && depth == 0 && item.Name == PatchCompatibility.EmbeddedFile) continue;
                        if (item is DirectoryInfo) Walk(folder.Enter(item.FullName),depth+1);
                        else
                        {
                            var file = linked ? new System.IO.FileInfo(PatchCompatibility.Physical(item.FullName)) : (System.IO.FileInfo)item;
                            Read(Path.GetRelativePath(origin,item.FullName),file.Length,()=>guard.OpenReportInput(file.FullName));
                        }
                    }
                    folder.Verify();
                }
                Walk(new SourceFolder(origin),0);
            }
            else
            {
                using var file = guard.OpenReportInput(origin);
                // Keep the game reader's filename decoding. The central directory also
                // exposes duplicate entries which the legacy reader may coalesce.
                int expected;
                using (var raw = new ZipArchive(file,ZipArchiveMode.Read,true,CodePagesEncodingProvider.Instance.GetEncoding(437)))
                {
                    var keys = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                    if (raw.Entries.Count > 500000) throw new InvalidDataException();
                    foreach (var entry in raw.Entries)
                    {
                        if (entry.Name.Length == 0) continue;
                        if ((entry.ExternalAttributes >> 16 & 0xf000) == 0xa000 || !keys.Add(SafeName(entry.FullName)))
                            throw new InvalidDataException();
                    }
                    expected = keys.Count;
                }
                file.Position = 0;
                using var input = Ionic.Zip.ZipFile.Read(file);
                foreach (var entry in input)
                {
                    if (entry.IsDirectory) continue;
                    Read(entry.FileName,entry.UncompressedSize,()=>entry.OpenReader(),unchecked((uint)entry.Crc));
                }
                if (seen.Count != expected) throw new InvalidDataException();
                guard.CheckReportInput(file,origin);
            }
            if (!source.Patch && origin != PatchCompatibility.Physical(path) || identity != new SourceIdentity().Observe(origin,directory)) throw new IOException();
            if (archive == null) continue;
            if (zip != null)
            {
                using (var stream = zip.CreateEntry("descriptor.mod").Open()) stream.Write(source.Descriptor);
                winners.Add("descriptor.mod",Convert.ToHexString(SHA256.HashData(source.Descriptor)));
                zip.Dispose();
                target.Dispose();
                using var check = ZipFile.OpenRead(Path.Combine(destination,archive));
                if (check.Entries.Count != winners.Count) throw new InvalidDataException();
                foreach (var entry in check.Entries)
                {
                    token.ThrowIfCancellationRequested();
                    using var data = entry.Open();
                    using var digest = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
                    int n;
                    while ((n = data.Read(bytes)) > 0)
                    {
                        token.ThrowIfCancellationRequested();
                        digest.AppendData(bytes, 0, n);
                    }
                    if (Convert.ToHexString(digest.GetHashAndReset()) != winners[entry.FullName]) throw new InvalidDataException();
                }
            }
            winners.Clear();
        }
        if (destination != null)
            foreach (var pair in winners)
            {
                using var file = guard.OpenReportInput(Path.Combine(destination,pair.Key));
                if (Digest(file,token) != pair.Value) throw new IOException();
            }
        return new(Convert.ToHexString(proof.GetHashAndReset()),total,count);
    }
}
