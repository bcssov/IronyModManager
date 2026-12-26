using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using IronyModManager.DI;
using IronyModManager.IO.Common;
using IronyModManager.IO.Common.Readers;
using IronyModManager.Shared;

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
            if (attributes.HasFlag(FileAttributes.ReparsePoint) && PatchCompatibility.IsLink(Entry(path, attributes))) return new(SourceKind.Unsafe);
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

    public PhysicalSource ProbeModSource(string path)
    {
        var observed = ProbeSource(path);
        if (observed.Kind != SourceKind.Unsafe) return observed;
        try
        {
            var followed = ProbeSource(PatchCompatibility.Physical(path));
            return followed.Kind is SourceKind.Absent or SourceKind.Unavailable or SourceKind.Denied ? observed : followed;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException) { return observed; }
    }

    private static FileSystemInfo Entry(string path, FileAttributes attributes) =>
        attributes.HasFlag(FileAttributes.Directory) ? new DirectoryInfo(path) : new System.IO.FileInfo(path);

    public IReadOnlyList<IFileInfo> DescriptorInventory(string path)
    {
        var reader = readers.OfType<BaseSpecializedDiskReader>().FirstOrDefault(r =>
            r.SearchOption == SearchOption.TopDirectoryOnly && r.CanRead(path));
        return reader?.Read(path, null)?.ToArray() ?? throw new IOException("Incomplete descriptor inventory.");
    }

    public IReadOnlyList<MetadataFolder> MetadataInventory(string root, string metadata, CancellationToken token)
    {
        // These overloads throw on inaccessible entries. Never filter with Directory.Exists or File.Exists.
        static IEnumerable<string> Children(string path) => Directory.EnumerateDirectories(path)
            .Where(child => !PatchCompatibility.IsReserved(Path.GetFileName(child)));

        // Metadata can be readable by path inside a folder whose content is not. Such a mod is unreadable.
        static void RequireReadable(string path)
        {
            using var content = Directory.EnumerateFileSystemEntries(path).GetEnumerator();
            content.MoveNext();
        }

        var result = new List<MetadataFolder>();
        root = Path.TrimEndingDirectorySeparator(root.StandardizeDirectorySeparator());
        var reading = root;
        try
        {
            foreach (var folder in Children(root))
            {
                token.ThrowIfCancellationRequested();
                reading = folder;
                if (ReadMetadata(folder, metadata) is { } file)
                {
                    RequireReadable(folder);
                    // A mod folder owns everything below it.
                    result.Add(new(folder, 1, file));
                    continue;
                }

                foreach (var child in Children(folder))
                {
                    token.ThrowIfCancellationRequested();
                    reading = child;
                    if (ReadMetadata(child, metadata) is not { } nested) continue;
                    RequireReadable(child);
                    result.Add(new(child, 2, nested));
                }
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // The user sees which folder it was.
            ex.Data["Folder"] = reading;
            throw;
        }

        return result;
    }

    public IFileInfo ReadMetadata(string folder, string metadata)
    {
        var path = Path.Combine(folder, metadata.StandardizeDirectorySeparator());
        // A plain file in place of the metadata folder is not a mod and not an access failure.
        if (Path.GetDirectoryName(path) is { } container && container != folder &&
            ProbeModSource(container).Kind is SourceKind.Absent or SourceKind.Unsupported or SourceKind.Archive) return null;
        var kind = ProbeModSource(path).Kind;
        // A directory carrying the file's name is not metadata.
        if (kind is SourceKind.Absent or SourceKind.Directory) return null;
        if (kind is not (SourceKind.Unsupported or SourceKind.Archive))
            throw new IOException($"Unreadable mod metadata ({kind}).");

        var observed = new System.IO.FileInfo(path);
        var content = DescriptorProof.Read(path, out var proof);
        var info = DIResolver.Get<IFileInfo>();
        info.FileName = folder;
        info.IsReadOnly = observed.IsReadOnly;
        info.Size = observed.Length;
        info.LastModified = observed.LastWriteTime;
        info.IsBinary = false;
        info.Content = content.SplitOnNewLine(false);
        info.ContentSHA = content.CalculateSHA();
        info.DescriptorProof = proof;
        return info;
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
