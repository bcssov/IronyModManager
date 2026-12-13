using System;
using System.IO;
using System.IO.Compression;
using System.Security.Cryptography;
using System.Text.Json;

namespace IronyModManager.Headless.Migration;

internal sealed class LegacyFiles
{
    private const int MaximumSnapshotBytes = 64 * 1024 * 1024;

    public string ExplicitRoot(string path)
    {
        if (!Path.IsPathFullyQualified(path) || path.StartsWith(@"\\?\", StringComparison.Ordinal) ||
            path.StartsWith(@"\\.\", StringComparison.Ordinal))
        {
            throw new ArgumentException("Migration roots must be absolute filesystem paths.");
        }

        return Path.TrimEndingDirectorySeparator(Path.GetFullPath(path));
    }

    public string Child(string root, params string[] segments)
    {
        var path = root;
        foreach (var segment in segments)
        {
            if (string.IsNullOrWhiteSpace(segment) || segment is "." or ".." ||
                segment.IndexOfAny(['/', '\\', ':', '\0']) >= 0 ||
                segment.EndsWith(' ') || segment.EndsWith('.') ||
                segment.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0)
            {
                throw new InvalidDataException("A legacy path contains an invalid component.");
            }

            path = Path.Combine(path, segment);
        }
        return path;
    }

    public ArtifactStatus Probe(string path, bool directory = false)
    {
        try
        {
            var attributes = GetUnlinkedAttributes(path);
            return attributes.HasFlag(FileAttributes.Directory) == directory ? ArtifactStatus.Present : ArtifactStatus.Unreadable;
        }
        catch (Exception ex) when (ex is FileNotFoundException or DirectoryNotFoundException)
        {
            return ArtifactStatus.Missing;
        }
        catch (Exception ex) when (ex is IOException or InvalidDataException or UnauthorizedAccessException)
        {
            return ArtifactStatus.Unreadable;
        }
    }

    public JsonDocument ReadJson(string path, bool compressed = false) => ReadJson(path, out _, compressed);

    public JsonDocument ReadJson(string path, out string contentHash, bool compressed = false, bool legacyStore = false)
    {
        if (GetUnlinkedAttributes(path).HasFlag(FileAttributes.Directory))
        {
            throw new InvalidDataException("A snapshot must be a regular file.");
        }

        using var file = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
        if (file.Length > MaximumSnapshotBytes)
        {
            throw new InvalidDataException("The legacy snapshot exceeds the preview size limit.");
        }

        using var gzip = compressed ? new GZipStream(file, CompressionMode.Decompress) : null;
        Stream source = gzip ?? (Stream)file;
        using var data = new MemoryStream();
        var buffer = new byte[81920];
        int length;
        while ((length = source.Read(buffer)) > 0)
        {
            if (data.Length + length > MaximumSnapshotBytes)
            {
                throw new InvalidDataException("The decoded legacy snapshot exceeds the preview size limit.");
            }
            data.Write(buffer, 0, length);
        }

        var bytes = data.GetBuffer().AsMemory(0, (int)data.Length);
        contentHash = Convert.ToHexString(SHA256.HashData(bytes.Span));
        if (bytes.Span.StartsWith("﻿"u8))
        {
            bytes = bytes[3..];
        }
        if (legacyStore && !bytes.IsEmpty)
        {
            data.Position = 0;
            using var input = new StreamReader(data, System.Text.Encoding.UTF8, true, leaveOpen: true);
            if (Shared.CompatibilityIdentity.Matches(input, "identity", "irony-v2"))
                throw new IncompatibleSnapshotException();
        }
        return JsonDocument.Parse(bytes);
    }

    private FileAttributes GetUnlinkedAttributes(string path)
    {
        var parent = Path.GetDirectoryName(path);
        if (parent != null)
        {
            GetUnlinkedAttributes(parent);
        }

        var attributes = File.GetAttributes(path);
        if (attributes.HasFlag(FileAttributes.ReparsePoint) || attributes.HasFlag(FileAttributes.Device))
        {
            throw new InvalidDataException("Linked paths and devices cannot be inspected.");
        }
        return attributes;
    }
}

internal sealed class IncompatibleSnapshotException : IOException;
