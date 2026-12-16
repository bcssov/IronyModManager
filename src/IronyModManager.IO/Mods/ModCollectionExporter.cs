// ***********************************************************************
// Assembly         : IronyModManager.IO
// Author           : Mario
// Created          : 03-09-2020
//
// Last Modified By : Mario
// Last Modified On : 05-18-2026
// ***********************************************************************
// <copyright file="ModCollectionExporter.cs" company="Mario">
//     Mario
// </copyright>
// <summary></summary>
// ***********************************************************************

using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading.Tasks;
using AutoMapper;
using Ionic.Zip;
using IronyModManager.DI;
using IronyModManager.IO.Common;
using IronyModManager.IO.Common.MessageBus;
using IronyModManager.IO.Common.Models;
using IronyModManager.IO.Common.Mods;
using IronyModManager.IO.Common.Streams;
using IronyModManager.IO.Mods.Exporter;
using IronyModManager.IO.Mods.Importers;
using IronyModManager.Models.Common;
using IronyModManager.Shared;
using IronyModManager.Shared.Configuration;
using IronyModManager.Shared.MessageBus;
using Newtonsoft.Json;

namespace IronyModManager.IO.Mods
{
    /// <summary>
    /// Class ModCollectionExporter.
    /// Implements the <see cref="IronyModManager.IO.Common.Mods.IModCollectionExporter" />
    /// </summary>
    /// <seealso cref="IronyModManager.IO.Common.Mods.IModCollectionExporter" />
    /// <remarks>Initializes a new instance of the <see cref="ModCollectionExporter" /> class.</remarks>
    [ExcludeFromCoverage("Skipping testing IO logic.")]
    public class ModCollectionExporter(IModWriter modWriter, ILogger logger, IMessageBus messageBus, IMapper mapper) : IModCollectionExporter
    {
        #region Fields

        /// <summary>
        /// The logger
        /// </summary>
        private readonly ILogger logger = logger;

        /// <summary>
        /// The mapper
        /// </summary>
        private readonly IMapper mapper = mapper;

        /// <summary>
        /// The message bus
        /// </summary>
        private readonly IMessageBus messageBus = messageBus;

        /// <summary>
        /// The mod writer
        /// </summary>
        private readonly IModWriter modWriter = modWriter;

        /// <summary>
        /// The paradox importer
        /// </summary>
        private readonly ParadoxImporter paradoxImporter = new(logger);

        /// <summary>
        /// The paradox launcher exporter
        /// </summary>
        private readonly ParadoxLauncherExporter paradoxLauncherExporter = new();

        /// <summary>
        /// The paradox launcher exporter202010
        /// </summary>
        private readonly ParadoxLauncherExporter202110 paradoxLauncherExporter202110 = new();

        /// <summary>
        /// The paradox launcher importer
        /// </summary>
        private readonly ParadoxLauncherImporter paradoxLauncherImporter = new(logger);

        /// <summary>
        /// The paradox launcher importer beta
        /// </summary>
        private readonly ParadoxLauncherImporterBeta paradoxLauncherImporterBeta = new(logger);

        /// <summary>
        /// The paradoxos importer
        /// </summary>
        private readonly ParadoxosImporter paradoxosImporter = new(logger);

        #endregion Fields

        #region Methods

        /// <summary>
        /// Exports the asynchronous.
        /// </summary>
        /// <param name="parameters">The parameters.</param>
        /// <returns>Task&lt;System.Boolean&gt;.</returns>
        /// <exception cref="ArgumentException">Invalid descriptor type</exception>
        /// <exception cref="System.ArgumentException">Invalid descriptor type</exception>
        public async Task<bool> ExportAsync(ModCollectionExporterParams parameters)
        {
            if (parameters.DescriptorType == DescriptorType.None)
            {
                throw new ArgumentException("Invalid descriptor type");
            }

            double processed = 0;
            double previousProgress = 0;

            void saveProgress(object sender, SaveProgressEventArgs e)
            {
                switch (e.EventType)
                {
                    case ZipProgressEventType.Saving_AfterWriteEntry:
                        processed++;
                        var perc = GetProgressPercentage(e.EntriesTotal, processed, 100);
                        if (perc.IsNotNearlyEqual(previousProgress))
                        {
                            messageBus.Publish(new ModExportProgressEvent(perc));
                            previousProgress = perc;
                        }

                        if (e.CurrentEntry is { InputStream: not null })
                        {
                            e.CurrentEntry.InputStream.Close();
                            e.CurrentEntry.InputStream.Dispose();
                        }

                        break;
                }
            }

            IMod cloneMod(IMod mod)
            {
                var newMod = DIResolver.Get<IMod>();
                newMod.DescriptorFile = mod.DescriptorFile;
                newMod.FileName = mod.FileName;
                newMod.Name = modWriter.FormatPrefixModName(parameters.ModNameOverride, mod.Name);
                newMod.Source = mod.Source;
                newMod.Version = mod.Version;
                newMod.FullPath = mod.FullPath;
                newMod.RemoteId = mod.RemoteId;
                newMod.Picture = mod.Picture;
                newMod.ReplacePath = mod.ReplacePath;
                newMod.Tags = mod.Tags;
                newMod.UserDir = mod.UserDir;
                newMod.Order = mod.Order;
                newMod.Game = mod.Game;
                var dependencies = mod.Dependencies;
                if (dependencies != null && dependencies.Any())
                {
                    var newDependencies = new List<string>();

                    // ReSharper disable once LoopCanBeConvertedToQuery
                    foreach (var item in dependencies)
                    {
                        newDependencies.Add(modWriter.FormatPrefixModName(parameters.ModNameOverride, item));
                    }

                    newMod.Dependencies = newDependencies;
                }

                return newMod;
            }

            var patchCompatibility = new PatchCompatibility();
            foreach (var mod in parameters.ExportMods ?? [])
            {
                if (Directory.Exists(mod.FullPath))
                {
                    patchCompatibility.VerifyDetachedDirectory(mod.FullPath);
                }
                else if (IsArchivedMod(mod.FullPath) && File.Exists(mod.FullPath))
                {
                    using var detached = File.OpenRead(mod.FullPath);
                    InspectDetachedPatchArchive(detached);
                }
            }
            var ulimitBypass = DIResolver.Get<IDomainConfiguration>().GetOptions().OSXOptions.UseFileStreams;
            var content = JsonConvert.SerializeObject(parameters.Mod, Newtonsoft.Json.Formatting.None);
            using var dataStream = new MemoryStream(Encoding.UTF8.GetBytes(content));

            var streams = new List<Stream> { dataStream };
            using var zip = new ZipFile();
            zip.UseZip64WhenSaving = Zip64Option.AsNecessary;
            zip.AddEntry(Common.Constants.ExportedModContentId, dataStream);

            if (Directory.Exists(parameters.ModDirectory) && !parameters.ExportModOrderOnly)
            {
                var files = Directory.GetFiles(parameters.ModDirectory, "*.*", SearchOption.AllDirectories);
                if (RuntimeInformation.IsOSPlatform(OSPlatform.OSX) && !ulimitBypass)
                {
                    // Yeah, osx sucks (ulimit bypass)
                    foreach (var item in files)
                    {
                        var fs = new OnDemandFileStream(item, FileMode.Open, FileAccess.Read, FileShare.Read);
                        var ms = new MemoryStream();
                        await fs.CopyToAsync(ms);
                        var file = item.Replace(parameters.ModDirectory, string.Empty).Trim('\\').Trim('/');
                        var entry = zip.AddEntry(file, ms);
                        entry.AlternateEncoding = Encoding.UTF8;
                        entry.AlternateEncodingUsage = ZipOption.AsNecessary;
                        fs.Close();
                        await fs.DisposeAsync();
                        streams.Add(ms);
                    }
                }
                else
                {
                    foreach (var item in files)
                    {
                        var fs = new OnDemandFileStream(item, FileMode.Open, FileAccess.Read, FileShare.Read);
                        var file = item.Replace(parameters.ModDirectory, string.Empty).Trim('\\').Trim('/');
                        var entry = zip.AddEntry(file, fs);
                        entry.AlternateEncoding = Encoding.UTF8;
                        entry.AlternateEncodingUsage = ZipOption.AsNecessary;
                        streams.Add(fs);
                    }
                }
            }

            if ((parameters.ExportMods?.Any()).GetValueOrDefault())
            {
                if (parameters.DescriptorType == DescriptorType.DescriptorMod)
                {
                    var prefixDataStream = new MemoryStream(Encoding.UTF8.GetBytes(parameters.ModNameOverride));
                    streams.Add(prefixDataStream);
                    zip.AddEntry(Path.Combine(Common.Constants.ModExportPath, Shared.Constants.ModNamePrefixOverride), prefixDataStream);
                }

                var collectionPrefix = parameters.Mod.Name.GenerateShortFileNameHashId(4).GenerateValidFileName();
                var archiveNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

                // Keep the legacy name for the first payload and reserve a distinct path for each collision.
                string reserveArchiveName(string hash, string extension = "")
                {
                    var prefix = collectionPrefix + "_" + hash;
                    var name = prefix + extension;
                    for (var suffix = 2; !archiveNames.Add(name); suffix++)
                    {
                        name = $"{prefix}_{suffix}{extension}";
                    }

                    return name;
                }

                foreach (var mod in parameters.ExportMods!)
                {
                    if (Directory.Exists(mod.FullPath))
                    {
                        var files = Directory.GetFiles(mod.FullPath, "*.*", SearchOption.AllDirectories);
                        var archiveName = reserveArchiveName(mod.Name.GenerateValidFileName().GenerateShortFileNameHashId(8));
                        if (RuntimeInformation.IsOSPlatform(OSPlatform.OSX) && !ulimitBypass)
                        {
                            foreach (var item in files)
                            {
                                var file = Path.Combine(Common.Constants.ModExportPath, archiveName,
                                    item.Replace(mod.FullPath, string.Empty).Trim('\\').Trim('/'));
                                if (item.EndsWith(Shared.Constants.DescriptorJsonMetadata) && parameters.DescriptorType is DescriptorType.JsonMetadata or DescriptorType.JsonMetadataV2)
                                {
                                    var ms = new MemoryStream();
                                    await modWriter.WriteDescriptorToStreamAsync(new ModWriterParameters { Mod = cloneMod(mod), DescriptorType = parameters.DescriptorType }, ms, true);
                                    ms.Seek(0, SeekOrigin.Begin);
                                    var entry = zip.AddEntry(file, ms);
                                    entry.AlternateEncoding = Encoding.UTF8;
                                    entry.AlternateEncodingUsage = ZipOption.AsNecessary;
                                    streams.Add(ms);
                                }
                                else
                                {
                                    var fs = new OnDemandFileStream(item, FileMode.Open, FileAccess.Read, FileShare.Read);
                                    var ms = new MemoryStream();
                                    await fs.CopyToAsync(ms);
                                    var entry = zip.AddEntry(file, ms);
                                    entry.AlternateEncoding = Encoding.UTF8;
                                    entry.AlternateEncodingUsage = ZipOption.AsNecessary;
                                    fs.Close();
                                    await fs.DisposeAsync();
                                    streams.Add(ms);
                                }
                            }
                        }
                        else
                        {
                            foreach (var item in files)
                            {
                                var file = Path.Combine(Common.Constants.ModExportPath, archiveName,
                                    item.Replace(mod.FullPath, string.Empty).Trim('\\').Trim('/'));
                                if (item.EndsWith(Shared.Constants.DescriptorJsonMetadata) && parameters.DescriptorType is DescriptorType.JsonMetadata or DescriptorType.JsonMetadataV2)
                                {
                                    var ms = new MemoryStream();
                                    await modWriter.WriteDescriptorToStreamAsync(new ModWriterParameters { Mod = cloneMod(mod), DescriptorType = parameters.DescriptorType }, ms, true);
                                    ms.Seek(0, SeekOrigin.Begin);
                                    var entry = zip.AddEntry(file, ms);
                                    entry.AlternateEncoding = Encoding.UTF8;
                                    entry.AlternateEncodingUsage = ZipOption.AsNecessary;
                                    streams.Add(ms);
                                }
                                else
                                {
                                    var fs = new OnDemandFileStream(item, FileMode.Open, FileAccess.Read, FileShare.Read);
                                    var entry = zip.AddEntry(file, fs);
                                    entry.AlternateEncoding = Encoding.UTF8;
                                    entry.AlternateEncodingUsage = ZipOption.AsNecessary;
                                    streams.Add(fs);
                                }
                            }
                        }
                    }
                    else if (File.Exists(mod.FullPath) && parameters.DescriptorType == DescriptorType.DescriptorMod) // Zips not allowed in json metadata type games (vicky 3)
                    {
                        var archiveName = reserveArchiveName(Path.GetFileNameWithoutExtension(mod.FullPath).GenerateShortFileNameHashId(8), Path.GetExtension(mod.FullPath));
                        var file = Path.Combine(Common.Constants.ModExportPath, archiveName);
                        if (RuntimeInformation.IsOSPlatform(OSPlatform.OSX) && !ulimitBypass)
                        {
                            var fs = new OnDemandFileStream(mod.FullPath, FileMode.Open, FileAccess.Read, FileShare.Read);
                            var ms = new MemoryStream();
                            await fs.CopyToAsync(ms);
                            var entry = zip.AddEntry(file, ms);
                            entry.AlternateEncoding = Encoding.UTF8;
                            entry.AlternateEncodingUsage = ZipOption.AsNecessary;
                            fs.Close();
                            await fs.DisposeAsync();
                            streams.Add(ms);
                        }
                        else
                        {
                            var fs = new OnDemandFileStream(mod.FullPath, FileMode.Open, FileAccess.Read, FileShare.Read);
                            var entry = zip.AddEntry(file, fs);
                            entry.AlternateEncoding = Encoding.UTF8;
                            entry.AlternateEncodingUsage = ZipOption.AsNecessary;
                            streams.Add(fs);
                        }
                    }
                }
            }

            zip.SaveProgress += saveProgress;
            zip.Save(parameters.File);
            zip.SaveProgress -= saveProgress;
            if (streams.Count != 0)
            {
                var task = streams.Select(async p =>
                {
                    p.Close();
                    await p.DisposeAsync();
                });
                await Task.WhenAll(task);
            }

            return true;
        }

        /// <summary>
        /// Exports the paradox launcher json202010 asynchronous.
        /// </summary>
        /// <param name="parameters">The parameters.</param>
        /// <returns>Task&lt;System.Boolean&gt;.</returns>
        public Task<bool> ExportParadoxLauncherJson202110Async(ModCollectionExporterParams parameters)
        {
            return paradoxLauncherExporter202110.ExportAsync(parameters);
        }

        /// <summary>
        /// Exports the paradox launcher json asynchronous.
        /// </summary>
        /// <param name="parameters">The parameters.</param>
        /// <returns>Task&lt;System.Boolean&gt;.</returns>
        public Task<bool> ExportParadoxLauncherJsonAsync(ModCollectionExporterParams parameters)
        {
            return paradoxLauncherExporter.ExportAsync(parameters);
        }

        /// <summary>
        /// Imports the asynchronous.
        /// </summary>
        /// <param name="parameters">The parameters.</param>
        /// <returns>Task&lt;System.Boolean&gt;.</returns>
        public Task<ICollectionImportResult> ImportAsync(ModCollectionExporterParams parameters)
        {
            var importResult = ImportInternal(parameters, true, out var result);
            if (importResult)
            {
                return Task.FromResult(result);
            }

            return Task.FromResult((ICollectionImportResult)null);
        }

        /// <summary>
        /// Imports the mod directory asynchronous.
        /// </summary>
        /// <param name="parameters">The parameters.</param>
        /// <returns>Task&lt;System.Boolean&gt;.</returns>
        public Task<bool> ImportModDirectoryAsync(ModCollectionExporterParams parameters)
        {
            var result = ImportInternal(parameters, false, out _);
            return Task.FromResult(result);
        }

        /// <summary>
        /// Imports the paradox asynchronous.
        /// </summary>
        /// <param name="parameters">The parameters.</param>
        /// <returns>Task&lt;System.Boolean&gt;.</returns>
        /// <exception cref="ArgumentException">Invalid descriptor type.</exception>
        /// <exception cref="System.ArgumentException">Invalid descriptor type.</exception>
        public Task<ICollectionImportResult> ImportParadoxAsync(ModCollectionExporterParams parameters)
        {
            if (parameters.DescriptorType == DescriptorType.None)
            {
                throw new ArgumentException("Invalid descriptor type.");
            }

            return paradoxImporter.ImportAsync(parameters);
        }

        /// <summary>
        /// Imports the paradox launcher asynchronous.
        /// </summary>
        /// <param name="parameters">The parameters.</param>
        /// <returns>Task&lt;System.Boolean&gt;.</returns>
        public Task<ICollectionImportResult> ImportParadoxLauncherAsync(ModCollectionExporterParams parameters)
        {
            return paradoxLauncherImporter.DatabaseImportAsync(parameters);
        }

        /// <summary>
        /// Imports the paradox launcher beta asynchronous.
        /// </summary>
        /// <param name="parameters">The parameters.</param>
        /// <returns>Task&lt;ICollectionImportResult&gt;.</returns>
        public Task<ICollectionImportResult> ImportParadoxLauncherBetaAsync(ModCollectionExporterParams parameters)
        {
            return paradoxLauncherImporterBeta.DatabaseImportAsync(parameters);
        }

        /// <summary>
        /// Imports the paradox launcher json asynchronous.
        /// </summary>
        /// <param name="parameters">The parameters.</param>
        /// <returns>Task&lt;System.Boolean&gt;.</returns>
        public Task<ICollectionImportResult> ImportParadoxLauncherJsonAsync(ModCollectionExporterParams parameters)
        {
            return paradoxLauncherImporter.JsonImportAsync(parameters);
        }

        /// <summary>
        /// import paradoxos as an asynchronous operation.
        /// </summary>
        /// <param name="parameters">The parameters.</param>
        /// <returns>Task&lt;System.Boolean&gt;.</returns>
        public Task<ICollectionImportResult> ImportParadoxosAsync(ModCollectionExporterParams parameters)
        {
            return paradoxosImporter.ImportAsync(parameters);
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
        /// Imports the internal.
        /// </summary>
        /// <param name="parameters">The parameters.</param>
        /// <param name="importInstance">if set to <c>true</c> [import instance].</param>
        /// <param name="collectionImportResult">The collection import result.</param>
        /// <returns><c>true</c> if XXXX, <c>false</c> otherwise.</returns>
        private bool ImportInternal(ModCollectionExporterParams parameters, bool importInstance, out ICollectionImportResult collectionImportResult)
        {
            ICollectionImportResult importResult = null;
            using var ownedInput = parameters.ArchiveInput == null ? File.OpenRead(parameters.File) : null;
            var archiveInput = parameters.ArchiveInput ?? ownedInput;
            InspectDuplicateManifests(archiveInput);
            archiveInput.Position = 0;
            using var zip = ZipFile.Read(archiveInput);
            var entries = zip.Where(entry => !entry.IsDirectory).ToList();
            // Scan every logical manifest before selecting a legacy entry or touching a destination.
            var manifestRoot = Path.GetTempPath();
            var manifestPath = Path.GetFullPath(Path.Combine(manifestRoot, Common.Constants.ExportedModContentId));
            foreach (var entry in entries)
            {
                var relative = ZipExtractionOpts.SanitizeArchivePath(entry.FileName);
                var logicalPath = Path.GetFullPath(Path.Combine(manifestRoot, relative));
                if (!logicalPath.Equals(manifestPath, StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }

                using var input = new StreamReader(entry.OpenReader());
                if (CompatibilityIdentity.Matches(input, "ironyFormat", "irony-v2-collection"))
                {
                    throw new IncompatibleCollectionArchiveException();
                }
            }

            var embeddedPatchPath = Path.GetFullPath(Path.Combine(manifestRoot, PatchCompatibility.EmbeddedFile));
            foreach (var entry in zip)
            {
                var relative = ZipExtractionOpts.SanitizeArchivePath(entry.FileName);
                var logicalPath = Path.TrimEndingDirectorySeparator(Path.GetFullPath(Path.Combine(manifestRoot, relative)));
                if (logicalPath.Equals(embeddedPatchPath, StringComparison.OrdinalIgnoreCase) ||
                    Path.GetRelativePath(manifestRoot, logicalPath).Split(Path.DirectorySeparatorChar).Any(segment =>
                        segment.Equals(PatchCompatibility.OwnershipDirectory, StringComparison.OrdinalIgnoreCase) ||
                        segment.Equals(PatchCompatibility.GameDirectory, StringComparison.OrdinalIgnoreCase)))
                {
                    throw new PatchCompatibilityException();
                }
                var exportPrefix = Common.Constants.ModExportPath + Path.DirectorySeparatorChar;
                if (!entry.IsDirectory && Path.GetRelativePath(manifestRoot, logicalPath).StartsWith(exportPrefix, StringComparison.OrdinalIgnoreCase) && IsArchivedMod(logicalPath))
                {
                    using var detached = new FileStream(Path.Combine(manifestRoot, Path.GetRandomFileName()), FileMode.CreateNew,
                        FileAccess.ReadWrite, FileShare.None, 4096, FileOptions.DeleteOnClose);
                    using var archivedMod = entry.OpenReader();
                    archivedMod.CopyTo(detached);
                    detached.Position = 0;
                    InspectDetachedPatchArchive(detached);
                }
            }

            var outputPaths = new Dictionary<ZipEntry, string>();
            if (!importInstance)
            {
                var source = ResolveArchiveSource(archiveInput is FileStream fileStream ? fileStream.Name : parameters.File);
                var patch = Path.TrimEndingDirectorySeparator(Path.GetFullPath(parameters.ModDirectory));
                var pathComparison = OperatingSystem.IsWindows() || OperatingSystem.IsMacOS() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;
                if (source.StartsWith(patch + Path.DirectorySeparatorChar, pathComparison))
                {
                    throw new PatchCompatibilityException();
                }
                foreach (var entry in entries)
                {
                    var relative = ZipExtractionOpts.SanitizeArchivePath(entry.FileName);
                    if (relative.Equals(Common.Constants.ExportedModContentId, StringComparison.OrdinalIgnoreCase))
                    {
                        continue;
                    }
                    var exportPrefix = Common.Constants.ModExportPath + Path.DirectorySeparatorChar;
                    var outputRoot = relative.StartsWith(exportPrefix) ? parameters.ExportModDirectory : parameters.ModDirectory;
                    var output = Path.GetFullPath(Path.Combine(outputRoot, relative.Replace(exportPrefix, string.Empty)));
                    var local = Path.GetRelativePath(Path.GetFullPath(outputRoot), output);
                    if (local is "." or ".." || Path.IsPathRooted(local) || local.StartsWith(".." + Path.DirectorySeparatorChar, StringComparison.Ordinal))
                    {
                        throw new InvalidOperationException("Archive entry escapes its extraction destination.");
                    }
                    if (local.Split(Path.DirectorySeparatorChar).Any(segment =>
                        segment.Equals(PatchCompatibility.EmbeddedFile, StringComparison.OrdinalIgnoreCase) ||
                        segment.Equals(PatchCompatibility.OwnershipDirectory, StringComparison.OrdinalIgnoreCase) ||
                        segment.Equals(PatchCompatibility.GameDirectory, StringComparison.OrdinalIgnoreCase)))
                    {
                        throw new PatchCompatibilityException();
                    }
                    if (output.Equals(source, pathComparison))
                    {
                        throw new PatchCompatibilityException();
                    }
                    outputPaths.Add(entry, output);
                }
            }
            using var compatibility = importInstance ? null : new PatchCompatibility().Acquire(
                string.IsNullOrEmpty(parameters.ExportModDirectory)
                    ? [new PatchTarget(parameters.ModDirectory) with { InspectTree = true }]
                    : [new PatchTarget(parameters.ModDirectory) with { InspectTree = true }, new PatchTarget(parameters.ExportModDirectory) with { InspectTree = true }]);
            if (!importInstance)
            {
                if (Directory.Exists(parameters.ModDirectory))
                {
                    DiskOperations.DeleteDirectory(parameters.ModDirectory, true);
                }
            }

            var result = false;
            double total = !importInstance ? entries.Count : 1;
            double processed = 0;
            double previousProgress = 0;
            foreach (var entry in entries)
            {
                var entryKey = ZipExtractionOpts.SanitizeArchivePath(entry.FileName);
                if (entryKey.Equals(Common.Constants.ExportedModContentId, StringComparison.OrdinalIgnoreCase))
                {
                    if (importInstance)
                    {
                        using var entryStream = entry.OpenReader();
                        using var memoryStream = new MemoryStream();
                        entryStream.CopyTo(memoryStream);
                        memoryStream.Seek(0, SeekOrigin.Begin);
                        using var streamReader = new StreamReader(memoryStream, true);
                        var text = streamReader.ReadToEnd();
                        streamReader.Close();
                        var model = JsonDISerializer.Deserialize<IModCollection>(text);
                        importResult = DIResolver.Get<ICollectionImportResult>();
                        mapper.Map(model, importResult);
                        importResult!.ModNames = model.ModNames;
                        importResult.Descriptors = model.Mods;
                        importResult.ModIds = model.ModIds;
                        result = true;
                        break;
                    }
                }
                else if (!importInstance)
                {
                    var exportFileName = outputPaths[entry];
                    if (!Directory.Exists(Path.GetDirectoryName(exportFileName)))
                    {
                        Directory.CreateDirectory(Path.GetDirectoryName(exportFileName)!);
                    }

                    ZipExtractionOpts.ExtractEntryToFile(entry, exportFileName);
                }

                processed++;
                var perc = GetProgressPercentage(total, processed, 100);
                if (perc.IsNotNearlyEqual(previousProgress))
                {
                    messageBus.Publish(new ModExportProgressEvent(perc));
                    previousProgress = perc;
                }
            }

            collectionImportResult = importResult;
            return !importInstance || result;
        }

        private static string ResolveArchiveSource(string path)
        {
            var fullPath = Path.GetFullPath(path);
            var current = Path.GetPathRoot(fullPath)!;
            foreach (var segment in fullPath[current.Length..].Split(Path.DirectorySeparatorChar, StringSplitOptions.RemoveEmptyEntries))
            {
                current = Path.Combine(current, segment);
                var attributes = File.GetAttributes(current);
                if (attributes.HasFlag(FileAttributes.ReparsePoint))
                {
                    FileSystemInfo info = attributes.HasFlag(FileAttributes.Directory) ? new DirectoryInfo(current) : new System.IO.FileInfo(current);
                    current = info.ResolveLinkTarget(true)?.FullName ?? throw new PatchCompatibilityException();
                }
            }
            return current;
        }

        private static bool IsArchivedMod(string path) => Path.GetExtension(path)?.ToLowerInvariant() is ".zip" or ".bin";

        private static void InspectDetachedPatchArchive(Stream input)
        {
            using var archive = new System.IO.Compression.ZipArchive(input, System.IO.Compression.ZipArchiveMode.Read, true);
            foreach (var entry in archive.Entries)
            {
                var relative = ZipExtractionOpts.SanitizeArchivePath(entry.FullName);
                var temp = Path.GetTempPath();
                var logicalPath = Path.GetRelativePath(temp, Path.GetFullPath(Path.Combine(temp, relative)));
                if (logicalPath.Split(Path.DirectorySeparatorChar).Any(segment =>
                    segment.Equals(PatchCompatibility.EmbeddedFile, StringComparison.OrdinalIgnoreCase) ||
                    segment.Equals(PatchCompatibility.OwnershipDirectory, StringComparison.OrdinalIgnoreCase) ||
                        segment.Equals(PatchCompatibility.GameDirectory, StringComparison.OrdinalIgnoreCase)))
                {
                    throw new PatchCompatibilityException();
                }
            }
        }

        private static void InspectDuplicateManifests(Stream input)
        {
            // DotNetZip may normalize duplicate names. Inspect the original central-directory names
            // when multiple entries could serve as the canonical native manifest.
            using var archive = new System.IO.Compression.ZipArchive(input, System.IO.Compression.ZipArchiveMode.Read, true);
            var temp = Path.GetTempPath();
            var manifest = Path.GetFullPath(Path.Combine(temp, Common.Constants.ExportedModContentId));
            var candidates = archive.Entries.Where(entry => !string.IsNullOrEmpty(entry.Name) &&
                Path.GetFullPath(Path.Combine(temp, ZipExtractionOpts.SanitizeArchivePath(entry.FullName)))
                    .Equals(manifest, StringComparison.OrdinalIgnoreCase)).ToList();
            if (candidates.Count < 2)
            {
                return;
            }
            foreach (var candidate in candidates)
            {
                using var reader = new StreamReader(candidate.Open());
                if (CompatibilityIdentity.Matches(reader, "ironyFormat", "irony-v2-collection"))
                {
                    throw new IncompatibleCollectionArchiveException();
                }
            }
        }

        #endregion Methods
    }
}
