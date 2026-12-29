using System;
using System.Diagnostics;
using System.IO;
using IronyModManager.IO.Common.Platforms;
using IronyModManager.Models.Common;
using IronyModManager.Shared;

namespace IronyModManager.IO.Platforms;

public sealed class GameProcess(ILogger logger) : IGameProcess
{
    public bool Start(IGame game, string path, string arguments)
    {
        var start = OperatingSystem.IsLinux() && path.EndsWith(".exe", StringComparison.OrdinalIgnoreCase)
            ? ProcessRunner.CreateProtonStartInfo(path, game.SteamRoot, game.LinuxProtonVersion, game.SteamAppId,
                game.SteamLibraryRoots, arguments)
            : new ProcessStartInfo(path) { WorkingDirectory = Path.GetDirectoryName(path), Arguments = arguments,
                UseShellExecute = false };
        // As in v1, the file is written for every direct start. A failure never stops the game.
        try
        {
            var file = Path.Combine(Path.GetDirectoryName(path)!, "steam_appid.txt");
            if (!File.Exists(file)) File.WriteAllText(file, game.SteamAppId + Environment.NewLine);
        }
        catch (Exception ex) when (ex is not OutOfMemoryException) { logger.Error(ex, "Failed to create steam_appid.txt in game directory"); }
        // Never let a child inherit the headless JSON-RPC streams.
        start.RedirectStandardInput = start.RedirectStandardOutput = start.RedirectStandardError = true;
        var child = Process.Start(start);
        if (child == null) return false;
        _ = DrainChild(child);
        return true;
    }

    private async System.Threading.Tasks.Task DrainChild(Process child)
    {
        using (child)
        {
            try
            {
                child.StandardInput.Close();
                await System.Threading.Tasks.Task.WhenAll(child.StandardOutput.BaseStream.CopyToAsync(Stream.Null),
                    child.StandardError.BaseStream.CopyToAsync(Stream.Null), child.WaitForExitAsync());
            }
            catch (Exception ex) { logger.Error(ex); }
        }
    }
}
