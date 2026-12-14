using System;
using System.IO;
using System.Linq;
using IronyModManager.Models.Common;
using IronyModManager.Services.Common;

namespace IronyModManager.Services;

public partial class ModService
{
    public virtual ModTargets ResolveTargets(IGame game, IMod mod, bool member, bool live)
    {
        var web = mod.RemoteId > 0 ? BuildModUrl(mod) : null;
        var steam = web != null ? BuildSteamUrl(mod) : null;
        if (string.IsNullOrEmpty(steam)) steam = null;
        var path = mod.FullPath;
        if (string.IsNullOrWhiteSpace(path) || path.Length > 4096 || path.Any(char.IsControl)) path = null;
        var kind = live && mod.IsValid && !mod.IsVirtual && path != null ? AssociatedKind(game, path) : null;
        return new(web, steam, kind == null ? null : path, kind, member || steam != null ? path : null);
    }

    private string AssociatedKind(IGame game, string path)
    {
        try
        {
            if (!Path.IsPathFullyQualified(path) || path.StartsWith(@"\\", StringComparison.Ordinal) ||
                path.StartsWith("//", StringComparison.Ordinal) || Path.GetFullPath(path) != path) return null;
            var roots = (game.WorkshopDirectory ?? []).Append(game.CustomModDirectory)
                .Append(Path.Combine(game.UserDirectory, "mod"));
            if (!roots.Any(root => !string.IsNullOrWhiteSpace(root) && Path.IsPathFullyQualified(root) &&
                path.StartsWith(Path.TrimEndingDirectorySeparator(Path.GetFullPath(root)) + Path.DirectorySeparatorChar,
                    OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal))) return null;

            var attributes = File.GetAttributes(path);
            for (var current = path; current != null; current = Path.GetDirectoryName(current))
            {
                if ((File.GetAttributes(current) & FileAttributes.ReparsePoint) != 0) return null;
            }

            if ((attributes & FileAttributes.Directory) != 0) return "directory";
            return Path.GetExtension(path).ToLowerInvariant() is ".zip" or ".bin" or ".mod" or ".json" ? "file" : null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        {
            return null;
        }
    }
}
