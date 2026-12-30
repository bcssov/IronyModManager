// ***********************************************************************
// Assembly         : IronyModManager.Services
// Author           : Mario
// Created          : 02-24-2020
//
// Last Modified By : Mario
// Last Modified On : 05-18-2026
// ***********************************************************************
// <copyright file="ModService.cs" company="Mario">
//     Mario
// </copyright>
// <summary></summary>
// ***********************************************************************

using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using AutoMapper;
using IronyModManager.IO.Common;
using IronyModManager.IO.Common.Mods;
using IronyModManager.IO.Common.FileSystem;
using IronyModManager.IO.Common.Readers;
using IronyModManager.Models.Common;
using IronyModManager.Parser.Common.Mod;
using IronyModManager.Parser.Common.Mod.Search;
using IronyModManager.Services.Common;
using IronyModManager.Services.Registrations;
using IronyModManager.Shared;
using IronyModManager.Shared.Cache;
using IronyModManager.Storage.Common;
using Nito.AsyncEx;

namespace IronyModManager.Services
{
    /// <summary>
    /// Class ModService.
    /// Implements the <see cref="IronyModManager.Services.ModBaseService" />
    /// Implements the <see cref="IronyModManager.Services.Common.IModService" />
    /// </summary>
    /// <seealso cref="IronyModManager.Services.ModBaseService" />
    /// <seealso cref="IronyModManager.Services.Common.IModService" />
    /// <remarks>Initializes a new instance of the <see cref="ModService" /> class.</remarks>
    public partial class ModService(
        ILanguagesService languageService,
        IParser searchParser,
        ILogger logger,
        ICache cache,
        IEnumerable<IDefinitionInfoProvider> definitionInfoProviders,
        IReader reader,
        IModParser modParser,
        IModWriter modWriter,
        IGameService gameService,
        IStorageProvider storageProvider,
        IMapper mapper,
        IFileSystemStateProbe fileSystemStateProbe,
        IGameStateSafetyService gameStateSafetyService,
        Func<IMod> modFactory,
        Func<IModAlias> modAliasFactory,
        InspectionModFactory inspectionMod) : ModBaseService(cache, definitionInfoProviders, reader, modWriter, modParser, gameService, storageProvider, mapper), IModService
    {
        #region Fields

        /// <summary>
        /// The mod read lock
        /// </summary>
        private static readonly AsyncLock modReadLock = new();

        /// <summary>
        /// The language service
        /// </summary>
        private readonly ILanguagesService languageService = languageService;

        /// <summary>
        /// The logger
        /// </summary>
        private readonly ILogger logger = logger;

        /// <summary>
        /// The filesystem state probe.
        /// </summary>
        private readonly IFileSystemStateProbe fileSystemStateProbe = fileSystemStateProbe;

        /// <summary>
        /// The per-game filesystem safety state.
        /// </summary>
        private readonly IGameStateSafetyService gameStateSafetyService = gameStateSafetyService;

        /// <summary>
        /// Creates runtime mod representations.
        /// </summary>
        private readonly Func<IMod> modFactory = modFactory;

        /// <summary>
        /// Creates persisted alias preferences.
        /// </summary>
        private readonly Func<IModAlias> modAliasFactory = modAliasFactory;

        /// <summary>
        /// The search parser
        /// </summary>
        private readonly IParser searchParser = searchParser;

        #endregion Fields

        #region Methods

        /// <summary>
        /// Builds the mod URL.
        /// </summary>
        /// <param name="mod">The mod.</param>
        /// <returns>System.String.</returns>
        public virtual string BuildModUrl(IMod mod)
        {
            if (!mod.RemoteId.HasValue)
            {
                return string.Empty;
            }

            return mod.Source == ModSource.Paradox
                ? string.Format(Constants.Paradox_Url, mod.RemoteId)
                : string.Format(Constants.Steam_Url, mod.RemoteId);
        }

        /// <summary>
        /// Builds the steam URL.
        /// </summary>
        /// <param name="mod">The mod.</param>
        /// <returns>System.String.</returns>
        public virtual string BuildSteamUrl(IMod mod)
        {
            if (mod.RemoteId.HasValue && mod.Source != ModSource.Paradox)
            {
                return string.Format(Constants.Steam_protocol_uri, BuildModUrl(mod));
            }

            return string.Empty;
        }

        /// <inheritdoc />
        public virtual bool SetModAlias(IMod mod, string nameOverride)
        {
            if (mod == null || string.IsNullOrWhiteSpace(mod.Game) || string.IsNullOrWhiteSpace(mod.DescriptorFile))
            {
                return false;
            }

            var aliases = StorageProvider.GetModAliases()?.ToList() ?? [];
            var existing = aliases.FirstOrDefault(p => p.Game.Equals(mod.Game, StringComparison.OrdinalIgnoreCase) &&
                                                       p.DescriptorFile.Equals(mod.DescriptorFile, StringComparison.OrdinalIgnoreCase));
            var value = string.IsNullOrWhiteSpace(nameOverride) ? null : nameOverride.Trim();
            if (existing != null)
            {
                if (value == null)
                {
                    aliases.Remove(existing);
                }
                else
                {
                    existing.NameOverride = value;
                }
            }
            else if (value != null)
            {
                var alias = modAliasFactory();
                alias.Game = mod.Game;
                alias.DescriptorFile = mod.DescriptorFile;
                alias.NameOverride = value;
                aliases.Add(alias);
            }

            StorageProvider.SetModAliases(aliases);
            mod.NameOverride = value;
            return true;
        }

        /// <summary>
        /// Customs the mod directory empty asynchronous.
        /// </summary>
        /// <param name="gameType">Type of the game.</param>
        /// <returns>The collection apply result.</returns>
        public virtual async Task<bool> CustomModDirectoryEmptyAsync(string gameType)
        {
            var game = GameService.Get().FirstOrDefault(p => p.Type.Equals(gameType));
            if (game == null)
            {
                return true;
            }

            if (string.IsNullOrWhiteSpace(game.CustomModDirectory))
            {
                return true;
            }

            var path = GetModDirectoryRootPath(game);
            var result = await ModWriter.ModDirectoryExistsAsync(new ModWriterParameters { RootDirectory = path });
            return !result;
        }

        /// <summary>
        /// delete descriptors as an asynchronous operation.
        /// </summary>
        /// <param name="mods">The mods.</param>
        /// <returns>Task&lt;System.Boolean&gt;.</returns>
        public virtual Task<bool> DeleteDescriptorsAsync(IEnumerable<IMod> mods)
        {
            if (mods?.Any(p => p.IsVirtual) == true)
            {
                return Task.FromResult(false);
            }

            return DeleteDescriptorsInternalAsync(mods);
        }

        /// <summary>
        /// Evals the achievement compatibility.
        /// </summary>
        /// <param name="mods">The mods.</param>
        /// <returns><c>true</c> if achievement compatible, <c>false</c> otherwise.</returns>
        public virtual bool EvalAchievementCompatibility(IEnumerable<IMod> mods)
        {
            if (mods?.Count() > 0)
            {
                var filtered = mods.Where(p => !p.IsVirtual && p.IsValid && p.AchievementStatus == AchievementStatus.NotEvaluated);
                if (filtered.Any())
                {
                    var game = GameService.GetSelected();
                    if (game == null)
                    {
                        return false;
                    }

                    foreach (var item in filtered)
                    {
                        item.AchievementStatus = EvaluateFiles(game, item.Files);
                    }

                    return true;
                }
            }

            return false;
        }

        /// <summary>
        /// Exports the mods asynchronous.
        /// </summary>
        /// <param name="enabledMods">The mods.</param>
        /// <param name="regularMods">The regular mods.</param>
        /// <param name="modCollection">The mod collection.</param>
        /// <returns>Task&lt;System.Boolean&gt;.</returns>
        public virtual async Task<ModApplyResult> ExportModsAsync(IReadOnlyCollection<IMod> enabledMods, IReadOnlyCollection<IMod> regularMods, IModCollection modCollection)
        {
            var game = GameService.GetSelected();
            var skippedVirtualMods = enabledMods?.Count(p => p.IsVirtual) ?? 0;
            return await gameStateSafetyService.ExecuteMutationAsync(game,
                async () => new ModApplyResult
                {
                    Succeeded = await ExportModsInternalAsync(game, enabledMods, regularMods, modCollection),
                    SkippedVirtualMods = skippedVirtualMods
                }, new ModApplyResult(), "Apply collection load order");
        }

        private async Task<bool> ExportModsInternalAsync(IGame game, IReadOnlyCollection<IMod> enabledMods, IReadOnlyCollection<IMod> regularMods, IModCollection modCollection)
        {
            if (game == null || enabledMods == null || regularMods == null || modCollection == null)
            {
                return false;
            }

            using var compatibility = ProtectPatchLocations(game, false, true, GetPatchModDirectory(game, modCollection));
            enabledMods = [.. enabledMods.Where(p => !p.IsVirtual)];
            regularMods = [.. regularMods.Where(p => !p.IsVirtual)];

            var allMods = GetInstalledModsInternal(game, false);
            var mod = GeneratePatchModDescriptor(allMods, game, CollectionPatch.Leaf(modCollection));
            var applyModParams = new ModWriterParameters
            {
                OtherMods = [.. regularMods.Where(p => !enabledMods.Any(m => m.DescriptorFile.Equals(p.DescriptorFile)))],
                EnabledMods = enabledMods,
                RootDirectory = game.UserDirectory,
                DescriptorType = MapDescriptorType(game.ModDescriptorType)
            };
            if (await ModWriter.ModDirectoryExistsAsync(new ModWriterParameters { RootDirectory = mod.FullPath }))
            {
                if (modCollection.PatchModEnabled && enabledMods.Count != 0)
                {
                    if (await ModWriter.WriteDescriptorAsync(new ModWriterParameters
                        {
                            Mod = mod,
                            RootDirectory = game.UserDirectory,
                            Path = mod.DescriptorFile,
                            LockDescriptor = CheckIfModShouldBeLocked(game, mod),
                            DescriptorType = MapDescriptorType(game.ModDescriptorType)
                        }, IsPatchModInternal(mod)))
                    {
                        applyModParams.TopPriorityMods = [mod];
                        Cache.Invalidate(new CacheInvalidateParameters { Region = ModsCacheRegion, Prefix = game.Type, Keys = [GetModsCacheKey(true), GetModsCacheKey(false)] });
                    }
                }
            }
            else
            {
                // Remove left over descriptor
                if (allMods.Any(p => p.Name.Equals(mod.Name)))
                {
                    await DeleteDescriptorsInternalAsync([mod]);
                }
            }

            return await ModWriter.ApplyModsAsync(applyModParams);
        }

        /// <summary>
        /// Filters the mods.
        /// </summary>
        /// <param name="collection">The collection.</param>
        /// <param name="text">The text.</param>
        /// <returns>IEnumerable&lt;IMod&gt;.</returns>
        public virtual IEnumerable<IMod> FilterMods(IEnumerable<IMod> collection, string text)
        {
            if (collection == null)
            {
                return null;
            }

            var parameters = CleanSearchResult(searchParser.Parse(languageService.GetSelected().Abrv, text));
            return Filter(collection, parameters, mod => mod.AchievementStatus);
        }

        // Inspect only the requested game. Do not retain complete file lists in the discovery cache.
        public virtual AchievementStatus InspectAchievements(IGame game, IMod mod)
        {
            if (mod.IsVirtual || !mod.IsValid || game.ChecksumFolders == null)
                return AchievementStatus.NotEvaluated;

            try
            {
                return EvaluateFiles(game, Reader.GetFiles(mod.FullPath) ?? []);
            }
            catch (Exception ex)
            {
                logger.Error(ex);
                return AchievementStatus.AttemptedEvaluation;
            }
        }

        private AchievementStatus EvaluateFiles(IGame game, IEnumerable<string> files)
        {
            var any = false;
            foreach (var file in files)
            {
                any = true;
                if (game.ChecksumFolders.Any(folder => file.StartsWith(folder, StringComparison.OrdinalIgnoreCase)))
                    return AchievementStatus.NotCompatible;
            }
            return any ? AchievementStatus.Compatible : AchievementStatus.AttemptedEvaluation;
        }

        public virtual IEnumerable<IMod> FilterInstalledMods(IEnumerable<IMod> collection, string text, Func<IMod, AchievementStatus> achievement)
        {
            var parameters = CleanSearchResult(searchParser.Parse(languageService.GetSelected().Abrv, text));
            // No collection membership has been supplied by this workflow.
            return parameters.IsSelected.Result.HasValue ? null : Filter(collection, parameters, achievement);
        }

        public virtual IEnumerable<IMod> FilterActiveMods(IEnumerable<IMod> collection, string text, Func<IMod, AchievementStatus> achievement, Func<IMod, bool> selected) =>
            Filter(collection, CleanSearchResult(searchParser.Parse(languageService.GetSelected().Abrv, text)), achievement, selected: selected);

        public virtual IEnumerable<IMod> FilterMembers(IEnumerable<IMod> members, string text, Func<IMod, AchievementStatus> achievement) =>
            Filter(members, CleanSearchResult(searchParser.Parse(languageService.GetSelected().Abrv, text)), achievement, membersOnly: true);

        private IEnumerable<IMod> Filter(IEnumerable<IMod> collection, ParsedSearchResult parameters, Func<IMod, AchievementStatus> achievement, bool membersOnly = false, Func<IMod, bool> selected = null)
        {
            static bool matches(string value, IReadOnlyList<string> pos, IReadOnlyList<string> neg)
            {
                var posOk = pos.Count == 0
                            || (value != null && pos.Any(t => value.Contains(t, StringComparison.OrdinalIgnoreCase)));
                var negOk = neg.Count == 0
                            || value == null
                            || neg.All(t => !value.Contains(t, StringComparison.OrdinalIgnoreCase));
                return posOk && negOk;
            }

            var hasName = parameters.Name.Any();
            var namePos = parameters.Name.Where(t => !t.Negate).Select(t => t.Text).ToList();
            var nameNeg = parameters.Name.Where(t => t.Negate).Select(t => t.Text).ToList();

            var hasId = parameters.RemoteIds.Any();
            var idPos = parameters.RemoteIds.Where(t => !t.Negate).Select(t => t.Text).ToList();
            var idNeg = parameters.RemoteIds.Where(t => t.Negate).Select(t => t.Text).ToList();
            var hasAnyFilter = hasName || hasId;

            var sourceNegateCol = parameters.Source.Any() ? parameters.Source.Where(p => p.Negate).ToList() : [];
            var versionNegateCol = parameters.Version.Any() ? parameters.Version.Where(p => p.Negate).ToList() : [];
            var result = (hasAnyFilter
                    ? collection.Where(p =>
                    {
                        var nameMatch = hasName && MatchesName(p, namePos, nameNeg);
                        var idStr = p.RemoteId?.ToString();
                        var idMatch = hasId && matches(idStr, idPos, idNeg);
                        return nameMatch || idMatch;
                    })
                    : collection)
                .ConditionalFilter(parameters.AchievementCompatible.Result.HasValue, q => q.Where(p =>
                {
                    var observed = achievement(p);
                    if (observed is not (AchievementStatus.Compatible or AchievementStatus.NotCompatible)) return false;
                    var result = observed == (parameters.AchievementCompatible.Result.GetValueOrDefault() ? AchievementStatus.Compatible : AchievementStatus.NotCompatible);
                    return !parameters.AchievementCompatible.Negate ? result : !result;
                }))
                .ConditionalFilter(parameters.IsSelected.Result.HasValue, q =>
                {
                    return parameters.IsSelected.Negate
                        ? q.Where(p => (membersOnly || (selected?.Invoke(p) ?? p.IsSelected)) != parameters.IsSelected.Result.GetValueOrDefault())
                        : q.Where(p => (membersOnly || (selected?.Invoke(p) ?? p.IsSelected)) == parameters.IsSelected.Result.GetValueOrDefault());
                })
                .ConditionalFilter(parameters.Source.Any(), q => q.Where(p => parameters.Source.Any(s => !s.Negate ? p.Source == SourceTypeToModSource(s.Result) : sourceNegateCol.All(a => p.Source != SourceTypeToModSource(a.Result)))))
                .ConditionalFilter(parameters.Version.Any(), q => q.Where(p => parameters.Version.Any(s => !s.Negate ? IsValidVersion(p.VersionData, s.Version) : !versionNegateCol.Any(a => IsValidVersion(p.VersionData, a.Version)))));
            return [.. result];
        }

        /// <summary>
        /// Finds the mod.
        /// </summary>
        /// <param name="collection">The collection.</param>
        /// <param name="text">The text.</param>
        /// <param name="reverse">if set to <c>true</c> [reverse].</param>
        /// <param name="skipIndex">Index of the skip.</param>
        /// <returns>IMod.</returns>
        public virtual IMod FindMod(IEnumerable<IMod> collection, string text, bool reverse, int? skipIndex = null)
        {
            if (collection == null)
            {
                return null;
            }

            static bool matches(string value, IReadOnlyList<string> pos, IReadOnlyList<string> neg)
            {
                var posOk = pos.Count == 0
                            || (value != null && pos.Any(t => value.Contains(t, StringComparison.OrdinalIgnoreCase)));
                var negOk = neg.Count == 0
                            || value == null
                            || neg.All(t => !value.Contains(t, StringComparison.OrdinalIgnoreCase));
                return posOk && negOk;
            }

            var parameters = CleanSearchResult(searchParser.Parse(languageService.GetSelected().Abrv, text));

            var hasName = parameters.Name.Any();
            var namePos = parameters.Name.Where(t => !t.Negate).Select(t => t.Text).ToList();
            var nameNeg = parameters.Name.Where(t => t.Negate).Select(t => t.Text).ToList();

            var hasId = parameters.RemoteIds.Any();
            var idPos = parameters.RemoteIds.Where(t => !t.Negate).Select(t => t.Text).ToList();
            var idNeg = parameters.RemoteIds.Where(t => t.Negate).Select(t => t.Text).ToList();
            var hasAnyFilter = hasName || hasId;

            var sourceNegateCol = parameters.Source.Any() ? parameters.Source.Where(p => p.Negate).ToList() : [];
            var versionNegateCol = parameters.Version.Any() ? parameters.Version.Where(p => p.Negate).ToList() : [];

            var result = !reverse ? collection.Skip(skipIndex.GetValueOrDefault()) : [.. collection.Reverse().Skip(skipIndex.GetValueOrDefault())];
            result = (hasAnyFilter
                    ? result.Where(p =>
                    {
                        var nameMatch = hasName && MatchesName(p, namePos, nameNeg);
                        var idStr = p.RemoteId?.ToString();
                        var idMatch = hasId && matches(idStr, idPos, idNeg);
                        return nameMatch || idMatch;
                    })
                    : result)
                .ConditionalFilter(parameters.AchievementCompatible.Result.HasValue, q => q.Where(p =>
                {
                    var result = p.AchievementStatus == (parameters.AchievementCompatible.Result.GetValueOrDefault() ? AchievementStatus.Compatible : AchievementStatus.NotCompatible);
                    return !parameters.AchievementCompatible.Negate ? result : !result;
                }))
                .ConditionalFilter(parameters.IsSelected.Result.HasValue, q =>
                {
                    return parameters.IsSelected.Negate
                        ? q.Where(p => p.IsSelected != parameters.IsSelected.Result.GetValueOrDefault())
                        : q.Where(p => p.IsSelected == parameters.IsSelected.Result.GetValueOrDefault());
                })
                .ConditionalFilter(parameters.Source.Any(), q => q.Where(p => parameters.Source.Any(s => !s.Negate ? p.Source == SourceTypeToModSource(s.Result) : sourceNegateCol.All(a => p.Source != SourceTypeToModSource(a.Result)))))
                .ConditionalFilter(parameters.Version.Any(), q => q.Where(p => parameters.Version.Any(s => !s.Negate ? IsValidVersion(p.VersionData, s.Version) : !versionNegateCol.Any(a => IsValidVersion(p.VersionData, a.Version)))));
            return result.FirstOrDefault();
        }

        /// <summary>
        /// Get available mods as an asynchronous operation.
        /// </summary>
        /// <param name="game">The game.</param>
        /// <returns>A Task&lt;IEnumerable`1&gt; representing the asynchronous operation.</returns>
        public virtual async Task<IEnumerable<IMod>> GetAvailableModsAsync(IGame game)
        {
            using var mutex = await modReadLock.LockAsync();
            var cacheParameters = new CacheGetParameters { Region = ModsCacheRegion, Prefix = game.Type, Key = GetModsCacheKey(true) };
            var previousMods = Cache.Get<IEnumerable<IMod>>(cacheParameters);
            if (gameStateSafetyService.IsLocked(game))
            {
                return previousMods ?? [];
            }

            IEnumerable<IMod> result;
            try
            {
                result = GetInstalledModsInternal(game, true);
            }
            catch (Exception exception) when (fileSystemStateProbe.IsFileSystemAccessFailure(exception))
            {
                gameStateSafetyService.Lock(game, GameStateLockReason.DiscoveryUnavailable, "Read available mods", exception);
                result = previousMods ?? [];
            }

            // ReSharper disable once DisposeOnUsingVariable
            mutex.Dispose();
            return result;
        }

        /// <summary>
        /// Gets the image stream asynchronous.
        /// </summary>
        /// <param name="modName">Name of the mod.</param>
        /// <param name="path">The path.</param>
        /// <param name="isFromGame">if set to <c>true</c> [is from game].</param>
        /// <returns>Task&lt;MemoryStream&gt;.</returns>
        public virtual Task<MemoryStream> GetImageStreamAsync(string modName, string path, bool isFromGame = false)
        {
            var game = GameService.GetSelected();
            if (game == null || string.IsNullOrWhiteSpace(modName))
            {
                return Task.FromResult((MemoryStream)null);
            }

            var mods = GetInstalledModsInternal(game, false);
            return GetImageStreamAsync(mods.FirstOrDefault(p => p.Name.Equals(modName)), path, isFromGame);
        }

        /// <summary>
        /// Gets the image stream asynchronous.
        /// </summary>
        /// <param name="mod">The mod.</param>
        /// <param name="path">The path.</param>
        /// <param name="isFromGame">if set to <c>true</c> [is from game].</param>
        /// <returns>Task&lt;MemoryStream&gt;.</returns>
        public virtual async Task<MemoryStream> GetImageStreamAsync(IMod mod, string path, bool isFromGame = false)
        {
            if (mod?.IsVirtual == true)
            {
                return null;
            }

            var game = GameService.GetSelected();
            if (!isFromGame)
            {
                if (mod != null && !string.IsNullOrWhiteSpace(path))
                {
                    return await Reader.GetImageStreamAsync(mod.FullPath, path);
                }
            }
            else
            {
                return await Reader.GetImageStreamAsync(Path.GetDirectoryName(game.ExecutableLocation), path);
            }

            return null;
        }

        /// <summary>
        /// Gets the installed mods asynchronous.
        /// </summary>
        /// <param name="game">The game.</param>
        /// <returns>Task&lt;IEnumerable&lt;IMod&gt;&gt;.</returns>
        public virtual async Task<IEnumerable<IMod>> GetInstalledModsAsync(IGame game)
        {
            return (await RefreshInstalledModsAsync(game)).Mods;
        }

        /// <inheritdoc />
        public virtual async Task<InstalledModsResult> RefreshInstalledModsAsync(IGame game)
        {
            return await RefreshInstalledModsInternalAsync(game);
        }

        /// <inheritdoc />
        public virtual void InvalidateInstalledMods(IGame game)
        {
            Cache.Invalidate(new CacheInvalidateParameters { Region = ModsCacheRegion, Prefix = game.Type, Keys = [GetModsCacheKey(true), GetModsCacheKey(false)] });
        }

        public virtual Task<InstalledModsResult> RecheckSourcesAsync(IGame game) =>
            RefreshInstalledModsInternalAsync(game, allowDescriptorInitialization: false, inspectLocked: true);

        public virtual Task<InstalledModsResult> RefreshInstalledModsReadOnlyAsync(IGame game)
        {
            return RefreshInstalledModsInternalAsync(game, allowDescriptorInitialization: false);
        }

        /// <inheritdoc />
        public virtual async Task<InstalledModsResult> RevalidateInstalledModsAsync(IGame game, GameStateLockInfo revalidationLock)
        {
            return await RefreshInstalledModsInternalAsync(game, revalidationLock);
        }

        public virtual async Task<InstalledModsResult> InspectCatalogAsync(IGame game, string profile, bool preview,
            System.Threading.CancellationToken token, GameStateLockInfo revalidationLock = null)
        {
            var catalog = new DescriptorCatalog(StorageProvider, game, profile, modFactory, token);
            var cached = catalog.Load();
            // A recovery inspection may observe a locked workspace without changing the lock.
            InstalledModsResult result;
            try
            {
                result = await RefreshInstalledModsInternalAsync(game, revalidationLock, allowDescriptorInitialization: false, inspectLocked: preview, catalog: catalog);
            }
            catch (AggregateException) when (token.IsCancellationRequested)
            {
                throw new OperationCanceledException(token);
            }
            if (!result.IsAuthoritative && cached) return new InstalledModsResult { FromCache = true, Mods = catalog.Preview() };
            return result;
        }

        private async Task<InstalledModsResult> RefreshInstalledModsInternalAsync(IGame game, GameStateLockInfo revalidationLock = null,
            bool allowDescriptorInitialization = true, bool inspectLocked = false, DescriptorCatalog catalog = null)
        {
            using var mutex = await modReadLock.LockAsync();
            ArgumentNullException.ThrowIfNull(game);

            var regularCacheKey = GetModsCacheKey(true);
            var allCacheKey = GetModsCacheKey(false);
            var previousRegularMods = Cache.Get<IEnumerable<IMod>>(new CacheGetParameters { Region = ModsCacheRegion, Prefix = game.Type, Key = regularCacheKey });
            var previousAllMods = Cache.Get<IEnumerable<IMod>>(new CacheGetParameters { Region = ModsCacheRegion, Prefix = game.Type, Key = allCacheKey });

            var isRevalidation = revalidationLock != null;
            // A guarded read may observe recovered files but can never publish an unlock.
            var observedLock = inspectLocked ? gameStateSafetyService.GetLock(game) : null;
            if (isRevalidation
                    ? !gameStateSafetyService.IsCurrentRevalidation(game, revalidationLock)
                    : !inspectLocked && gameStateSafetyService.IsLocked(game))
            {
                return new InstalledModsResult { IsAuthoritative = false, FromCache = previousRegularMods != null, Mods = previousRegularMods ?? [] };
            }

            if (!ValidateDiscoverySources(game, revalidationLock, allowDescriptorInitialization))
            {
                return new InstalledModsResult { IsAuthoritative = false, FromCache = previousRegularMods != null, Mods = previousRegularMods ?? [] };
            }

            try
            {
                Cache.Invalidate(new CacheInvalidateParameters { Region = ModsCacheRegion, Prefix = game.Type, Keys = [regularCacheKey, allCacheKey] });
                string[] Bindings() => !game.HasDescriptorFiles ? new ModSources(Reader, game, default).Identities() :
                    DiscoveryDirectories(game).Select(path => Reader.ProbeModSource(path) is { Kind: SourceKind.Directory } dir
                        ? dir.Identity : throw new IOException("Unavailable descriptor root.")).ToArray();
                string[] identities;
                List<IMod> result;
                for (int attempt = 0; ; attempt++)
                {
                    try
                    {
                        identities = catalog == null ? null : Bindings();
                        if (catalog != null && game.HasDescriptorFiles) RequireReadableMods(game);
                        result = (catalog == null ? GetInstalledModsInternal(game, true) :
                            ReadInstalledModsInternal(game, true, false, catalog)).ToList();
                        if (catalog != null && !identities.SequenceEqual(Bindings())) throw new IOException("Discovery root changed.");
                        break;
                    }
                    catch (Exception ex) when (catalog != null && attempt == 0 && fileSystemStateProbe.IsFileSystemAccessFailure(ex))
                    {
                        catalog.Restart();
                    }
                }
                if (catalog != null && !ValidateDiscoverySources(game, revalidationLock, false))
                    return new InstalledModsResult { IsAuthoritative = false, Mods = [] };
                var stillAuthoritative = isRevalidation
                    ? gameStateSafetyService.IsCurrentRevalidation(game, revalidationLock)
                    : inspectLocked ? ReferenceEquals(observedLock, gameStateSafetyService.GetLock(game)) : !gameStateSafetyService.IsLocked(game);
                if (!stillAuthoritative)
                {
                    RestoreInstalledModsCache(game, regularCacheKey, allCacheKey, previousRegularMods, previousAllMods);
                    return new InstalledModsResult { IsAuthoritative = false, FromCache = previousRegularMods != null, Mods = previousRegularMods ?? [] };
                }

                catalog?.Publish();
                return new InstalledModsResult
                {
                    IsAuthoritative = true, Mods = result,
                    DuplicateNames = new RegisteredNames().Find(result),
                    Census = catalog == null ? null : new SourceCensus(Reader, StorageProvider, catalog, game,
                        identities, game.HasDescriptorFiles ? DiscoveryDirectories(game).ToArray() :
                            new ModSources(Reader, game, default).Roots().Select(r => r.Path).ToArray())
                };
            }
            catch (Exception exception) when (fileSystemStateProbe.IsFileSystemAccessFailure(exception))
            {
                RestoreInstalledModsCache(game, regularCacheKey, allCacheKey, previousRegularMods, previousAllMods);
                if (isRevalidation)
                {
                    gameStateSafetyService.LockRevalidationFailure(game, revalidationLock,
                        GameStateLockReason.DiscoveryUnavailable, "Installed mod discovery", exception);
                }
                else
                {
                    gameStateSafetyService.Lock(game, GameStateLockReason.DiscoveryUnavailable,
                        "Installed mod discovery", exception);
                }

                return new InstalledModsResult { IsAuthoritative = false, FromCache = previousRegularMods != null, Mods = previousRegularMods ?? [] };
            }
        }

        // v1 lists every mod folder of a source during discovery, registered or not. One that cannot be read locks the game.
        private void RequireReadableMods(IGame game)
        {
            foreach (var folder in DiscoveryDirectories(game).Distinct(StringComparer.Ordinal).SelectMany(Directory.EnumerateDirectories))
            {
                if (PatchCompatibility.IsReserved(Path.GetFileName(folder))) continue;
                try
                {
                    _ = Directory.EnumerateFileSystemEntries(folder).Any();
                }
                catch (Exception ex)
                {
                    ex.Data[nameof(GameStateLockInfo.Folder)] = folder;
                    throw;
                }
            }
        }

        private void RestoreInstalledModsCache(IGame game, string regularCacheKey, string allCacheKey,
            IEnumerable<IMod> previousRegularMods, IEnumerable<IMod> previousAllMods)
        {
            Cache.Invalidate(new CacheInvalidateParameters
                { Region = ModsCacheRegion, Prefix = game.Type, Keys = [regularCacheKey, allCacheKey] });
            if (previousRegularMods != null)
            {
                Cache.Set(new CacheAddParameters<IEnumerable<IMod>>
                    { Region = ModsCacheRegion, Prefix = game.Type, Key = regularCacheKey, Value = previousRegularMods });
            }

            if (previousAllMods != null)
            {
                Cache.Set(new CacheAddParameters<IEnumerable<IMod>>
                    { Region = ModsCacheRegion, Prefix = game.Type, Key = allCacheKey, Value = previousAllMods });
            }
        }

        /// <inheritdoc />
        public virtual IReadOnlyCollection<IMod> ResolveCollectionMods(IEnumerable<IMod> installedMods, IModCollection collection, IEnumerable<IMod> previousMods = null) =>
            ResolveMembers(installedMods, collection, previousMods, null, default);

        public virtual IReadOnlyList<CollectionMember> InspectMembers(IEnumerable<IMod> installed, IModCollection collection, System.Threading.CancellationToken token)
        {
            var ambiguous = new HashSet<int>();
            return ResolveMembers(installed, collection, null, ambiguous, token)
                .Select((mod, position) => new CollectionMember(mod, ambiguous.Contains(position))).ToArray();
        }

        // Legacy reconciliation selects the first match. Inspection must leave discovery untouched.
        private IReadOnlyCollection<IMod> ResolveMembers(IEnumerable<IMod> installedMods, IModCollection collection,
            IEnumerable<IMod> previousMods, HashSet<int> ambiguous, System.Threading.CancellationToken token)
        {
            if (collection == null)
            {
                return [];
            }

            var installed = installedMods?.Where(p => !p.IsVirtual).ToList() ?? [];
            var previous = previousMods?.ToList() ?? [];
            var previousDescriptors = previous.Where(p => !string.IsNullOrWhiteSpace(p.DescriptorFile))
                .ToLookup(p => p.DescriptorFile, StringComparer.OrdinalIgnoreCase);
            var previousPaths = previous.Where(p => !string.IsNullOrWhiteSpace(p.FullPath))
                .ToLookup(p => p.FullPath, StringComparer.OrdinalIgnoreCase);
            var lookup = new ModLookup(installed);
            var result = new List<IMod>();
            ILookup<string, IModAlias> aliases = null;
            var descriptors = collection.Mods?.ToList() ?? [];
            var paths = collection.ModPaths?.ToList() ?? [];
            var names = collection.ModNames?.ToList() ?? [];
            var ids = collection.ModIds?.ToList() ?? [];

            var displaced = lookup.Displaced(descriptors, paths);

            for (var index = 0; index < descriptors.Count; index++)
            {
                token.ThrowIfCancellationRequested();
                var descriptor = descriptors[index] ?? string.Empty;
                var path = paths.Count == descriptors.Count ? paths[index] ?? string.Empty : string.Empty;
                var candidates = lookup.Find(descriptor, path);
                var mod = candidates.FirstOrDefault();
                if (displaced.Contains(index)) mod = null;
                if (ambiguous != null && mod != null &&
                    (candidates.Skip(1).Any() || string.IsNullOrWhiteSpace(mod.DescriptorFile) || lookup.Descriptors[mod.DescriptorFile].Skip(1).Any()))
                {
                    ambiguous.Add(index);
                    mod = null;
                }

                if (mod != null)
                {
                    if (ambiguous == null) mod.IsSelected = true;
                    result.Add(mod);
                    continue;
                }

                var oldMod = previousDescriptors[descriptor].FirstOrDefault();
                oldMod ??= previousPaths[path].FirstOrDefault();

                var sourceInfo = ids.Count == descriptors.Count ? ids[index] : null;
                var virtualMod = ambiguous == null ? modFactory() : inspectionMod();
                virtualMod.AchievementStatus = AchievementStatus.AttemptedEvaluation;
                virtualMod.Dependencies = oldMod?.Dependencies ?? [];
                virtualMod.DescriptorFile = descriptor;
                virtualMod.FileName = oldMod?.FileName ?? string.Empty;
                virtualMod.Files = [];
                virtualMod.FullPath = !string.IsNullOrWhiteSpace(path) ? path : oldMod?.FullPath ?? string.Empty;
                virtualMod.Game = collection.Game;
                virtualMod.IsLocked = true;
                virtualMod.IsSelected = true;
                virtualMod.IsValid = false;
                virtualMod.IsVirtual = true;
                virtualMod.JsonId = oldMod?.JsonId ?? string.Empty;
                virtualMod.Name = names.Count == descriptors.Count ? names[index] ?? string.Empty : oldMod?.Name ?? descriptor;
                virtualMod.Order = index + 1;
                virtualMod.RemoteId = sourceInfo?.SteamId ?? sourceInfo?.ParadoxId ?? oldMod?.RemoteId;
                virtualMod.Source = sourceInfo?.SteamId != null ? ModSource.Steam : sourceInfo?.ParadoxId != null ? ModSource.Paradox : oldMod?.Source ?? ModSource.Local;
                virtualMod.Version = oldMod?.Version ?? string.Empty;
                if (ambiguous == null) ApplyDisplayNameOverride(virtualMod);
                else if (!string.IsNullOrWhiteSpace(descriptor))
                {
                    aliases ??= (StorageProvider.GetModAliases() ?? []).Where(a => a.Game.Equals(collection.Game, StringComparison.OrdinalIgnoreCase))
                        .ToLookup(a => a.DescriptorFile, StringComparer.OrdinalIgnoreCase);
                    virtualMod.NameOverride = aliases[descriptor].FirstOrDefault()?.NameOverride;
                }
                result.Add(virtualMod);
            }

            return result;
        }

        private List<string> DiscoveryDirectories(IGame game)
        {
            // Without descriptor files only the data folder itself is required. ModSources observes <data>/mod, which may be absent.
            var sources = new List<string> { game.HasDescriptorFiles ? Path.Combine(game.UserDirectory, Shared.Constants.ModDirectory) : game.UserDirectory };
            sources.AddRange(game.WorkshopDirectory?.Where(p => !string.IsNullOrWhiteSpace(p)) ?? []);
            if (!string.IsNullOrWhiteSpace(game.CustomModDirectory))
            {
                sources.Add(game.CustomModDirectory);
            }

            return sources;
        }

        /// <inheritdoc />
        public virtual string ResolveLocation(string path) => PatchCompatibility.Physical(path);

        public virtual DiscoverySources InspectSources(IGame game)
        {
            string Inspect(string path)
            {
                if (string.IsNullOrWhiteSpace(path)) return "unset";
                if (!Path.IsPathFullyQualified(path) || path.IndexOfAny(Path.GetInvalidPathChars()) >= 0) return "invalid";
                return fileSystemStateProbe.CheckDirectory(path).State switch
                {
                    FileSystemPathState.Available => "available",
                    FileSystemPathState.Missing => "missing",
                    _ => "unavailable"
                };
            }

            var data = Inspect(game.UserDirectory);
            var custom = Inspect(game.CustomModDirectory);
            var workshop = game.WorkshopDirectory?.Where(p => !string.IsNullOrWhiteSpace(p))
                .Distinct(StringComparer.OrdinalIgnoreCase).Select(Inspect).ToArray() ?? [];
            var steam = workshop.Length == 0 ? "unset" :
                workshop.Contains("invalid") ? "invalid" :
                workshop.Contains("unavailable") ? "unavailable" :
                workshop.Contains("missing") ? "missing" : "available";
            // Without descriptor files this reports the local mod folder. Its absence is a normal state.
            string Local() => Reader.ProbeModSource(Path.Combine(game.UserDirectory, Shared.Constants.ModDirectory)).Kind switch
            {
                SourceKind.Directory => "available",
                SourceKind.Absent => "missing",
                _ => "unavailable"
            };
            var descriptor = data is "invalid" or "unset" ? data :
                game.HasDescriptorFiles ? Inspect(DiscoveryDirectories(game)[0]) : Local();
            return new DiscoverySources(data, descriptor, steam, custom);
        }

        public virtual async Task PrepareStandardDirectoryAsync(IGame game, string profile, GameStateLockInfo configurationLock, Action authorize)
        {
            ArgumentNullException.ThrowIfNull(authorize);
            if (game.ModDescriptorType != ModDescriptorType.DescriptorMod) return;
            using var mutex = await modReadLock.LockAsync();
            if (configurationLock != null
                ? !gameStateSafetyService.IsCurrentRevalidation(game, configurationLock)
                : gameStateSafetyService.IsLocked(game)) return;
            // A valid earlier catalog (even an empty one) proves this binding
            // was already observed. Never replace a lost source on restart.
            if (new DescriptorCatalog(StorageProvider, game, profile, modFactory, default).Load()) return;
            authorize();
            ValidateDiscoverySources(game, configurationLock, authorize: authorize);
        }

        private bool ValidateDiscoverySources(IGame game, GameStateLockInfo revalidationLock,
            bool allowDescriptorInitialization = true, Action authorize = null)
        {
            var dataDirectory = game.UserDirectory;
            var sources = DiscoveryDirectories(game);
            var descriptorDirectory = sources[0];

            var initializeDescriptorDirectory = false;
            foreach (var source in sources.Distinct(StringComparer.Ordinal))
            {
                var result = fileSystemStateProbe.CheckDirectory(source);
                if (result.State == FileSystemPathState.Available)
                {
                    continue;
                }

                if (allowDescriptorInitialization && game.HasDescriptorFiles && source == descriptorDirectory &&
                    result.State == FileSystemPathState.Missing &&
                    !sources.Skip(1).Contains(descriptorDirectory, StringComparer.OrdinalIgnoreCase))
                {
                    initializeDescriptorDirectory = true;
                    continue;
                }

                // Name the folder that is really gone. Without the data folder its mod folder cannot exist.
                var folder = result.State == FileSystemPathState.Missing && game.HasDescriptorFiles && source == descriptorDirectory &&
                             fileSystemStateProbe.CheckDirectory(dataDirectory).State == FileSystemPathState.Missing ? dataDirectory : result.Path;
                LockFileSystemFailure(game, revalidationLock,
                    result.State == FileSystemPathState.Missing ? GameStateLockReason.ExpectedSourceMissing : GameStateLockReason.DiscoveryUnavailable,
                    folder);
                return false;
            }

            // Only write after the other authoritative sources have passed discovery.
            return !initializeDescriptorDirectory ||
                   InitializeDescriptorDirectory(game, revalidationLock, dataDirectory, descriptorDirectory, authorize);
        }

        private bool InitializeDescriptorDirectory(IGame game, GameStateLockInfo revalidationLock,
            string dataDirectory, string descriptorDirectory, Action authorize)
        {
            bool ownsBootstrap()
            {
                authorize?.Invoke();
                return revalidationLock != null
                    ? gameStateSafetyService.IsCurrentRevalidation(game, revalidationLock)
                    : !gameStateSafetyService.IsLocked(game);
            }

            var parent = fileSystemStateProbe.CheckDirectory(dataDirectory);
            if (parent.State != FileSystemPathState.Available)
            {
                LockFileSystemFailure(game, revalidationLock,
                    parent.State == FileSystemPathState.Missing ? GameStateLockReason.ExpectedSourceMissing : GameStateLockReason.DiscoveryUnavailable,
                    dataDirectory);
                return false;
            }

            try
            {
                // Directory.Exists can hide access errors and reports false for occupied non-directory paths.
                _ = File.GetAttributes(descriptorDirectory);
                if (fileSystemStateProbe.CheckDirectory(descriptorDirectory).State == FileSystemPathState.Available)
                {
                    return ownsBootstrap();
                }

                LockFileSystemFailure(game, revalidationLock, GameStateLockReason.DiscoveryUnavailable, descriptorDirectory);
                return false;
            }
            catch (FileNotFoundException)
            {
                // The leaf is absent under the verified parent.
            }
            catch (Exception exception) when (fileSystemStateProbe.IsFileSystemAccessFailure(exception))
            {
                LockFileSystemFailure(game, revalidationLock, GameStateLockReason.DiscoveryUnavailable, descriptorDirectory, exception);
                return false;
            }

            if (!ownsBootstrap())
            {
                return false;
            }

            try
            {
                var targets = new List<PatchTarget> { new(descriptorDirectory, null, GameData: dataDirectory, ProvisionStandard: true) };
                if (!string.IsNullOrWhiteSpace(game.CustomModDirectory))
                {
                    // A pending reservation at the effective mod root must also block bootstrap.
                    targets.Add(new PatchTarget(game.CustomModDirectory, null, GameData: dataDirectory, ReadOnly: true));
                }

                using var provisioning = new PatchCompatibility().TryAcquireForStandardProvisioning(ownsBootstrap, [.. targets]);
                if (provisioning == null || !ownsBootstrap()) return false;
                if (fileSystemStateProbe.CheckDirectory(descriptorDirectory).State == FileSystemPathState.Available) return true;
                throw new PatchCompatibilityException();
            }
            catch (Exception exception) when (exception is PatchCompatibilityException ||
                                              fileSystemStateProbe.IsFileSystemAccessFailure(exception))
            {
                LockFileSystemFailure(game, revalidationLock, GameStateLockReason.WriteAccessFailure, descriptorDirectory, exception);
                return false;
            }
        }

        /// <summary>
        /// install mods as an asynchronous operation.
        /// </summary>
        /// <param name="statusToRetain">The status to retain.</param>
        /// <returns>Task&lt;System.Boolean&gt;.</returns>
        public virtual Task<IReadOnlyCollection<IModInstallationResult>> InstallModsAsync(IEnumerable<IMod> statusToRetain)
        {
            var game = GameService.GetSelected();
            return InstallModsInternalAsync(game, statusToRetain);
        }

        /// <inheritdoc />
        public virtual async Task<bool> InstallModsAsync(IGame game, IEnumerable<IMod> statusToRetain,
            GameStateLockInfo revalidationLock)
        {
            if (!gameStateSafetyService.IsCurrentRevalidation(game, revalidationLock))
            {
                return false;
            }

            await InstallModsInternalAsync(game, statusToRetain, revalidationLock);
            return gameStateSafetyService.IsCurrentRevalidation(game, revalidationLock);
        }

        public virtual async Task<bool> SynchronizeImportedModsAsync(IGame game, IEnumerable<IMod> statusToRetain)
        {
            bool canSynchronize() => game != null && !gameStateSafetyService.IsLocked(game) &&
                string.Equals(GameService.GetSelected()?.Type, game.Type, StringComparison.OrdinalIgnoreCase);

            if (!canSynchronize())
            {
                return false;
            }
            await InstallModsInternalAsync(game, statusToRetain, requireDescriptorWrites: true);
            return canSynchronize();
        }

        public async Task<IReadOnlyCollection<IModInstallationResult>> RefreshDescriptorsAsync(IEnumerable<IMod> descriptors, IEnumerable<IMod> statusToRetain, bool onlyWhenEnabled = false)
        {
            var game = GameService.GetSelected();
            if (game == null || onlyWhenEnabled && !game.RefreshDescriptors || gameStateSafetyService.IsLocked(game))
            {
                return null;
            }

            var requested = descriptors?.ToArray() ?? [];
            if (requested.Any(mod => !string.IsNullOrWhiteSpace(mod.Game) && !string.Equals(mod.Game, game.Type, StringComparison.OrdinalIgnoreCase)))
            {
                throw new PatchCompatibilityException();
            }
            // The legacy delete path declines a batch containing a virtual mod.
            var deletions = requested.Any(mod => mod.IsVirtual) ? [] : requested;
            var standardRoot = Path.Combine(game.UserDirectory, Shared.Constants.ModDirectory);
            var roots = new List<PatchTarget> { new(standardRoot, null, GameData: game.UserDirectory, ProvisionStandard: true) };
            if (!string.IsNullOrWhiteSpace(game.CustomModDirectory))
            {
                roots.Add(new PatchTarget(game.CustomModDirectory, null, GameData: game.UserDirectory, ReadOnly: true));
            }
            using var compatibility = new PatchCompatibility().Acquire([.. roots]);
            return await InstallModsInternalAsync(game, statusToRetain, requireDescriptorWrites: true, refreshDeletions: deletions);
        }

        private void VerifyRefreshSources(IGame game, IEnumerable<IMod> mods)
        {
            var guard = new PatchCompatibility();
            foreach (var mod in mods)
            {
                if (!string.IsNullOrWhiteSpace(mod.FullPath))
                {
                    guard.VerifyDescriptorSource(mod.FullPath);
                    continue;
                }

                if (!string.IsNullOrWhiteSpace(mod.FileName))
                {
                    var path = mod.FileName.StandardizeDirectorySeparator();
                    if (Path.IsPathFullyQualified(path))
                    {
                        guard.VerifyDescriptorSource(path);
                    }
                    else
                    {
                        guard.VerifyDescriptorSource(Path.Combine(game.UserDirectory, path));
                        if (!string.IsNullOrWhiteSpace(game.CustomModDirectory))
                        {
                            guard.VerifyDescriptorSource(Path.Combine(game.CustomModDirectory, path));
                        }
                    }
                }
            }
        }

        private string ResolveRefreshDescriptor(IGame game, IMod mod)
        {
            var descriptor = mod.DescriptorFile?.StandardizeDirectorySeparator();
            var parts = descriptor?.Split(Path.DirectorySeparatorChar);
            var directory = game.ModDescriptorType == ModDescriptorType.DescriptorMod ? Shared.Constants.ModDirectory : Shared.Constants.JsonModDirectory;
            var comparison = OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;
            if (parts?.Length != 2 || !string.Equals(parts[0], directory, comparison) ||
                string.IsNullOrWhiteSpace(parts[1]) || parts[1] is "." or ".." || parts[1].EndsWith(' ') ||
                parts[1].EndsWith('.') || parts[1].IndexOfAny(Path.GetInvalidFileNameChars()) >= 0)
            {
                throw PatchCompatibilityException.Unusable();
            }

            var path = Path.Combine(game.UserDirectory, descriptor);
            // The writer uses this exact relative path, so check both its directory and existing entry.
            var parent = Path.GetDirectoryName(path)!;
            foreach (var target in new[] { parent, path })
            {
                try
                {
                    // The descriptor folder may be a link, the descriptor itself may not.
                    var location = target == parent && PatchCompatibility.IsLink(new DirectoryInfo(target)) ? PatchCompatibility.Physical(target) : target;
                    var attributes = File.GetAttributes(location);
                    if (PatchCompatibility.IsLink(new FileInfo(location))) throw PatchCompatibilityException.Link();
                    if (attributes.HasFlag(FileAttributes.Directory) != (target == parent)) throw PatchCompatibilityException.Unusable();
                }
                catch (FileNotFoundException) { }
                catch (DirectoryNotFoundException) { }
            }
            return path;
        }

        private async Task<IReadOnlyCollection<IModInstallationResult>> InstallModsInternalAsync(IGame game,
            IEnumerable<IMod> statusToRetain, GameStateLockInfo revalidationLock = null, bool requireDescriptorWrites = false, IReadOnlyCollection<IMod> refreshDeletions = null)
        {
            using var mutex = await modReadLock.LockAsync();
            if (game == null)
            {
                return null;
            }

            bool ownsRevalidation() => revalidationLock == null ||
                                        gameStateSafetyService.IsCurrentRevalidation(game, revalidationLock);
            if (!ownsRevalidation())
            {
                return null;
            }

            if (revalidationLock != null && !ValidateDiscoverySources(game, revalidationLock))
            {
                return null;
            }

            async Task<bool> canWriteDescriptorsAsync()
            {
                bool canWrite;
                try
                {
                    async Task<bool> validateOutput()
                    {
                        return ownsRevalidation() &&
                               await ModWriter.CanWriteToModDirectoryAsync(new ModWriterParameters { RootDirectory = game.UserDirectory, Path = Shared.Constants.ModDirectory }) &&
                               (game.ModDescriptorType is not (ModDescriptorType.JsonMetadata or ModDescriptorType.JsonMetadataV2) ||
                                await ModWriter.CanWriteToModDirectoryAsync(new ModWriterParameters { RootDirectory = game.UserDirectory, Path = Shared.Constants.JsonModDirectory }));
                    }

                    canWrite = revalidationLock != null
                        ? await validateOutput()
                        : await gameStateSafetyService.ExecuteMutationAsync(game, validateOutput, false, "Validate mod descriptor output");
                }
                catch (Exception exception) when (fileSystemStateProbe.IsFileSystemAccessFailure(exception))
                {
                    LockFileSystemFailure(game, revalidationLock, GameStateLockReason.WriteAccessFailure,
                        "Validate mod descriptor output", exception);
                    return false;
                }

                if (!canWrite)
                {
                    if (ownsRevalidation())
                    {
                        LockFileSystemFailure(game, revalidationLock, GameStateLockReason.WriteAccessFailure,
                            revalidationLock != null ? "Validate mod descriptor output" : GetModDirectoryRootPath(game));
                    }

                    return false;
                }
                return true;
            }

            if (refreshDeletions == null && !await canWriteDescriptorsAsync())
            {
                return null;
            }

            List<IModInstallationResult> filteredDescriptors;
            IEnumerable<IMod> mods;
            try
            {
                if (!ownsRevalidation())
                {
                    return null;
                }

                var args = new ModParserArgs { BaseSteamDirectory = game.BaseSteamGameDirectory, IsProton = !string.IsNullOrWhiteSpace(game.LinuxProtonVersion), SteamAppId = game.SteamAppId };
                if (refreshDeletions != null && (game.WorkshopDirectory ?? []).Where(path => !string.IsNullOrWhiteSpace(path))
                    .Any(path => fileSystemStateProbe.CheckDirectory(path).State != FileSystemPathState.Available))
                {
                    throw new PatchCompatibilityException();
                }
                mods = refreshDeletions == null ? GetInstalledModsInternal(game, false) : ReadInstalledModsInternal(game, false, useCache: false);
                var descriptors = new List<IModInstallationResult>();
                var userDirectoryMods = GetAllModDescriptors(Path.Combine(game.UserDirectory, Shared.Constants.ModDirectory), ModSource.Local, game.ModDescriptorType, game.Type, args, requireReadableSources: refreshDeletions != null);
                if (userDirectoryMods?.Count() > 0)
                {
                    descriptors.AddRange(userDirectoryMods);
                }

                if (!string.IsNullOrWhiteSpace(game.CustomModDirectory))
                {
                    var customMods = GetAllModDescriptors(GetModDirectoryRootPath(game), ModSource.Local, game.ModDescriptorType, game.Type, args, requireReadableSources: refreshDeletions != null);
                    if (customMods != null && customMods.Any())
                    {
                        descriptors.AddRange(customMods);
                    }
                }

                var workshopDirectoryMods = (game.WorkshopDirectory ?? []).Where(path => !string.IsNullOrWhiteSpace(path)).SelectMany(p =>
                    GetAllModDescriptors(p, ModSource.Steam, game.ModDescriptorType, game.Type, args, requireReadableSources: refreshDeletions != null));
                if (workshopDirectoryMods.Any())
                {
                    descriptors.AddRange(workshopDirectoryMods);
                }

                filteredDescriptors = [];
                var grouped = descriptors.GroupBy(p => p.ParentDirectory);
                foreach (var item in grouped)
                {
                    if (item.Any())
                    {
                        filteredDescriptors.AddRange(item.All(p => p.IsFile) ? item : item.Where(p => !p.IsFile));
                    }
                }
            }
            catch (Exception exception) when (fileSystemStateProbe.IsFileSystemAccessFailure(exception))
            {
                LockFileSystemFailure(game, revalidationLock, GameStateLockReason.DiscoveryUnavailable,
                    "Read mod descriptor sources", exception);
                return null;
            }

            if (!ownsRevalidation())
            {
                return null;
            }

            var descriptorComparison = OperatingSystem.IsWindows() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal;
            var deletionPaths = refreshDeletions?.Select(mod => ResolveRefreshDescriptor(game, mod)).ToHashSet(descriptorComparison);
            var allDeletions = refreshDeletions?.ToList();
            if (deletionPaths != null)
            {
                var remainingMods = new List<IMod>();
                foreach (var mod in mods)
                {
                    if (!string.IsNullOrEmpty(mod.DescriptorFile) && deletionPaths.Contains(Path.GetFullPath(
                        Path.Combine(game.UserDirectory, mod.DescriptorFile.StandardizeDirectorySeparator()))))
                    {
                        allDeletions!.Add(mod);
                    }
                    else
                    {
                        remainingMods.Add(mod);
                    }
                }
                mods = remainingMods;
            }

            var installPlan = filteredDescriptors.Where(result => result.Mod != null && !mods.Any(mod => AreModDefinitionsEquivalent(mod, result.Mod)))
                .GroupBy(result => result.Mod.DescriptorFile)
                .Select(group => group.FirstOrDefault(result => game.WorkshopDirectory?.FirstOrDefault() is { } workshop &&
                    result.Path.StartsWith(workshop)) ?? group.First())
                .Where(result => !IsPatchModInternal(result.Mod)).ToList();
            var affectedMods = (allDeletions ?? []).Concat(installPlan.Select(item => item.Mod)).ToList();
            using var compatibility = ProtectDescriptorLocations(game, affectedMods, requireStandardRoot: installPlan.Count > 0);
            if (refreshDeletions != null)
            {
                VerifyRefreshSources(game, affectedMods);
            }
            var refreshWrites = refreshDeletions == null ? null : installPlan.ToDictionary(item => item, item => ResolveRefreshDescriptor(game, item.Mod));
            if (deletionPaths != null)
            {
                var dataDirectory = game.UserDirectory;
                var customDirectory = game.CustomModDirectory;
                var descriptorType = game.ModDescriptorType;
                bool ownsRefresh() => GameService.GetSelected() is { } selected &&
                    string.Equals(selected.Type, game.Type, StringComparison.OrdinalIgnoreCase) &&
                    descriptorComparison.Equals(selected.UserDirectory, dataDirectory) &&
                    descriptorComparison.Equals(selected.CustomModDirectory, customDirectory) && selected.ModDescriptorType == descriptorType;
                if (!ownsRefresh() || !await canWriteDescriptorsAsync() || !ownsRefresh() || gameStateSafetyService.IsLocked(game))
                {
                    return null;
                }
                if (deletionPaths.Count > 0)
                {
                    // These exact paths were checked before the writer's probe or any descriptor mutation.
                    var existing = deletionPaths.Where(File.Exists).ToList();
                    try
                    {
                        var deleted = await Task.WhenAll(existing.Select(path => ModWriter.DeleteDescriptorAsync(new ModWriterParameters { Path = path })));
                        Cache.Invalidate(new CacheInvalidateParameters { Region = ModsCacheRegion, Prefix = game.Type, Keys = [GetModsCacheKey(true), GetModsCacheKey(false)] });
                        if (deleted.Any(success => !success))
                        {
                            LockFileSystemFailure(game, revalidationLock, GameStateLockReason.WriteAccessFailure, "Delete descriptors for launch refresh");
                            return null;
                        }
                    }
                    catch (Exception exception) when (fileSystemStateProbe.IsFileSystemAccessFailure(exception))
                    {
                        LockFileSystemFailure(game, revalidationLock, GameStateLockReason.WriteAccessFailure, "Delete descriptors for launch refresh", exception);
                        return null;
                    }
                }
            }

            if (installPlan.Count > 0)
            {
                var result = new List<IModInstallationResult>();
                try
                {
                    if (!ownsRevalidation())
                    {
                        return null;
                    }

                    await ModWriter.CreateModDirectoryAsync(
                        new ModWriterParameters { RootDirectory = game.UserDirectory, Path = Shared.Constants.ModDirectory });
                    if (!ownsRevalidation())
                    {
                        return null;
                    }

                    if (game.ModDescriptorType is ModDescriptorType.JsonMetadata or ModDescriptorType.JsonMetadataV2)
                    {
                        await ModWriter.CreateModDirectoryAsync(
                            new ModWriterParameters { RootDirectory = game.UserDirectory, Path = Shared.Constants.JsonModDirectory });
                        if (!ownsRevalidation())
                        {
                            return null;
                        }
                    }

                    var tasks = new List<Task<bool>>();
                    foreach (var installResult in installPlan)
                    {
                        var localDiff = installResult.Mod;
                        tasks.Add(Task.Run(async () =>
                        {
                            if (!ownsRevalidation())
                            {
                                return false;
                            }

                            var shouldLock = CheckIfModShouldBeLocked(game, localDiff);
                            if (statusToRetain != null && !shouldLock)
                            {
                                var mod = statusToRetain.FirstOrDefault(p => p.DescriptorFile.Equals(localDiff.DescriptorFile, StringComparison.OrdinalIgnoreCase));
                                if (mod != null)
                                {
                                    shouldLock = mod.IsLocked;
                                }
                            }

                            return await ModWriter.WriteDescriptorAsync(new ModWriterParameters
                            {
                                Mod = localDiff,
                                RootDirectory = game.UserDirectory,
                                Path = refreshWrites == null ? localDiff.DescriptorFile : refreshWrites[installResult],
                                LockDescriptor = shouldLock,
                                DescriptorType = MapDescriptorType(game.ModDescriptorType)
                            }, IsPatchModInternal(localDiff));
                        }));
                        installResult.Installed = true;
                        result.Add(installResult);
                    }

                    if (tasks.Count > 0)
                    {
                        var writes = await Task.WhenAll(tasks);
                        if (!ownsRevalidation())
                        {
                            return null;
                        }

                        if ((revalidationLock != null || requireDescriptorWrites) && writes.Any(p => !p))
                        {
                            LockFileSystemFailure(game, revalidationLock, GameStateLockReason.WriteAccessFailure,
                                "Write mod descriptors");
                            return null;
                        }

                        Cache.Invalidate(new CacheInvalidateParameters { Region = ModsCacheRegion, Prefix = game.Type, Keys = [GetModsCacheKey(true), GetModsCacheKey(false)] });
                    }
                }
                catch (Exception exception) when (fileSystemStateProbe.IsFileSystemAccessFailure(exception))
                {
                    LockFileSystemFailure(game, revalidationLock, GameStateLockReason.WriteAccessFailure,
                        "Write mod descriptors", exception);
                    return null;
                }

                if (filteredDescriptors.Any(p => p.Invalid))
                {
                    result.AddRange(filteredDescriptors.Where(p => p.Invalid));
                }

                // ReSharper disable once DisposeOnUsingVariable
                mutex.Dispose();
                return result;
            }

            if (filteredDescriptors.Any(p => p.Invalid))
            {
                // ReSharper disable once DisposeOnUsingVariable
                mutex.Dispose();
                return [.. filteredDescriptors.Where(p => p.Invalid)];
            }

            // ReSharper disable once DisposeOnUsingVariable
            mutex.Dispose();
            return refreshDeletions == null ? null : [];
        }

        private void LockFileSystemFailure(IGame game, GameStateLockInfo revalidationLock,
            GameStateLockReason reason, string context, Exception exception = null)
        {
            if (revalidationLock != null)
            {
                gameStateSafetyService.LockRevalidationFailure(game, revalidationLock, reason, context, exception);
            }
            else if (!gameStateSafetyService.IsLocked(game))
            {
                gameStateSafetyService.Lock(game, reason, context, exception);
            }
        }

        /// <summary>
        /// lock descriptors as an asynchronous operation.
        /// </summary>
        /// <param name="mods">The mods.</param>
        /// <param name="isLocked">if set to <c>true</c> [is locked].</param>
        /// <returns>Task&lt;System.Boolean&gt;.</returns>
        public virtual async Task<bool> LockDescriptorsAsync(IEnumerable<IMod> mods, bool isLocked)
        {
            var game = GameService.GetSelected();
            if (game != null && mods?.Count() > 0 && !mods.Any(p => p.IsVirtual))
            {
                var writableMods = mods.Where(item => !CheckIfModShouldBeLocked(game, item)).ToList();
                using var compatibility = ProtectDescriptorLocations(game, writableMods);
                var tasks = writableMods.Select(item => ModWriter.SetDescriptorLockAsync(
                    new ModWriterParameters { Mod = item, RootDirectory = game.UserDirectory }, isLocked));
                await Task.WhenAll(tasks);
                foreach (var item in writableMods)
                {
                    item.IsLocked = isLocked;
                }

                return true;
            }

            return false;
        }

        /// <summary>
        /// Mods the directory exists asynchronous.
        /// </summary>
        /// <param name="folder">The folder.</param>
        /// <returns>Task&lt;System.Boolean&gt;.</returns>
        public virtual async Task<bool> ModDirectoryExistsAsync(string folder)
        {
            var game = GameService.GetSelected();
            if (game == null)
            {
                return false;
            }

            var result = await ModWriter.ModDirectoryExistsAsync(new ModWriterParameters { RootDirectory = game.UserDirectory, Path = Path.Combine(Shared.Constants.ModDirectory, folder) });
            if (!result && !string.IsNullOrEmpty(game.CustomModDirectory))
            {
                result = await ModWriter.ModDirectoryExistsAsync(new ModWriterParameters { RootDirectory = GetModDirectoryRootPath(game), Path = folder });
            }

            return result;
        }

        /// <summary>
        /// Patches the mod exists asynchronous.
        /// </summary>
        /// <param name="collectionName">Name of the collection.</param>
        /// <returns>Task&lt;System.Boolean&gt;.</returns>
        public virtual Task<bool> PatchModExistsAsync(string collectionName)
        {
            return ModDirectoryExistsAsync(GenerateCollectionPatchName(collectionName));
        }

        /// <summary>
        /// populate mod files as an asynchronous operation.
        /// </summary>
        /// <param name="mods">The mods.</param>
        /// <returns>Task&lt;System.Boolean&gt;.</returns>
        public virtual Task<bool> PopulateModFilesAsync(IEnumerable<IMod> mods)
        {
            var realMods = mods?.Where(p => !p.IsVirtual).ToList() ?? [];
            return realMods.Count == 0 ? Task.FromResult(false) : PopulateModFilesInternalAsync(realMods);
        }

        /// <summary>
        /// Purges the mod directory asynchronous.
        /// </summary>
        /// <param name="folder">The folder.</param>
        /// <returns>Task&lt;System.Boolean&gt;.</returns>
        public virtual async Task<bool> PurgeModDirectoryAsync(string folder)
        {
            var game = GameService.GetSelected();
            if (game == null)
            {
                return false;
            }

            var fullPath = Path.Combine(game.UserDirectory, Shared.Constants.ModDirectory, folder);
            var exists = await ModWriter.ModDirectoryExistsAsync(new ModWriterParameters { RootDirectory = fullPath });
            if (!exists)
            {
                fullPath = Path.Combine(GetModDirectoryRootPath(game), folder);
            }

            using var compatibility = ProtectPatchLocations(game, true, fullPath);
            var comparison = OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;
            var destination = Path.TrimEndingDirectorySeparator(fullPath.StandardizeDirectorySeparator());
            var mods = GetInstalledModsInternal(game, false).Where(mod => !string.IsNullOrWhiteSpace(mod.FullPath))
                .Where(mod => mod.FullPath.StandardizeDirectorySeparator().Equals(destination, comparison) ||
                    mod.FullPath.StandardizeDirectorySeparator().StartsWith(destination + Path.DirectorySeparatorChar, comparison)).ToList();
            using var descriptors = ProtectDescriptorLocations(game, mods);
            var result = await ModWriter.PurgeModDirectoryAsync(new ModWriterParameters { RootDirectory = fullPath }, true);
            if (result && mods.Count > 0)
            {
                await DeleteDescriptorsInternalAsync(mods);
            }
            return result;
        }

        /// <summary>
        /// Purges the mod patch asynchronous.
        /// </summary>
        /// <param name="collectionName">Name of the collection.</param>
        /// <returns>Task&lt;System.Boolean&gt;.</returns>
        public virtual Task<bool> PurgeModPatchAsync(string collectionName)
        {
            return PurgeModDirectoryAsync(GenerateCollectionPatchName(collectionName));
        }

        /// <summary>
        /// Queries the contains achievements.
        /// </summary>
        /// <param name="query">The query.</param>
        /// <returns><c>true</c> if query contains achievements <c>false</c> otherwise.</returns>
        public virtual bool QueryContainsAchievements(string query)
        {
            var result = searchParser.Parse(languageService.GetSelected().Abrv, query);
            return result is { AchievementCompatible.Result: not null };
        }

        /// <summary>
        /// Determines whether two mod definitions have equivalent state.
        /// </summary>
        /// <param name="mod">The mod.</param>
        /// <param name="otherMod">The other mod.</param>
        /// <returns><c>true</c> when the represented mod definitions are equivalent; otherwise, <c>false</c>.</returns>
        public virtual bool AreModDefinitionsEquivalent(IMod mod, IMod otherMod)
        {
            if (mod == null || otherMod == null)
            {
                return false;
            }

            return mod.DescriptorFile.Equals(otherMod.DescriptorFile, StringComparison.OrdinalIgnoreCase) &&
                   (mod.Version ?? string.Empty) == (otherMod.Version ?? string.Empty) &&
                   mod.VersionFallback == otherMod.VersionFallback && (mod.ModVersion ?? string.Empty) == (otherMod.ModVersion ?? string.Empty) &&
                   mod.Name.Equals(otherMod.Name) && mod.Dependencies.ListsSame(otherMod.Dependencies) && mod.RemoteId.GetValueOrDefault().Equals(otherMod.RemoteId.GetValueOrDefault()) &&
                   mod.ReplacePath.ListsSame(otherMod.ReplacePath) && mod.UserDir.ListsSame(otherMod.UserDir) && (mod.JsonId ?? string.Empty).Equals(otherMod.JsonId ?? string.Empty, StringComparison.OrdinalIgnoreCase);
        }

        /// <inheritdoc />
        public virtual bool AreModIdentitiesEquivalent(IMod mod, IMod otherMod)
        {
            if (mod == null || otherMod == null)
            {
                return false;
            }

            return HasDescriptorIdentity(mod, otherMod.DescriptorFile) || HasPathIdentity(mod, otherMod.FullPath);
        }

        /// <summary>
        /// Determines whether a runtime mod matches a persisted descriptor identity.
        /// </summary>
        private bool HasDescriptorIdentity(IMod mod, string descriptor)
        {
            return mod != null && !string.IsNullOrWhiteSpace(descriptor) &&
                   string.Equals(mod.DescriptorFile, descriptor, StringComparison.OrdinalIgnoreCase);
        }

        /// <summary>
        /// Determines whether a runtime mod matches a persisted full-path identity.
        /// </summary>
        private bool HasPathIdentity(IMod mod, string path)
        {
            return mod != null && !string.IsNullOrWhiteSpace(path) &&
                   string.Equals(mod.FullPath, path, StringComparison.OrdinalIgnoreCase);
        }

        /// <summary>
        /// Cleans the search result.
        /// </summary>
        /// <param name="parserResult">The parser result.</param>
        /// <returns>ISearchParserResult.</returns>
        protected virtual ParsedSearchResult CleanSearchResult(ISearchParserResult parserResult)
        {
            var names = parserResult.Name.Where(p => !string.IsNullOrWhiteSpace(p.Text)).ToList();
            var remoteIds = names.Where(p => long.TryParse(p.Text, out _)).ToList();

            //remoteIds.ForEach(p => names.Remove(p)); Was actually a feature #569
            var result = new ParsedSearchResult
            {
                AchievementCompatible = parserResult.AchievementCompatible,
                Source = [.. parserResult.Source.Where(p => p.Result != SourceType.None)],
                Version = [.. parserResult.Version.Where(p => p.Version != null)],
                IsSelected = parserResult.IsSelected,
                Name = names,
                RemoteIds = remoteIds
            };
            return result;
        }

        /// <summary>
        /// Gets all mod descriptors.
        /// </summary>
        /// <param name="path">The path.</param>
        /// <param name="modSource">The mod source.</param>
        /// <param name="modDescriptorType">Type of the mod descriptor.</param>
        /// <param name="gameType">Type of the game.</param>
        /// <param name="args">The arguments.</param>
        /// <returns>IEnumerable&lt;IModInstallationResult&gt;.</returns>
        protected virtual IEnumerable<IModInstallationResult> GetAllModDescriptors(string path, ModSource modSource, ModDescriptorType modDescriptorType, string gameType, ModParserArgs args, bool requireReadableSources = false, bool eachMod = false)
        {
            static bool IsSubPath(string path, string potentialParent)
            {
                return path.StartsWith(potentialParent.TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase);
            }

            // Json metadata doesn't support zips to ignore them
            var files = Directory.Exists(path) && modDescriptorType == ModDescriptorType.DescriptorMod
                ? Directory.EnumerateFiles(path, $"*{Shared.Constants.ZipExtension}").Union(Directory.EnumerateFiles(path, $"*{Shared.Constants.BinExtension}"))
                : [];
            var directories = Directory.Exists(path)
                ? Directory.EnumerateDirectories(path).Where(directory =>
                    !PatchCompatibility.IsReserved(Path.GetFileName(directory)))
                : [];
            var mods = new ConcurrentBag<IModInstallationResult>();

            static void setDescriptorPath(IMod mod, string desiredPath, string localPath)
            {
                if (desiredPath.Equals(localPath, StringComparison.OrdinalIgnoreCase) || mod.RemoteId.GetValueOrDefault() > 0)
                {
                    mod.DescriptorFile = desiredPath;
                }
                else
                {
                    mod.Source = ModSource.Local;
                    mod.DescriptorFile = localPath;
                }
            }

            string readModPrefix(string path)
            {
                if (modDescriptorType == ModDescriptorType.DescriptorMod)
                {
                    var fileInfo = Reader.GetFileInfo(path, Shared.Constants.ModNamePrefixOverride);
                    return fileInfo == null ? string.Empty : fileInfo.Content.FirstOrDefault();
                }

                return string.Empty;
            }

            void parseModFiles(string path, ModSource source, bool isDirectory, string modNamePrefix)
            {
                var result = GetModelInstance<IModInstallationResult>();
                try
                {
                    IFileInfo fileInfo;
                    if (modDescriptorType is ModDescriptorType.JsonMetadata or ModDescriptorType.JsonMetadataV2)
                    {
                        fileInfo = Reader.GetFileInfo(path, Shared.Constants.DescriptorJsonMetadata);
                        if (fileInfo == null)
                        {
                            return;
                        }
                    }
                    else
                    {
                        fileInfo = Reader.GetFileInfo(path, Shared.Constants.DescriptorFile);
                        if (fileInfo == null)
                        {
                            fileInfo = Reader.GetFileInfo(path, $"*{Shared.Constants.ModExtension}");
                            if (fileInfo == null)
                            {
                                return;
                            }
                        }
                    }

                    var mod = Mapper.Map<IMod>(ModParser.Parse(fileInfo.Content, MapDescriptorModType(modDescriptorType), args));
                    mod.Name = ModWriter.FormatPrefixModName(modNamePrefix, mod.Name);
                    if (!string.IsNullOrWhiteSpace(modNamePrefix) && mod.Dependencies != null && mod.Dependencies.Any())
                    {
                        var dependencies = mod.Dependencies;
                        var newDependencies = new List<string>();
                        dependencies.ToList().ForEach(p => newDependencies.Add(ModWriter.FormatPrefixModName(modNamePrefix, p)));
                        mod.Dependencies = newDependencies;
                    }

                    mod.FileName = path.Replace("\\", "/");
                    mod.FullPath = path.StandardizeDirectorySeparator();
                    mod.IsLocked = fileInfo.IsReadOnly;
                    mod.Source = source;
                    mod.Game = gameType;
                    var cleanedPath = path;
                    if (!isDirectory)
                    {
                        cleanedPath = Path.Combine(Path.GetDirectoryName(path) ?? string.Empty, Path.GetFileNameWithoutExtension(path));
                    }

                    var localPath = modDescriptorType == ModDescriptorType.DescriptorMod
                        ? $"{Shared.Constants.ModDirectory}/{cleanedPath.Split(Path.DirectorySeparatorChar, StringSplitOptions.RemoveEmptyEntries).LastOrDefault()}{Shared.Constants.ModExtension}"
                        : $"{Shared.Constants.JsonModDirectory}/{cleanedPath.Split(Path.DirectorySeparatorChar, StringSplitOptions.RemoveEmptyEntries).LastOrDefault()}{Shared.Constants.JsonExtension}";

                    // ReSharper disable once SwitchStatementHandlesSomeKnownEnumValuesWithDefault
                    switch (mod.Source)
                    {
                        case ModSource.Local:
                            setDescriptorPath(mod, localPath, localPath);
                            break;

                        case ModSource.Steam:
                            if (!isDirectory)
                            {
                                var modParentDirectory = Path.GetDirectoryName(path);
                                mod.RemoteId = GetSteamModId(modParentDirectory);
                            }
                            else
                            {
                                mod.RemoteId = GetSteamModId(path);
                            }

                            var steamPath = modDescriptorType == ModDescriptorType.DescriptorMod
                                ? $"{Shared.Constants.ModDirectory}/{Constants.Steam_mod_id}{mod.RemoteId}{Shared.Constants.ModExtension}"
                                : $"{Shared.Constants.JsonModDirectory}/{Constants.Steam_mod_id}{mod.RemoteId}{Shared.Constants.JsonExtension}";

                            setDescriptorPath(mod, steamPath, localPath);
                            break;

                        case ModSource.Paradox:
                            if (!isDirectory)
                            {
                                var modParentDirectory = Path.GetDirectoryName(path);
                                mod.RemoteId = GetPdxModId(modParentDirectory);
                            }
                            else
                            {
                                mod.RemoteId = GetPdxModId(path);
                            }

                            var pdxPath = modDescriptorType == ModDescriptorType.DescriptorMod
                                ? $"{Shared.Constants.ModDirectory}/{Constants.Paradox_mod_id}{mod.RemoteId}{Shared.Constants.ModExtension}"
                                : $"{Shared.Constants.JsonModDirectory}/{Constants.Paradox_mod_id}{mod.RemoteId}{Shared.Constants.JsonExtension}";

                            setDescriptorPath(mod, pdxPath, localPath);
                            break;
                    }

                    result.Mod = mod;
                }
                catch (Exception ex) when (eachMod || !requireReadableSources || !fileSystemStateProbe.IsFileSystemAccessFailure(ex))
                {
                    logger.Error(ex);
                    result.Invalid = true;
                }

                result.Path = path;
                result.IsFile = File.Exists(path);
                result.ParentDirectory = result.IsFile ? Path.GetDirectoryName(path) : path;

                mods.Add(result);
            }

            if (files.Any())
            {
                files.AsParallel().WithDegreeOfParallelism(MaxModsToProcess).ForAll(file =>
                {
                    parseModFiles(file, modSource, false, string.Empty);
                });
            }

            if (directories.Any())
            {
                directories.AsParallel().WithDegreeOfParallelism(MaxModsToProcess).ForAll(directory =>
                {
                    try
                    {
                        parseDirectory(directory);
                    }
                    catch (Exception ex) when (eachMod && fileSystemStateProbe.IsFileSystemAccessFailure(ex))
                    {
                        // One folder that cannot be read does not hide the mods in the others.
                        logger.Error(ex);
                        var result = GetModelInstance<IModInstallationResult>();
                        result.Invalid = true;
                        result.Path = result.ParentDirectory = directory;
                        mods.Add(result);
                    }
                });

                void parseDirectory(string directory)
                {
                    // ReSharper disable once PossibleNullReferenceException
                    var modSourceOverride = directory.Split(Path.DirectorySeparatorChar, StringSplitOptions.RemoveEmptyEntries).LastOrDefault().Contains(Constants.Paradox_mod_id, StringComparison.OrdinalIgnoreCase)
                        ? ModSource.Paradox
                        : modSource;

                    var modNamePrefix = readModPrefix(directory);
                    parseModFiles(directory, modSourceOverride, true, modNamePrefix);

                    var zipFiles = Directory.EnumerateFiles(directory, $"*{Shared.Constants.ZipExtension}").Union(Directory.EnumerateFiles(directory, $"*{Shared.Constants.BinExtension}"));
                    if (zipFiles.Any())
                    {
                        foreach (var zip in zipFiles)
                        {
                            parseModFiles(zip, modSourceOverride, false, modNamePrefix);
                        }
                    }

                    var subdirectories = Directory.EnumerateDirectories(directory).Where(subdirectory =>
                        !PatchCompatibility.IsReserved(Path.GetFileName(subdirectory)));
                    if (subdirectories.Any())
                    {
                        foreach (var subdirectory in subdirectories)
                        {
                            // ReSharper disable once PossibleNullReferenceException
                            var subDirectoryModSourceOverride = subdirectory.Split(Path.DirectorySeparatorChar, StringSplitOptions.RemoveEmptyEntries).LastOrDefault().Contains(Constants.Paradox_mod_id, StringComparison.OrdinalIgnoreCase)
                                ? ModSource.Paradox
                                : modSource;
                            parseModFiles(subdirectory, subDirectoryModSourceOverride, true, modNamePrefix);
                        }
                    }
                }
            }

            var filtered = mods
                .Where(x => !mods.Any(y => x != y && IsSubPath(x.Path, y.Path)))
                .ToList();

            return [.. filtered];
        }

        /// <summary>
        /// Determines whether [is valid version] [the specified current version].
        /// </summary>
        /// <param name="currentVersion">The current version.</param>
        /// <param name="requestedVersion">The requested version.</param>
        /// <returns><c>true</c> if [is valid version] [the specified current version]; otherwise, <c>false</c>.</returns>
        protected virtual bool IsValidVersion(Shared.Version currentVersion, Shared.Version requestedVersion)
        {
            static bool validateValues(int x, int y)
            {
                return x > -1 && y > -1 && !(x == int.MaxValue || y == int.MaxValue);
            }

            if (validateValues(currentVersion.Major, requestedVersion.Major))
            {
                var result = currentVersion.Major.CompareTo(requestedVersion.Major);
                if (result != 0)
                {
                    return false;
                }
            }

            if (validateValues(currentVersion.Minor, requestedVersion.Minor))
            {
                var result = currentVersion.Minor.CompareTo(requestedVersion.Minor);
                if (result != 0)
                {
                    return false;
                }
            }

            if (validateValues(currentVersion.Build, requestedVersion.Build))
            {
                var result = currentVersion.Build.CompareTo(requestedVersion.Build);
                if (result != 0)
                {
                    return false;
                }
            }

            if (validateValues(currentVersion.Revision, requestedVersion.Revision))
            {
                var result = currentVersion.Revision.CompareTo(requestedVersion.Revision);
                if (result != 0)
                {
                    return false;
                }
            }

            return true;
        }

        /// <summary>
        /// Sources the type to mod source.
        /// </summary>
        /// <param name="type">The type.</param>
        /// <returns>ModSource.</returns>
        protected virtual ModSource SourceTypeToModSource(SourceType type)
        {
            return type switch
            {
                SourceType.Paradox => ModSource.Paradox,
                SourceType.Steam => ModSource.Steam,
                _ => ModSource.Local
            };
        }

        /// <summary>
        /// Evaluates the two representations of Irony's logical name-search field.
        /// A negative term rejects a mod when it appears in either canonical or display name.
        /// </summary>
        protected static bool MatchesName(IMod mod, IReadOnlyList<string> positive, IReadOnlyList<string> negative)
        {
            var values = new[] { mod?.Name, mod?.NameOverride }.Where(p => !string.IsNullOrWhiteSpace(p)).ToList();
            var positiveMatches = positive.Count == 0 || positive.Any(term => values.Any(value => value.Contains(term, StringComparison.OrdinalIgnoreCase)));
            var negativeMatches = negative.All(term => values.All(value => !value.Contains(term, StringComparison.OrdinalIgnoreCase)));
            return positiveMatches && negativeMatches;
        }

        #endregion Methods

        #region Structs

        /// <summary>
        /// Struct ParsedSearchResult
        /// </summary>
        protected struct ParsedSearchResult
        {
            #region Properties

            /// <summary>
            /// Gets or sets the achievement compatible.
            /// </summary>
            /// <value>The achievement compatible.</value>
            public BoolFilterResult AchievementCompatible { get; set; }

            /// <summary>
            /// Gets or sets the is selected.
            /// </summary>
            /// <value>The is selected.</value>
            public BoolFilterResult IsSelected { get; set; }

            /// <summary>
            /// Gets or sets the name.
            /// </summary>
            /// <value>The name.</value>
            public IList<NameFilterResult> Name { get; set; }

            /// <summary>
            /// Gets or sets the remote ids.
            /// </summary>
            /// <value>The remote ids.</value>
            public IList<NameFilterResult> RemoteIds { get; set; }

            /// <summary>
            /// Gets or sets the source.
            /// </summary>
            /// <value>The source.</value>
            public IList<SourceTypeResult> Source { get; set; }

            /// <summary>
            /// Gets or sets the version.
            /// </summary>
            /// <value>The version.</value>
            public IList<VersionTypeResult> Version { get; set; }

            #endregion Properties
        }

        #endregion Structs
    }
}
