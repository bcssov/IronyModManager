using System;
using System.Linq;
using Castle.DynamicProxy;
using IronyModManager.Localization;
using IronyModManager.Application;
using IronyModManager.Services.Common;
using IronyModManager.Storage.Common;

namespace IronyModManager.Headless;


internal sealed class EngineOperations
{
    private readonly IGameService games;
    private readonly IModService mods;
    private readonly IGameStateSafetyService safety;
    private readonly ILocalizationManager localization;

    public EngineOperations(EngineHost host)
    {
        games = host.Get<IGameService>();
        mods = host.Get<IModService>();
        safety = host.Get<IGameStateSafetyService>();
        host.Get<IStorageProvider>();
        host.Get<IModPatchCollectionService>();
        localization = host.Get<ILocalizationManager>();
        Workspace = host.Get<GameWorkspace>();
        Focus = new(host.Get<IAppStateService>());
        Search = new(host.Get<IAppStateService>());
        SafetyInterceptor = mods is IProxyTargetAccessor proxy && proxy.GetInterceptors()
            .Any(interceptor => interceptor.GetType().FullName == "IronyModManager.Services.GameStateSafetyInterceptor");
        if (!SafetyInterceptor)
        {
            throw new InvalidOperationException("The game-state safety interceptor was not composed.");
        }
    }

    public ModSearch Search { get; }
    public CollectionFocus Focus { get; }
    public GameWorkspace Workspace { get; }

    public bool SafetyInterceptor { get; }

    public (string Game, string Mods, string Safety) ServiceTypes =>
        (ProxyUtil.GetUnproxiedType(games).FullName, ProxyUtil.GetUnproxiedType(mods).FullName,
            ProxyUtil.GetUnproxiedType(safety).FullName);

    public string MergeLabel(string locale,string key) =>
        localization.GetResource(locale,"Collection_Mods.MergeCollection." + key);

    public string LocalizedTitle => localization.GetResource("en", "App.Title");

}
