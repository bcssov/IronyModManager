using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Text;
using System.Text.Json;
using IronyModManager.IO.Common;
using IronyModManager.IO.Readers;
using IronyModManager.Shared;

namespace IronyModManager.IO.Mods;

internal static class NativeFormat
{
    internal const string Collection = "irony-v2-collection";
    internal const int Version = 1;
    internal static byte[] Marker => JsonSerializer.SerializeToUtf8Bytes(new { ironyFormat = PatchCompatibility.PatchIdentity, ironyFormatVersion = Version });

    internal static string[] PatchFiles(string root) => Files(root, false);

    // A packaged mod follows links as v1 does. A patch must not contain any.
    internal static string[] ModFiles(string root) => Files(root, true);

    private static string[] Files(string root, bool follow)
    {
        var result = new List<string>();
        if (!follow && PatchCompatibility.IsLink(new DirectoryInfo(root))) throw new PatchCompatibilityException();
        Visit(new(root));
        return result.ToArray();

        void Visit(SourceFolder folder)
        {
            var directory = folder.Path;
            foreach (var path in Directory.EnumerateFileSystemEntries(directory))
            {
                var attributes = File.GetAttributes(path);
                var link = attributes.HasFlag(FileAttributes.ReparsePoint) &&
                    PatchCompatibility.IsLink(attributes.HasFlag(FileAttributes.Directory) ? new DirectoryInfo(path) : new System.IO.FileInfo(path));
                if (link && !follow) throw new PatchCompatibilityException();
                var name = Path.GetFileName(path);
                if (directory == root && name == PatchCompatibility.EmbeddedFile)
                {
                    using var marker = File.OpenRead(path);
                    Validate(marker, PatchCompatibility.PatchIdentity, true);
                    continue;
                }
                if (PatchCompatibility.IsReserved(name) || directory == root &&
                    (name.Equals(Common.Constants.ExportedModContentId, StringComparison.OrdinalIgnoreCase) ||
                     name.Equals(Common.Constants.ModExportPath, StringComparison.OrdinalIgnoreCase))) throw new PatchCompatibilityException();
                if (attributes.HasFlag(FileAttributes.Directory)) Visit(folder.Enter(path));
                else result.Add(path);
            }
        }
    }

    // Inspect the original central directory before DotNetZip normalizes duplicate names.
    internal static void Inspect(Stream input)
    {
        input.Position = 0;
        using var archive = new ZipArchive(input, ZipArchiveMode.Read, true);
        var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var marked = false;
        var patch = false;
        var payload = false;
        var root = Path.GetTempPath();
        foreach (var entry in archive.Entries)
        {
            var relative = ZipExtractionOpts.SanitizeArchivePath(entry.FullName);
            var key = Path.TrimEndingDirectorySeparator(Path.GetRelativePath(root, Path.GetFullPath(Path.Combine(root, relative))));
            var segments = key.Split(Path.DirectorySeparatorChar);
            if ((key.Equals(Common.Constants.ExportedModContentId, StringComparison.OrdinalIgnoreCase) || segments.Any(PatchCompatibility.IsReserved)) && !names.Add(key)) throw new IncompatibleCollectionArchiveException();
            if (key.Equals(Common.Constants.ExportedModContentId, StringComparison.OrdinalIgnoreCase))
            {
                if (!entry.FullName.Equals(key, StringComparison.Ordinal)) throw new IncompatibleCollectionArchiveException();
                using var manifest = entry.Open();
                marked = Validate(manifest, Collection, false);
                if (marked && key != Common.Constants.ExportedModContentId) throw new IncompatibleCollectionArchiveException();
            }
            else if (entry.FullName == PatchCompatibility.EmbeddedFile)
            {
                using var marker = entry.Open();
                patch = Validate(marker, PatchCompatibility.PatchIdentity, true);
            }
            else if (segments.Any(PatchCompatibility.IsReserved)) throw new PatchCompatibilityException();
            else if (entry.Name.Length != 0 && segments[0] != Common.Constants.ModExportPath) payload = true;
        }
        if (patch && !marked || marked && payload && !patch) throw new IncompatibleCollectionArchiveException();
    }

    private static bool Validate(Stream stream, string family, bool required)
    {
        try
        {
            using var reader = new StreamReader(stream, new UTF8Encoding(false, true), true);
            using var document = JsonDocument.Parse(reader.ReadToEnd());
            var root = document.RootElement;
            if (root.ValueKind != JsonValueKind.Object) throw new IncompatibleCollectionArchiveException();
            var fields = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var field in root.EnumerateObject())
            {
                if (!fields.Add(field.Name) || field.Name.Equals("CollectionId", StringComparison.OrdinalIgnoreCase) ||
                    field.Name.Equals("PatchDirectoryName", StringComparison.OrdinalIgnoreCase) ||
                    field.Name.Equals("OwnershipRoot", StringComparison.OrdinalIgnoreCase) ||
                    field.Name.Equals("OwnershipId", StringComparison.OrdinalIgnoreCase)) throw new IncompatibleCollectionArchiveException();
            }
            if (!required && !fields.Contains("ironyFormat") && !fields.Contains("ironyFormatVersion")) return false;
            if (!root.TryGetProperty("ironyFormat", out var id) || id.ValueKind != JsonValueKind.String || id.GetString() != family ||
                !root.TryGetProperty("ironyFormatVersion", out var version) || version.ValueKind != JsonValueKind.Number ||
                !version.TryGetInt32(out var number) || number != Version || required && fields.Count != 2)
                throw new IncompatibleCollectionArchiveException();
            return true;
        }
        catch (Exception ex) when (ex is JsonException or DecoderFallbackException)
        {
            throw new IncompatibleCollectionArchiveException();
        }
    }
}
