using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using IronyModManager.Shared;

namespace IronyModManager.Headless.Migration;

internal sealed class LegacyPatchReader(LegacyFiles files)
{
    public CollectionPreview Inspect(LegacyCollection collection, string[] roots, List<PreviewIssue> issues)
    {
        var order = (collection.Mods ?? []).Select((descriptor, i) =>
            new ModPreview(i + 1, descriptor, FindDescriptor(descriptor, roots))).ToArray();
        var name = ("IronyModManager_" + collection.Name).GenerateValidFileName();
        try
        {
            return new(collection.Name, collection.Game, order, InspectPatch(name, roots, issues));
        }
        catch (InvalidDataException)
        {
            issues.Add(new("InvalidPatchPath", name, "The generated patch name is not a safe path component."));
            return new(collection.Name, collection.Game, order, new(name, MigrationAction.Review, [], [], null, [], []));
        }
    }

    private ArtifactStatus FindDescriptor(string descriptor, string[] roots)
    {
        if (roots.Length == 0)
        {
            return ArtifactStatus.Unchecked;
        }

        var components = descriptor.Split(['/', (char)92]);
        if (components.Length != 2 || !components[0].Equals("mod", StringComparison.OrdinalIgnoreCase) &&
            !components[0].Equals("irony-mod", StringComparison.OrdinalIgnoreCase))
        {
            return ArtifactStatus.Unchecked;
        }

        try
        {
            var statuses = roots.Where(root => MatchesDescriptorFolder(root, components[0]))
                .Select(root => files.Probe(files.Child(root, components[1]))).ToArray();
            if (statuses.Length == 0)
            {
                return ArtifactStatus.Unchecked;
            }
            if (statuses.Contains(ArtifactStatus.Present))
            {
                return ArtifactStatus.Present;
            }
            return statuses.Contains(ArtifactStatus.Unreadable) ? ArtifactStatus.Unreadable : ArtifactStatus.Missing;
        }
        catch (InvalidDataException)
        {
            return ArtifactStatus.Unreadable;
        }
    }

    private bool MatchesDescriptorFolder(string root, string folder) =>
        Path.GetFileName(root).Equals("irony-mod", StringComparison.OrdinalIgnoreCase) ==
        folder.Equals("irony-mod", StringComparison.OrdinalIgnoreCase);

    private PatchPreview InspectPatch(string name, string[] roots, List<PreviewIssue> issues)
    {
        var directories = roots.Where(root => MatchesDescriptorFolder(root, "mod"))
            .Select(root => InspectArtifact(files.Child(root, name), directory: true)).ToArray();
        var descriptors = roots.Select(root => InspectArtifact(files.Child(root,
            name + (MatchesDescriptorFolder(root, "mod") ? ".mod" : ".json")))).ToArray();
        var present = directories.Where(artifact => artifact.Status == ArtifactStatus.Present).ToArray();
        if (present.Length != 1 || directories.Any(artifact => artifact.Status == ArtifactStatus.Unreadable))
        {
            if (present.Length > 1)
            {
                issues.Add(new("AmbiguousPatch", name, "More than one supplied root contains the collection patch."));
            }
            return new(name, MigrationAction.Review, directories, descriptors, null, [], []);
        }

        var folder = present[0].Path;
        var json = InspectArtifact(files.Child(folder, "state.json"));
        var gzip = InspectArtifact(files.Child(folder, "state.irony"));
        var state = json.Status == ArtifactStatus.Missing ? gzip : json;
        var backups = new[] { "state.json.bak", "state.json.tmp", "state.irony.bak", "state.irony.tmp" }
            .Select(file => InspectArtifact(files.Child(folder, file)))
            .Where(item => item.Status != ArtifactStatus.Missing).ToArray();

        var generated = InspectGeneratedEntries(folder, issues);
        var preview = InspectState(state, folder, issues);
        var safeCopy = generated != null && preview.File.Status == ArtifactStatus.Present && backups.Length == 0 &&
            descriptors.Any(artifact => artifact.Status == ArtifactStatus.Present) &&
            preview.HistoryFiles.All(artifact => artifact.Status == ArtifactStatus.Present);
        return new(name, safeCopy ? MigrationAction.Copy : MigrationAction.Review, directories, descriptors, preview, backups, generated ?? []);
    }

    private string[] InspectGeneratedEntries(string folder, List<PreviewIssue> issues)
    {
        const int limit = 512;
        string[] entries;
        try
        {
            if (files.Probe(folder, directory: true) != ArtifactStatus.Present)
            {
                throw new IOException("The patch directory is unavailable.");
            }
            entries = Directory.EnumerateFileSystemEntries(folder).Select(Path.GetFileName)
                .Where(name => !name.Equals("state_conflict_history", StringComparison.OrdinalIgnoreCase) &&
                    !name.StartsWith("state.json", StringComparison.OrdinalIgnoreCase) &&
                    !name.StartsWith("state.irony", StringComparison.OrdinalIgnoreCase))
                .Take(limit + 1).ToArray();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            issues.Add(new("UnreadablePatchDirectory", folder, "The patch contents could not be enumerated."));
            return null;
        }

        if (entries.Length > limit)
        {
            issues.Add(new("PatchInventoryLimit", folder, "The patch exceeds the top-level preview inventory limit."));
            return null;
        }
        return entries.Order(StringComparer.Ordinal).ToArray();
    }

    private PatchStatePreview InspectState(Artifact state, string folder, List<PreviewIssue> issues)
    {
        var empty = new PatchStatePreview(state, [], [], null, 0, 0, 0, 0, 0, false, 0, []);
        if (state.Status != ArtifactStatus.Present)
        {
            return empty;
        }

        try
        {
            using var document = files.ReadJson(state.Path, state.Path.EndsWith(".irony", StringComparison.OrdinalIgnoreCase));
            var root = document.RootElement;
            if (!(root.TryGetProperty("LoadOrder", out _) || root.TryGetProperty("Conflicts", out _) ||
                root.TryGetProperty("ConflictHistory", out _)))
            {
                throw new InvalidDataException("The state does not contain known Conflict Solver fields.");
            }
            var history = ReadArray(root, "ConflictHistory");
            var external = new List<Artifact>();
            foreach (var item in history)
            {
                var id = item.GetProperty("Id").GetString();
                var type = item.GetProperty("Type").GetString();
                if (string.IsNullOrWhiteSpace(id) || string.IsNullOrWhiteSpace(type))
                {
                    throw new InvalidDataException("A conflict history entry is missing its identity.");
                }

                var typeSegments = type.Split(['/', (char)92]);
                var path = files.Child(folder, ["state_conflict_history", .. typeSegments, id.GenerateValidFileName() + ".txt"]);
                var artifact = InspectArtifact(path);
                if (artifact.Status != ArtifactStatus.Missing || !item.TryGetProperty("Code", out var code) ||
                    code.ValueKind == JsonValueKind.Null)
                {
                    external.Add(artifact);
                }
            }

            return new(state, ReadStrings(root, "LoadOrder"), ReadStrings(root, "AllowedLanguages"),
                root.TryGetProperty("Mode", out var mode) && mode.ValueKind != JsonValueKind.Null ? mode.GetInt32() : null,
                ReadArray(root, "Conflicts").Length, ReadArray(root, "IgnoredConflicts").Length,
                ReadArray(root, "ResolvedConflicts").Length, ReadArray(root, "OverwrittenConflicts").Length,
                ReadArray(root, "CustomConflicts").Length,
                root.TryGetProperty("IgnoreConflictPaths", out var ignore) && !string.IsNullOrWhiteSpace(ignore.GetString()),
                history.Length, external.Distinct().ToArray());
        }
        catch (Exception ex) when (ex is IOException or InvalidDataException or UnauthorizedAccessException or JsonException or
            InvalidOperationException or KeyNotFoundException or FormatException)
        {
            issues.Add(new("InvalidPatchState", state.Path, "The Conflict Solver snapshot could not be inspected."));
            return empty with { File = state with { Status = ArtifactStatus.Unreadable } };
        }
    }

    private JsonElement[] ReadArray(JsonElement root, string key) =>
        root.TryGetProperty(key, out var value) && value.ValueKind != JsonValueKind.Null ? value.EnumerateArray().ToArray() : [];

    private string[] ReadStrings(JsonElement root, string key) => ReadArray(root, key).Select(item => item.GetString()).ToArray();

    private Artifact InspectArtifact(string path, bool directory = false) => new(path, files.Probe(path, directory));
}
