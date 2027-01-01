// ***********************************************************************
// Assembly         : IronyModManager.IO
// Author           : Mario
// Created          : 03-31-2020
//
// Last Modified By : Mario
// Last Modified On : 05-18-2026
// ***********************************************************************
// <copyright file="ModWriter.cs" company="Mario">
//     Mario
// </copyright>
// <summary></summary>
// ***********************************************************************

using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Security.Principal;
using System.Threading.Tasks;
using AutoMapper;
using IronyModManager.IO.Common;
using IronyModManager.IO.Common.MessageBus;
using IronyModManager.IO.Common.Mods;
using IronyModManager.IO.Mods.Exporter;
using IronyModManager.Models.Common;
using IronyModManager.Shared;
using IronyModManager.Shared.MessageBus;
using Newtonsoft.Json;
using Nito.AsyncEx;

namespace IronyModManager.IO.Mods
{
    /// <summary>
    /// Class ModWriter.
    /// Implements the <see cref="IronyModManager.IO.Common.Mods.IModWriter" />
    /// </summary>
    /// <seealso cref="IronyModManager.IO.Common.Mods.IModWriter" />
    [ExcludeFromCoverage("Skipping testing IO logic.")]
    public partial class ModWriter : IModWriter
    {
        #region Fields

        /// <summary>
        /// The integrity check
        /// </summary>
        private const string IntegrityCheck = nameof(IronyModManager) + "_IntegrityCheck" + ".txt";

        /// <summary>
        /// The write lock
        /// </summary>
        private static readonly AsyncLock writeLock = new();

        /// <summary>
        /// The drive information provider
        /// </summary>
        private readonly IDriveInfoProvider driveInfoProvider;

        /// <summary>
        /// The json exporter
        /// </summary>
        private readonly JsonExporter jsonExporter;

        /// <summary>
        /// The logger
        /// </summary>
        private readonly ILogger logger;

        /// <summary>
        /// The mapper
        /// </summary>
        private readonly IMapper mapper;

        /// <summary>
        /// The mbus
        /// </summary>
        private readonly IMessageBus mbus;

        /// <summary>
        /// The sqlite exporter
        /// </summary>
        private readonly SQLiteExporter sqliteExporter;

        /// <summary>
        /// The sqlite exporter beta
        /// </summary>
        private readonly SQLiteExporter sqliteExporterBeta;

        #endregion Fields

        #region Constructors

        /// <summary>
        /// Initializes a new instance of the <see cref="ModWriter" /> class.
        /// </summary>
        /// <param name="logger">The logger.</param>
        /// <param name="mapper">The mapper.</param>
        /// <param name="driveInfoProvider">The drive information provider.</param>
        /// <param name="mbus">The mbus.</param>
        public ModWriter(ILogger logger, IMapper mapper, IDriveInfoProvider driveInfoProvider, IMessageBus mbus)
        {
            jsonExporter = new JsonExporter();
            sqliteExporter = new SQLiteExporter(logger, false);
            sqliteExporterBeta = new SQLiteExporter(logger, true);
            this.logger = logger;
            this.mapper = mapper;
            this.driveInfoProvider = driveInfoProvider;
            this.mbus = mbus;
        }

        #endregion Constructors

        #region Methods

        /// <summary>
        /// Apply mods as an asynchronous operation.
        /// </summary>
        /// <param name="parameters">The parameters.</param>
        /// <returns>A Task&lt;System.Boolean&gt; representing the asynchronous operation.</returns>
        /// <exception cref="System.ArgumentException">Invalid descriptor type.</exception>
        public async Task<bool> ApplyModsAsync(ModWriterParameters parameters)
        {
            if (parameters.DescriptorType == DescriptorType.None)
            {
                throw new ArgumentException("Invalid descriptor type.");
            }

            Task<bool>[] tasks;

            using (await writeLock.LockAsync())
            {
                if (parameters.DescriptorType == DescriptorType.JsonMetadataV2)
                {
                    tasks =
                    [
                        Task.Run(async () => await jsonExporter.ExportModsAsync(parameters))
                    ];
                }
                else
                {
                    tasks =
                    [
                        Task.Run(async () => await sqliteExporter.ExportAsync(parameters)),
                        Task.Run(async () => await sqliteExporterBeta.ExportAsync(parameters)),
                        Task.Run(async () => await jsonExporter.ExportModsAsync(parameters))
                    ];
                }

                await Task.WhenAll(tasks);
            }

            return tasks.All(p => p.Result);
        }

        /// <summary>
        /// Determines whether this instance [can write to mod directory] the specified parameters.
        /// </summary>
        /// <param name="parameters">The parameters.</param>
        /// <returns>Task&lt;System.Boolean&gt;.</returns>
        public Task<bool> CanWriteToModDirectoryAsync(ModWriterParameters parameters)
        {
            var fullPath = Path.Combine(parameters.RootDirectory ?? string.Empty, parameters.Path ?? string.Empty);

            // If drive doesn't exist it should not return a value
            var size = driveInfoProvider.GetFreeSpace(fullPath);
            if (size.HasValue)
            {
                if (RuntimeInformation.IsOSPlatform(OSPlatform.Windows))
                {
                    // Partially prepare handling for #478
                    var parentFolder = parameters.RootDirectory ?? parameters.Path;
                    var integrityCheck = Path.Combine(parentFolder, IntegrityCheck);
                    if (!File.Exists(integrityCheck))
                    {
                        if (!Directory.Exists(parentFolder))
                        {
                            // If the base directory does not exist, bail out and fail
                            var el = parentFolder.StandardizeDirectorySeparator().Split(Path.DirectorySeparatorChar);
                            if (el.Length <= 1)
                            {
                                // Real genius you picked C, D or whatever drive
                                return Task.FromResult(false);
                            }

                            var root = Path.Combine(el[0], el[1]);
                            if (!Directory.Exists(root) && !IsAdmin())
                            {
                                return Task.FromResult(false);
                            }
                        }
                        else
                        {
                            try
                            {
                                if (!File.Exists(integrityCheck))
                                {
                                    _ = File.Create(integrityCheck);
                                }
                            }
                            catch
                            {
                                return Task.FromResult(false);
                            }
                        }
                    }
                }

                return Task.FromResult(true);
            }

            return Task.FromResult(false);
        }

        /// <summary>
        /// Creates the mod directory asynchronous.
        /// </summary>
        /// <param name="parameters">The parameters.</param>
        /// <returns>Task&lt;System.Boolean&gt;.</returns>
        public Task<bool> CreateModDirectoryAsync(ModWriterParameters parameters)
        {
            var fullPath = Path.Combine(parameters.RootDirectory ?? string.Empty, parameters.Path ?? string.Empty);
            if (!Directory.Exists(fullPath))
            {
                Directory.CreateDirectory(fullPath);
                return Task.FromResult(true);
            }

            return Task.FromResult(false);
        }

        /// <summary>
        /// Deletes the descriptor asynchronous.
        /// </summary>
        /// <param name="parameters">The parameters.</param>
        /// <returns>Task&lt;System.Boolean&gt;.</returns>
        public Task<bool> DeleteDescriptorAsync(ModWriterParameters parameters)
        {
            Task<bool> delete()
            {
                var fullPath = Path.Combine(parameters.RootDirectory ?? string.Empty, parameters.Path ?? parameters.Mod?.DescriptorFile ?? string.Empty);
                if (File.Exists(fullPath))
                {
                    DiskOperations.DeleteFile(fullPath);
                    return Task.FromResult(true);
                }

                return Task.FromResult(false);
            }

            var retry = new RetryStrategy();
            return retry.RetryActionAsync(() => delete());
        }

        /// <summary>
        /// Descriptors the exists asynchronous.
        /// </summary>
        /// <param name="parameters">The parameters.</param>
        /// <returns>Task&lt;System.Boolean&gt;.</returns>
        public Task<bool> DescriptorExistsAsync(ModWriterParameters parameters)
        {
            var fullPath = Path.Combine(parameters.RootDirectory ?? string.Empty, parameters.Mod.DescriptorFile ?? string.Empty);
            return Task.FromResult(File.Exists(fullPath));
        }

        /// <summary>
        /// Formats the name of the prefix mod.
        /// </summary>
        /// <param name="prefix">The prefix.</param>
        /// <param name="name">The name.</param>
        /// <returns>System.String.</returns>
        public string FormatPrefixModName(string prefix, string name)
        {
            return !string.IsNullOrWhiteSpace(prefix) ? $"{prefix}{name}" : name;
        }

        /// <summary>
        /// Mods the directory exists.
        /// </summary>
        /// <param name="parameters">The parameters.</param>
        /// <returns><c>true</c> if XXXX, <c>false</c> otherwise.</returns>
        public virtual bool ModDirectoryExists(ModWriterParameters parameters)
        {
            var fullPath = Path.Combine(parameters.RootDirectory ?? string.Empty, parameters.Path ?? string.Empty);
            return Directory.Exists(fullPath) && Directory.EnumerateFiles(fullPath, "*", SearchOption.AllDirectories).Any(p => !PatchCompatibility.IsReserved(Path.GetFileName(p)));
        }

        /// <summary>
        /// Mods the directory exists asynchronous.
        /// </summary>
        /// <param name="parameters">The parameters.</param>
        /// <returns>Task&lt;System.Boolean&gt;.</returns>
        public virtual Task<bool> ModDirectoryExistsAsync(ModWriterParameters parameters)
        {
            return Task.FromResult(ModDirectoryExists(parameters));
        }

        /// <summary>
        /// Purges the mod directory asynchronous.
        /// </summary>
        /// <param name="parameters">The parameters.</param>
        /// <param name="deleteAll">if set to <c>true</c> [delete all].</param>
        /// <returns>Task&lt;System.Boolean&gt;.</returns>
        public Task<bool> PurgeModDirectoryAsync(ModWriterParameters parameters, bool deleteAll = false)
        {
            Task<bool> purge()
            {
                var fullPath = Path.Combine(parameters.RootDirectory ?? string.Empty, parameters.Path ?? string.Empty);
                if (Directory.Exists(fullPath))
                {
                    if (deleteAll) new PatchCompatibility().VerifyDetachedDirectory(fullPath);
                    if (!deleteAll)
                    {
                        var files = Directory.EnumerateFiles(fullPath, "*", SearchOption.TopDirectoryOnly);
                        foreach (var item in files)
                        {
                            if (!PatchCompatibility.IsReserved(Path.GetFileName(item))) DiskOperations.DeleteFile(item);
                        }
                    }
                    else
                    {
                        DiskOperations.DeleteDirectory(fullPath, true);
                    }

                    return Task.FromResult(true);
                }
                else if (File.Exists(fullPath))
                {
                    DiskOperations.DeleteFile(fullPath);
                    var directory = Path.GetDirectoryName(fullPath);
                    var files = Directory.EnumerateFiles(directory!, "*", SearchOption.AllDirectories);
                    if (!files.Any())
                    {
                        DiskOperations.DeleteDirectory(directory, true);
                    }

                    return Task.FromResult(true);
                }

                return Task.FromResult(false);
            }

            var retry = new RetryStrategy();
            return retry.RetryActionAsync(purge);
        }

        /// <summary>
        /// Sets the descriptor lock asynchronous.
        /// </summary>
        /// <param name="parameters">The parameters.</param>
        /// <param name="isLocked">if set to <c>true</c> [is locked].</param>
        /// <returns>Task&lt;System.Boolean&gt;.</returns>
        public Task<bool> SetDescriptorLockAsync(ModWriterParameters parameters, bool isLocked)
        {
            var fullPath = Path.Combine(parameters.RootDirectory ?? string.Empty, parameters.Mod.DescriptorFile ?? string.Empty);
            if (File.Exists(fullPath))
            {
                _ = new System.IO.FileInfo(fullPath) { IsReadOnly = isLocked };
                return Task.FromResult(true);
            }

            return Task.FromResult(false);
        }

        /// <summary>
        /// Write descriptor as an asynchronous operation.
        /// </summary>
        /// <param name="parameters">The parameters.</param>
        /// <param name="writeDescriptorInModDirectory">if set to <c>true</c> [write descriptor in mod directory].</param>
        /// <returns>A Task&lt;System.Boolean&gt; representing the asynchronous operation.</returns>
        /// <exception cref="System.ArgumentException">Invalid descriptor type.</exception>
        public async Task<bool> WriteDescriptorAsync(ModWriterParameters parameters, bool writeDescriptorInModDirectory)
        {
            if (parameters.DescriptorType == DescriptorType.None)
            {
                throw new ArgumentException("Invalid descriptor type.");
            }

            async Task<bool> writeDescriptors()
            {
                // ReSharper disable once CommentTypo
                // If needed I've got a much more complex serializer, it is written for Kerbal Space Program but the structure seems to be the same though this is much simpler
                var fullPath = Path.Combine(parameters.RootDirectory ?? string.Empty, parameters.Path ?? string.Empty);
                await writeDescriptor(fullPath, false);

                // Attempt to fix issues where the game decides to delete local zipped mod descriptors (I'm assuming this happens to all pdx games)
                if (parameters.LockDescriptor && File.Exists(fullPath))
                {
                    _ = new System.IO.FileInfo(fullPath) { IsReadOnly = true };
                }

                if (writeDescriptorInModDirectory)
                {
                    var modPath = Path.Combine(parameters.Mod.FileName ?? string.Empty, parameters.DescriptorType == DescriptorType.DescriptorMod ? Shared.Constants.DescriptorFile : Shared.Constants.DescriptorJsonMetadata);
                    if (parameters.DescriptorType is DescriptorType.JsonMetadata or DescriptorType.JsonMetadataV2)
                    {
                        var dir = Path.GetDirectoryName(modPath);
                        if (!Directory.Exists(dir))
                        {
                            Directory.CreateDirectory(dir!);
                        }
                    }

                    await writeDescriptor(modPath, true);
                }

                return true;
            }

            // ReSharper disable once UnusedLocalFunctionReturnValue
            async Task<bool> writeDescriptor(string fullPath, bool truncatePath)
            {
                bool? state = null;
                if (File.Exists(fullPath))
                {
                    var fileInfo = new System.IO.FileInfo(fullPath);
                    state = fileInfo.IsReadOnly;
                    fileInfo.IsReadOnly = false;
                }

                await using var fs = new FileStream(fullPath!, FileMode.Create, FileAccess.Write, FileShare.Read);
                var result = await WriteDescriptorToStreamAsync(parameters, fs, truncatePath);
                if (state.HasValue)
                {
                    _ = new System.IO.FileInfo(fullPath) { IsReadOnly = state.GetValueOrDefault() };
                }

                return result;
            }

            var retry = new RetryStrategy();
            return await retry.RetryActionAsync(writeDescriptors);
        }

        /// <summary>
        /// Writes the descriptor to stream asynchronous.
        /// </summary>
        /// <param name="parameters">The parameters.</param>
        /// <param name="stream">The stream.</param>
        /// <param name="truncatePath">if set to <c>true</c> [truncate path].</param>
        /// <returns>Task&lt;System.Boolean&gt;.</returns>
        /// <exception cref="System.ArgumentException">Invalid descriptor type.</exception>
        public Task<bool> WriteDescriptorToStreamAsync(ModWriterParameters parameters, Stream stream, bool truncatePath = false)
        {
            return parameters.DescriptorType == DescriptorType.None ? throw new ArgumentException("Invalid descriptor type.") : WriteDescriptorToStreamInternalAsync(parameters.Mod, stream, parameters.DescriptorType, truncatePath);
        }

        /// <summary>
        /// write descriptor to stream internal as an asynchronous operation.
        /// </summary>
        /// <param name="mod">The mod.</param>
        /// <param name="stream">The stream.</param>
        /// <param name="descriptorType">Type of the descriptor.</param>
        /// <param name="truncatePath">if set to <c>true</c> [truncate path].</param>
        /// <returns><c>true</c> if XXXX, <c>false</c> otherwise.</returns>
        protected async Task<bool> WriteDescriptorToStreamInternalAsync(IMod mod, Stream stream, DescriptorType descriptorType, bool truncatePath = false)
        {
            var request = new GameInfoRequestEvent(mod.Game);
            await mbus.PublishAsync(request);
            var protonPrefix = LinuxProtonResolver.GetProtonPrefix(request.BaseSteamDir, request.SteamAppId);

            async Task serializeDescriptorMod(IMod content, StreamWriter sw)
            {
                var props = content.GetType().GetProperties().Where(p => Attribute.IsDefined(p, typeof(DescriptorPropertyAttribute)));
                foreach (var prop in props)
                {
                    var attr = Attribute.GetCustomAttribute(prop, typeof(DescriptorPropertyAttribute), true) as DescriptorPropertyAttribute;
                    if (content.VersionFallback && prop.Name == nameof(IMod.Version)) continue;
                    var val = prop.GetValue(content, null);
                    if (val is IEnumerable<string> col)
                    {
                        if (col.Any())
                        {
                            if (attr!.KeyedArray)
                            {
                                foreach (var item in col)
                                {
                                    var inner = item;
                                    if (attr.TranslateProtonPath && request.IsProton && !string.IsNullOrWhiteSpace(protonPrefix))
                                    {
                                        inner = LinuxProtonResolver.ToProtonPath(inner, protonPrefix);
                                    }

                                    await sw.WriteLineAsync($"{attr.PropertyName}=\"{inner.Replace("\"", "\\\"")}\"");
                                }
                            }
                            else
                            {
                                await sw.WriteLineAsync($"{attr.PropertyName}={{");
                                foreach (var item in col)
                                {
                                    var inner = item;
                                    if (attr.TranslateProtonPath && request.IsProton && !string.IsNullOrWhiteSpace(protonPrefix))
                                    {
                                        inner = LinuxProtonResolver.ToProtonPath(inner, protonPrefix);
                                    }

                                    await sw.WriteLineAsync($"\t\"{inner.Replace("\"", "\\\"")}\"");
                                }

                                await sw.WriteLineAsync("}");
                            }
                        }
                    }
                    else
                    {
                        var inner = val != null ? val.ToString() : string.Empty;
                        if (!string.IsNullOrWhiteSpace(inner))
                        {
                            if (attr!.TranslateProtonPath && request.IsProton && !string.IsNullOrWhiteSpace(protonPrefix))
                            {
                                inner = LinuxProtonResolver.ToProtonPath(inner, protonPrefix);
                            }

                            if (attr!.AlternateNameEndsWithCondition?.Count() > 0 && attr.AlternateNameEndsWithCondition.Any(p => val!.ToString()!.EndsWith(p, StringComparison.OrdinalIgnoreCase)))
                            {
                                await sw.WriteLineAsync($"{attr.AlternatePropertyName}=\"{inner.Replace("\"", "\\\"")}\"");
                            }
                            else
                            {
                                await sw.WriteLineAsync($"{attr.PropertyName}=\"{inner.Replace("\"", "\\\"")}\"");
                            }
                        }
                    }
                }
            }

            async Task serializeJsonDescriptorMod(IMod content, StreamWriter sw)
            {
                var customData = content.AdditionalData != null ? new Dictionary<string, object>(content.AdditionalData) : new Dictionary<string, object>();
                if (content.ReplacePath != null && content.ReplacePath.Any())
                {
                    customData[Shared.Constants.JsonMetadataReplacePaths] = content.ReplacePath;
                }

                if (content.UserDir != null && content.UserDir.Any())
                {
                    customData[Shared.Constants.DescriptorUserDir] = content.UserDir;
                }

                var relationshipData = new List<Dictionary<string, object>>();
                if (content.RelationshipData != null)
                {
                    relationshipData.AddRange(content.RelationshipData.Select(relData => new Dictionary<string, object>(relData)));
                }

                var filename = content.FileName;
                if (request.IsProton && !string.IsNullOrWhiteSpace(protonPrefix))
                {
                    filename = LinuxProtonResolver.ToProtonPath(filename, protonPrefix);
                }

                var metaData = new JsonMetadata
                {
                    Id = !string.IsNullOrWhiteSpace(content.JsonId) ? content.JsonId : content.RemoteId.HasValue ? content.RemoteId.ToString() : string.Empty,
                    Name = content.Name,
                    Path = filename,
                    Relationships = relationshipData,
                    SupportedGameVersion = content.Version,
                    Tags = content.Tags != null ? content.Tags.ToList() : [],
                    ShortDescription = string.Empty,
                    Version = content.ModVersion ?? string.Empty,
                    GameCustomData = customData
                };
                var json = JsonConvert.SerializeObject(metaData, Formatting.Indented);
                await sw.WriteAsync(json);
            }

            if (truncatePath)
            {
                mod = mapper.Map<IMod>(mod);
                mod.FileName = descriptorType is DescriptorType.JsonMetadata or DescriptorType.JsonMetadataV2 ? null : string.Empty;
            }

            await using var sw = new StreamWriter(stream, leaveOpen: true);
            if (descriptorType == DescriptorType.DescriptorMod)
            {
                await serializeDescriptorMod(mod, sw);
            }
            else
            {
                await serializeJsonDescriptorMod(mod, sw);
            }

            await sw.FlushAsync();
            return true;
        }

        /// <summary>
        /// Determines whether this instance is admin.
        /// </summary>
        /// <returns>bool.</returns>
        private bool IsAdmin()
        {
            try
            {
                if (RuntimeInformation.IsOSPlatform(OSPlatform.Windows))
                {
                    using var identity = WindowsIdentity.GetCurrent();
                    return new WindowsPrincipal(identity).IsInRole(WindowsBuiltInRole.Administrator);
                }

                return false;
            }
            catch
            {
                return false;
            }
        }

        #endregion Methods

        #region Classes

        /// <summary>
        /// Class JsonMetadata.
        /// </summary>
        private class JsonMetadata
        {
            #region Properties

            /// <summary>
            /// Gets or sets the game custom data.
            /// </summary>
            /// <value>The game custom data.</value>
            [JsonProperty("game_custom_data", NullValueHandling = NullValueHandling.Include)]
            public Dictionary<string, object> GameCustomData { get; set; }

            /// <summary>
            /// Gets or sets the identifier.
            /// </summary>
            /// <value>The identifier.</value>
            [JsonProperty("id", NullValueHandling = NullValueHandling.Include)]
            public string Id { get; set; }

            /// <summary>
            /// Gets or sets the name.
            /// </summary>
            /// <value>The name.</value>
            [JsonProperty("name", NullValueHandling = NullValueHandling.Include)]
            public string Name { get; set; }

            /// <summary>
            /// Gets or sets the path.
            /// </summary>
            /// <value>The path.</value>
            [JsonProperty("path", NullValueHandling = NullValueHandling.Ignore)]
            public string Path { get; set; }

            /// <summary>
            /// Gets or sets the relationships.
            /// </summary>
            /// <value>The relationships.</value>
            [JsonProperty("relationships", NullValueHandling = NullValueHandling.Include)]
            public List<Dictionary<string, object>> Relationships { get; set; }

            /// <summary>
            /// Gets or sets the short description.
            /// </summary>
            /// <value>The short description.</value>
            [JsonProperty("short_description", NullValueHandling = NullValueHandling.Include)]
            public string ShortDescription { get; set; }

            /// <summary>
            /// Gets or sets the supported game version.
            /// </summary>
            /// <value>The supported game version.</value>
            [JsonProperty("supported_game_version", NullValueHandling = NullValueHandling.Include)]
            public string SupportedGameVersion { get; set; }

            /// <summary>
            /// Gets or sets the tags.
            /// </summary>
            /// <value>The tags.</value>
            [JsonProperty("tags", NullValueHandling = NullValueHandling.Include)]
            public List<string> Tags { get; set; }

            /// <summary>
            /// Gets or sets the version.
            /// </summary>
            /// <value>The version.</value>
            [JsonProperty("version", NullValueHandling = NullValueHandling.Include)]
            public string Version { get; set; }

            #endregion Properties
        }

        #endregion Classes
    }
}
