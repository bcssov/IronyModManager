// ***********************************************************************
// Assembly         : IronyModManager.Services
// Author           : Mario
// Created          : 02-24-2020
//
// Last Modified By : Mario
// Last Modified On : 12-06-2025
// ***********************************************************************
// <copyright file="SteamDirectory.cs" company="Mario">
//     Mario
// </copyright>
// <summary></summary>
// ***********************************************************************

using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using Gameloop.Vdf;
using Gameloop.Vdf.JsonConverter;
using Gameloop.Vdf.Linq;
using IronyModManager.DI;
using IronyModManager.Services.Models;
using IronyModManager.Services.Resolver;
using IronyModManager.Shared;
using IronyModManager.Shared.Configuration;
using Microsoft.Win32;

namespace IronyModManager.Services.Registrations
{
    /// <summary>
    /// Class SteamDirectory.
    /// </summary>
    [ExcludeFromCoverage("Helper setup static class.")]
    public static class SteamDirectory
    {
        #region Fields

        /// <summary>
        /// The acf format
        /// </summary>
        private const string ACFFormat = "appmanifest_{0}.acf";

        /// <summary>
        /// The compat tool mapping
        /// </summary>
        private const string CompatToolMapping = "CompatToolMapping";

        /// <summary>
        /// The steam apps directory
        /// </summary>
        private const string SteamAppsDirectory = "steamapps";

        /// <summary>
        /// The steam registry path
        /// </summary>
        private const string SteamRegistryPath = @"Software\Valve\Steam";

        /// <summary>
        /// The steam registry sub key
        /// </summary>
        private const string SteamRegistrySubKey = "SteamPath";

        /// <summary>
        /// The steam user data directory
        /// </summary>
        private const string SteamUserDataDirectory = "userdata";

        /// <summary>
        /// The steam VDF base install folder identifier
        /// </summary>
        private const string SteamVDFBaseInstallFolderId = "BaseInstallFolder_";

        /// <summary>
        /// The cached paths
        /// </summary>
        private static readonly Dictionary<string, List<string>> cachedPaths = new();

        /// <summary>
        /// The flat pak resolver
        /// </summary>
        private static readonly LinuxFlatPakResolver flatPakResolver = new();

        /// <summary>
        /// The library folder VDF
        /// </summary>
        private static readonly string libraryFolderVDF = PathHelper.MergePaths("config", "libraryfolders.vdf");

        /// <summary>
        /// The proton cache
        /// </summary>
        private static readonly Dictionary<long, string> protonCache = new();

        /// <summary>
        /// The steam apps library folder VDF
        /// </summary>
        private static readonly string steamAppsLibraryFolderVDF = PathHelper.MergePaths(SteamAppsDirectory, "libraryfolders.vdf");

        /// <summary>
        /// The steam common directory
        /// </summary>
        private static readonly string steamCommonDirectory = PathHelper.MergePaths(SteamAppsDirectory, "common");

        /// <summary>
        /// The steam configuration VDF
        /// </summary>
        private static readonly string steamConfigVDF = PathHelper.MergePaths("config", "config.vdf");

        /// <summary>
        /// The steam workshop directory
        /// </summary>
        private static readonly string steamWorkshopDirectory = PathHelper.MergePaths(SteamAppsDirectory, "workshop", "content");

        /// <summary>
        /// The VDF serializer settings
        /// </summary>
        // Deliberate headroom for growing Steam values such as DownloadsStoreRecentlyCompleted (Gameloop.Vdf#32).
        private static readonly VdfSerializerSettings vdfSerializerSettings = new() { MaximumTokenSize = 8192 * 8, UsesEscapeSequences = true, UsesConditionals = true };

        /// <summary>
        /// The base steam location
        /// </summary>
        private static string baseSteamLocation = string.Empty;

        #endregion Fields

        #region Methods

        /// <summary>
        /// Gets the game directory.
        /// </summary>
        /// <param name="appId">The application identifier.</param>
        /// <param name="rootPathOnly">if set to <c>true</c> returns root path only.</param>
        /// <returns>System.String.</returns>
        public static string GetGameDirectory(int appId, bool rootPathOnly = false)
        {
            static string findInstallDirectory(string path)
            {
                try
                {
                    var vdf = LoadVDF(path);
                    if (vdf != null)
                    {
                        var model = vdf.Value.ToJson().ToObject<SteamAppManifest>();
                        return model.InstallDir.StandardizeDirectorySeparator();
                    }
                }
                catch
                {
                }

                return string.Empty;
            }

            var steamInstallDirectory = GetSteamRootPath().StandardizeDirectorySeparator();
            if (Directory.Exists(steamInstallDirectory))
            {
                var acfFile = string.Format(ACFFormat, appId);
                if (File.Exists(Path.Combine(steamInstallDirectory, SteamAppsDirectory, acfFile)))
                {
                    var path = findInstallDirectory(Path.Combine(steamInstallDirectory, SteamAppsDirectory, acfFile));
                    if (!string.IsNullOrWhiteSpace(path) && Directory.Exists(Path.Combine(steamInstallDirectory, steamCommonDirectory, path)))
                    {
                        return rootPathOnly ? Path.Combine(steamInstallDirectory, SteamAppsDirectory) : Path.Combine(steamInstallDirectory, steamCommonDirectory, path);
                    }
                }

                var vdfPath = Path.Combine(steamInstallDirectory, steamConfigVDF);
                var libraryFolderVDF = Path.Combine(steamInstallDirectory, SteamDirectory.libraryFolderVDF);
                var steamAppsLibraryFolderVDF = Path.Combine(steamInstallDirectory, SteamDirectory.steamAppsLibraryFolderVDF);
                var vdfData = GetVdfData(vdfPath, libraryFolderVDF, steamAppsLibraryFolderVDF);
                foreach (var path in vdfData.Item1)
                {
                    if (File.Exists(Path.Combine(path, SteamAppsDirectory, acfFile)))
                    {
                        var installDir = findInstallDirectory(Path.Combine(path, SteamAppsDirectory, acfFile));
                        if (!string.IsNullOrWhiteSpace(installDir) && Directory.Exists(Path.Combine(path, steamCommonDirectory, installDir)))
                        {
                            return rootPathOnly ? Path.Combine(path, SteamAppsDirectory) : Path.Combine(path, steamCommonDirectory, installDir);
                        }
                    }
                }
            }

            return string.Empty;
        }

        /// <summary>
        /// Gets the proton version.
        /// </summary>
        /// <param name="appId">The application identifier.</param>
        /// <returns>string.</returns>
        public static string GetProtonVersion(int appId)
        {
            var steamInstallDirectory = GetSteamRootPath().StandardizeDirectorySeparator();
            var vdfPath = Path.Combine(steamInstallDirectory, steamConfigVDF);
            var libraryFolderVDF = Path.Combine(steamInstallDirectory, SteamDirectory.libraryFolderVDF);
            var steamAppsLibraryFolderVDF = Path.Combine(steamInstallDirectory, SteamDirectory.steamAppsLibraryFolderVDF);
            var vdfData = GetVdfData(vdfPath, libraryFolderVDF, steamAppsLibraryFolderVDF);
            if (vdfData.Item2 != null && vdfData.Item2.TryGetValue(appId, out var result))
            {
                return result;
            }

            return string.Empty;
        }

        /// <summary>
        /// Enumerates Steam library roots for the cold-start game registration snapshot.
        /// </summary>
        public static IEnumerable<string> GetSteamLibraryRoots(string steamRoot)
        {
            if (string.IsNullOrWhiteSpace(steamRoot))
            {
                yield break;
            }

            var paths = GetVdfData(Path.Combine(steamRoot, steamConfigVDF), Path.Combine(steamRoot, libraryFolderVDF), Path.Combine(steamRoot, steamAppsLibraryFolderVDF)).Item1;
            var seen = new HashSet<string>(OperatingSystem.IsWindows() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal);
            foreach (var path in new[] { steamRoot }.Concat(paths))
            {
                if (string.IsNullOrWhiteSpace(path))
                {
                    continue;
                }

                string normalized;
                try
                {
                    normalized = Path.TrimEndingDirectorySeparator(Path.GetFullPath(path.StandardizeDirectorySeparator()));
                }
                catch (Exception ex) when (ex is ArgumentException or NotSupportedException or IOException)
                {
                    continue;
                }

                if (Directory.Exists(normalized) && seen.Add(normalized))
                {
                    yield return normalized;
                }
            }
        }

        /// <summary>
        /// Gets the steam root path.
        /// </summary>
        /// <returns>System.String.</returns>
        public static string GetSteamRootPath()
        {
            if (string.IsNullOrWhiteSpace(baseSteamLocation))
            {
                // We're going to use an override if set
                var options = DIResolver.Get<IDomainConfiguration>().GetOptions();
                if (!string.IsNullOrWhiteSpace(options.Steam.InstallLocationOverride) && Directory.Exists(options.Steam.InstallLocationOverride))
                {
                    baseSteamLocation = options.Steam.InstallLocationOverride;
                    return baseSteamLocation;
                }

                if (RuntimeInformation.IsOSPlatform(OSPlatform.OSX))
                {
                    baseSteamLocation = GetSteamOSXRootPath();
                }
                else if (RuntimeInformation.IsOSPlatform(OSPlatform.Linux))
                {
                    baseSteamLocation = GetSteamLinuxRootPath();
                }
                else if (RuntimeInformation.IsOSPlatform(OSPlatform.Windows))
                {
                    return GetSteamWindowsRootPath();
                }
            }

            return baseSteamLocation;
        }

        /// <summary>
        /// Gets the user data folders.
        /// </summary>
        /// <param name="appId">The application identifier.</param>
        /// <returns>IEnumerable&lt;System.String&gt;.</returns>
        public static IEnumerable<string> GetUserDataFolders(int appId)
        {
            var userDataFolders = new List<string>();
            var steamInstallDirectory = GetSteamRootPath().StandardizeDirectorySeparator();

            // I always thought that steam would create this folder during installation
            var path = Path.Combine(steamInstallDirectory, SteamUserDataDirectory);
            if (Directory.Exists(path))
            {
                var folders = Directory.EnumerateDirectories(path).Where(p => Directory.Exists(Path.Combine(p, appId.ToString(), "remote"))).Select(p => Path.Combine(p, appId.ToString(), "remote"));
                if (folders.Any())
                {
                    userDataFolders.AddRange(folders);
                }
            }

            return userDataFolders;
        }

        /// <summary>
        /// Gets the workshop directory.
        /// </summary>
        /// <param name="appId">The application identifier.</param>
        /// <returns>System.Collections.Generic.IReadOnlyCollection&lt;string&gt;.</returns>
        public static IReadOnlyCollection<string> GetWorkshopDirectory(int appId)
        {
            var gameDirectory = GetGameDirectory(appId, true).ToLowerInvariant().StandardizeDirectorySeparator();
            var steamInstallDirectory = GetSteamRootPath().StandardizeDirectorySeparator();
            var result = new List<WorkshopDirectoryContainer>();
            if (Directory.Exists(steamInstallDirectory))
            {
                if (Directory.Exists(Path.Combine(steamInstallDirectory, steamWorkshopDirectory, appId.ToString())))
                {
                    result.Add(new WorkshopDirectoryContainer(Path.Combine(steamInstallDirectory, steamWorkshopDirectory, appId.ToString()).StandardizeDirectorySeparator()));
                }

                var vdfPath = Path.Combine(steamInstallDirectory, steamConfigVDF);
                var libraryFolderVDF = Path.Combine(steamInstallDirectory, SteamDirectory.libraryFolderVDF);
                var steamAppsLibraryFolderVDF = Path.Combine(steamInstallDirectory, SteamDirectory.steamAppsLibraryFolderVDF);
                var vdfData = GetVdfData(vdfPath, libraryFolderVDF, steamAppsLibraryFolderVDF);

                // ReSharper disable once ForeachCanBeConvertedToQueryUsingAnotherGetEnumerator
                foreach (var path in vdfData.Item1)
                {
                    if (Directory.Exists(Path.Combine(path, steamWorkshopDirectory, appId.ToString())))
                    {
                        result.Add(new WorkshopDirectoryContainer(Path.Combine(path, steamWorkshopDirectory, appId.ToString()).StandardizeDirectorySeparator()));
                    }
                }
            }

            return result.GroupBy(p => p.PathCI).Select(p => p.FirstOrDefault()).OrderBy(p => p!.PathCI.StartsWith(gameDirectory) ? 0 : 1).Select(p => p.Path).ToList();
        }

        /// <summary>
        /// Determines whether a library can be reached. An unmounted disk can leave an empty mount point, so the library folder alone proves nothing.
        /// </summary>
        /// <param name="library">The library.</param>
        /// <returns><c>true</c> if the library can be reached; otherwise, <c>false</c>.</returns>
        public static bool IsLibraryReachable(string library) => Directory.Exists(Path.Combine(library, SteamAppsDirectory));

        /// <summary>
        /// Gets the workshop directories of the libraries that Steam lists for an app, including a library that cannot be reached.
        /// An unreachable one counts only while no reachable library holds the app, so a stale entry never outlives a moved game.
        /// </summary>
        /// <param name="steamRoot">The steam root.</param>
        /// <param name="appId">The application identifier.</param>
        /// <returns>System.Collections.Generic.IReadOnlyCollection&lt;string&gt;.</returns>
        public static IReadOnlyCollection<string> GetListedWorkshopDirectory(string steamRoot, int appId)
        {
            if (string.IsNullOrWhiteSpace(steamRoot) || !Directory.Exists(steamRoot))
            {
                return [];
            }

            var id = appId.ToString();
            var libraries = new List<(string Path, bool Listed)> { (steamRoot.StandardizeDirectorySeparator(), false) };
            try
            {
                var file = new[] { libraryFolderVDF, steamAppsLibraryFolderVDF }.Select(p => Path.Combine(steamRoot, p)).FirstOrDefault(File.Exists);
                // Read before any filter. The usual list leaves out missing and unmounted libraries.
                foreach (var entry in (file == null ? null : LoadVDF(file))?.Value?.Children().OfType<VProperty>() ?? [])
                {
                    if (entry.Value is VObject library && library["path"] is VValue path && Path.IsPathFullyQualified(path.Value<string>() ?? string.Empty))
                    {
                        libraries.Add((path.Value<string>().StandardizeDirectorySeparator(), library["apps"] is VObject apps && apps.ContainsKey(id)));
                    }
                }
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                DIResolver.Get<ILogger>().Error(ex);
                return [];
            }

            // A listing can outlive the game. Only the app manifest proves that a library holds it.
            var held = libraries.Any(p => IsLibraryReachable(p.Path) && File.Exists(Path.Combine(p.Path, SteamAppsDirectory, $"appmanifest_{id}.acf")));
            return libraries.Where(p => p.Listed).Where(p => IsLibraryReachable(p.Path)
                    ? Directory.Exists(Path.Combine(p.Path, steamWorkshopDirectory, id))
                    : !held)
                .Select(p => Path.Combine(p.Path, steamWorkshopDirectory, id)).Distinct().ToList();
        }

        /// <summary>
        /// Gets the steam linux root path.
        /// </summary>
        /// <returns>System.String.</returns>
        private static string GetSteamLinuxRootPath()
        {
            var nativeRootPath = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Steam");
            if (Directory.Exists(nativeRootPath) && File.Exists(Path.Combine(nativeRootPath, "steam")))
            {
                return nativeRootPath;
            }

            if (flatPakResolver.HasFlatpak() && flatPakResolver.IsSteamInstalled())
            {
                return flatPakResolver.GetFlatpakSteamPath();
            }

            return nativeRootPath; // yes fallback to root regardless for backwards compatibility
        }

        /// <summary>
        /// Gets the steam osx root path.
        /// </summary>
        /// <returns>System.String.</returns>
        private static string GetSteamOSXRootPath()
        {
            return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), PathHelper.MergePaths("Library", "Application Support", "Steam"));
        }

        /// <summary>
        /// Gets the steam windows root path.
        /// </summary>
        /// <returns>System.String.</returns>
        private static string GetSteamWindowsRootPath()
        {
#pragma warning disable CA1416 // Validate platform compatibility
            // I know it's supported only on windows hence the OS detection.
            var key = ReadSteamWindowsRegistryKey(RegistryHive.CurrentUser);
            if (string.IsNullOrWhiteSpace(key))
            {
                key = ReadSteamWindowsRegistryKey(RegistryHive.LocalMachine);
            }
#pragma warning restore CA1416 // Validate platform compatibility
            return key;
        }

        /// <summary>
        /// Gets the VDF data.
        /// </summary>
        /// <param name="vdfPath">The VDF path.</param>
        /// <param name="libraryFolderPath">The library folder path.</param>
        /// <param name="steamAppsLibraryFolderPath">The steam apps library folder path.</param>
        /// <returns>(System.Collections.Generic.List&lt;string&gt;, System.Collections.Generic.Dictionary&lt;long, string&gt;).</returns>
        private static (List<string>, Dictionary<long, string>) GetVdfData(string vdfPath, string libraryFolderPath, string steamAppsLibraryFolderPath)
        {
            static string ParseLibraryFolderData(VObject item)
            {
                try
                {
                    var deserialized = item.Value<VObject>().ToJson().ToObject<SteamLibraryFolderData>();
                    if (deserialized.Mounted)
                    {
                        return deserialized.Path.StandardizeDirectorySeparator();
                    }
                }
                catch
                {
                }

                return string.Empty;
            }

            if (!(cachedPaths.ContainsKey(vdfPath) || cachedPaths.ContainsKey(libraryFolderPath) || cachedPaths.ContainsKey(steamAppsLibraryFolderPath)))
            {
                if (File.Exists(vdfPath))
                {
                    var paths = new List<string>();
                    var model = LoadVDF(vdfPath);
                    if (model is not null)
                    {
                        var softwareKeyKey = model.Value.OfType<VProperty>().FirstOrDefault(p => p.Key == "Software");
                        var valveKey = softwareKeyKey?.Value.OfType<VProperty>().FirstOrDefault(p => p.Key == "Valve");
                        var steamKey = valveKey?.Value.OfType<VProperty>().FirstOrDefault(p => p.Key == "Steam");
                        if (steamKey != null)
                        {
                            paths.AddRange(steamKey.Value.OfType<VProperty>().Where(p => p.Key.StartsWith(SteamVDFBaseInstallFolderId) && p.Value.Type == VTokenType.Value).Select(p => (p.Value as VValue)!.Value<string>())
                                .Where(p => !string.IsNullOrWhiteSpace(p)));
                            var compatMapping = steamKey.Value.OfType<VProperty>().FirstOrDefault(p => p.Key.Equals(CompatToolMapping));
                            if (compatMapping != null)
                            {
                                var values = compatMapping.Value.ToList();
                                foreach (var value in values)
                                {
                                    if (value is VProperty vProp)
                                    {
                                        var key = vProp.Key;
                                        if (long.TryParse(key, out var intKey))
                                        {
                                            var name = (vProp.Value["name"] as VValue)!.Value<string>();
                                            protonCache[intKey] = name;
                                        }
                                    }
                                }
                            }
                        }
                    }

                    cachedPaths.Add(vdfPath, paths);
                }

                var loadAppsLibraryFolder = true;
                if (File.Exists(libraryFolderPath))
                {
                    // In newer steam versions and libraries this file is present in config folder
                    loadAppsLibraryFolder = false;
                    var paths = new List<string>();
                    var model = LoadVDF(libraryFolderPath);
                    if (model is { Value: not null } && model.Value.Children().Any())
                    {
                        paths.AddRange(model.Value.Children().OfType<VProperty>().Where(p => p.Value.Type == VTokenType.Object && p.Value is VObject vObject && vObject.Properties().Any(k => k.Key.Equals("path")))
                            .Select(p => ParseLibraryFolderData(p.Value as VObject)).Where(p => !string.IsNullOrWhiteSpace(p)));
                    }

                    cachedPaths.Add(libraryFolderPath, paths);
                }

                if (File.Exists(steamAppsLibraryFolderPath) && loadAppsLibraryFolder)
                {
                    var paths = new List<string>();
                    var model = LoadVDF(steamAppsLibraryFolderPath);
                    if (model is { Value: not null } && model.Value.Children().Any())
                    {
                        paths.AddRange(model.Value.Children().OfType<VProperty>().Where(p => p.Value.Type == VTokenType.Value && p is not null && int.TryParse(p.Key, out _)).Select(p => (p.Value as VValue)!.Value<string>())
                            .Where(p => !string.IsNullOrWhiteSpace(p)));
                    }

                    cachedPaths.Add(steamAppsLibraryFolderPath, paths);
                }
            }

            if (cachedPaths.ContainsKey(vdfPath) || cachedPaths.ContainsKey(libraryFolderPath) || cachedPaths.ContainsKey(steamAppsLibraryFolderPath))
            {
                var result = new List<string>();
                if (cachedPaths.TryGetValue(vdfPath, out var cachedPath))
                {
                    result.AddRange(cachedPath);
                }

                if (cachedPaths.TryGetValue(libraryFolderPath, out var cachedLibPath))
                {
                    result.AddRange(cachedLibPath);
                }

                if (cachedPaths.TryGetValue(steamAppsLibraryFolderPath, out var cachedFolderPath))
                {
                    result.AddRange(cachedFolderPath);
                }

                return (result.Distinct().ToList(), new Dictionary<long, string>(protonCache));
            }

            return ([], new Dictionary<long, string>(protonCache));
        }

        /// <summary>
        /// Loads the VDF.
        /// </summary>
        /// <param name="path">The path.</param>
        /// <returns>VProperty.</returns>
        private static VProperty LoadVDF(string path)
        {
            var content = File.ReadAllText(path);
            if (!string.IsNullOrWhiteSpace(content))
            {
                try
                {
                    return VdfConvert.Deserialize(content, vdfSerializerSettings);
                }
                catch (Exception ex)
                {
                    var logger = DIResolver.Get<ILogger>();
                    logger.Error(new Exception($"Failed parsing {path}", ex));
                }
            }

            return null;
        }

        /// <summary>
        /// Reads the steam Windows registry key.
        /// </summary>
        /// <param name="registryHive">The registry hive.</param>
        /// <returns>System.String.</returns>
        private static string ReadSteamWindowsRegistryKey(RegistryHive registryHive)
        {
#pragma warning disable CA1416 // Validate platform compatibility
            using var key = registryHive.GetRegistryKey(SteamRegistryPath);
            var value = key?.GetValue(SteamRegistrySubKey);
            return value != null ? value.ToString() : string.Empty;
#pragma warning restore CA1416 // Validate platform compatibility
        }

        #endregion Methods

        #region Classes

        /// <summary>
        /// Class WorkshopDirectoryContainer.
        /// </summary>
        private class WorkshopDirectoryContainer
        {
            #region Constructors

            /// <summary>
            /// Initializes a new instance of the <see cref="WorkshopDirectoryContainer" /> class.
            /// </summary>
            /// <param name="path">The path.</param>
            public WorkshopDirectoryContainer(string path)
            {
                Path = path;
            }

            #endregion Constructors

            #region Properties

            /// <summary>
            /// Gets the path.
            /// </summary>
            /// <value>The path.</value>
            public string Path
            {
                get;
            }

            /// <summary>
            /// Gets the path ci.
            /// </summary>
            /// <value>The path ci.</value>
            public string PathCI
            {
                get
                {
                    return Path.ToLowerInvariant();
                }
            }

            #endregion Properties
        }

        #endregion Classes
    }
}
