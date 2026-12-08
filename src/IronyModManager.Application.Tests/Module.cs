using System.Collections.Generic;
using IronyModManager.Shared;

namespace IronyModManager.Application.Tests;

public sealed class Module : IModule
{
    public string Name => typeof(Module).Namespace;

    public IEnumerable<string> Dependencies =>
    [
        typeof(Application.Module).Namespace
    ];
}
