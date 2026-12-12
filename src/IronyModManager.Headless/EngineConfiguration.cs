using IronyModManager.Shared.Configuration;

namespace IronyModManager.Headless;

internal sealed class EngineConfiguration(string profilePath, string steamRoot, V2ProfileOpen existing = null) : IDomainConfiguration
{
    private readonly DomainConfigurationOptions options = new()
    {
        App = { StoragePath = profilePath, V2ProfilePath = profilePath, ExistingProfile = existing },
        Steam = { InstallLocationOverride = steamRoot },
        Formatting = { UseSystemCulture = true },
        ConflictSolver = { UseHybridMemory = true, UseDiskSearch = true, CompressIndexedDefinitions = true }
    };

    public DomainConfigurationOptions GetOptions() => options;
}
