// ***********************************************************************
// Assembly         : IronyModManager.Services
// Author           : Mario
// Created          : 02-12-2020
//
// Last Modified By : Mario
// Last Modified On : 05-18-2026
// ***********************************************************************
// <copyright file="GameService.cs" company="Mario">
//     Mario
// </copyright>
// <summary></summary>
// ***********************************************************************

using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using AutoMapper;
using IronyModManager.IO.Common;
using IronyModManager.IO.Common.Readers;
using IronyModManager.Models.Common;
using IronyModManager.Services.Common;
using IronyModManager.Services.Common.MessageBus;
using IronyModManager.Services.Models;
using IronyModManager.Services.Resolver;
using IronyModManager.Shared;
using IronyModManager.Shared.MessageBus;
using IronyModManager.Storage.Common;
using Newtonsoft.Json;

#pragma warning disable CA2208

namespace IronyModManager.Services
{
    /// <summary>
    /// Class GameService.
    /// Implements the <see cref="IronyModManager.Services.Common.IGameService" />
    /// Implements the <see cref="IronyModManager.Services.BaseService" />
    /// </summary>
    /// <seealso cref="IronyModManager.Services.BaseService" />
    /// <seealso cref="IronyModManager.Services.Common.IGameService" />
    /// <remarks>Initializes a new instance of the <see cref="GameService" /> class.</remarks>
    public class GameService(
        IMessageBus messageBus,
        IReportExportService reportExportService,
        IReader reader,
        IStorageProvider storageProvider,
        IPreferencesService preferencesService,
        IMapper mapper) : BaseService(storageProvider, mapper), IGameService
    {
        #region Fields

        /// <summary>
        /// The continue game arguments
        /// </summary>
        private const string ContinueGameArgs = "--continuelastsave";

        /// <summary>
        /// The continue game file name
        /// </summary>
        private const string ContinueGameFileName = "continue_game.json";

        /// <summary>
        /// The steam launch arguments
        /// </summary>
        private const string SteamLaunchArgs = "steam://run/";

        /// <summary>
        /// The version signature regex
        /// </summary>
        private static readonly Regex versionSignatureRegex = new(@"(\d+\.\d+\.\d+(?:\.\d+)?)$", RegexOptions.Compiled | RegexOptions.IgnoreCase);

        /// <summary>
        /// The game path resolver
        /// </summary>
        private readonly GameRootPathResolver gamePathResolver = new();

        /// <summary>
        /// The linux flat pak resolver
        /// </summary>
        private readonly LinuxFlatPakResolver linuxFlatPakResolver = new();

        /// <summary>
        /// The message bus
        /// </summary>
        private readonly IMessageBus messageBus = messageBus;

        /// <summary>
        /// The path resolver
        /// </summary>
        private readonly PathResolver pathResolver = new();

        /// <summary>
        /// The preferences service
        /// </summary>
        private readonly IPreferencesService preferencesService = preferencesService;

        /// <summary>
        /// The reader
        /// </summary>
        private readonly IReader reader = reader;

        /// <summary>
        /// The report export service
        /// </summary>
        private readonly IReportExportService reportExportService = reportExportService;

        #endregion Fields

        #region Methods

        /// <summary>
        /// export hash report as an asynchronous operation.
        /// </summary>
        /// <param name="game">The game.</param>
        /// <param name="path">The path.</param>
        /// <returns>Task&lt;System.Boolean&gt;.</returns>
        public virtual async Task<bool> ExportHashReportAsync(IGame game, string path)
        {
            if (string.IsNullOrWhiteSpace(path))
            {
                return false;
            }

            if (!string.IsNullOrWhiteSpace(game.ExecutableLocation))
            {
                var basePath = Path.GetDirectoryName(Path.Combine(gamePathResolver.GetPath(game), gamePathResolver.ResolveDLCDirectory(game.DLCContainer, GameRootPathResolver.DLCFolder)));
                if (!string.IsNullOrWhiteSpace(basePath))
                {
                    var files = reader.GetFiles(basePath);
                    if (files != null && files.Any())
                    {
                        var reports = await ParseReportAsync(game, basePath, files);
                        return await reportExportService.ExportAsync(reports, path);
                    }
                }
            }

            return false;
        }

        /// <summary>
        /// Gets this instance.
        /// </summary>
        /// <returns>IEnumerable&lt;IGame&gt;.</returns>
        public virtual IEnumerable<IGame> Get() => ReadGames(out _, out _);

        public virtual GameCatalog GetWorkspaceGames()
        {
            var available = ReadGames(out var preference, out var settings);
            return new GameCatalog(preference, available.Select(game => new RegisteredGame(game,
                settings.Any(item => item.Type == game.Type),
                game.ExecutableLocation?.StartsWith(SteamLaunchArgs, StringComparison.OrdinalIgnoreCase) == true,
                settings.FirstOrDefault(item => item.Type == game.Type))).ToArray());
        }

        public virtual IGame ResolveMigrationGame(string type, IGameSettings settings)
        {
            var definition = StorageProvider.GetGames().SingleOrDefault(g => g.Name == type);
            return definition == null ? null : InitModel(definition, settings, null);
        }

        public virtual IGame RegisteredDefaults(IGame game) =>
            InitModel(StorageProvider.GetGames().Single(g => g.Name == game.Type), null, null);

        // The desktop has separate selection and settings intents. Each owns one setter.
        public virtual bool SaveActivePreference(IGame game)
        {
            var prefs = preferencesService.Get();
            prefs.Game = game.Type;
            return preferencesService.Save(prefs);
        }

        public virtual bool SaveConfiguration(IGame game)
        {
            if (!game.IsSelected) throw new InvalidOperationException("Game not selected");
            return PersistSettings(game);
        }

        private IEnumerable<IGame> ReadGames(out string preference, out IEnumerable<IGameSettings> settings)
        {
            preference = preferencesService.Get().Game;
            var registeredGames = StorageProvider.GetGames();
            settings = StorageProvider.GetGameSettings();
            var games = new List<IGame>();
            foreach (var item in registeredGames)
            {
                games.Add(InitModel(item, settings.FirstOrDefault(p => p.Type.Equals(item.Name)), preference));
            }

            return games.OrderBy(p => p.Type);
        }

        /// <summary>
        /// Gets the default game settings.
        /// </summary>
        /// <param name="game">The game.</param>
        /// <returns>IGameSettings.</returns>
        public virtual IGameSettings GetDefaultGameSettings(IGame game)
        {
            var model = GetModelInstance<IGameSettings>();
            var settings = StorageProvider.GetGames().FirstOrDefault(p => p.Name.Equals(game.Type));
            if (!string.IsNullOrWhiteSpace(settings!.ExecutablePath))
            {
                model.ExecutableLocation = settings.ExecutablePath;
                model.LaunchArguments = settings.ExecutableArgs;
                model.UserDirectory = settings.UserDirectory;
            }
            else if (!string.IsNullOrWhiteSpace(game.ExecutableLocation) &&
                     !game.ExecutableLocation.StartsWith(SteamLaunchArgs, StringComparison.OrdinalIgnoreCase) &&
                     !string.IsNullOrWhiteSpace(game.LauncherSettingsFileName))
            {
                var basePath = Path.GetDirectoryName(game.ExecutableLocation);
                var jsonData = GetGameSettingsFromJson(game, basePath);
                if (jsonData != null)
                {
                    model.LaunchArguments = jsonData.LaunchArguments;
                    model.UserDirectory = jsonData.UserDirectory;
                }
            }

            if (string.IsNullOrWhiteSpace(model.UserDirectory))
            {
                model.UserDirectory = game.UserDirectory;
            }

            model.CustomModDirectory = string.Empty;
            return model;
        }

        /// <summary>
        /// Gets the game settings from json.
        /// </summary>
        /// <param name="game">The game.</param>
        /// <param name="path">The path.</param>
        /// <returns>IGameSettings.</returns>
        public virtual IGameSettings GetGameSettingsFromJson(IGame game, string path)
        {
            var settingsObject = GetGameLauncherSettings(game, path);
            if (settingsObject != null)
            {
                path = settingsObject.BasePath;
                var model = GetModelInstance<IGameSettings>();
                if (settingsObject.ExeArgs != null)
                {
                    model.LaunchArguments = string.Join(" ", settingsObject.ExeArgs);
                }

                model.UserDirectory = pathResolver.GetUserDirectory(game.LinuxProtonVersion, settingsObject.GameDataPath, game.BaseSteamGameDirectory, game.SteamAppId);
                model.ExecutableLocation = PathOperations.ResolveRelativePath(path, settingsObject.ExePath).StandardizeDirectorySeparator();
                model.CustomModDirectory = string.Empty;
                return model;
            }

            return null;
        }

        /// <summary>
        /// Gets the launch arguments.
        /// </summary>
        /// <param name="game">The game.</param>
        /// <param name="appendContinueGame">if set to <c>true</c> [append continue game].</param>
        /// <returns>System.String.</returns>
        public virtual IGameSettings GetLaunchSettings(IGame game, bool appendContinueGame = false)
        {
            var model = GetModelInstance<IGameSettings>();
            var exeLoc = game.ExecutableLocation ?? string.Empty;
            model.LaunchArguments = string.Empty;
            if (!string.IsNullOrWhiteSpace(exeLoc))
            {
                if (exeLoc.StartsWith(SteamLaunchArgs, StringComparison.OrdinalIgnoreCase))
                {
                    model.ExecutableLocation = !string.IsNullOrWhiteSpace(game.LaunchArguments) ? $"{exeLoc.Trim('/')}//{game.LaunchArguments}" : $"{exeLoc.Trim('/')}";
                }
                else
                {
                    model.ExecutableLocation = exeLoc;
                    if (!string.IsNullOrWhiteSpace(game.LaunchArguments))
                    {
                        model.LaunchArguments = game.LaunchArguments;
                    }
                }
            }

            if (appendContinueGame)
            {
                model.LaunchArguments = $"{model.LaunchArguments.Trim()} {ContinueGameArgs}".Trim();
            }

            model.UserDirectory = game.UserDirectory;
            model.RefreshDescriptors = game.RefreshDescriptors;
            model.CloseAppAfterGameLaunch = game.CloseAppAfterGameLaunch;
            model.Type = game.Type;
            model.CustomModDirectory = string.Empty;
            return model;
        }

        /// <summary>
        /// Gets the selected.
        /// </summary>
        /// <returns>IGame.</returns>
        public virtual IGame GetSelected()
        {
            return Get().FirstOrDefault(s => s.IsSelected);
        }

        /// <summary>
        /// Gets the version.
        /// </summary>
        /// <param name="game">The game.</param>
        /// <returns>System.String.</returns>
        public virtual string GetVersion(IGame game)
        {
            if (game != null)
            {
                var path = Path.GetDirectoryName(game.ExecutableLocation);
                var settingsObject = GetGameLauncherSettings(game, path);

                // Some games use version field (inconsistency again)
                if (settingsObject != null)
                {
                    if (!string.IsNullOrWhiteSpace(settingsObject.RawVersion) && Shared.Version.TryParse(settingsObject.RawVersion, out _))
                    {
                        return settingsObject.RawVersion;
                    }

                    if (!string.IsNullOrWhiteSpace(settingsObject.Version) && Shared.Version.TryParse(settingsObject.Version, out _))
                    {
                        return settingsObject.Version;
                    }
                }
            }

            return string.Empty;
        }

        /// <summary>
        /// Gets the version.
        /// </summary>
        /// <param name="game">The game.</param>
        /// <returns>System.String.</returns>
        public virtual IEnumerable<string> GetVersions(IGame game)
        {
            if (game != null)
            {
                var path = Path.GetDirectoryName(game.ExecutableLocation);
                var settingsObject = GetGameLauncherSettings(game, path);
                if (settingsObject != null)
                {
                    var result = new List<string>();
                    if (!string.IsNullOrWhiteSpace(settingsObject.RawVersion))
                    {
                        result.Add(settingsObject.RawVersion);
                    }

                    if (!string.IsNullOrWhiteSpace(settingsObject.Version))
                    {
                        result.Add(settingsObject.Version);
                    }

                    return result;
                }
            }

            return [];
        }

        /// <summary>
        /// import hash report as an asynchronous operation.
        /// </summary>
        /// <param name="game">The game.</param>
        /// <param name="hashReports">The hash reports.</param>
        /// <returns>Task&lt;IEnumerable&lt;IHashReport&gt;&gt;.</returns>
        public virtual async Task<IEnumerable<IHashReport>> ImportHashReportAsync(IGame game, IReadOnlyCollection<IHashReport> hashReports)
        {
            var importedReports = reportExportService.GetGameReports(hashReports);
            if (importedReports == null || !importedReports.Any())
            {
                return null;
            }

            if (!string.IsNullOrWhiteSpace(game.ExecutableLocation))
            {
                var basePath = Path.GetDirectoryName(Path.Combine(gamePathResolver.GetPath(game), gamePathResolver.ResolveDLCDirectory(game.DLCContainer, GameRootPathResolver.DLCFolder)));
                if (!string.IsNullOrWhiteSpace(basePath))
                {
                    var files = reader.GetFiles(basePath);
                    var currentReports = await ParseReportAsync(game, basePath, files);
                    return reportExportService.CompareReports([.. currentReports], [.. importedReports]);
                }
            }

            return null;
        }

        /// <summary>
        /// Determines whether continue game is allowed.
        /// </summary>
        /// <param name="game">The game.</param>
        /// <returns><c>true</c>, if you can continue game; otherwise, <c>false</c>.</returns>
        public virtual bool IsContinueGameAllowed(IGame game)
        {
            const string saveGames = "save games";
            try
            {
                var continueGameFile = Path.Combine(game.UserDirectory, ContinueGameFileName);
                var parsed = reader.Read(continueGameFile);
                if (parsed?.Count() == 1)
                {
                    var data = JsonConvert.DeserializeObject<ContinueGame>(string.Join(Environment.NewLine, parsed.FirstOrDefault()!.Content));
                    var path = string.IsNullOrWhiteSpace(data.Filename) ? data.Title : data.Filename;
                    var fileWithoutExtension = Path.GetFileNameWithoutExtension(path);
                    var fileWithExtension = Path.GetFileName(path);
                    var saveDir = Path.GetDirectoryName(path)!.Replace(saveGames, string.Empty).StandardizeDirectorySeparator();
                    var files = new List<string>();
                    if (!string.IsNullOrWhiteSpace(saveDir))
                    {
                        var saves = new List<string> { Path.Combine(game.UserDirectory, saveGames, saveDir.Trim(Path.DirectorySeparatorChar)) };
                        saves.AddRange(game.RemoteSteamUserDirectory.Select(item => Path.Combine(item, saveGames, saveDir.Trim(Path.DirectorySeparatorChar))));
                        foreach (var item in saves)
                        {
                            if (Directory.Exists(item))
                            {
                                files.AddRange(Directory.GetFiles(item, "*"));
                            }
                        }
                    }
                    else
                    {
                        var saves = new List<string> { Path.Combine(game.UserDirectory, saveGames) };
                        foreach (var item in game.RemoteSteamUserDirectory)
                        {
                            saves.Add(Path.Combine(item, saveGames));
                        }

                        foreach (var item in saves)
                        {
                            if (Directory.Exists(item))
                            {
                                files.AddRange(Directory.GetFiles(item, "*"));
                            }
                        }
                    }

                    return files.Any(p => Path.GetFileNameWithoutExtension(p).Equals(fileWithoutExtension, StringComparison.OrdinalIgnoreCase) ||
                                          Path.GetFileNameWithoutExtension(p).Equals(fileWithExtension, StringComparison.OrdinalIgnoreCase));
                }
            }
            catch
            {
                return false;
            }

            return false;
        }

        /// <summary>
        /// Determines whether game is a flatpak steam installation.
        /// </summary>
        /// <param name="settings">The settings.</param>
        /// <returns><c>true</c> if flatpak steam installation; otherwise, <c>false</c>.</returns>
        public virtual bool IsFlatpakSteamGame(IGameSettings settings)
        {
            if (RuntimeInformation.IsOSPlatform(OSPlatform.Linux))
            {
                var settingsExe = (settings.ExecutableLocation ?? string.Empty).StandardizeDirectorySeparator();
                return linuxFlatPakResolver.IsFlatpakSteamInstall(settingsExe);
            }

            return false;
        }

        /// <summary>
        /// Determines whether [is steam game] [the specified settings].
        /// </summary>
        /// <param name="settings">The settings.</param>
        /// <returns><c>true</c> if [is steam game] [the specified settings]; otherwise, <c>false</c>.</returns>
        public virtual bool IsSteamGame(IGameSettings settings)
        {
            var game = StorageProvider.GetGames().FirstOrDefault(p => p.Name.Equals(settings.Type));
            var baseGameDirectory = (game!.BaseSteamGameDirectory ?? string.Empty).StandardizeDirectorySeparator();
            var settingsExe = (settings.ExecutableLocation ?? string.Empty).StandardizeDirectorySeparator();
            return !string.IsNullOrWhiteSpace(baseGameDirectory) && !string.IsNullOrWhiteSpace(settingsExe) && settingsExe.StartsWith(baseGameDirectory, StringComparison.OrdinalIgnoreCase);
        }

        /// <summary>
        /// Determines whether [is steam launch path] [the specified settings].
        /// </summary>
        /// <param name="settings">The settings.</param>
        /// <returns><c>true</c> if [is steam launch path] [the specified settings]; otherwise, <c>false</c>.</returns>
        public virtual bool IsSteamLaunchPath(IGameSettings settings)
        {
            return settings.ExecutableLocation.StartsWith(SteamLaunchArgs);
        }

        /// <summary>
        /// Saves the specified game.
        /// </summary>
        /// <param name="game">The game.</param>
        /// <returns><c>true</c> if XXXX, <c>false</c> otherwise.</returns>
        /// <exception cref="InvalidOperationException">Game not selected</exception>
        public virtual bool Save(IGame game)
        {
            if (!game.IsSelected)
            {
                throw new InvalidOperationException("Game not selected");
            }

            var prefs = preferencesService.Get();

            SaveGameSettings(game);

            return preferencesService.Save(Mapper.Map(game, prefs));
        }

        /// <summary>
        /// Sets the selected.
        /// </summary>
        /// <param name="games">The games.</param>
        /// <param name="selectedGame">The selected game.</param>
        /// <returns><c>true</c> if XXXX, <c>false</c> otherwise.</returns>
        /// <exception cref="ArgumentNullException">$"{nameof(games)} or {nameof(selectedGame)}.</exception>
        public virtual bool SetSelected(IEnumerable<IGame> games, IGame selectedGame)
        {
            if (games == null || !games.Any() || selectedGame == null)
            {
                throw new ArgumentNullException($"{nameof(games)} or {nameof(selectedGame)}.");
            }

            var currentSelection = GetSelected();
            if (currentSelection?.Type == selectedGame.Type)
            {
                return false;
            }

            foreach (var item in games)
            {
                item.IsSelected = item.Type == selectedGame.Type;
            }

            selectedGame.IsSelected = true;
            var storedSelectedGame = Get().FirstOrDefault(p => p.Type.Equals(selectedGame.Type));
            storedSelectedGame!.IsSelected = true;
            return Save(storedSelectedGame);
        }

        /// <summary>
        /// Gets the progress percentage.
        /// </summary>
        /// <param name="total">The total.</param>
        /// <param name="processed">The processed.</param>
        /// <param name="maxPerc">The maximum perc.</param>
        /// <returns>System.Double.</returns>
        protected virtual double GetProgressPercentage(double total, double processed, double maxPerc = 100)
        {
            var perc = Math.Round(processed / total * 100, 2);
            if (perc < 0)
            {
                perc = 0;
            }
            else if (perc > maxPerc)
            {
                perc = maxPerc;
            }

            return perc;
        }

        /// <summary>
        /// Initializes the model.
        /// </summary>
        /// <param name="gameType">Type of the game.</param>
        /// <param name="gameSettings">The game settings.</param>
        /// <param name="selectedGame">The selected game.</param>
        /// <returns>IGame.</returns>
        protected virtual IGame InitModel(IGameType gameType, IGameSettings gameSettings, string selectedGame)
        {
            var game = GetModelInstance<IGame>();
            game.Type = gameType.Name;
            game.Name = gameType.Name;
            game.IsSelected = selectedGame == gameType.Name;
            game.UserDirectory = gameType.UserDirectory;
            game.SteamAppId = gameType.SteamAppId;
            game.WorkshopDirectory = gameType.WorkshopDirectory;
            game.LogLocation = gameType.LogLocation;
            game.ChecksumFolders = gameType.ChecksumFolders == null ? null : Array.AsReadOnly(gameType.ChecksumFolders.ToArray());
            game.AchievementSchema = new AchievementRules().Describe(game.ChecksumFolders, gameType.AchievementSchema?.RulesVersion ?? 1);
            game.DLCContainer = gameType.DLCContainer;
            game.GameFolders = gameType.GameFolders ?? [];
            game.BaseSteamGameDirectory = gameType.BaseSteamGameDirectory;
            game.AdvancedFeatures = gameType.AdvancedFeatures;
            game.SupportedMergeTypes = gameType.SupportedMergeTypes;
            game.ModDescriptorType = gameType.ModDescriptorType;
            game.GameIndexCacheVersion = gameType.GameIndexCacheVersion;
            game.ParadoxGameId = gameType.ParadoxGameId;
            game.LauncherSettingsFileName = gameType.LauncherSettingsFileName;
            game.LauncherSettingsPrefix = gameType.LauncherSettingsPrefix;
            game.RemoteSteamUserDirectory = gameType.RemoteSteamUserDirectory;
            game.Abrv = gameType.Abrv;
            game.CloseAppAfterGameLaunch = true;
            game.CustomModDirectory = string.Empty;
            game.GogAppId = gameType.GogAppId;
            game.SteamRoot = gameType.SteamRoot;
            game.SteamLibraryRoots = gameType.SteamLibraryRoots?.ToList() ?? [];
            game.LinuxProtonVersion = gameType.LinuxProtonVersion;
            var setExeLocation = true;
            var setUserDirLocation = true;
            if (gameSettings != null)
            {
                game.CloseAppAfterGameLaunch = gameSettings.CloseAppAfterGameLaunch.GetValueOrDefault(true);
                game.RefreshDescriptors = gameSettings.RefreshDescriptors;
                if (!string.IsNullOrWhiteSpace(gameSettings.LaunchArguments))
                {
                    game.LaunchArguments = gameSettings.LaunchArguments;
                }

                if (!string.IsNullOrWhiteSpace(gameSettings.ExecutableLocation))
                {
                    setExeLocation = false;
                    game.ExecutableLocation = gameSettings.ExecutableLocation;
                }

                if (!string.IsNullOrWhiteSpace(gameSettings.UserDirectory))
                {
                    setUserDirLocation = false;
                    game.UserDirectory = gameSettings.UserDirectory;
                }

                if (!string.IsNullOrWhiteSpace(gameSettings.CustomModDirectory))
                {
                    game.CustomModDirectory = gameSettings.CustomModDirectory;
                }
            }

            if (setExeLocation || setUserDirLocation)
            {
                var settings = GetDefaultGameSettings(game);
                if (setExeLocation)
                {
                    game.ExecutableLocation = settings.ExecutableLocation ?? string.Empty;
                    game.LaunchArguments = settings.LaunchArguments ?? string.Empty;
                }

                if (setUserDirLocation)
                {
                    game.UserDirectory = settings.UserDirectory;
                }
            }

            if (string.IsNullOrWhiteSpace(game.UserDirectory))
            {
                game.UserDirectory = gameType.UserDirectory;
            }

            return game;
        }

        /// <summary>
        /// parse report as an asynchronous operation.
        /// </summary>
        /// <param name="game">The game.</param>
        /// <param name="basePath">The base path.</param>
        /// <param name="files">The files.</param>
        /// <returns>IEnumerable&lt;IHashReport&gt;.</returns>
        protected virtual async Task<IEnumerable<IHashReport>> ParseReportAsync(IGame game, string basePath, IEnumerable<string> files)
        {
            var reports = new List<IHashReport>();
            var reports2 = new List<IHashFileReport[]>();

            var total = files.Count(p => game.GameFolders.Any(x => p.StartsWith(x)));
            var progress = 0;
            double lastPercentage = 0;
            var i = 0;
            var tasks = new List<Task<Tuple<int, int, IHashFileReport>>>();

            foreach (var item in game.GameFolders)
            {
                var report = GetModelInstance<IHashReport>();
                report.Name = item;
                report.ReportType = HashReportType.Game;
                var j = 0;

                foreach (var file in files.Where(p => p.StartsWith(item)))
                {
                    var folderPath = basePath;
                    var filePath = file;
                    var folderIndex = i;
                    var fileIndex = j;
                    tasks.Add(Task.Run(() =>
                    {
                        var info = reader.GetFileInfo(folderPath, filePath);
                        if (info != null)
                        {
                            var fileReport = GetModelInstance<IHashFileReport>();
                            fileReport.File = filePath;
                            fileReport.Hash = info.ContentSHA;
                            return new Tuple<int, int, IHashFileReport>(folderIndex, fileIndex, fileReport);
                        }

                        return null;
                    }));
                    j++;
                }

                reports.Add(report);
                reports2.Add(new IHashFileReport[j]);
                i++;
            }

            while (tasks.Count > 0)
            {
                i = Task.WaitAny([.. tasks]);
                var task = tasks[i];
                tasks.RemoveAt(i);
                if (task.Result != null)
                {
                    reports2[task.Result.Item1][task.Result.Item2] = task.Result.Item3;
                }

                progress++;
                var percentage = GetProgressPercentage(total, progress);
                if (percentage.IsNotNearlyEqual(lastPercentage))
                {
                    await messageBus.PublishAsync(new ModReportExportEvent(1, percentage));
                }

                lastPercentage = percentage;
            }

            for (i = 0; i < reports.Count; i++)
            {
                reports[i].Reports = [.. reports2[i]];
            }

            return reports;
        }

        /// <summary>
        /// Saves the game settings.
        /// </summary>
        /// <param name="game">The game.</param>
        protected virtual void SaveGameSettings(IGame game) => PersistSettings(game);

        private bool PersistSettings(IGame game)
        {
            var gameSettings = StorageProvider.GetGameSettings().ToList();
            var settings = gameSettings.FirstOrDefault(p => p.Type.Equals(game.Type));
            if (settings == null)
            {
                settings = GetModelInstance<IGameSettings>();
                settings.Type = game.Type;
                gameSettings.Add(settings);
            }

            settings.ExecutableLocation = game.ExecutableLocation;
            settings.LaunchArguments = game.LaunchArguments;
            settings.CloseAppAfterGameLaunch = game.CloseAppAfterGameLaunch;
            settings.RefreshDescriptors = game.RefreshDescriptors;
            settings.UserDirectory = game.UserDirectory;
            settings.CustomModDirectory = game.CustomModDirectory;
            return StorageProvider.SetGameSettings(gameSettings);
        }

        /// <summary>
        /// Gets the game launcher settings.
        /// </summary>
        /// <param name="game">The game.</param>
        /// <param name="path">The path.</param>
        /// <returns>Models.LauncherSettings.</returns>
        private LauncherSettings GetGameLauncherSettings(IGame game, string path)
        {
            (string, IEnumerable<IFileInfo>) resolvePath(string path, string file)
            {
                var infoPath = PathOperations.ResolveRelativePath(path, file);
                var info = reader.Read(infoPath);
                if (info == null)
                {
                    // Try to traverse down
                    var gamePath = Path.GetDirectoryName(path);
                    while (!string.IsNullOrWhiteSpace(gamePath))
                    {
                        infoPath = PathOperations.ResolveRelativePath(gamePath, file);
                        info = reader.Read(infoPath);
                        if (info != null)
                        {
                            break;
                        }

                        gamePath = Path.GetDirectoryName(gamePath);
                    }

                    return (gamePath, info);
                }

                return (path, info);
            }

            static string getSignatureVersion(string path)
            {
                var text = File.ReadAllText(path);
                if (!string.IsNullOrWhiteSpace(text))
                {
                    var result = versionSignatureRegex.Match(text);
                    if (result.Success)
                    {
                        return result.Groups[0].Value;
                    }
                }

                return string.Empty;
            }

            if (string.IsNullOrWhiteSpace(game.LauncherSettingsFileName))
            {
                // They killed pdx launcher here so fake it. I or whoever maintains Irony in the future will regret this, probably.
                var storedData = StorageProvider.GetGames().FirstOrDefault(p => p.Name.Equals(game.Type));
                LauncherSettings result = null;

                if (storedData is { SignatureFiles: not null })
                {
                    // ReSharper disable once LoopCanBeConvertedToQuery
                    foreach (var file in storedData!.SignatureFiles)
                    {
                        var info = resolvePath(path, file);

                        if (info.Item2 != null)
                        {
                            if (result == null)
                            {
                                var exePath = storedData.ExecutablePath;
                                if (string.IsNullOrWhiteSpace(exePath))
                                {
                                    exePath = storedData.DefaultGameBinaryPath;
                                }

                                result = new LauncherSettings
                                {
                                    BasePath = info.Item1,
                                    ExeArgs = [],
                                    GameDataPath = storedData.UserDirectory,
                                    ExePath = exePath,
                                    RawVersion = getSignatureVersion(Path.Combine(info.Item1, file))
                                };
                            }
                            else
                            {
                                result.Version = getSignatureVersion(Path.Combine(info.Item1, file));
                            }
                        }
                    }
                }

                return result;
            }
            else
            {
                string settingsFile;
                if (string.IsNullOrWhiteSpace(game.LauncherSettingsPrefix))
                {
                    settingsFile = game.LauncherSettingsFileName;
                }
                else
                {
                    settingsFile = game.LauncherSettingsPrefix + game.LauncherSettingsFileName;
                }

                var info = resolvePath(path, settingsFile);
                if (info.Item2 != null && info.Item2.Any())
                {
                    var text = string.Join(Environment.NewLine, info.Item2.FirstOrDefault()!.Content);
                    try
                    {
                        var settingsObject = JsonConvert.DeserializeObject<LauncherSettings>(text);
                        settingsObject.BasePath = info.Item1;
                        return settingsObject;
                    }
                    catch
                    {
                    }
                }
            }

            return null;
        }

        #endregion Methods
    }
}
