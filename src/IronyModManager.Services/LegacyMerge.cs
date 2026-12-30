using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using IronyModManager.IO.Common;
using IronyModManager.IO.Common.Mods;
using IronyModManager.Models.Common;
using IronyModManager.Services.Common;

namespace IronyModManager.Services;

// A mod that v1 merged. The profile has only the name of its folder, so every other fact is checked on the disk.
public partial class ModCollectionService
{
    private sealed record LegacyMerge(string Root, string Leaf, string[] Files);

    // As in v1, the mod folder of the game data comes before the custom one.
    private string[] MergedRoots(IGame game) =>
    [
        .. new[] { string.IsNullOrWhiteSpace(game.UserDirectory) ? null : Path.Combine(game.UserDirectory, Shared.Constants.ModDirectory), game.CustomModDirectory }
            .Where(root => !string.IsNullOrWhiteSpace(root) && Path.IsPathFullyQualified(root)).Select(Path.GetFullPath)
    ];

    public string FindMergedFolder(IGame game, IModCollection row)
    {
        var name = row.MergedFolderName;
        // An address of another computer is never contacted. A bundle that v2 imported is no merge.
        if (string.IsNullOrWhiteSpace(name) || name.Contains('\0') || name.Length > 1 && name[0] is '/' or '\\' && name[1] is '/' or '\\' ||
            name.StartsWith("imm_", StringComparison.Ordinal) && Guid.TryParseExact(name[4..], "N", out _)) return null;
        return MergedRoots(game).Select(root => Path.GetFullPath(Path.Combine(root, name))).FirstOrDefault(path =>
        {
            try { return ModWriter.ModDirectoryExists(new ModWriterParameters { RootDirectory = path }); }
            // It exists, but it cannot be read now.
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return Directory.Exists(path); }
        });
    }

    // V1 compares with Contains, which also finds a folder whose name only begins the same way.
    // Compressed merges and imported bundles hold several mods, each with its own descriptor.
    private static bool InFolder(IMod mod, string folder)
    {
        if (string.IsNullOrEmpty(mod.FullPath)) return false;
        var path = Path.TrimEndingDirectorySeparator(mod.IsValid ? PatchCompatibility.Physical(mod.FullPath) : Path.GetFullPath(mod.FullPath));
        return path.Equals(folder, StringComparison.OrdinalIgnoreCase) ||
            path.StartsWith(folder + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase);
    }

    public int CountMods(string folder, IEnumerable<IMod> installed)
    {
        var real = PatchCompatibility.Physical(folder);
        // The number is for the question only. A mod on a disk that is gone is not counted, and its disk is asked once.
        var lost = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        return installed.Count(mod =>
        {
            if (string.IsNullOrEmpty(mod.FullPath) || lost.Contains(Path.GetPathRoot(mod.FullPath) ?? string.Empty)) return false;
            try { return InFolder(mod, real); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                if (Path.GetPathRoot(mod.FullPath) is { } root && !Directory.Exists(root)) lost.Add(root);
                return false;
            }
        });
    }

    private LegacyMerge InspectLegacy(IGame game, IModCollection source, IMod[] installed)
    {
        var keys = new ModKeys();
        var path = FindMergedFolder(game, source) ?? throw new IOException().Because("gone");
        var root = Path.GetDirectoryName(path);
        // The name must be the folder itself. A path, a short name of Windows or a dropped dot would lead somewhere else.
        var leaf = Path.GetFileName(path) != source.MergedFolderName || !MergedRoots(game).Any(r => keys.SameFolder(r, root)) ? null :
            Directory.EnumerateDirectories(root).Select(Path.GetFileName)
                .SingleOrDefault(n => n.Equals(source.MergedFolderName, StringComparison.OrdinalIgnoreCase));
        if (leaf == null) throw new IOException().Because("outside");
        path = Path.Combine(root, leaf);
        if (PatchCompatibility.IsLink(new DirectoryInfo(path))) throw new IOException().Because("link");
        var all = StorageProvider.GetModCollections().ToArray();
        if (leaf.StartsWith(CollectionPatch.Prefix, StringComparison.OrdinalIgnoreCase) || PatchCompatibility.IsReserved(leaf) ||
            File.Exists(Path.Combine(path, PatchCompatibility.EmbeddedFile)) ||
            all.Any(row => leaf.Equals(row.PatchDirectoryName, StringComparison.OrdinalIgnoreCase))) throw new IOException().Because("patch");
        var games = GameService.Get().ToLookup(g => g.Type);
        bool Uses(IModCollection row) => row.Game == game.Type && leaf.Equals(row.MergedFolderName, StringComparison.OrdinalIgnoreCase) ||
            keys.SameFolder(row.Game == game.Type ? FindMergedFolder(game, row) :
                games[row.Game].Select(g => FindMergedFolder(g, row)).FirstOrDefault(), path);
        if (all.FirstOrDefault(row => row.CollectionId != source.CollectionId && Uses(row)) is { } user)
            throw new IOException().Because("merged", user.Name);
        var real = PatchCompatibility.Physical(path);
        return new(root, leaf, game.HasDescriptorFiles
            ? [.. installed.Where(mod => InFolder(mod, real)).Where(mod => Path.GetDirectoryName(mod.DescriptorFile) == Shared.Constants.ModDirectory)
                .Select(mod => Path.GetFileName(mod.DescriptorFile)).Order(StringComparer.Ordinal)] : []);
    }
}
