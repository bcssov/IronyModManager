using System;
using System.IO;

namespace IronyModManager.Services.Tests;

internal sealed class PatchGameProfile : IDisposable
{
    internal string Root { get; } = Directory.CreateTempSubdirectory("irony-v1-patch-tests-").FullName;

    internal PatchGameProfile()
    {
        Directory.CreateDirectory(Path.Combine(Root, "mod"));
    }

    internal string CustomModDirectory => Directory.CreateDirectory(Path.Combine(Root, "custom")).FullName;

    public void Dispose() => Directory.Delete(Root, true);
}
