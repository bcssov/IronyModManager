using System;
using System.IO;
using System.Linq;
using IronyModManager.Application;

namespace IronyModManager.Headless.Migration;

internal sealed record OnboardingPlan(string Kind, string CatalogRevision, string[] Locales,
    string Token = null, int Collections = 0, int Mods = 0, int Games = 0, int Aliases = 0,
    MappedPreferences Preferences = null, bool Review = false, IdentityProblem InvalidIdentity = null);

internal sealed class OnboardingProfile(string destination)
{
    private readonly LegacyFiles files = new();
    private readonly ApplicationCatalog catalog = new(new EngineLocalizationResources());
    private readonly string source = ResolveLegacyPath();

    public OnboardingPlan Inspect()
    {
        var info = new OnboardingPlan("existing", catalog.Revision, catalog.GetLocales());
        var profile = files.Probe(destination, directory: true);
        if (profile != ArtifactStatus.Missing)
            return profile == ArtifactStatus.Present ? info : info with { Kind = "blocked" };

        if (source == null || files.Probe(source, directory: true) == ArtifactStatus.Missing)
            return info with { Kind = "fresh" };

        var preview = new MigrationPreviewReader().InspectStore(source, null);
        if (preview.InvalidIdentity != null)
            return info with { Kind = "unavailableLegacy", InvalidIdentity = preview.InvalidIdentity };
        if (preview.Profile == null)
            return info with { Kind = preview.Stores.Count == 0 && preview.Status == PreviewStatus.NoSupportedStore ? "fresh" : "unavailableLegacy" };

        return info with
        {
            Kind = "legacy",
            Token = preview.SnapshotToken,
            Collections = preview.Collections.Count,
            Mods = preview.Collections.Sum(collection => collection.LoadOrder.Count),
            Games = preview.Profile.GameSettings.Length,
            Aliases = preview.Profile.ModAliases.Length,
            Preferences = preview.MappedPreferences,
            Review = preview.Status == PreviewStatus.NeedsReview || preview.Issues.Count > 0
        };
    }

    public string Complete(string mode, string expected, string revision, Personalization choices)
    {
        if (catalog.Revision != revision)
            return "CatalogMismatch";
        if (catalog.FindLocale(choices.Locale) == null || choices.Appearance is not ("light" or "dark" or "system"))
            return "InvalidPreferences";
        if (mode is not ("fresh" or "migrate") || mode == "migrate" && (source == null || string.IsNullOrEmpty(expected)))
            return "InvalidSelection";

        var result = new ProfileMigration().Execute(new(mode == "migrate" ? source : null,
            null, Path.GetDirectoryName(destination), expected, true), choices, protectedSource: source);
        return result.Status == MigrationStatus.Completed ? "Completed" : result.Code;
    }

    private static string ResolveLegacyPath()
    {
        var configured = Environment.GetEnvironmentVariable("IRONY_LEGACY_PROFILE_ROOT");
        if (!string.IsNullOrWhiteSpace(configured))
            return new LegacyFiles().ExplicitRoot(configured);
        if (OperatingSystem.IsWindows())
        {
            var appData = Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData);
            return string.IsNullOrEmpty(appData) ? null : Path.Combine(appData, "Mario", "IronyModManager");
        }
        var home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        return OperatingSystem.IsLinux() && !string.IsNullOrEmpty(home)
            ? Path.Combine(home, ".config", "Mario", "IronyModManager")
            : null;
    }
}
