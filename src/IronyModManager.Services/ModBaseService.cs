// ***********************************************************************
// Assembly         : IronyModManager.Services
// Author           : Mario
// Created          : 04-07-2020
//
// Last Modified By : Mario
// Last Modified On : 05-18-2026
// ***********************************************************************
// <copyright file="ModBaseService.cs" company="Mario">
//     Mario
// </copyright>
// <summary></summary>
// ***********************************************************************

using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using AutoMapper;
using IronyModManager.DI;
using IronyModManager.IO.Common;
using IronyModManager.IO.Common.Mods;
using IronyModManager.IO.Common.Readers;
using IronyModManager.Models.Common;
using IronyModManager.Parser.Common.Mod;
using IronyModManager.Parser.Common.Parsers;
using IronyModManager.Parser.Common.Parsers.Models;
using IronyModManager.Services.Common;
using IronyModManager.Services.Resolver;
using IronyModManager.Shared;
using IronyModManager.Shared.Cache;
using IronyModManager.Shared.Models;
using IronyModManager.Storage.Common;
using NaturalSort.Extension;
using ValueType = IronyModManager.Shared.Models.ValueType;

namespace IronyModManager.Services
{
    /// <summary>
    /// Class ModBaseService.
    /// Implements the <see cref="IronyModManager.Services.BaseService" />
    /// </summary>
    /// <seealso cref="IronyModManager.Services.BaseService" />
    public abstract partial class ModBaseService(
        ICache cache,
        IEnumerable<IDefinitionInfoProvider> definitionInfoProviders,
        IReader reader,
        IModWriter modWriter,
        IModParser modParser,
        IGameService gameService,
        IStorageProvider storageProvider,
        IMapper mapper) : BaseService(storageProvider, mapper)
    {
        #region Fields

        /// <summary>
        /// All mods cache key
        /// </summary>
        protected const string AllModsCacheKey = "AllMods";

        /// <summary>
        /// The clean variables pattern
        /// </summary>
        protected const string CleanVariablesPattern = @"[^\w\s\@=.,_]";

        /// <summary>
        /// The math expression close
        /// </summary>
        protected const string MathExpressionClose = "]";

        /// <summary>
        /// The math expression open
        /// </summary>
        protected const string MathExpressionOpen = "@[";

        /// <summary>
        /// The maximum mods to process
        /// </summary>
        protected const int MaxModsToProcess = 4;

        /// <summary>
        /// The mods cache prefix
        /// </summary>
        protected const string ModsCacheRegion = "Mods";

        /// <summary>
        /// The patch collection name
        /// </summary>
        protected const string PatchCollectionName = CollectionPatch.Prefix;

        /// <summary>
        /// The regular mods cache key
        /// </summary>
        protected const string RegularModsCacheKey = "RegularMods";

        /// <summary>
        /// The math regex
        /// </summary>
        protected static readonly Regex MathRegex = new(@"@\[\s*([\s\S]+?)\s*\]", RegexOptions.Compiled | RegexOptions.IgnoreCase);

        /// <summary>
        /// The variable match regex
        /// </summary>
        protected static readonly Regex VarMatchRegex = new(@"@\S+", RegexOptions.Compiled | RegexOptions.IgnoreCase);

        /// <summary>
        /// The path resolver
        /// </summary>
        protected readonly IGameRootPathResolver PathResolver = new GameRootPathResolver();

        #endregion Fields

        #region Properties

        /// <summary>
        /// Gets the cache.
        /// </summary>
        /// <value>The cache.</value>
        protected ICache Cache { get; } = cache;

        /// <summary>
        /// Gets the definition information providers.
        /// </summary>
        /// <value>The definition information providers.</value>
        protected IEnumerable<IDefinitionInfoProvider> DefinitionInfoProviders { get; } = definitionInfoProviders;

        /// <summary>
        /// Gets the game service.
        /// </summary>
        /// <value>The game service.</value>
        protected IGameService GameService { get; } = gameService;

        /// <summary>
        /// Gets the mod parser.
        /// </summary>
        /// <value>The mod parser.</value>
        protected IModParser ModParser { get; } = modParser;

        /// <summary>
        /// Gets the mod writer.
        /// </summary>
        /// <value>The mod writer.</value>
        protected IModWriter ModWriter { get; } = modWriter;

        /// <summary>
        /// Gets the reader.
        /// </summary>
        /// <value>The reader.</value>
        protected IReader Reader { get; } = reader;

        #endregion Properties

        #region Methods

        /// <summary>
        /// Checks if mod should be locked.
        /// </summary>
        /// <param name="game">The game.</param>
        /// <param name="mod">The mod.</param>
        /// <returns>bool.</returns>
        protected virtual bool CheckIfModShouldBeLocked(IGame game, IMod mod)
        {
            if (game != null && mod != null)
            {
                var fullPath = mod.FullPath ?? string.Empty;
                return IsPatchModInternal(mod.Name) || (mod.Source == ModSource.Local &&
                                                        (fullPath.EndsWith(Shared.Constants.ZipExtension, StringComparison.OrdinalIgnoreCase) || fullPath.EndsWith(Shared.Constants.BinExtension, StringComparison.OrdinalIgnoreCase)) &&
                                                        (fullPath.StartsWith(game.UserDirectory) || !string.IsNullOrEmpty(game.CustomModDirectory) && fullPath.StartsWith(game.CustomModDirectory)));
            }

            return false;
        }

        /// <summary>
        /// Copies the definition.
        /// </summary>
        /// <param name="definition">The definition.</param>
        /// <returns>IDefinition.</returns>
        protected virtual IDefinition CopyDefinition(IDefinition definition)
        {
            var clone = DIResolver.Get<IObjectClone>();
            return clone.CloneDefinition(definition, true);
        }

        /// <summary>
        /// Keeps an expected inline rejection in the ordinary invalid-file diagnostics.
        /// </summary>
        protected virtual IDefinition CreateInlineFailure(IDefinition source, string target, ScriptParseException failure)
        {
            var invalid = CopyDefinition(source);
            invalid.ValueType = ValueType.Invalid;
            invalid.ContainsInlineIdentifier = false;
            invalid.Code = invalid.OriginalCode = source.OriginalCode ?? source.Code;
            invalid.ErrorLine = failure.Error.Line;
            invalid.ErrorColumn = failure.Error.Column;
            var reason = failure.Message;
            if (reason.Length > 1024)
            {
                reason = reason[..1024] + "...";
            }

            invalid.ErrorMessage = $"Inline script {target} could not be processed from mod {source.ModName}. {reason} Processing of {source.File} was skipped.";
            return invalid;
        }

        /// <summary>
        /// Preserves a rejection detected by the subsequent ParserManager stage.
        /// </summary>
        protected virtual ScriptParseException GetInlineParseFailure(IEnumerable<IDefinition> definitions)
        {
            var invalid = definitions?.FirstOrDefault(p => p.ValueType == ValueType.Invalid);
            if (invalid == null)
            {
                return null;
            }

            var error = DIResolver.Get<IScriptError>();
            error.Message = invalid.ErrorMessage;
            error.Line = invalid.ErrorLine;
            error.Column = invalid.ErrorColumn;
            return new ScriptParseException(error);
        }

        /// <summary>
        /// delete descriptors internal as an asynchronous operation.
        /// </summary>
        /// <param name="mods">The mods.</param>
        /// <returns><c>true</c> if deleted, <c>false</c> otherwise.</returns>
        protected virtual async Task<bool> DeleteDescriptorsInternalAsync(IEnumerable<IMod> mods)
        {
            var game = GameService.GetSelected();
            if (game != null && mods?.Count() > 0)
            {
                var targets = mods.ToList();
                using var compatibility = ProtectDescriptorLocations(game, targets);
                var tasks = new List<Task>();
                foreach (var item in targets)
                {
                    var task = ModWriter.DeleteDescriptorAsync(new ModWriterParameters { Mod = item, RootDirectory = game.UserDirectory });
                    tasks.Add(task);
                }

                await Task.WhenAll(tasks);
                Cache.Invalidate(new CacheInvalidateParameters { Region = ModsCacheRegion, Prefix = game.Type, Keys = [GetModsCacheKey(true), GetModsCacheKey(false)] });
                return true;
            }

            return false;
        }

        /// <summary>
        /// Evaluates the definition priority internal.
        /// </summary>
        /// <param name="definitions">The definitions.</param>
        /// <param name="forceFios">if set to <c>true</c> [force fios].</param>
        /// <returns>IPriorityDefinitionResult.</returns>
        protected virtual IPriorityDefinitionResult EvalDefinitionPriorityInternal(IEnumerable<IDefinition> definitions, bool forceFios = false)
        {
            // We're expecting properly ordered definitions based on load order.
            // In case of game being included this should be done by the calling method as well,
            // though there should not be any problems since it's all based on a list of strings modOrder.IndexOf(modName).
            // And the game is never a mod. If this changes this is going to be bad for me.
            var game = GameService.GetSelected();
            var result = GetModelInstance<IPriorityDefinitionResult>();
            var noProvider = false;
            if (game != null && definitions?.Count() > 1)
            {
                var provider = DefinitionInfoProviders.FirstOrDefault(p => p.CanProcess(game.Type) && p.IsFullyImplemented);
                noProvider = provider == null;
                if (!noProvider)
                {
                    // Handle localizations differently
                    var file = definitions.FirstOrDefault()!.File ?? string.Empty;
                    if (file.StartsWith(Shared.Constants.LocalizationDirectory))
                    {
                        IEnumerable<IDefinition> filtered = null;
                        if (definitions.Any(p => p.FileCI.Contains(Shared.Constants.LocalizationReplaceDirectory, StringComparison.OrdinalIgnoreCase)))
                        {
                            var replaceDefinitions = definitions.Where(p => p.FileCI.Contains(Shared.Constants.LocalizationReplaceDirectory, StringComparison.OrdinalIgnoreCase));
                            if (replaceDefinitions.GroupBy(p => p.CustomPriorityOrder).Count() == 1)
                            {
                                filtered = [.. replaceDefinitions];
                            }
                            else
                            {
                                var topPriority = replaceDefinitions.MaxBy(p => p.CustomPriorityOrder)!.CustomPriorityOrder;
                                filtered = replaceDefinitions.Where(p => p.CustomPriorityOrder == topPriority);
                            }
                        }
                        else
                        {
                            if (definitions.GroupBy(p => p.CustomPriorityOrder).Count() == 1)
                            {
                                filtered = [.. definitions];
                            }
                            else
                            {
                                var topPriority = definitions.MaxBy(p => p.CustomPriorityOrder)!.CustomPriorityOrder;
                                filtered = definitions.Where(p => p.CustomPriorityOrder == topPriority);
                            }
                        }

                        var uniqueDefinitions = filtered.GroupBy(p => p.ModName).Select(p => p.OrderBy(f => Path.GetFileNameWithoutExtension(f.File), StringComparer.Ordinal).Last());
                        switch (uniqueDefinitions.Count())
                        {
                            case 1:
                            {
                                var definition = uniqueDefinitions.FirstOrDefault(p => !p.IsFromGame);
                                result.DefinitionOrder = definition != null ? [.. uniqueDefinitions.Where(p => !p.IsFromGame).Union(uniqueDefinitions.Where(p => p.IsFromGame))] : uniqueDefinitions.ToList();
                                definition ??= uniqueDefinitions.FirstOrDefault();
                                result.Definition = definition;
                                result.FileName = definition!.File;
                                break;
                            }
                            case > 1:
                            {
                                var modDefinitions = uniqueDefinitions.Where(p => !p.IsFromGame);
                                if (!modDefinitions.Any())
                                {
                                    definitions = uniqueDefinitions;
                                }

                                var order = modDefinitions.OrderBy(p => Path.GetFileNameWithoutExtension(p.File), StringComparer.Ordinal);
                                var definition = order.Last();
                                result.Definition = definition;
                                result.FileName = definition.File;
                                var reverse = new List<IDefinition>([.. order]);
                                reverse.Reverse();
                                result.DefinitionOrder = reverse;
                                break;
                            }
                        }
                    }
                    else
                    {
                        var validDefinitions = definitions.Where(p => p.ExistsInLastFile).ToList();
                        if (validDefinitions.Any(d => !string.IsNullOrWhiteSpace(d.VirtualPath)))
                        {
                            validDefinitions = [.. definitions.Where(d => !string.IsNullOrWhiteSpace(d.VirtualPath))];
                        }

                        switch (validDefinitions.Count)
                        {
                            case 1:
                                result.Definition = validDefinitions.FirstOrDefault();
                                result.DefinitionOrder = [.. validDefinitions];

                                // If it's the only valid one assume load order is responsible
                                result.PriorityType = DefinitionPriorityType.ModOrder;
                                result.FileName = validDefinitions.FirstOrDefault()!.File;
                                break;
                            case > 1:
                            {
                                var definitionEvals = new List<DefinitionEval>();
                                var isFios = false;

                                var overrideSkipped = false;
                                isFios = forceFios || provider.DefinitionUsesFIOSRules(validDefinitions.First());
                                foreach (var item in validDefinitions)
                                {
                                    var fileName = isFios
                                        ? item.AdditionalFileNames.OrderBy(Path.GetFileNameWithoutExtension, StringComparer.Ordinal).First()
                                        : item.AdditionalFileNames.OrderBy(Path.GetFileNameWithoutExtension, StringComparer.Ordinal).Last();
                                    var hasOverrides = validDefinitions.Any(p => !p.IsCustomPatch && p.Dependencies != null && p.Dependencies.Any(d => d.Equals(item.ModName)) &&
                                                                                 (isFios
                                                                                     ? p.AdditionalFileNames.OrderBy(Path.GetFileNameWithoutExtension, StringComparer.Ordinal).First().Equals(fileName)
                                                                                     : p.AdditionalFileNames.OrderBy(Path.GetFileNameWithoutExtension, StringComparer.Ordinal).Last().Equals(fileName)));
                                    if (hasOverrides)
                                    {
                                        overrideSkipped = true;
                                        continue;
                                    }

                                    definitionEvals.Add(new DefinitionEval { Definition = item, FileName = fileName });
                                }

                                var uniqueDefinitions = isFios
                                    ? [.. definitionEvals.GroupBy(p => p.Definition.ModName).Select(p => p.OrderBy(f => Path.GetFileNameWithoutExtension(f.FileName), StringComparer.Ordinal).First())]
                                    : definitionEvals.GroupBy(p => p.Definition.ModName).Select(p => p.OrderBy(f => Path.GetFileNameWithoutExtension(f.FileName), StringComparer.Ordinal).Last()).ToList();

                                // Filter out game definitions which might have the same filename
                                var filteredGameDefinitions = false;
                                var gameDefinitions = uniqueDefinitions.GroupBy(p => p.FileNameCI).Where(p => p.Any(a => a.Definition.IsFromGame) && p.Count() > 1).SelectMany(p => p.Where(w => w.Definition.IsFromGame));
                                if (gameDefinitions.Any())
                                {
                                    filteredGameDefinitions = true;
                                    foreach (var gameDef in gameDefinitions)
                                    {
                                        uniqueDefinitions.Remove(gameDef);
                                    }
                                }

                                switch (uniqueDefinitions.Count)
                                {
                                    case 1 when overrideSkipped || filteredGameDefinitions:
                                    {
                                        var definition = definitionEvals.FirstOrDefault(p => !p.Definition.IsFromGame);
                                        result.DefinitionOrder = definition != null
                                            ? definitionEvals.Where(p => !p.Definition.IsFromGame).Union(uniqueDefinitions.Where(p => p.Definition.IsFromGame)).Select(p => p.Definition).ToList()
                                            : [.. definitionEvals.Select(p => p.Definition)];
                                        definition ??= definitionEvals.FirstOrDefault();
                                        result.Definition = definition!.Definition;
                                        result.FileName = definition.FileName;
                                        if (overrideSkipped)
                                        {
                                            result.PriorityType = DefinitionPriorityType.ModOverride;
                                        }
                                        else if (filteredGameDefinitions)
                                        {
                                            result.PriorityType = DefinitionPriorityType.ModOrder;
                                        }

                                        break;
                                    }

                                    // Has same filenames?
                                    case > 1 when uniqueDefinitions.GroupBy(p => p.FileNameCI).Count() == 1:
                                    {
                                        if (uniqueDefinitions.Any(p => p.Definition.IsCustomPatch))
                                        {
                                            var definition = uniqueDefinitions.FirstOrDefault(p => p.Definition.IsCustomPatch);
                                            result.Definition = definition!.Definition;
                                            result.FileName = definition.FileName;
                                            result.DefinitionOrder = [.. uniqueDefinitions.Where(p => !p.Definition.IsCustomPatch).Union(uniqueDefinitions.Where(p => p.Definition.IsCustomPatch)).Select(p => p.Definition)];
                                        }
                                        else
                                        {
                                            var definition = uniqueDefinitions.Last();
                                            result.Definition = definition.Definition;
                                            result.FileName = definition.FileName;
                                            var reverse = new List<DefinitionEval>(uniqueDefinitions);
                                            reverse.Reverse();
                                            result.DefinitionOrder = [.. reverse.Select(p => p.Definition)];
                                        }

                                        result.PriorityType = DefinitionPriorityType.ModOrder;

                                        break;
                                    }

                                    // Using FIOS or LIOS?
                                    case > 1 when isFios:
                                    {
                                        var ordered = uniqueDefinitions.GroupBy(p => p.FileName).Select(p => p.LastOrDefault()).OrderBy(p => Path.GetFileNameWithoutExtension(p?.FileName), StringComparer.Ordinal);
                                        var definition = ordered.First();
                                        result.Definition = definition.Definition;
                                        result.FileName = definition.FileName;
                                        result.PriorityType = DefinitionPriorityType.FIOS;
                                        result.DefinitionOrder = [.. ordered.Select(p => p.Definition)];
                                        break;
                                    }
                                    case > 1:
                                    {
                                        var ordered = uniqueDefinitions.GroupBy(p => p.FileName).Select(p => p.LastOrDefault()).OrderBy(p => Path.GetFileNameWithoutExtension(p?.FileName), StringComparer.Ordinal);
                                        var definition = ordered.Last();
                                        result.Definition = definition.Definition;
                                        result.FileName = definition.FileName;
                                        result.PriorityType = DefinitionPriorityType.LIOS;
                                        result.DefinitionOrder = [.. ordered.Select(p => p.Definition)];
                                        break;
                                    }
                                }

                                break;
                            }
                        }
                    }
                }
            }

            if (result.Definition == null)
            {
                IEnumerable<IDefinition> ordered = null;
                if (definitions != null)
                {
                    ordered = definitions.Where(p => !p.IsFromGame).Union(definitions.Where(p => p.IsFromGame));
                }

                var definition = definitions?.FirstOrDefault(p => !p.IsFromGame);
                if (definition == null && (definitions?.Any()).GetValueOrDefault())
                {
                    definition = definitions!.FirstOrDefault();
                    ordered = [.. definitions];
                }

                result.Definition = definition;
                result.FileName = definition?.File;
                result.DefinitionOrder = ordered;
                if (noProvider)
                {
                    result.PriorityType = DefinitionPriorityType.NoProvider;
                }
            }

            return result;
        }

        /// <summary>
        /// Evaluates the patch name path.
        /// </summary>
        /// <param name="game">The game.</param>
        /// <param name="patchName">Name of the patch.</param>
        /// <param name="modDirectoryRootPath">The mod directory root path.</param>
        /// <returns>System.String.</returns>
        protected virtual string EvaluatePatchNamePath(IGame game, string patchName, string modDirectoryRootPath = Shared.Constants.EmptyParam)
        {
            if (string.IsNullOrWhiteSpace(modDirectoryRootPath))
            {
                modDirectoryRootPath = GetModDirectoryRootPath(game);
            }

            modDirectoryRootPath = modDirectoryRootPath.StandardizeDirectorySeparator();
            var patchNamePath = GetPatchModDirectory(game, patchName).StandardizeDirectorySeparator();
            if (Path.GetDirectoryName(patchNamePath)!.Equals(modDirectoryRootPath))
            {
                patchNamePath = patchName;
            }

            return patchNamePath;
        }

        /// <summary>
        /// Generates the name of the collection patch.
        /// </summary>
        /// <param name="collectionName">Name of the collection.</param>
        /// <returns>System.String.</returns>
        protected virtual string GenerateCollectionPatchName(string collectionName)
        {
            // Legacy callers with only a name must resolve the stored link too.
            var type = GameService.GetSelected()?.Type;
            var rows = StorageProvider.CollectionLinks().Where(c => c.Game == type && c.Name == collectionName).ToArray();
            if (rows.Length != 1 || !CollectionPatch.Valid(rows[0].Patch))
                throw new InvalidDataException("Unknown or ambiguous collection patch.");
            return rows[0].Patch;
        }

        /// <summary>
        /// Generates the patch mod descriptor.
        /// </summary>
        /// <param name="allMods">All mods.</param>
        /// <param name="game">The game.</param>
        /// <param name="patchName">Name of the patch.</param>
        /// <returns>IMod.</returns>
        protected virtual IMod GeneratePatchModDescriptor(IEnumerable<IMod> allMods, IGame game, string patchName)
        {
            var mod = DIResolver.Get<IMod>();
            mod.DescriptorFile = game.ModDescriptorType == ModDescriptorType.DescriptorMod
                ? $"{Shared.Constants.ModDirectory}/{patchName}{Shared.Constants.ModExtension}"
                : $"{Shared.Constants.JsonModDirectory}/{patchName}{Shared.Constants.JsonExtension}";
            mod.FileName = GetPatchModDirectory(game, patchName).Replace("\\", "/");
            mod.Name = patchName;
            mod.Source = ModSource.Local;
            var version = GameService.GetVersion(game);
            if (!string.IsNullOrWhiteSpace(version))
            {
                mod.Version = version;
            }
            else
            {
                mod.Version = allMods.MaxBy(p => p.VersionData) != null ? allMods.MaxBy(p => p.VersionData)!.Version : string.Empty;
            }

            mod.Tags = ["Fixes"];
            mod.IsValid = true;
            mod.FullPath = mod.FileName.StandardizeDirectorySeparator();
            mod.Game = game.Type;
            return mod;
        }

        /// <summary>
        /// Gets all mod collections internal.
        /// </summary>
        /// <returns>IEnumerable&lt;IModCollection&gt;.</returns>
        protected virtual IEnumerable<IModCollection> GetAllModCollectionsInternal()
        {
            var game = GameService.GetSelected();
            if (game == null)
            {
                return [];
            }

            var collections = StorageProvider.GetModCollections().Where(s => s.Game.Equals(game.Type));
            if (collections.Any())
            {
                return collections.OrderBy(p => p.Name, StringComparer.OrdinalIgnoreCase.WithNaturalSort());
            }

            return [];
        }

        /// <summary>
        /// Gets the installed, file-backed members of a persisted collection.
        /// </summary>
        /// <param name="mods">The mods.</param>
        /// <param name="collectionName">Name of the collection.</param>
        /// <returns>IEnumerable&lt;IMod&gt;.</returns>
        protected virtual IEnumerable<IMod> GetFileBackedCollectionMods(IEnumerable<IMod> mods = null,
            string collectionName = Shared.Constants.EmptyParam)
        {
            var installedMods = (mods ?? GetInstalledModsInternal(GameService.GetSelected(), false))
                .Where(p => !p.IsVirtual).ToList();
            var collectionMods = new List<IMod>();
            var collection = GetModCollectionInternal(collectionName);
            if (collection != null)
            {
                var descriptors = collection.Mods?.ToList() ?? [];
                var paths = collection.ModPaths?.ToList() ?? [];
                var modsByDescriptor = installedMods
                    .Where(p => !string.IsNullOrWhiteSpace(p.DescriptorFile))
                    .GroupBy(p => p.DescriptorFile, StringComparer.OrdinalIgnoreCase)
                    .ToDictionary(p => p.Key, p => p.First(), StringComparer.OrdinalIgnoreCase);
                var modsByPath = installedMods
                    .Where(p => !string.IsNullOrWhiteSpace(p.FullPath))
                    .GroupBy(p => p.FullPath, StringComparer.OrdinalIgnoreCase)
                    .ToDictionary(p => p.Key, p => p.First(), StringComparer.OrdinalIgnoreCase);
                for (var index = 0; index < descriptors.Count; index++)
                {
                    var descriptor = descriptors[index];
                    modsByDescriptor.TryGetValue(descriptor ?? string.Empty, out var mod);
                    if (mod == null && paths.Count == descriptors.Count)
                    {
                        modsByPath.TryGetValue(paths[index] ?? string.Empty, out mod);
                    }

                    if (mod != null)
                    {
                        collectionMods.Add(mod);
                    }
                }
            }

            return collectionMods;
        }

        /// <summary>
        /// Gets the persisted descriptor order for a collection, including unavailable members.
        /// </summary>
        /// <param name="collectionName">Name of the collection.</param>
        /// <returns>The persisted descriptor order.</returns>
        protected virtual IReadOnlyList<string> GetPersistedCollectionModDescriptors(
            string collectionName = Shared.Constants.EmptyParam)
        {
            return GetModCollectionInternal(collectionName)?.Mods?.ToList() ?? [];
        }

        private IModCollection GetModCollectionInternal(string collectionName)
        {
            var collections = GetAllModCollectionsInternal()?.ToList() ?? [];
            return !string.IsNullOrWhiteSpace(collectionName)
                ? collections.FirstOrDefault(p => p.Name.Equals(collectionName, StringComparison.OrdinalIgnoreCase))
                : collections.FirstOrDefault(p => p.IsSelected);
        }

        /// <summary>
        /// Gets the installed mods internal.
        /// </summary>
        /// <param name="game">The game.</param>
        /// <param name="ignorePatchMods">if set to <c>true</c> [ignore patch mods].</param>
        /// <returns>IEnumerable&lt;IMod&gt;.</returns>
        protected virtual IEnumerable<IMod> GetInstalledModsInternal(string game, bool ignorePatchMods)
        {
            return GetInstalledModsInternal(GameService.Get().FirstOrDefault(p => p.Type.Equals(game)), ignorePatchMods);
        }

        /// <summary>
        /// Gets the installed mods internal.
        /// </summary>
        /// <param name="game">The game.</param>
        /// <param name="ignorePatchMods">if set to <c>true</c> [ignore patch mods].</param>
        /// <returns>IEnumerable&lt;IMod&gt;.</returns>
        /// <exception cref="System.ArgumentNullException"></exception>
        protected virtual IEnumerable<IMod> GetInstalledModsInternal(IGame game, bool ignorePatchMods) =>
            ReadInstalledModsInternal(game, ignorePatchMods, useCache: true);

        protected IEnumerable<IMod> ReadInstalledModsInternal(IGame game, bool ignorePatchMods, bool useCache) =>
            ReadInstalledModsInternal(game, ignorePatchMods, useCache, null);

        private protected IEnumerable<IMod> ReadInstalledModsInternal(IGame game, bool ignorePatchMods, bool useCache, DescriptorCatalog catalog)
        {
            ArgumentNullException.ThrowIfNull(game);

            var mods = useCache ? Cache.Get<IEnumerable<IMod>>(new CacheGetParameters { Region = ModsCacheRegion, Prefix = game.Type, Key = GetModsCacheKey(ignorePatchMods) }) : null;
            if (mods != null)
            {
                return mods;
            }
            else if (!game.HasDescriptorFiles)
            {
                var sources = ReadSourceMods(game, ignorePatchMods, catalog);
                if (useCache)
                {
                    Cache.Set(new CacheAddParameters<IEnumerable<IMod>> { Region = ModsCacheRegion, Prefix = game.Type, Key = GetModsCacheKey(ignorePatchMods), Value = sources });
                }
                return sources;
            }
            else
            {
                var result = new ConcurrentBag<IMod>();
                var aliases = StorageProvider.GetModAliases()?.Where(p => p.Game.Equals(game.Type, StringComparison.OrdinalIgnoreCase)).ToList() ?? [];
                var directory = Path.Combine(game.UserDirectory, Shared.Constants.ModDirectory);
                var installedMods = catalog == null ? Reader.Read(directory) : Reader.DescriptorInventory(directory);
                if (installedMods?.Count() > 0)
                {
                    var args = new ModParserArgs { BaseSteamDirectory = game.BaseSteamGameDirectory, IsProton = !string.IsNullOrWhiteSpace(game.LinuxProtonVersion), SteamAppId = game.SteamAppId };
                    installedMods.Where(p => p.Content.Any()).AsParallel().WithDegreeOfParallelism(MaxModsToProcess).ForAll(installedMod =>
                    {
                        IMod Parse() => Mapper.Map<IMod>(ModParser.Parse(installedMod.Content, MapDescriptorModType(game.ModDescriptorType), args));
                        string digest = null;
                        var mod = catalog == null ? Parse() : catalog.Parse(installedMod, Parse, out digest);
                        if (ignorePatchMods && IsPatchModInternal(mod))
                        {
                            return;
                        }

                        mod.Name = string.IsNullOrWhiteSpace(mod.Name) ? string.Empty : mod.Name;
                        mod.Version = string.IsNullOrWhiteSpace(mod.Version) ? string.Empty : mod.Version;
                        mod.IsLocked = installedMod.IsReadOnly;
                        mod.DescriptorFile = $"{Shared.Constants.ModDirectory}/{installedMod.FileName}";
                        mod.Source = GetModSource(installedMod);
                        if (mod.Source == ModSource.Paradox)
                        {
                            mod.RemoteId = GetPdxModId(installedMod.FileName);
                        }

                        if (catalog != null)
                        {
                            catalog.Bind(Reader, mod);
                        }
                        else if (string.IsNullOrWhiteSpace(mod.FileName))
                        {
                            mod.FileName = string.Empty;
                            mod.FullPath = string.Empty;
                        }
                        else
                        {
                            if (Path.IsPathFullyQualified(mod.FileName))
                            {
                                mod.FullPath = mod.FileName.StandardizeDirectorySeparator();
                            }
                            else
                            {
                                // Check user directory and workshop directory.
                                var userDirectoryMod = new List<string> { Path.Combine(game.CustomModDirectory, mod.FileName), Path.Combine(game.UserDirectory, mod.FileName) }.GroupBy(p => p).Select(p => p.First());
                                var workshopDirectoryMod = game.WorkshopDirectory.Select(p => Path.Combine(p, mod.FileName)).GroupBy(p => p).Select(p => p.First());
                                if (userDirectoryMod.Any(p => File.Exists(p) || Directory.Exists(p)))
                                {
                                    mod.FullPath = userDirectoryMod.FirstOrDefault(p => File.Exists(p) || Directory.Exists(p)).StandardizeDirectorySeparator();
                                }
                                else if (workshopDirectoryMod.Any(p => File.Exists(p) || Directory.Exists(p)))
                                {
                                    mod.FullPath = workshopDirectoryMod.FirstOrDefault(p => File.Exists(p) || Directory.Exists(p)).StandardizeDirectorySeparator();
                                }
                            }
                        }

                        // Validate if path exists
                        if (catalog == null) mod.IsValid = File.Exists(mod.FullPath) || Directory.Exists(mod.FullPath);
                        mod.Game = game.Type;
                        mod.NameOverride = aliases.FirstOrDefault(p => p.DescriptorFile.Equals(mod.DescriptorFile, StringComparison.OrdinalIgnoreCase))?.NameOverride;
                        catalog?.Observe(installedMod, digest, mod);
                        result.Add(mod);
                    });
                }

                catalog?.Confirm(Reader.DescriptorInventory(directory), installedMods);
                if (useCache)
                {
                    Cache.Set(new CacheAddParameters<IEnumerable<IMod>> { Region = ModsCacheRegion, Prefix = game.Type, Key = GetModsCacheKey(ignorePatchMods), Value = [.. result] });
                }
                return result;
            }
        }

        /// <summary>
        /// Applies the stored presentation override without changing canonical mod metadata.
        /// </summary>
        protected virtual void ApplyDisplayNameOverride(IMod mod)
        {
            if (mod == null || string.IsNullOrWhiteSpace(mod.Game) || string.IsNullOrWhiteSpace(mod.DescriptorFile))
            {
                return;
            }

            mod.NameOverride = StorageProvider.GetModAliases()?.FirstOrDefault(p =>
                p.Game.Equals(mod.Game, StringComparison.OrdinalIgnoreCase) &&
                p.DescriptorFile.Equals(mod.DescriptorFile, StringComparison.OrdinalIgnoreCase))?.NameOverride;
        }

        /// <summary>
        /// Gets the mod directory root path.
        /// </summary>
        /// <param name="game">The game.</param>
        /// <returns>System.String.</returns>
        protected virtual string GetModDirectoryRootPath(IGame game)
        {
            return !string.IsNullOrWhiteSpace(game.CustomModDirectory) ? game.CustomModDirectory : Path.Combine(game.UserDirectory, Shared.Constants.ModDirectory);
        }

        /// <summary>
        /// Constructs the mods cache key.
        /// </summary>
        /// <param name="regularMods">if set to <c>true</c> [regular mods].</param>
        /// <returns>System.String.</returns>
        protected virtual string GetModsCacheKey(bool regularMods)
        {
            return regularMods ? RegularModsCacheKey : AllModsCacheKey;
        }

        /// <summary>
        /// Gets the mod source.
        /// </summary>
        /// <param name="fileInfo">The file information.</param>
        /// <returns>ModSource.</returns>
        protected virtual ModSource GetModSource(IFileInfo fileInfo)
        {
            if (fileInfo.FileName.Contains(Constants.Paradox_mod_id))
            {
                return ModSource.Paradox;
            }
            else if (fileInfo.FileName.Contains(Constants.Steam_mod_id))
            {
                return ModSource.Steam;
            }

            return ModSource.Local;
        }

        /// <summary>
        /// Gets the patch mod directory.
        /// </summary>
        /// <param name="game">The game.</param>
        /// <param name="patchOrMergeName">Name of the patch or merge.</param>
        /// <returns>System.String.</returns>
        protected virtual string GetPatchModDirectory(IGame game, string patchOrMergeName)
        {
            var path = Path.Combine(game.UserDirectory, Shared.Constants.ModDirectory, patchOrMergeName);
            path = path.StandardizeDirectorySeparator();
            var parameters = new ModWriterParameters { Path = path };
            if (!ModWriter.ModDirectoryExists(parameters) && !string.IsNullOrWhiteSpace(game.CustomModDirectory))
            {
                path = Path.Combine(game.CustomModDirectory, patchOrMergeName).StandardizeDirectorySeparator();
            }

            return path;
        }

        /// <summary>
        /// Gets the patch mod directory.
        /// </summary>
        /// <param name="game">The game.</param>
        /// <param name="modCollection">The mod collection.</param>
        /// <returns>System.String.</returns>
        protected virtual string GetPatchModDirectory(IGame game, IModCollection modCollection)
        {
            return GetPatchModDirectory(game, CollectionPatch.Leaf(modCollection));
        }

        /// <summary>
        /// Proves that a file registers the patch with this folder name. After a move it can still hold the old path.
        /// </summary>
        /// <param name="game">The game.</param>
        /// <param name="leaf">The folder name of the patch.</param>
        /// <param name="file">The registration file.</param>
        /// <param name="gone">If set to <c>true</c>, the patch folder does not exist, so the file must not name one that does.</param>
        /// <param name="attributes">The attributes of the file.</param>
        /// <returns>The proof of the file that was read.</returns>
        protected DescriptorProof ReadPatchRegistration(IGame game, string leaf, string file, bool gone, out FileAttributes attributes)
        {
            var proof = ReadPatchDescriptor(file, out var text, out attributes);
            var parsed = Mapper.Map<IMod>(ModParser.Parse(text.Split('\n'), MapDescriptorModType(game.ModDescriptorType), new ModParserArgs()));
            if (parsed.Name != leaf || string.IsNullOrEmpty(parsed.FileName)) throw new IOException();
            var target = Path.TrimEndingDirectorySeparator(Path.GetFullPath(parsed.FileName, game.UserDirectory));
            if (Path.GetFileName(target) != leaf || gone && Directory.Exists(target)) throw new IOException();
            return proof;
        }

        /// <summary>
        /// Reads a descriptor of a patch together with the proof of the exact file.
        /// </summary>
        /// <param name="file">The file.</param>
        /// <param name="text">The text.</param>
        /// <param name="attributes">The attributes.</param>
        /// <returns>The proof of the file that was read.</returns>
        protected DescriptorProof ReadPatchDescriptor(string file, out string text, out FileAttributes attributes)
        {
            using var stream = new PatchCompatibility().OpenReportInput(file);
            if (stream.Length > 4194304) throw new IOException();
            text = DescriptorProof.Read(file, out var proof);
            if (proof == null) throw new IOException();
            using var pin = proof.Pin(file);
            attributes = pin.Attributes;
            return proof;
        }

        protected IDisposable ProtectDescriptorLocations(IGame game, IEnumerable<IMod> mods, bool requireStandardRoot = false) =>
            new PatchCompatibility().Acquire([.. GetDescriptorPatchTargets(game, mods, requireStandardRoot)]);

        protected IReadOnlyCollection<PatchTarget> GetDescriptorPatchTargets(IGame game, IEnumerable<IMod> mods, bool requireStandardRoot = false)
        {
            var standardRoot = Path.Combine(game.UserDirectory, Shared.Constants.ModDirectory).StandardizeDirectorySeparator();
            var effectiveRoot = GetModDirectoryRootPath(game).StandardizeDirectorySeparator();
            var comparison = OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;
            var paths = new List<string>();
            foreach (var mod in mods)
            {
                if (!string.IsNullOrWhiteSpace(mod.DescriptorFile))
                {
                    var descriptor = mod.DescriptorFile.StandardizeDirectorySeparator();
                    var parent = Path.GetDirectoryName(descriptor);
                    if (string.Equals(parent, Shared.Constants.ModDirectory, comparison) ||
                        string.Equals(parent, Shared.Constants.JsonModDirectory, comparison))
                    {
                        paths.Add(GetPatchModDirectory(game, Path.GetFileNameWithoutExtension(descriptor)));
                    }
                }
                if (!string.IsNullOrWhiteSpace(mod.FullPath))
                {
                    foreach (var root in new[] { standardRoot, effectiveRoot }.Distinct())
                    {
                        var modPath = mod.FullPath.StandardizeDirectorySeparator();
                        if (!Path.IsPathFullyQualified(modPath))
                        {
                            continue;
                        }
                        var relative = Path.GetRelativePath(root, modPath);
                        if (!Path.IsPathRooted(relative) && relative is not ("." or "..") &&
                            !relative.StartsWith(".." + Path.DirectorySeparatorChar, comparison))
                        {
                            var leaf = relative.Split(Path.DirectorySeparatorChar)[0];
                            var physicalTarget = Path.Combine(root, leaf);
                            paths.Add(File.Exists(physicalTarget) ? Path.Combine(root, Path.GetFileNameWithoutExtension(leaf)) : physicalTarget);
                        }
                    }
                }
            }
            // These folders are only read. A linked mod is checked at its real location. The descriptors are written into the
            // standard folder, so only a custom folder can do without permission to write.
            var written = Path.TrimEndingDirectorySeparator(standardRoot);
            return [.. GetPatchTargets(game, false, requireStandardRoot, [.. paths.Distinct()]).Select(target => target with
            {
                Source = true, ReadOnly = !string.Equals(target.Root, written, comparison)
            })];
        }

        protected IDisposable ProtectPatchLocations(IGame game, params string[] destinations) => ProtectPatchLocations(game, false, destinations);

        protected IDisposable ProtectPatchLocations(IGame game, bool inspectTree, params string[] destinations) =>
            ProtectPatchLocations(game, inspectTree, false, destinations);

        protected IDisposable ProtectPatchLocations(IGame game, bool inspectTree, bool requireStandardRoot, params string[] destinations) =>
            new PatchCompatibility().Acquire([.. GetPatchTargets(game, inspectTree, requireStandardRoot, destinations)]);

        protected IReadOnlyCollection<PatchTarget> GetPatchTargets(IGame game, bool inspectTree, bool requireStandardRoot, params string[] destinations)
        {
            var standardRoot = Path.TrimEndingDirectorySeparator(Path.Combine(game.UserDirectory, Shared.Constants.ModDirectory).StandardizeDirectorySeparator());
            var customRoot = string.IsNullOrWhiteSpace(game.CustomModDirectory) ? null : Path.TrimEndingDirectorySeparator(game.CustomModDirectory.StandardizeDirectorySeparator());
            var comparison = OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;
            var targets = new List<PatchTarget>();
            foreach (var destination in destinations)
            {
                var target = new PatchTarget(destination.StandardizeDirectorySeparator()) with { InspectTree = inspectTree };
                var usesStandardRoot = string.Equals(target.Root, standardRoot, comparison);
                if (!usesStandardRoot && !string.Equals(target.Root, customRoot, comparison))
                {
                    throw new PatchCompatibilityException();
                }
                targets.Add(target with { GameData = game.UserDirectory, ProvisionStandard = usesStandardRoot && requireStandardRoot });
                if (!usesStandardRoot)
                {
                    targets.Add(new PatchTarget(standardRoot, target.Leaf, OptionalRoot: !requireStandardRoot, InspectTree: inspectTree,
                        GameData: game.UserDirectory, ProvisionStandard: requireStandardRoot));
                }
                if (customRoot != null && !string.Equals(target.Root, customRoot, comparison))
                {
                    targets.Add(new PatchTarget(customRoot, target.Leaf, InspectTree: inspectTree, GameData: game.UserDirectory));
                }
            }
            return GuardStoredPatchLeaves(targets);
        }

        protected IReadOnlyCollection<PatchTarget> GuardStoredPatchLeaves(IEnumerable<PatchTarget> targets)
        {
            // Legacy service operations have no authority to adopt a patch that
            // was absent during enrollment. Check every possible physical root
            // while holding the lease, including cross-game references.
            var leaves = StorageProvider.CollectionLinks()?.Select(c => c.Patch).ToHashSet(StringComparer.OrdinalIgnoreCase);
            return targets.Select(t => t with { RequireAbsent = leaves == null || leaves.Contains(t.Leaf) }).ToArray();
        }

        /// <summary>
        /// Gets the steam mod identifier.
        /// </summary>
        /// <param name="path">The path.</param>
        /// <returns>System.Int32.</returns>
        protected virtual long GetSteamModId(string path)
        {
            var name = Path.GetFileNameWithoutExtension(path);
#pragma warning disable CA1806 // Do not ignore method results
            long.TryParse(name.Replace(Constants.Steam_mod_id, string.Empty), out var id);
#pragma warning restore CA1806 // Do not ignore method results
            return id;
        }

        /// <summary>
        /// Gets the PDX mod identifier.
        /// </summary>
        /// <param name="path">The path.</param>
        /// <returns>System.Int32.</returns>
        protected virtual long GetPdxModId(string path)
        {
            var name = Path.GetFileNameWithoutExtension(path);
#pragma warning disable IDE0079 // Remove unnecessary suppression -- Resharper yah
#pragma warning disable CA1806
            long.TryParse(name.Replace(Constants.Paradox_mod_id, string.Empty), out var id);
#pragma warning restore IDE0079 // Remove unnecessary suppression
#pragma warning restore CA1806
            return id;
        }

        /// <summary>
        /// Determines whether [is patch mod] [the specified mod].
        /// </summary>
        /// <param name="mod">The mod.</param>
        /// <returns><c>true</c> if [is patch mod] [the specified mod]; otherwise, <c>false</c>.</returns>
        protected virtual bool IsPatchModInternal(IMod mod)
        {
            if (mod != null)
            {
                return IsPatchModInternal(mod.Name);
            }

            return false;
        }

        /// <summary>
        /// Determines whether [is patch mod] [the specified mod name].
        /// </summary>
        /// <param name="modName">Name of the mod.</param>
        /// <returns><c>true</c> if [is patch mod] [the specified mod name]; otherwise, <c>false</c>.</returns>
        protected virtual bool IsPatchModInternal(string modName)
        {
            if (!string.IsNullOrWhiteSpace(modName))
            {
                return modName.StartsWith(PatchCollectionName);
            }

            return false;
        }

        /// <summary>
        /// Determines whether [is valid definition type] [the specified definition].
        /// </summary>
        /// <param name="definition">The definition.</param>
        /// <returns><c>true</c> if [is valid definition type] [the specified definition]; otherwise, <c>false</c>.</returns>
        protected virtual bool IsValidDefinitionType(IDefinition definition)
        {
            return definition != null && definition.ValueType != ValueType.Variable &&
                   definition.ValueType != ValueType.Namespace &&
                   definition.ValueType != ValueType.Invalid &&
                   definition.ValueType != ValueType.EmptyFile;
        }

        /// <summary>
        /// Merges the definitions.
        /// </summary>
        /// <param name="definitions">The definitions.</param>
        protected virtual void MergeDefinitions(IEnumerable<IDefinition> definitions)
        {
            static string cleanCodeForVarCheck(string code)
            {
                code = code.ReplaceTabs().ReplaceNewLine();
                return Regex.Replace(code, CleanVariablesPattern, " ");
            }

            HashSet<string> collectVariableReferences(string code)
            {
                if (string.IsNullOrWhiteSpace(code))
                {
                    return [];
                }

                var references = cleanCodeForVarCheck(code).Split(" ", StringSplitOptions.RemoveEmptyEntries).ToHashSet(StringComparer.Ordinal);
                foreach (Match expression in MathRegex.Matches(code))
                {
                    // Inline math uses bare identifiers. Collect references without changing the expression.
                    var tokens = expression.Groups[1].Value.Split([' ', '\t', '\n', '\r', '+', '/', '*', '%', '-', ')', '(', '|'], StringSplitOptions.RemoveEmptyEntries);
                    foreach (var token in tokens)
                    {
                        if ((char.IsLetter(token[0]) || token[0] == '_') && token.All(c => char.IsLetterOrDigit(c) || c == '_'))
                        {
                            references.Add($"{Parser.Common.Constants.Scripts.VariableId}{token}");
                        }
                    }
                }

                return references;
            }

            static bool evalNamespace(string code, string id)
            {
                var split = code.Split(Parser.Common.Constants.Scripts.EqualsOperator, StringSplitOptions.RemoveEmptyEntries);
                if (split.Length == 2)
                {
                    return id.Trim().StartsWith(split[1].Trim(), StringComparison.OrdinalIgnoreCase);
                }

                return true;
            }

            static void appendLine(StringBuilder sb, IEnumerable<string> lines)
            {
                if (lines != null && lines.Any())
                {
                    sb.AppendLine(string.Join(Environment.NewLine, lines));
                }
            }

            static string mergeCode(string codeTag, string separator, IEnumerable<string> lines)
            {
                if (Shared.Constants.CodeSeparators.ClosingSeparators.Map.TryGetValue(separator, out var value))
                {
                    var sb = new StringBuilder();
                    sb.AppendLine($"{codeTag} = {separator}");
                    foreach (var item in lines)
                    {
                        var splitLines = item.SplitOnNewLine();
                        foreach (var split in splitLines)
                        {
                            sb.AppendLine($"{new string(' ', 4)}{split}");
                        }
                    }

                    sb.Append(value);
                    return sb.ToString();
                }
                else
                {
                    var sb = new StringBuilder();
                    sb.AppendLine($"{codeTag}{separator}");
                    foreach (var item in lines)
                    {
                        var splitLines = item.SplitOnNewLine();
                        foreach (var split in splitLines)
                        {
                            sb.AppendLine($"{new string(' ', 4)}{split}");
                        }
                    }

                    return sb.ToString();
                }
            }

            if (definitions != null && definitions.Any())
            {
                var otherDefinitions = definitions.Where(IsValidDefinitionType);
                var variableDefinitions = definitions.Where(p => !IsValidDefinitionType(p));
                if (variableDefinitions.Any())
                {
                    var variablesById = variableDefinitions.Where(p => p.ValueType == ValueType.Variable).ToLookup(p => p.Id, StringComparer.Ordinal);
                    var referencesByCode = new Dictionary<string, HashSet<string>>(StringComparer.Ordinal);
                    foreach (var definition in otherDefinitions)
                    {
                        var originalCode = collectVariableReferences(definition.OriginalCode);
                        var pending = new Queue<string>(variablesById.Select(p => p.Key).Where(originalCode.Contains));
                        while (pending.TryDequeue(out var id))
                        {
                            foreach (var variable in variablesById[id])
                            {
                                var code = string.IsNullOrWhiteSpace(variable.OriginalCode) ? variable.Code ?? string.Empty : variable.OriginalCode;
                                if (!referencesByCode.TryGetValue(code, out var references))
                                {
                                    references = collectVariableReferences(code);
                                    referencesByCode.Add(code, references);
                                }

                                foreach (var reference in references)
                                {
                                    // Each local ID is queued once, including when declarations form a cycle.
                                    if (variablesById.Contains(reference) && originalCode.Add(reference))
                                    {
                                        pending.Enqueue(reference);
                                    }
                                }
                            }
                        }

                        var namespaces = variableDefinitions.Where(p => p.ValueType == ValueType.Namespace && evalNamespace(p.Code, definition.Id));
                        var variables = variableDefinitions.Where(p => originalCode.Contains(p.Id));
                        var allVars = namespaces.Concat(variables);
                        if (allVars.Any())
                        {
                            definition.Variables = [.. allVars];
                        }

                        if (definition.ContainsInlineIdentifier && definition.Code.SplitOnNewLine().Any(line =>
                            {
                                var separator = line.IndexOf(Parser.Common.Constants.Scripts.EqualsOperator);
                                return separator > 0 && line[..separator].Trim().Trim('"').Equals(Parser.Common.Constants.Stellaris.InlineScriptId, StringComparison.OrdinalIgnoreCase);
                            }))
                        {
                            // Inline expansion consumes the caller's root. Keep dependencies attached and
                            // assemble their declarations when the resolved definitions are merged again.
                            continue;
                        }

                        if (string.IsNullOrWhiteSpace(definition.CodeTag))
                        {
                            var sb = new StringBuilder();
                            appendLine(sb, namespaces.GroupBy(p => p.Code).Select(p => p.FirstOrDefault()!.Code));
                            appendLine(sb, variables.GroupBy(p => p.Code).Select(p => p.FirstOrDefault()!.Code));
                            appendLine(sb, [definition.Code]);
                            definition.Code = sb.ToString();
                        }
                        else
                        {
                            definition.Code = mergeCode(definition.CodeTag, definition.CodeSeparator, namespaces.Select(p => p.OriginalCode).Concat(variables.Select(p => p.OriginalCode)).Concat([definition.OriginalCode]));
                        }
                    }
                }
            }
        }

        /// <summary>
        /// populate mod files internal as an asynchronous operation.
        /// </summary>
        /// <param name="mods">The mods.</param>
        /// <returns><c>true</c> if populated, <c>false</c> otherwise.</returns>
        protected virtual async Task<bool> PopulateModFilesInternalAsync(IEnumerable<IMod> mods)
        {
            var logger = DIResolver.Get<ILogger>();
            if (mods?.Count() > 0)
            {
                var analyzeList = new List<IMod>();
                foreach (var mod in mods)
                {
                    if (!mod.IsValid)
                    {
                        mod.Files = [];
                    }
                    else
                    {
                        if (mod.Files == null || !mod.Files.Any())
                        {
                            analyzeList.Add(mod);
                        }
                    }
                }

                if (analyzeList.Count != 0)
                {
                    using var semaphore = new SemaphoreSlim(MaxModsToProcess);
                    var tasks = analyzeList.Select(async mod =>
                    {
                        await semaphore.WaitAsync();
                        var localMod = mod;
                        if (!localMod.IsValid)
                        {
                            localMod.Files = [];
                        }
                        else if (localMod.Files == null || !localMod.Files.Any())
                        {
                            try
                            {
                                var files = Reader.GetFiles(localMod.FullPath);
                                localMod.Files = files ?? [];
                            }
                            catch (Exception ex)
                            {
                                localMod.Files = [];
                                logger.Error(ex);
                            }
                            finally
                            {
                                semaphore.Release();
                            }
                        }
                        else
                        {
                            semaphore.Release();
                        }
                    });
                    await Task.WhenAll(tasks);
                }

                return true;
            }

            return false;
        }

        /// <summary>
        /// Populates the mod path.
        /// </summary>
        /// <param name="definition">The definition.</param>
        /// <param name="collectionMods">The collection mods.</param>
        /// <returns>IEnumerable&lt;IDefinition&gt;.</returns>
        protected virtual IEnumerable<IDefinition> PopulateModPath(IDefinition definition, IEnumerable<IMod> collectionMods, string patchName)
        {
            return PopulateModPath([definition], collectionMods, patchName);
        }

        /// <summary>
        /// Populates the mod path.
        /// </summary>
        /// <param name="definitions">The definitions.</param>
        /// <param name="collectionMods">The collection mods.</param>
        /// <returns>IEnumerable&lt;IDefinition&gt;.</returns>
        protected virtual IEnumerable<IDefinition> PopulateModPath(IEnumerable<IDefinition> definitions, IEnumerable<IMod> collectionMods, string patchName)
        {
            if (definitions == null)
            {
                return [];
            }

            var populated = new List<IDefinition>();
            var fileBackedMods = collectionMods?.Where(p => !p.IsVirtual)
                .GroupBy(p => p.Name, StringComparer.Ordinal)
                .ToDictionary(p => p.Key, p => p.First(), StringComparer.Ordinal) ??
                new Dictionary<string, IMod>(StringComparer.Ordinal);
            foreach (var item in definitions)
            {
                if (item == null)
                {
                    continue;
                }

                if (IsPatchModInternal(item.ModName))
                {
                    item.ModName = patchName;
                    item.ModPath = GetPatchModDirectory(GameService.GetSelected(), patchName);
                }
                else if (item.IsFromGame)
                {
                    item.ModPath = PathResolver.GetPath(GameService.GetSelected());
                }
                else if (fileBackedMods.TryGetValue(item.ModName ?? string.Empty, out var mod) &&
                         !string.IsNullOrWhiteSpace(mod.FullPath))
                {
                    item.ModPath = mod.FullPath;
                }

                populated.Add(item);
            }

            return populated;
        }

        /// <summary>
        /// Processes the inline constants.
        /// </summary>
        /// <param name="code">The code.</param>
        /// <param name="variables">The variables.</param>
        /// <param name="globalVariables">The global variables.</param>
        /// <param name="appliedGlobalIds">The applied global ids.</param>
        /// <returns>System.String.</returns>
        protected virtual string ProcessInlineConstants(string code, IEnumerable<IDefinition> variables, IEnumerable<IDefinition> globalVariables, out IEnumerable<IDefinition> appliedGlobalIds)
        {
            static List<string> extractTextBetweenAtBrackets(string text)
            {
                var result = new List<string>();
                var matches = MathRegex.Matches(text);

                foreach (Match match in matches)
                {
                    var insideBrackets = match.Groups[1].Value;
                    var vars = extractVariable(insideBrackets);
                    if (vars != null && vars.Count != 0)
                    {
                        result.AddRange(vars);
                    }
                }

                return result;
            }

            static List<string> extractVariable(string text)
            {
                // All math operators or newline constants, whitespace and such
                return [.. text.Split([' ', '\t', '\n', '\r', '+', '/', '*', '%', '-', ')', '('], StringSplitOptions.RemoveEmptyEntries).Where(token => token.Any(char.IsLetter))];
            }

            if (string.IsNullOrWhiteSpace(code))
            {
                appliedGlobalIds = null;
                return string.Empty;
            }

            var appliedIds = new List<IDefinition>();
            var allVars = new List<IDefinition>();
            if (variables != null)
            {
                allVars.AddRange(variables);
            }

            if (globalVariables != null)
            {
                allVars.AddRange(globalVariables);
            }

            var matchedVars = VarMatchRegex.Matches(code);
            var ids = new Dictionary<string, string>();
            foreach (Match matchedVar in matchedVars)
            {
                ids[$"{Parser.Common.Constants.Scripts.VariableId}{matchedVar.Value.Trim(Parser.Common.Constants.Scripts.VariableId)}"] = matchedVar.Value.Trim(Parser.Common.Constants.Scripts.VariableId);
            }

            // Giga has a scenario where global var maybe in a math block? ex toggle = @[ 1 - has_bug_branch ]
            var mathIds = extractTextBetweenAtBrackets(code);
            if (mathIds.Count != 0)
            {
                foreach (var mathId in mathIds)
                {
                    var id = mathId.Trim(Parser.Common.Constants.Scripts.VariableId);
                    ids[$"{Parser.Common.Constants.Scripts.VariableId}{id}"] = id;
                }
            }

            var sb = new StringBuilder();
            foreach (var line in code.SplitOnNewLine(false))
            {
                if (string.IsNullOrWhiteSpace(line))
                {
                    sb.AppendLine(line);
                    continue;
                }

                if (line.TrimStart().StartsWith(Parser.Common.Constants.Scripts.VariableId))
                {
                    sb.AppendLine(line);
                }
                else
                {
                    var text = line;
                    if (ids.Any(p => text.Contains(p.Value, StringComparison.OrdinalIgnoreCase)))
                    {
                        foreach (var id in ids)
                        {
                            if (allVars.Any(p => p.Id.Equals(id.Key, StringComparison.OrdinalIgnoreCase)))
                            {
                                var variable = allVars.FirstOrDefault(p => p.Id.Equals(id.Key));
                                var values = variable!.Code.Split(Parser.Common.Constants.Scripts.EqualsOperator, StringSplitOptions.RemoveEmptyEntries);
                                if (values.Length == 2)
                                {
                                    var replacement = text.Replace(variable.Id, values[1].Trim(), StringComparison.OrdinalIgnoreCase);

                                    // Test for math operator
                                    var openMath = text.IndexOf(MathExpressionOpen, StringComparison.OrdinalIgnoreCase);
                                    var mathClose = text.LastIndexOf(MathExpressionClose, StringComparison.OrdinalIgnoreCase);
                                    var expression = text.IndexOf(id.Value, StringComparison.OrdinalIgnoreCase);
                                    if (openMath < expression && expression < mathClose)
                                    {
                                        replacement = replacement.Replace(id.Value, values[1].Trim(), StringComparison.OrdinalIgnoreCase);
                                    }

                                    if (globalVariables != null && globalVariables.Contains(variable) && text != replacement)
                                    {
                                        text = replacement;
                                        appliedIds.Add(variable);
                                    }
                                }
                            }
                        }
                    }

                    sb.AppendLine(text);
                }
            }

            appliedGlobalIds = appliedIds;
            return sb.ToString();
        }

        #endregion Methods

        #region Classes

        /// <summary>
        /// Class DefinitionEval.
        /// </summary>
        protected class DefinitionEval
        {
            #region Properties

            /// <summary>
            /// Gets or sets the definition.
            /// </summary>
            /// <value>The definition.</value>
            public IDefinition Definition { get; set; }

            /// <summary>
            /// Gets or sets the name of the file.
            /// </summary>
            /// <value>The name of the file.</value>
            public string FileName { get; set; }

            /// <summary>
            /// Gets the file name ci.
            /// </summary>
            /// <value>The file name ci.</value>
            public string FileNameCI
            {
                get
                {
                    return FileName.ToLowerInvariant();
                }
            }

            #endregion Properties
        }

        #endregion Classes
    }
}
