using System.Collections.Generic;
using System.Linq;

namespace IronyModManager.Headless.Migration;

internal enum FieldAction { Migrate, Exclude, Defer }
internal sealed record FieldDisposition(string Entry, string Field, FieldAction Action, string Reason);

internal sealed class ProfileFieldPolicy
{
    private readonly Dictionary<string, HashSet<string>> migrated = new()
    {
        ["ModCollection"] = ["Name", "Game", "Mods", "ModNames", "ModPaths", "ModIds", "IsSelected", "MergedFolderName", "PatchModEnabled"],
        ["AppState"] = ["CollectionJumpOnPositionChange", "InstalledModsSearchTerm", "CollectionModsSearchTerm"],
        ["ModAliases"] = ["Game", "DescriptorFile", "NameOverride"],
        ["GameSettings"] = ["Type", "UserDirectory", "CustomModDirectory", "ExecutableLocation", "LaunchArguments",
            "RefreshDescriptors", "CloseAppAfterGameLaunch"],
        ["Preferences"] = ["Game", "ConflictSolverLanguages", "ConflictSolverLanguagesSet",
            "MergedCollectionNameTemplate", "MergeCollectionModNameTemplate"]
    };

    private readonly HashSet<string> excludedPreferences =
    [
        "NotificationPosition", "ConflictSolverDeletedLineColor", "ConflictSolverImaginaryLineColor",
        "ConflictSolverInsertedLineColor", "ConflictSolverModifiedLineColor", "ConflictSolverPromptShown",
        "AutoUpdates", "CheckForPrerelease", "LastSkippedVersion"
    ];

    private readonly HashSet<string> excludedAppState =
    [
        "CollectionModsSelectedMod", "CollectionModsSortColumn",
        "InstalledModsSortColumn", "InstalledModsSortMode", "LastPrankCheck", "LastWritableCheck",
        "UseNewDiffViewer"
    ];

    private readonly HashSet<string> excludedWindowState = ["Width", "Height", "LocationX", "LocationY", "IsMaximized"];

    public IReadOnlyList<FieldDisposition> Describe(LegacyProfile profile, MappedPreferences preferences)
    {
        var fields = profile.StoredFields.SelectMany(entry => entry.Value.Select(field => Classify(entry.Key, field, preferences))).ToList();
        fields.AddRange(profile.UnrecognizedEntries.Select(entry =>
            new FieldDisposition(entry, null, FieldAction.Defer, "Review this unrecognized store entry before mapping it.")));
        return fields;
    }

    private FieldDisposition Classify(string entry, string field, MappedPreferences preferences)
    {
        if (entry == "Preferences" && field is "Locale" or "Theme")
        {
            var mapped = field == "Locale" ? preferences.Locale : preferences.Appearance;
            return mapped != null
                ? new(entry, field, FieldAction.Migrate, field == "Theme" ? "Map to the v2 appearance preference." : "Retain the supported application locale.")
                : new(entry, field, FieldAction.Exclude, "No supported preference was established by this legacy value.");
        }
        if (migrated.TryGetValue(entry, out var fields) && fields.Contains(field))
        {
            return new(entry, field, FieldAction.Migrate, "Retain the persisted application value or reference.");
        }

        if (entry == "Preferences" && excludedPreferences.Contains(field) ||
            entry == "AppState" && excludedAppState.Contains(field) ||
            entry == "WindowState" && excludedWindowState.Contains(field))
        {
            return new(entry, field, FieldAction.Exclude, "This belongs to v1 presentation, onboarding or update state.");
        }

        if (entry == "Preferences" && field is "ExternalEditorLocation" or "ExternalEditorParameters")
        {
            return new(entry, field, FieldAction.Defer, "External editor configuration needs a v2 workflow and explicit reauthorization.");
        }

        return new(entry, field, FieldAction.Defer, "No mapping exists for this persisted field.");
    }
}
