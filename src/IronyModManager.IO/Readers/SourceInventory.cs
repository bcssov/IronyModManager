using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using IronyModManager.IO.Common.Readers;

namespace IronyModManager.IO.Readers;

public partial class Reader
{
    public PhysicalSource ProbeSource(string path)
    {
        if (string.IsNullOrWhiteSpace(path) || !Path.IsPathFullyQualified(path)) return new(SourceKind.Ambiguous);
        try
        {
            path = Path.GetFullPath(path);
            var attributes = File.GetAttributes(path);
            if ((attributes & FileAttributes.ReparsePoint) != 0) return new(SourceKind.Unsafe);
            var directory = (attributes & FileAttributes.Directory) != 0;
            var identity = new SourceIdentity().Observe(path, directory);
            if (directory) return new(SourceKind.Directory, identity, 0, Directory.GetLastWriteTimeUtc(path).Ticks);
            if (!readers.OfType<ArchiveFileReader>().Any(r => r.CanRead(path))) return new(SourceKind.Unsupported);
            var file = new System.IO.FileInfo(path);
            return new(SourceKind.Archive, identity, file.Length, file.LastWriteTimeUtc.Ticks);
        }
        catch (UnauthorizedAccessException) { return new(SourceKind.Denied); }
        catch (Exception ex) when (ex is FileNotFoundException or DirectoryNotFoundException)
        {
            // Require a readable ancestor on this volume and explicit absence in its listing.
            var child = Path.TrimEndingDirectorySeparator(path);
            while (Path.GetDirectoryName(child) is { } parent)
            {
                try
                {
                    if (Directory.EnumerateFileSystemEntries(parent, Path.GetFileName(child), SearchOption.TopDirectoryOnly)
                        .Any(p => string.Equals(p, child, StringComparison.OrdinalIgnoreCase))) return new(SourceKind.Ambiguous);
                    return new(SourceKind.Absent);
                }
                catch (DirectoryNotFoundException) { child = parent; }
                catch (UnauthorizedAccessException) { return new(SourceKind.Denied); }
                catch (IOException) { return new(SourceKind.Unavailable); }
            }
            return new(SourceKind.Unavailable);
        }
        catch (IOException) { return new(SourceKind.Unavailable); }
        catch (ArgumentException) { return new(SourceKind.Unsafe); }
    }

    public IReadOnlyList<IFileInfo> DescriptorInventory(string path)
    {
        var reader = readers.OfType<BaseSpecializedDiskReader>().FirstOrDefault(r =>
            r.SearchOption == SearchOption.TopDirectoryOnly && r.CanRead(path));
        return reader?.Read(path, null)?.ToArray() ?? throw new IOException("Incomplete descriptor inventory.");
    }

    public string[] Inventory(string path, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        var reader = readers.FirstOrDefault(r => r.CanRead(path) && r.CanListFiles(path))
            ?? throw new IOException("No inventory reader.");
        var files = new List<string>();
        long characters = 0;
        var entries = reader is DiskFileReader disk ? disk.EnumerateInventory(path) :
            reader is ArchiveFileReader archive ? archive.EnumerateInventory(path) : reader.GetFiles(path);
        foreach (var name in entries ?? throw new IOException("Incomplete file inventory."))
        {
            token.ThrowIfCancellationRequested();
            if (files.Count >= 500000 || (characters += name.Length) > 16000000 || name.Length > 32768)
                throw new IOException("Inventory exceeds observation budget.");
            files.Add(name);
        }
        return files.ToArray();
    }
}
