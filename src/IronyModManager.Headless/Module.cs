using System.Collections.Generic;
using IronyModManager.Shared;

namespace IronyModManager.Headless;

public sealed class Module : IModule
{
    public string Name => typeof(Module).Namespace;

    public IEnumerable<string> Dependencies =>
    [
        typeof(Application.Module).Namespace,
        typeof(DI.Module).Namespace,
        typeof(Localization.Module).Namespace,
        typeof(Models.Common.Module).Namespace,
        typeof(Services.Common.Module).Namespace,
        typeof(Storage.Common.Module).Namespace
    ];
}
