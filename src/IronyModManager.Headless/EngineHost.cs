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

internal sealed class ProfileAccessException(string state, Exception inner = null) : IOException("Cannot open the selected v2 profile.", inner)
{
    public string State { get; } = state;
}

internal sealed class EngineHost : IDisposable
{
    private readonly Container container = new();
    private readonly FileStream profileLock;

    public EngineHost(string profilePath, string steamRoot, bool runPostStartup = true,
        V2ProfileOpen existing = null, string expectedFingerprint = null, MigrationReceipt receipt = null,
        Action<EngineHost> validateUpgrade = null)
    {
        if (existing?.PreviewOnly != true && existing?.ReadOnly != true && receipt == null &&
            new OwnershipTransaction(profilePath).Pending) throw new ProfileAccessException("recovery");
        if (existing == null)
            Directory.CreateDirectory(profilePath);
        var lockPath = Path.Combine(profilePath, "profile.lock");
        if ((File.GetAttributes(profilePath) & FileAttributes.ReparsePoint) != 0 ||
            new FileInfo(lockPath).LinkTarget != null)
        {
            throw new IOException("The v2 profile directory and lock file must not be links.");
        }

        var inspect = existing?.ReadOnly == true;
        try
        {
            // A markerless backup may also lack a lock file. Never create it on inspection.
            if (existing?.PreviewOnly != true) profileLock = new FileStream(lockPath, inspect ? FileMode.Open : FileMode.OpenOrCreate,
                inspect ? FileAccess.Read : FileAccess.ReadWrite, FileShare.None);
        }
        catch (FileNotFoundException) when (inspect)
        {
            // The authorized open will acquire a lock and recheck the store fingerprint.
        }
        catch (IOException ex) when (existing != null)
        {
            throw new ProfileAccessException("locked", ex);
        }
        try
        {
            var opening = existing ?? new V2ProfileOpen { AllowCreate = true, Receipt = receipt };
            container.RegisterInstance<IDomainConfiguration>(new EngineConfiguration(profilePath, steamRoot, opening));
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

            if (existing != null && !existing.PreviewOnly && (existing.Fingerprint == null ||
                expectedFingerprint != null && expectedFingerprint != existing.Fingerprint))
                throw new ProfileAccessException("changed");

            if (opening.UpgradeRequired && opening.ReadOnly || opening.CommitUpgrade != null) Bootstrap.PostStartup();
            validateUpgrade?.Invoke(this);
            opening.PublishMigration?.Invoke();
            opening.PublishMigration = null;
            if (opening.PreviewOnly) Bootstrap.PostStartup();
            else if (runPostStartup)
            {
                Get<IronyModManager.Services.Common.IModCollectionService>().WorkingCollections(profilePath, true);
            Preferences = Get<ApplicationPreferences>();
                Preferences.RestoreLocale();
                if (opening.CommitUpgrade == null) Bootstrap.PostStartup();
                // GameRegistration supplies the authoritative roots for physical recovery.
                Get<GameWorkspace>().RecoverCollectionWork(profilePath);
            }
        }
        // Debug verification wraps activation failures in InvalidOperationException.
        // Only a failed store read belongs to the profile diagnostic.
        catch (Exception ex) when (existing?.ReadFailed == true && ex is ActivationException or InvalidOperationException)
        {
            Dispose();
            throw new ProfileAccessException(existing.Missing ? "occupied" : "unreadable", ex);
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
            profileLock?.Dispose();
        }
    }
}
