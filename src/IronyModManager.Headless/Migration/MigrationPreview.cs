using System.Collections.Generic;
using System.Text.Json.Serialization;

namespace IronyModManager.Headless.Migration;

internal enum PreviewStatus { Ready, NeedsReview, NoSupportedStore, Unreadable }
internal enum ArtifactStatus { Present, Missing, Unchecked, Unreadable }
internal enum MigrationAction { Copy, Review, Rebuild, Skip }

internal sealed record MigrationPreview(
    PreviewStatus Status, string SourceRoot, string SelectedStore, IReadOnlyList<StoreCandidate> Stores,
    LegacyProfile Profile, IReadOnlyList<CollectionPreview> Collections, IReadOnlyList<PlanItem> Actions,
    IReadOnlyList<PreviewIssue> Issues)
{
    public IdentityProblem InvalidIdentity { get; init; }
    public MappedPreferences MappedPreferences { get; init; }
    public string SnapshotToken { get; init; }
    public IReadOnlyList<FieldDisposition> Fields { get; init; } = [];
}

internal sealed record StoreCandidate(string Schema, bool Supported, string Main, string Temporary);
internal sealed record PreviewIssue(string Code, string Path, string Message);
internal sealed record PlanItem(string Data, MigrationAction Action, string Reason);
internal sealed record ModRoot(string Game, string Path);

internal sealed record LegacyProfile(
    LegacyCollection[] ModCollection, LegacyAlias[] ModAliases, LegacyGame[] GameSettings,
    LegacyPreferences Preferences, LegacyAppState AppState, LegacyWindowState WindowState,
    IReadOnlyDictionary<string, string[]> StoredFields, string[] UnrecognizedEntries);

internal sealed record LegacyCollection(string Name, string Game, string[] Mods, string[] ModNames, string[] ModPaths,
    ModSourceIds[] ModIds, bool IsSelected, string MergedFolderName, bool PatchModEnabled = true)
{
    [JsonIgnore]
    public string[] PersistedFields { get; init; } = [];
}
internal sealed record ModSourceIds(long? ParadoxId, long? SteamId);
internal sealed record LegacyAlias(string Game, string DescriptorFile, string NameOverride);
internal sealed record LegacyGame(string Type, string UserDirectory, string CustomModDirectory, string ExecutableLocation,
    bool RefreshDescriptors, bool? CloseAppAfterGameLaunch, bool HasLaunchArguments)
{
    [JsonIgnore]
    public string LaunchArguments { get; init; }
}
internal sealed record LegacyPreferences(string Game, string Locale, string Theme, string[] ConflictSolverLanguages,
    bool ConflictSolverLanguagesSet, string MergedCollectionNameTemplate, string MergeCollectionModNameTemplate,
    bool HasExternalEditorConfiguration);
internal sealed record LegacyAppState(bool CollectionJumpOnPositionChange, bool UseNewDiffViewer = true,
    string InstalledModsSearchTerm = null, string CollectionModsSearchTerm = null,
    string InstalledModsSortColumn = null, int InstalledModsSortMode = 0, string CollectionModsSelectedMod = null);
internal sealed record LegacyWindowState(int? Width, int? Height, int? LocationX, int? LocationY, bool? IsMaximized);

internal sealed record CollectionPreview(string Name, string Game, IReadOnlyList<ModPreview> LoadOrder, PatchPreview Patch);
internal sealed record ModPreview(int Position, string Descriptor, ArtifactStatus DescriptorStatus);
internal sealed record PatchPreview(string Name, MigrationAction Action, IReadOnlyList<Artifact> Directories,
    IReadOnlyList<Artifact> Descriptors, PatchStatePreview State, IReadOnlyList<Artifact> OtherSnapshots,
    IReadOnlyList<string> GeneratedEntries);
internal sealed record Artifact(string Path, ArtifactStatus Status);
internal sealed record PatchStatePreview(Artifact File, string[] LoadOrder, string[] AllowedLanguages, int? Mode,
    int Conflicts, int Ignored, int Resolved, int Overwritten, int Custom, bool HasIgnoreRules,
    int HistoryEntries, IReadOnlyList<Artifact> HistoryFiles);
