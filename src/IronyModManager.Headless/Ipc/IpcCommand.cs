using IronyModManager.Application;
using System;
using System.Threading.Tasks;

namespace IronyModManager.Headless.Ipc;

internal sealed class IpcCommand
{
    public const string Usage = "ipc [--profile-root PATH] [--steam-root PATH] [--game-data GAME PATH]";

    public async Task<int> RunAsync(string profilePath, string steamRoot, DiscoveryRoot root)
    {
        var input = Console.OpenStandardInput();
        var output = Console.OpenStandardOutput();
        Console.SetOut(Console.Error);
        using var engine = new RpcEngine(profilePath, steamRoot, root);
        return await new RpcSession(new RpcFrames(input, output), engine).RunAsync();
    }
}
