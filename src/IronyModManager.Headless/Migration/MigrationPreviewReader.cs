using System;
using IronyModManager.Application;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;

namespace IronyModManager.Headless.Migration;

internal sealed class MigrationPreviewReader
{
    private readonly LegacyFiles files = new();
    private readonly ProfilePreferenceMapper preferences = new(new ApplicationCatalog(new EngineLocalizationResources()));

    public MigrationPreview Inspect(string source, string requestedSchema, IReadOnlyList<ModRoot> artifactRoots)
    {
        var preview = InspectStore(source, requestedSchema);
        if (preview.Profile == null || artifactRoots.Count == 0)
        {
            return preview;
        }

        var roots = artifactRoots.Select(item => item with { Path = files.ExplicitRoot(item.Path) })
            .ToLookup(item => item.Game, item => item.Path, StringComparer.OrdinalIgnoreCase);
        var issues = preview.Issues.ToList();
        var patchReader = new LegacyPatchReader(files);
        var collections = preview.Profile.ModCollection.Select((collection, index) =>
            roots.Contains(collection.Game)
                ? patchReader.Inspect(collection, roots[collection.Game].Distinct().ToArray(), issues)
                : preview.Collections[index]).ToArray();
        var needsReview = issues.Count != 0 || collections.Any(collection => collection.Patch?.Action == MigrationAction.Review ||
            collection.LoadOrder.Any(mod => mod.DescriptorStatus is ArtifactStatus.Missing or ArtifactStatus.Unreadable));
        return preview with { Status = needsReview ? PreviewStatus.NeedsReview : preview.Status, Collections = collections, Issues = issues };
    }

    public MigrationPreview InspectStore(string source, string requestedSchema)
    {
        var root = files.ExplicitRoot(source);
        var issues = new List<PreviewIssue>();
        IReadOnlyList<StoreCandidate> stores = [];
        var sourceStatus = files.Probe(root, directory: true);
        if (sourceStatus == ArtifactStatus.Missing)
        {
            issues.Add(new("MissingSource", root, "The selected v1 profile directory does not exist."));
            return new(PreviewStatus.NoSupportedStore, root, null, stores, null, [], [], issues);
        }

        var reader = new LegacyStoreReader(files);
        try
        {
            if (sourceStatus != ArtifactStatus.Present)
            {
                throw new IOException("The source directory is not readable.");
            }
            stores = reader.Discover(root);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            issues.Add(new("UnreadableSource", root, "The selected v1 profile directory could not be inspected."));
            return new(PreviewStatus.Unreadable, root, null, stores, null, [], [], issues);
        }

        var selected = requestedSchema == null
            ? stores.FirstOrDefault(store => store.Supported)
            : stores.FirstOrDefault(store => store.Schema == requestedSchema);
        if (selected is not { Supported: true })
        {
            issues.Add(new("NoSupportedStore", root, "No selected store is within the supported v1 preview range (unversioned or v1.1–v1.28)."));
            return new(PreviewStatus.NoSupportedStore, root, null, stores, null, [], [], issues);
        }

        var snapshot = reader.Read(selected, issues);
        if (snapshot == null)
        {
            return new(PreviewStatus.Unreadable, root, null, stores, null, [], [], issues);
        }

        var profile = snapshot.Profile;
        // Select the recovery snapshot first. A semantic error in the preferred
        // snapshot must never silently select an older readable file.
        var problem = new ProfileIdentityValidator().Check(profile);
        if (problem != null)
        {
            issues.Add(new("InvalidIdentity", snapshot.Path, problem.DescribeLegacy()));
            return new(PreviewStatus.Unreadable, root, snapshot.Path, stores, null, [], [], issues)
            {
                InvalidIdentity = problem
            };
        }

        var mappedPreferences = preferences.Map(profile.Preferences);
        var collections = profile.ModCollection.Select(collection =>
            new CollectionPreview(collection.Name, collection.Game, (collection.Mods ?? []).Select((descriptor, index) =>
                new ModPreview(index + 1, descriptor, ArtifactStatus.Unchecked)).ToArray(), null)).ToArray();
        if (profile.UnrecognizedEntries.Length > 0)
        {
            issues.Add(new("UnrecognizedEntries", snapshot.Path, "The source contains entries outside the preview contract."));
        }

        return new(issues.Count > 0 ? PreviewStatus.NeedsReview : PreviewStatus.Ready, root, snapshot.Path,
            stores, profile, collections, Plan(profile), issues)
        {
            SnapshotToken = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(snapshot.Path + "\n" + snapshot.ContentHash + "\n" + snapshot.Candidates))),
            MappedPreferences = mappedPreferences,
            Fields = new ProfileFieldPolicy().Describe(profile, mappedPreferences)
        };
    }

    private IReadOnlyList<PlanItem> Plan(LegacyProfile profile)
    {
        var plan = new List<PlanItem>();
        if (profile.StoredFields.ContainsKey("ModCollection"))
            plan.Add(new("Collections and load orders", MigrationAction.Copy, "Preserve stored order and entries whose descriptors are missing or unchecked."));
        if (profile.StoredFields.ContainsKey("ModAliases"))
            plan.Add(new("Mod aliases", MigrationAction.Copy, "Transfer alias text with its game and descriptor reference."));
        if (profile.Preferences != null || profile.GameSettings.Length > 0)
            plan.Add(new("Preferences and game configuration", MigrationAction.Review, "Review supported settings and revalidate paths and command grants."));
        if (profile.AppState != null || profile.WindowState != null)
            plan.Add(new("Desktop state", MigrationAction.Review, "Retain only preferences with a v2 equivalent."));

        plan.Add(new("Game index databases, parser StoreCache and search indexes", MigrationAction.Rebuild,
            "Regenerate derived data from v2 inputs."));
        plan.Add(new("Installed mods, launcher databases, logs and locks", MigrationAction.Skip,
            "Keep these resources outside profile migration."));
        return plan;
    }
}
