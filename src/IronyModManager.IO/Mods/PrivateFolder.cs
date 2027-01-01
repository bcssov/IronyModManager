using System;
using System.IO;
using System.Linq;
using IronyModManager.IO.Common;
using IronyModManager.Shared;

namespace IronyModManager.IO.Mods;

// A folder in the game data in which Irony prepares its files. What happens while it is removed never decides
// about the result, so these errors only go to the log.
internal sealed class PrivateFolder(ILogger logger, string prefix, string[] files)
{
    public string NewPath(string root) => Path.Combine(root, prefix + Guid.NewGuid().ToString("N"));

    public void Remove(string stage, Action verify)
    {
        try
        {
            var left = false;
            foreach (var name in files)
            {
                verify();
                try { File.Delete(Path.Combine(stage, name)); }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                {
                    left = true;
                    logger.Error(ex);
                }
            }
            verify();
            if (!left) Directory.Delete(stage);
        }
        catch (Exception ex) { logger.Error(ex); }
    }

    // A folder whose cleanup failed stays until the next time. The caller holds the lock of this game,
    // so no other Irony works in it. A folder with anything that Irony did not put there is never touched.
    public void RemoveOld(string root, string identity)
    {
        try
        {
            foreach (var old in new DirectoryInfo(root).GetDirectories(prefix + "*")) RemoveProven(old);
        }
        catch (Exception ex) { logger.Error(ex); }

        void RemoveProven(DirectoryInfo old)
        {
            try
            {
                var id = old.Name[prefix.Length..];
                if (!old.Name.StartsWith(prefix, StringComparison.Ordinal) || !Guid.TryParseExact(id, "N", out var guid) ||
                    guid.ToString("N") != id || PatchCompatibility.IsLink(old) ||
                    old.EnumerateFileSystemInfos().Any(e => e is not System.IO.FileInfo || PatchCompatibility.IsLink(e) ||
                        !files.Contains(e.Name, StringComparer.Ordinal))) return;
                var folder = PatchCompatibility.DirectoryId(old.FullName);
                Remove(old.FullName, () =>
                {
                    if (identity != PatchCompatibility.RootId(root) || folder != PatchCompatibility.DirectoryId(old.FullName))
                        throw new IOException();
                });
            }
            catch (Exception ex) { logger.Error(ex); }
        }
    }
}
