using System;
using System.IO;
using System.Linq;
using IronyModManager.Application;
using IronyModManager.Shared.Configuration;
using IronyModManager.Storage.Common;

namespace IronyModManager.Headless.Migration;

internal sealed record OnboardingPlan(string Kind, string CatalogRevision, string[] Locales,
    string Token = null, int Collections = 0, int Mods = 0, int Games = 0, int Aliases = 0,
    MappedPreferences Preferences = null, bool Review = false, IdentityProblem InvalidIdentity = null,
    string Destination = "absent");

internal sealed class OnboardingProfile(string destination, ApplicationCatalog catalog)
{
    private readonly LegacyFiles files = new();
    private readonly string source = ResolveLegacyPath();

    private string fingerprint;
    private OnboardingPlan inspected;

    public OnboardingPlan Inspect()
    {
        fingerprint = null;
        inspected = InspectDestination();
        return inspected;
    }

    private OnboardingPlan InspectDestination()
    {
        var info = new OnboardingPlan("existing", catalog.Revision, catalog.GetLocales());
        var profile = files.Probe(destination, directory: true);
        if (profile == ArtifactStatus.Unreadable)
            return info with { Kind = "blocked", Destination = "occupied" };
        if (profile == ArtifactStatus.Present)
        {
            try
            {
                var open = new V2ProfileOpen { ReadOnly = true };
                using var probe = new EngineHost(destination, null, runPostStartup: false, existing: open);
                fingerprint = open.Fingerprint;
                return info with { Kind = open.UpgradeRequired ? "upgrade" : "existing", Token = open.UpgradeRequired ? fingerprint : null, Destination = "valid", Collections = probe.Get<IDatabase>().ModCollection.Count() };
            }
            catch (ProfileIdentityException ex)
            {
                return info with { Kind = "blocked", Destination = "invalidIdentity", InvalidIdentity = ex.Problem };
            }
            catch (ProfileAccessException ex)
            {
                if (ex.State == "unreadable")
                    new EngineLogger().Error(ex, "IPC engine operation failed: profile could not be read.");
                return info with { Kind = "blocked", Destination = ex.State };
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException)
            {
                return info with { Kind = "blocked", Destination = "unreadable" };
            }
        }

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

    public EngineHost Open(string steamRoot, string upgradeToken = null)
    {
        if (fingerprint == null)
        {
            if (inspected?.Destination == "invalidIdentity")
                throw new ProfileIdentityException(inspected.InvalidIdentity);
            throw new ProfileAccessException(inspected?.Destination ?? "changed");
        }

        if (inspected?.Kind == "upgrade" ? upgradeToken != fingerprint : upgradeToken != null)
            throw new ProfileAccessException("changed");
        return new EngineHost(destination, steamRoot, existing: new V2ProfileOpen(), expectedFingerprint: fingerprint);
    }

    public string Complete(string mode, string expected, string revision, Personalization choices, Action beginCommit)
    {
        if (catalog.Revision != revision)
            return "CatalogMismatch";
        if (catalog.FindLocale(choices.Locale) == null || choices.Appearance is not ("light" or "dark" or "system"))
            return "InvalidPreferences";
        if (mode is not ("fresh" or "migrate") || mode == "migrate" && (source == null || string.IsNullOrEmpty(expected)))
            return "InvalidSelection";

        var migration = new ProfileMigration();
        var result = migration.Execute(new(mode == "migrate" ? source : null,
            null, Path.GetDirectoryName(destination), expected, true), choices, protectedSource: source, beginCommit: beginCommit);
        // A duplicate refusal must not invalidate an earlier successful handoff.
        if (result.Status == MigrationStatus.Completed)
            fingerprint = migration.PublishedFingerprint;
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
