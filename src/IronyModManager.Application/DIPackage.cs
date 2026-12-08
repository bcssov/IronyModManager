using SimpleInjector;
using SimpleInjector.Packaging;

namespace IronyModManager.Application;

public sealed class DIPackage : IPackage
{
    public void RegisterServices(Container container)
    {
        container.Register<GameWorkspace>();
        container.Register<ApplicationCatalog>();
        container.Register<ApplicationPreferences>();
    }
}
