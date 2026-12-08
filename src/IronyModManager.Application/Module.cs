using System.Collections.Generic;
using IronyModManager.Shared;

namespace IronyModManager.Application;

[ExcludeFromCoverage("Module metadata is verified by headless composition tests.")]
public sealed class Module : IModule
{
    public string Name => typeof(Module).Namespace;

    public IEnumerable<string> Dependencies =>
    [
        typeof(DI.Module).Namespace,
        typeof(Localization.Module).Namespace,
        typeof(Models.Common.Module).Namespace,
        typeof(Services.Common.Module).Namespace,
        typeof(Shared.Module).Namespace
    ];
}
