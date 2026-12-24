using System;
using System.IO;
using System.Linq;
using IronyModManager.IO.Common;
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
        // The desktop opens the real location and refuses a path that still leads through a link.
        return new(web, steam, kind == null ? null : PatchCompatibility.Physical(path), kind, member || steam != null ? path : null);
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

            path = PatchCompatibility.Physical(path);
            if (path.StartsWith(@"\\", StringComparison.Ordinal)) return null;
            var attributes = File.GetAttributes(path);
            if (PatchCompatibility.IsLink(new FileInfo(path))) return null;

            if ((attributes & FileAttributes.Directory) != 0) return "directory";
            return Path.GetExtension(path).ToLowerInvariant() is ".zip" or ".bin" or ".mod" or ".json" ? "file" : null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        {
            return null;
        }
    }
}
