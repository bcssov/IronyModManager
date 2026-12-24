using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using IronyModManager.IO.Common;
using IronyModManager.IO.Common.Readers;
using IronyModManager.Shared;

namespace IronyModManager.IO.Readers;

public partial class Reader
{
    // One source at a time. Preserve v1 enumeration order, including empty groups.
    public IReadOnlyList<ContentDigest> HashContent(string path, string[] prefixes, bool patch, CancellationToken token)
    {
        var guard = new PatchCompatibility();
        guard.CheckReportRoot(path, patch);
        PhysicalSource Probe() => patch ? ProbeSource(path) : ProbeModSource(path);
        var source = Probe();
        if (!source.Present) throw new IOException();
        var result = new List<ContentDigest>();
        var paths = new HashSet<string>(source.Kind == SourceKind.Archive ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal);
        long characters = 0, bytes = 0;
        var count = 0;
        bool Include(string relative)
        {
            token.ThrowIfCancellationRequested();
            if (++count > 500000 || (characters += relative.Length) > 16000000 || relative.Length > 4096 ||
                relative.Split('/', '\\').Any(s => s is ".." or "." || PatchCompatibility.IsReserved(s)) ||
                !paths.Add(relative)) throw new InvalidDataException();
            return prefixes.Any(relative.StartsWith);
        }

        void Add(string name, Stream stream)
        {
            if ((bytes += stream.Length) > 256L << 30) throw new InvalidDataException();
            var size = stream.Length;
            var text = FileSignatureUtility.IsReportText(name, stream);
            stream.Position = 0;
            var hash = ContentHash(stream, text, token);
            result.Add(new(name, hash, size));
        }

        if (source.Kind == SourceKind.Archive)
        {
            var archive = PatchCompatibility.Physical(path);
            using var input = guard.OpenReportInput(archive);
            // DotNetZip may rename repeated entries while indexing. Inspect the original
            // central directory first, without decompressing any contents.
            using (var original = new System.IO.Compression.ZipArchive(input, System.IO.Compression.ZipArchiveMode.Read, true))
            {
                if (original.Entries.Count > 500000) throw new InvalidDataException();
                foreach (var item in original.Entries)
                {
                    if (item.Name.Length != 0) Include(item.FullName.StandardizeDirectorySeparator());
                }
            }
            paths.Clear();
            count = 0;
            characters = 0;
            input.Position = 0;
            using var zip = Ionic.Zip.ZipFile.Read(input);
            var buffer = new byte[65536];
            foreach (var entry in zip)
            {
                token.ThrowIfCancellationRequested();
                if (entry.IsDirectory) continue;
                var name = entry.FileName.StandardizeDirectorySeparator().Trim(Path.DirectorySeparatorChar);
                if (!Include(name)) continue;
                // The signature detector needs the tail as well as the header. Spill large entries privately.
                if (entry.UncompressedSize is < 0 or > 8589934592L) throw new InvalidDataException();
                using Stream scratch = entry.UncompressedSize <= 1048576 ? new MemoryStream((int)entry.UncompressedSize) :
                    Scratch();
                using var reader = entry.OpenReader();
                int read;
                while ((read = reader.Read(buffer, 0, buffer.Length)) > 0)
                {
                    token.ThrowIfCancellationRequested();
                    if (scratch.Length + read > entry.UncompressedSize) throw new InvalidDataException();
                    scratch.Write(buffer, 0, read);
                }
                if (scratch.Length != entry.UncompressedSize || reader.Crc != entry.Crc) throw new InvalidDataException();
                scratch.Position = 0;
                Add(name, scratch);
            }
            guard.CheckReportInput(input, archive);
        }
        else
        {
            var pending = new Queue<SourceFolder>();
            pending.Enqueue(new(path));
            while (pending.TryDequeue(out var folder))
            {
                var directory = folder.Path;
                var time = Directory.GetLastWriteTimeUtc(directory);
                foreach (var file in Directory.EnumerateFileSystemEntries(directory))
                {
                    token.ThrowIfCancellationRequested();
                    if (patch && directory == path && Path.GetFileName(file) == PatchCompatibility.EmbeddedFile) continue;
                    var name = Path.GetRelativePath(path, file);
                    var include = Include(name);
                    var attributes = File.GetAttributes(file);
                    var linked = attributes.HasFlag(FileAttributes.ReparsePoint) && PatchCompatibility.IsLink(Entry(file, attributes));
                    if (linked && patch) throw new IOException();
                    if (attributes.HasFlag(FileAttributes.Directory))
                    {
                        if (include || prefixes.Any(p => p.StartsWith(name))) pending.Enqueue(folder.Enter(file));
                        continue;
                    }
                    if (!include) continue;
                    var target = linked ? PatchCompatibility.Physical(file) : file;
                    using var stream = guard.OpenReportInput(target);
                    var modified = File.GetLastWriteTimeUtc(target);
                    var length = stream.Length;
                    Add(name, stream);
                    guard.CheckReportInput(stream, target);
                    if (modified != File.GetLastWriteTimeUtc(target) || length != stream.Length) throw new IOException();
                }
                folder.Verify();
                if (time != Directory.GetLastWriteTimeUtc(directory)) throw new IOException();
            }
        }
        guard.CheckReportRoot(path, patch);
        if (source != Probe()) throw new IOException();
        return result;
    }

    private FileStream Scratch()
    {
        var options = new FileStreamOptions
        {
            Mode = FileMode.CreateNew, Share = FileShare.None, Access = FileAccess.ReadWrite,
            Options = FileOptions.DeleteOnClose
        };
        if (!OperatingSystem.IsWindows()) options.UnixCreateMode = UnixFileMode.UserRead | UnixFileMode.UserWrite;
        return new FileStream(Path.Combine(Path.GetTempPath(), Path.GetRandomFileName()), options);
    }

    private string ContentHash(Stream input, bool text, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        using var cancellable = new CheckedRead(input, token);
        if (!text) return cancellable.CalculateSHA();
        Span<byte> header = stackalloc byte[4];
        var length = input.ReadAtLeast(header, 4, false);
        Encoding encoding = Encoding.UTF8;
        var skip = 0;
        foreach (var candidate in encodings)
        {
            if (!header[..length].StartsWith(candidate.Preamble)) continue;
            encoding = candidate;
            skip = candidate.Preamble.Length;
            break;
        }
        input.Position = skip;
        using var utf8 = Encoding.CreateTranscodingStream(cancellable, encoding, Encoding.UTF8, true);
        return utf8.CalculateSHA();
    }

    private readonly Encoding[] encodings = [Encoding.UTF32, new UTF32Encoding(true, true), Encoding.Unicode, Encoding.BigEndianUnicode, Encoding.UTF8];

    private sealed class CheckedRead(Stream input, CancellationToken token) : Stream
    {
        public override int Read(byte[] buffer, int offset, int count)
        {
            token.ThrowIfCancellationRequested();
            return input.Read(buffer, offset, count);
        }
        public override bool CanRead => true;
        public override bool CanSeek => false;
        public override bool CanWrite => false;
        public override long Length => input.Length;
        public override long Position { get => input.Position; set => throw new NotSupportedException(); }
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void Flush() { }
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
    }
}
