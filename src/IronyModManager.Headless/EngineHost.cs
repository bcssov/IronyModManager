using System;
using System.IO;
using IronyModManager.Application;
using IronyModManager.DI;
using IronyModManager.Headless.Migration;
using IronyModManager.Localization;
using IronyModManager.Localization.ResourceProviders;
using IronyModManager.Shared;
using IronyModManager.Shared.Cache;
using IronyModManager.Shared.Configuration;
using IronyModManager.Storage.Common;
using SimpleInjector;

namespace IronyModManager.Headless;

internal sealed class EngineHost : IDisposable
{
    private readonly Container container = new();
    private readonly FileStream profileLock;

    public EngineHost(string profilePath, string steamRoot, bool runPostStartup = true)
    {
        Directory.CreateDirectory(profilePath);
        var lockPath = Path.Combine(profilePath, "profile.lock");
        if ((File.GetAttributes(profilePath) & FileAttributes.ReparsePoint) != 0 ||
            new FileInfo(lockPath).LinkTarget != null)
        {
            throw new IOException("The v2 profile directory and lock file must not be links.");
        }

        profileLock = new FileStream(lockPath, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None);
        try
        {
            container.RegisterInstance<IDomainConfiguration>(new EngineConfiguration(profilePath, steamRoot));
            container.Register<ILogger, EngineLogger>(Lifestyle.Singleton);
            container.Register<ICache, Cache>(Lifestyle.Singleton);
            var localizationResources = new EngineLocalizationResources();
            container.RegisterInstance<IDefaultLocalizationResourceProvider>(localizationResources);
            container.Collection.Register<ILocalizationResourceProvider>(new[] { localizationResources });

            CurrentLocale.SetCurrent(Constants.DefaultAppCulture);
            Bootstrap.Setup(new DIOptions { Container = container });
            DIContainer.Finish();
            // Check the loaded graph under the profile lock, including the staged
            // reopen. Do not start game discovery or copy the profile to validate it.
            var problem = new ProfileIdentityValidator().Check(Get<IDatabase>());
            if (problem != null)
                throw new ProfileIdentityException(problem);

            if (runPostStartup)
            {
                Preferences = Get<ApplicationPreferences>();
                Preferences.RestoreLocale();
                Bootstrap.PostStartup();
            }
        }
        catch
        {
            Dispose();
            throw;
        }
    }

    public ApplicationPreferences Preferences { get; }

    public T Get<T>() where T : class => container.GetInstance<T>();

    public void Dispose()
    {
        try
        {
            container.Dispose();
        }
        finally
        {
            profileLock.Dispose();
        }
    }
}
