using System;
using System.IO;
using System.Linq;
using System.Text.Json;
using IronyModManager.Application;
using IronyModManager.Models.Common;
using IronyModManager.Storage.Common;
using IronyModManager.Shared.Configuration;

namespace IronyModManager.Headless.Migration;

internal sealed record Personalization(string Locale, string Appearance);

internal sealed class StagedProfileStore
{
    public string WriteAndValidate(string stagingPath, LegacyProfile profile, MappedPreferences mapped, Personalization choices = null, OwnershipPlan plan = null)
    {
        string expected;
        var installed = profile?.AppState?.InstalledModsSearchTerm;
        var members = profile?.AppState?.CollectionModsSearchTerm;
        var sort = (profile?.AppState?.InstalledModsSortColumn, profile?.AppState?.InstalledModsSortMode ?? 0);
        var selected = profile?.AppState?.CollectionModsSelectedMod;
        var jump = profile?.AppState?.CollectionJumpOnPositionChange ?? false;
        using (var host = new EngineHost(stagingPath, null, runPostStartup: false, receipt: plan?.Receipt))
        {
            var storage = host.Get<IStorageProvider>();
            var collections = (profile?.ModCollection ?? []).Select(collection => CreateCollection(host, collection)).ToArray();
            if (plan != null)
            {
                var ids = plan.Identities;
                for (var i = 0; i < collections.Length; i++)
                {
                    collections[i].CollectionId = ids[i].CollectionId;
                    collections[i].OwnershipId = ids[i].OwnershipId;
                    collections[i].OwnershipRoot = ids[i].OwnershipRoot;
                }
            }
            var aliases = (profile?.ModAliases ?? []).Select(alias =>
            {
                var model = host.Get<IModAlias>();
                model.Game = alias.Game;
                model.DescriptorFile = alias.DescriptorFile;
                model.NameOverride = alias.NameOverride;
                return model;
            }).ToArray();
            var games = (profile?.GameSettings ?? []).Select(game =>
            {
                var model = host.Get<IGameSettings>();
                model.Type = game.Type;
                model.UserDirectory = game.UserDirectory;
                model.CustomModDirectory = game.CustomModDirectory;
                model.ExecutableLocation = game.ExecutableLocation;
                model.LaunchArguments = game.LaunchArguments;
                model.CloseAppAfterGameLaunch = game.CloseAppAfterGameLaunch;
                model.RefreshDescriptors = game.RefreshDescriptors;
                return model;
            }).ToArray();

            var preferences = storage.GetPreferences();
            if (profile?.Preferences is { } source)
            {
                preferences.Game = source.Game;
                preferences.Locale = mapped.Locale;
                preferences.Appearance = mapped.Appearance;
                if (source.ConflictSolverLanguages != null)
                {
                    preferences.ConflictSolverLanguages = source.ConflictSolverLanguages.ToList();
                }
                preferences.ConflictSolverLanguagesSet = source.ConflictSolverLanguagesSet;
                preferences.MergedCollectionNameTemplate = source.MergedCollectionNameTemplate;
                preferences.MergeCollectionModNameTemplate = source.MergeCollectionModNameTemplate;
            }

            if (choices != null && !host.Get<ApplicationPreferences>().ConfigureOnboarding(preferences, choices.Locale, choices.Appearance))
                throw new InvalidDataException("The selected application preferences are unsupported.");

            if (jump || installed != null || members != null || sort != default || selected != null)
            {
                var state = storage.GetAppState();
                state.CollectionJumpOnPositionChange = jump;
                state.InstalledModsSearchTerm = installed;
                state.CollectionModsSearchTerm = members;
                (state.InstalledModsSortColumn, state.InstalledModsSortMode) = sort;
                state.CollectionModsSelectedMod = selected;
                if (!storage.SetAppState(state)) throw new InvalidDataException("Navigation preference rejected.");
            }
            if (profile?.WindowState is { } place)
            {
                var window = storage.GetWindowState();
                (window.Width, window.Height, window.LocationX, window.LocationY, window.IsMaximized) =
                    (place.Width, place.Height, place.LocationX, place.LocationY, place.IsMaximized);
                if (!storage.SetWindowState(window)) throw new InvalidDataException("Window state rejected.");
            }
            expected = SerializeProfile(collections, aliases, games, preferences);
            if (!storage.SetModCollections(collections) || !storage.SetModAliases(aliases) ||
                !storage.SetGameSettings(games) || !storage.SetPreferences(preferences))
            {
                throw new InvalidDataException("The v2 profile store rejected the converted data.");
            }
        }

        var open = new V2ProfileOpen { ReadOnly = true };
        using var validation = new EngineHost(stagingPath, null, runPostStartup: false, existing: open);
        var reopened = validation.Get<IStorageProvider>();
        var actual = SerializeProfile(reopened.GetModCollections().ToArray(), reopened.GetModAliases().ToArray(),
            reopened.GetGameSettings().ToArray(), reopened.GetPreferences());
        var presentation = reopened.GetAppState();
        if (presentation.InstalledModsSearchTerm != installed || presentation.CollectionModsSearchTerm != members ||
            (presentation.InstalledModsSortColumn, presentation.InstalledModsSortMode) != sort || presentation.CollectionModsSelectedMod != selected ||
            presentation.CollectionJumpOnPositionChange != jump || !string.Equals(expected, actual, StringComparison.Ordinal))
        {
            throw new InvalidDataException("The reopened v2 profile differs from the converted data.");
        }
        if (profile?.WindowState is { } wanted)
        {
            var window = reopened.GetWindowState();
            if (new LegacyWindowState(window.Width, window.Height, window.LocationX, window.LocationY, window.IsMaximized) != wanted)
                throw new InvalidDataException("The reopened v2 profile lost the window state.");
        }
        return open.Fingerprint;
    }

    private IModCollection CreateCollection(EngineHost host, LegacyCollection collection)
    {
        var model = host.Get<IModCollection>();
        model.Name = collection.Name;
        model.PatchDirectoryName = CollectionPatch.Legacy(collection.Name);
        model.Game = collection.Game;
        model.IsSelected = collection.IsSelected;
        model.PatchModEnabled = collection.PatchModEnabled;
        model.MergedFolderName = collection.MergedFolderName;
        if (collection.PersistedFields.Contains(nameof(model.Mods), StringComparer.OrdinalIgnoreCase))
            model.Mods = collection.Mods;
        if (collection.PersistedFields.Contains(nameof(model.ModNames), StringComparer.OrdinalIgnoreCase))
            model.ModNames = collection.ModNames;
        if (collection.PersistedFields.Contains(nameof(model.ModPaths), StringComparer.OrdinalIgnoreCase))
            model.ModPaths = collection.ModPaths;
        if (collection.PersistedFields.Contains(nameof(model.ModIds), StringComparer.OrdinalIgnoreCase))
        {
            model.ModIds = collection.ModIds?.Select(id =>
            {
                if (id == null)
                    return null;
                var source = host.Get<IModCollectionSourceInfo>();
                source.SteamId = id.SteamId;
                source.ParadoxId = id.ParadoxId;
                return source;
            }).ToArray();
        }
        return model;
    }

    private string SerializeProfile(IModCollection[] collections, IModAlias[] aliases, IGameSettings[] games, IPreferences preferences)
    {
        // Serialize the contracts, so proxy-specific members never enter the equality check.
        return JsonSerializer.Serialize(new { collections, aliases, games, preferences });
    }
}
