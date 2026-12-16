// ***********************************************************************
// Assembly         : IronyModManager.IO.Tests
// Author           : Mario
// Created          : 09-09-2026
//
// Last Modified By : Mario
// Last Modified On : 09-09-2026
// ***********************************************************************
// <copyright file="ArchiveCompatibilityTests.cs" company="Mario">
//     Mario
// </copyright>
// <summary></summary>
// ***********************************************************************

using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using AutoMapper;
using AwesomeAssertions;
using Ionic.Zip;
using IronyModManager.IO.Common;
using IronyModManager.IO.Common.MessageBus;
using IronyModManager.IO.Common.Models;
using IronyModManager.IO.Common.Mods;
using IronyModManager.IO.Mods;
using IronyModManager.IO.Readers;
using IronyModManager.IO.Updater;
using IronyModManager.Models.Common;
using IronyModManager.Shared;
using IronyModManager.Shared.Configuration;
using IronyModManager.Tests.Common;
using IronyModManager.Shared.MessageBus;
using Moq;
using Xunit;

namespace IronyModManager.IO.Tests
{
    /// <summary>
    /// Characterizes Irony's supported ZIP behavior independently of the archive implementation.
    /// </summary>
    [CollectionDefinition("Native archive compatibility", DisableParallelization = true)]
    public sealed class NativeArchiveCompatibilityCollection
    {
    }

    [Collection("Native archive compatibility")]
    public sealed class ArchiveCompatibilityTests : IDisposable
    {
        private readonly string testDirectory;

        /// <summary>
        /// Initializes a new instance of the <see cref="ArchiveCompatibilityTests" /> class.
        /// </summary>
        public ArchiveCompatibilityTests()
        {
            testDirectory = Path.Combine(Path.GetTempPath(), $"IronyArchiveTests-{Guid.NewGuid():N}");
            Directory.CreateDirectory(testDirectory);
        }

        /// <summary>
        /// Verifies that both supported filename conventions route to the ZIP reader.
        /// </summary>
        [Fact]
        public void Should_recognize_zip_and_legacy_bin_filenames_only()
        {
            var zipPath = CreateArchive("archive.zip", zip => zip.AddEntry("folder/file.txt", "content"));
            var binPath = Path.Combine(testDirectory, "archive.bin");
            var sevenZipPath = Path.Combine(testDirectory, "archive.7z");
            File.Copy(zipPath, binPath);
            File.Copy(zipPath, sevenZipPath);
            var reader = new ArchiveFileReader(Mock.Of<ILogger>());

            reader.CanRead(zipPath).Should().BeTrue();
            reader.CanRead(binPath).Should().BeTrue();
            reader.CanRead(sevenZipPath).Should().BeFalse();
            reader.GetFiles(binPath).Should().ContainSingle()
                .Which.Should().Be("folder/file.txt".StandardizeDirectorySeparator());

            var (stream, _, _, _) = reader.GetStream(binPath, "folder/file.txt");
            using (stream)
            using (var streamReader = new StreamReader(stream, Encoding.UTF8))
            {
                streamReader.ReadToEnd().Should().Be("content");
            }
        }

        /// <summary>
        /// Verifies entry enumeration, wildcard lookup, Unicode names, directories, and returned stream ownership.
        /// </summary>
        [Fact]
        public void Should_enumerate_and_read_supported_zip_entries()
        {
            const string unicodePath = "common/naïve/日本語.txt";
            var archivePath = CreateArchive("entries.zip", zip =>
            {
                zip.AddDirectoryByName("common/");
                zip.AddEntry(unicodePath, "unicode-content");
                var bzipEntry = zip.AddEntry("common/data/descriptor.mod", "descriptor-content");
                bzipEntry.CompressionMethod = CompressionMethod.BZip2;
            });
            var reader = new ArchiveFileReader(Mock.Of<ILogger>());

            reader.GetFiles(archivePath).Should().BeEquivalentTo(
                unicodePath.StandardizeDirectorySeparator(),
                "common/data/descriptor.mod".StandardizeDirectorySeparator());

            var (stream, isReadOnly, modified, _) = reader.GetStream(archivePath, "*descriptor.mod");
            using (stream)
            using (var streamReader = new StreamReader(stream, Encoding.UTF8))
            {
                streamReader.ReadToEnd().Should().Be("descriptor-content");
            }

            isReadOnly.Should().BeFalse();
            modified.Should().BeCloseTo(File.GetLastWriteTime(archivePath), TimeSpan.FromSeconds(1));
        }

        /// <summary>
        /// Preserves the historical size calculation of the primary archive path.
        /// </summary>
        [Fact]
        public void Should_preserve_historical_archive_size_calculation()
        {
            var archivePath = CreateArchive("sizes.zip", zip =>
            {
                zip.AddEntry("common/a.txt", "abc");
                zip.AddEntry("common/b.bin", "1234");
            });
            var reader = new ArchiveFileReader(Mock.Of<ILogger>());

            reader.GetTotalSize(archivePath).Should().Be(14);
            reader.GetTotalSize(archivePath, [".txt"]).Should().Be(10);
        }

        /// <summary>
        /// Verifies that Zip64 archives remain readable.
        /// </summary>
        [Fact]
        public void Should_read_zip64_archives()
        {
            var archivePath = CreateArchive("zip64.zip", zip =>
            {
                zip.UseZip64WhenSaving = Zip64Option.Always;
                zip.AddEntry("common/file.txt", "zip64-content");
            });
            var reader = new ArchiveFileReader(Mock.Of<ILogger>());

            var (stream, _, _, _) = reader.GetStream(archivePath, "common/file.txt");
            using (stream)
            using (var streamReader = new StreamReader(stream, Encoding.UTF8))
            {
                streamReader.ReadToEnd().Should().Be("zip64-content");
            }
        }

        /// <summary>
        /// Preserves the historical reader behavior for an entry whose stored payload no longer matches its CRC.
        /// </summary>
        [Fact]
        public void Should_read_entries_with_invalid_crc()
        {
            const string content = "unique-uncompressed-payload";
            var archivePath = CreateArchive("bad-crc.zip", zip =>
            {
                var entry = zip.AddEntry("common/file.txt", content);
                entry.CompressionMethod = CompressionMethod.None;
            });
            CorruptStoredPayload(archivePath, content);
            var reader = new ArchiveFileReader(Mock.Of<ILogger>());

            var (stream, _, _, _) = reader.GetStream(archivePath, "common/file.txt");
            using (stream)
            using (var streamReader = new StreamReader(stream, Encoding.UTF8))
            {
                streamReader.ReadToEnd().Should().NotBe(content);
            }
        }

        /// <summary>
        /// Preserves the historical empty-result behavior for ZIPs with a truncated end record.
        /// </summary>
        [Fact]
        public void Should_enumerate_archives_with_truncated_end_record()
        {
            var archivePath = CreateArchive("truncated.zip", zip => zip.AddEntry("common/file.txt", "content"));
            var bytes = File.ReadAllBytes(archivePath);
            File.WriteAllBytes(archivePath, bytes[..^8]);
            var reader = new ArchiveFileReader(Mock.Of<ILogger>());

            reader.GetFiles(archivePath).Should().BeEmpty();
        }

        /// <summary>
        /// Verifies update extraction semantics and progress reporting.
        /// </summary>
        [Fact]
        public async Task Should_unpack_zip_updates_with_progress_and_timestamps()
        {
            var timestamp = new DateTime(2020, 2, 3, 4, 5, 6, DateTimeKind.Local);
            var archivePath = CreateArchive("update.zip", zip =>
            {
                zip.AddDirectoryByName("nested/");
                var first = zip.AddEntry("nested/first.txt", "first");
                first.LastModified = timestamp;
                zip.AddEntry("second.txt", "second");
            });
            var extractionPath = Path.Combine(testDirectory, "update");
            Directory.CreateDirectory(extractionPath);
            File.WriteAllText(Path.Combine(extractionPath, "stale.txt"), "stale");
            var progress = new List<int>();
            var messageBus = new Mock<IMessageBus>();
            messageBus.Setup(p => p.PublishAsync(It.IsAny<UpdateUnpackProgressEvent>()))
                .Callback<UpdateUnpackProgressEvent>(e => progress.Add(e.Progress))
                .Returns(Task.CompletedTask);
            var unpacker = new Unpacker(messageBus.Object);

            var result = await unpacker.UnpackUpdateAsync(archivePath);

            result.Should().Be(extractionPath);
            File.Exists(Path.Combine(extractionPath, "stale.txt")).Should().BeFalse();
            File.ReadAllText(Path.Combine(extractionPath, "nested", "first.txt")).Should().Be("first");
            File.GetLastWriteTime(Path.Combine(extractionPath, "nested", "first.txt"))
                .Should().BeCloseTo(timestamp, TimeSpan.FromSeconds(2));
            progress.Should().Equal(50, 100);
        }

        /// <summary>
        /// Verifies that update entries cannot escape their extraction root.
        /// </summary>
        [Fact]
        public async Task Should_reject_update_path_traversal()
        {
            var outsidePath = Path.Combine(testDirectory, "outside.txt");
            var archivePath = CreateArchive("unsafe-update.zip", zip => zip.AddEntry("../outside.txt", "unsafe"));
            var messageBus = new Mock<IMessageBus>();
            messageBus.Setup(p => p.PublishAsync(It.IsAny<UpdateUnpackProgressEvent>())).Returns(Task.CompletedTask);
            var unpacker = new Unpacker(messageBus.Object);

            Func<Task> action = () => unpacker.UnpackUpdateAsync(archivePath);

            await action.Should().ThrowAsync<InvalidOperationException>();
            File.Exists(outsidePath).Should().BeFalse();
        }

        /// <summary>
        /// Verifies whole-collection file extraction and its path-safety boundary.
        /// </summary>
        [Fact]
        public async Task Should_import_collection_files_with_unicode_paths_and_overwrite()
        {
            var archivePath = CreateArchive("collection.zip", zip =>
            {
                zip.AddEntry("nested/日本語.txt", "unicode-content");
                zip.AddEntry("collision.txt", "first");
                zip.AddEntry("nested/../collision.txt", "second");
            });
            var modDirectory = Path.Combine(testDirectory, "mod");
            Directory.CreateDirectory(modDirectory);
            File.WriteAllText(Path.Combine(modDirectory, "stale.txt"), "stale");
            var exporter = CreateCollectionExporter();

            var result = await exporter.ImportModDirectoryAsync(new ModCollectionExporterParams
            {
                File = archivePath,
                ModDirectory = modDirectory,
                ExportModDirectory = Path.Combine(testDirectory, "exported-mods")
            });

            result.Should().BeTrue();
            File.Exists(Path.Combine(modDirectory, "stale.txt")).Should().BeFalse();
            File.ReadAllText(Path.Combine(modDirectory, "nested", "日本語.txt")).Should().Be("unicode-content");
            File.ReadAllText(Path.Combine(modDirectory, "collision.txt")).Should().Be("second");
        }

        /// <summary>
        /// Verifies that collection entries cannot escape their extraction root.
        /// </summary>
        [Fact]
        public async Task Should_reject_collection_path_traversal()
        {
            var outsidePath = Path.Combine(testDirectory, "outside-collection.txt");
            var archivePath = CreateArchive("unsafe-collection.zip", zip => zip.AddEntry("../outside-collection.txt", "unsafe"));
            var exporter = CreateCollectionExporter();

            Func<Task> action = () => exporter.ImportModDirectoryAsync(new ModCollectionExporterParams
            {
                File = archivePath,
                ModDirectory = Path.Combine(testDirectory, "mod"),
                ExportModDirectory = Path.Combine(testDirectory, "exported-mods")
            });

            await action.Should().ThrowAsync<InvalidOperationException>();
            File.Exists(outsidePath).Should().BeFalse();
        }

        /// <inheritdoc />
        [Theory]
        [InlineData("exported.json", "{\"ironyFormat\":\"irony-v2-collection\",\"ironyFormatVersion\":1}")]
        [InlineData("EXPORTED.JSON", "{\"ironyFormat\":\"irony-v2-collection\",\"ironyFormatVersion\":99}")]
        [InlineData("./exported.json", "{\"ironyFormat\":\"irony-v2-collection\"")]
        public async Task Should_refuse_marked_collection_before_any_destination_effect(string name, string content)
        {
            var archivePath = Path.Combine(testDirectory, "incompatible.zip");
            using (var zip = System.IO.Compression.ZipFile.Open(archivePath, System.IO.Compression.ZipArchiveMode.Create))
            {
                if (name.StartsWith("./", StringComparison.Ordinal))
                {
                    using var unmarked = new StreamWriter(zip.CreateEntry("exported.json").Open());
                    unmarked.Write("{}");
                }
                using var marked = new StreamWriter(zip.CreateEntry(name).Open());
                marked.Write(content);
            }
            var bytes = File.ReadAllBytes(archivePath);
            var modDirectory = Directory.CreateDirectory(Path.Combine(testDirectory, "mod")).FullName;
            var patch = Path.Combine(modDirectory, "state.irony");
            File.WriteAllText(patch, "original patch");
            var exported = Path.Combine(testDirectory, "exported");
            var exporter = CreateCollectionExporter();
            var parameters = new ModCollectionExporterParams
            {
                File = archivePath,
                ModDirectory = modDirectory,
                ExportModDirectory = exported
            };
            Func<Task> preview = () => exporter.ImportAsync(parameters);
            Func<Task> extract = () => exporter.ImportModDirectoryAsync(parameters);

            await preview.Should().ThrowAsync<IncompatibleCollectionArchiveException>();
            await extract.Should().ThrowAsync<IncompatibleCollectionArchiveException>();
            File.ReadAllText(patch).Should().Be("original patch");
            File.ReadAllBytes(archivePath).Should().Equal(bytes);
            Directory.Exists(exported).Should().BeFalse();
        }

        [Theory]
        [InlineData("pending.json")]
        [InlineData("mod/owner.json")]
        [InlineData("mod/")]
        [InlineData("../mod/.irony-patch.json")]
        [InlineData("../mod/nested/.irony-ownership-v1/owner.json")]
        public async Task Should_preserve_destinations_when_patch_ownership_is_present(string evidence)
        {
            var archive = CreateArchive("legacy.zip", zip => zip.AddEntry("common/new.txt", "incoming"));
            var archiveBytes = File.ReadAllBytes(archive);
            var patch = Directory.CreateDirectory(Path.Combine(testDirectory, "mod")).FullName;
            var oldFile = Path.Combine(patch, "state.irony");
            var exported = Directory.CreateDirectory(Path.Combine(testDirectory, "exported")).FullName;
            File.WriteAllText(oldFile, "existing state");
            File.WriteAllText(Path.Combine(exported, "mod.txt"), "existing export");
            var control = Directory.CreateDirectory(Path.Combine(testDirectory, PatchCompatibility.OwnershipDirectory)).FullName;
            var evidencePath = Path.GetFullPath(Path.Combine(control, evidence));
            if (evidence.EndsWith('/'))
            {
                Directory.CreateDirectory(evidencePath);
            }
            else
            {
                Directory.CreateDirectory(Path.GetDirectoryName(evidencePath)!);
                File.WriteAllText(evidencePath, "{ malformed evidence");
            }
            var before = SnapshotTree(testDirectory);
            var exporter = CreateCollectionExporter();
            Func<Task> extract = () => exporter.ImportModDirectoryAsync(new ModCollectionExporterParams
            {
                File = archive, ModDirectory = patch, ExportModDirectory = exported
            });
            await extract.Should().ThrowAsync<PatchCompatibilityException>();
            SnapshotTree(testDirectory).Should().Equal(before);
            File.ReadAllBytes(archive).Should().Equal(archiveBytes);
        }

        [Theory]
        [InlineData(".irony-patch.json")]
        [InlineData("irony_exported_mods/new-mod/.irony-patch.json")]
        [InlineData("folder/.irony-ownership-v1/owner.json")]
        public async Task Should_preserve_destination_for_reserved_archive_entry(string entryPath)
        {
            var archive = CreateArchive("legacy.zip", zip => zip.AddEntry(entryPath, "{ malformed evidence"));
            var patch = Directory.CreateDirectory(Path.Combine(testDirectory, "mod")).FullName;
            File.WriteAllText(Path.Combine(patch, "state.irony"), "existing state");
            var before = SnapshotTree(testDirectory);
            var exporter = CreateCollectionExporter();
            Func<Task> extract = () => exporter.ImportModDirectoryAsync(new ModCollectionExporterParams
            {
                File = archive, ModDirectory = patch, ExportModDirectory = Path.Combine(testDirectory, "exported")
            });
            await extract.Should().ThrowAsync<PatchCompatibilityException>();
            SnapshotTree(testDirectory).Should().Equal(before);
        }

        private static string[] SnapshotTree(string root, string excluded = null) =>
            Directory.EnumerateFileSystemEntries(root, "*", SearchOption.AllDirectories)
                .Where(path => path != excluded)
                .OrderBy(path => path, StringComparer.Ordinal)
                .Select(path => Path.GetRelativePath(root, path) + (File.Exists(path) ? "|" + Convert.ToHexString(File.ReadAllBytes(path)) : "/"))
                .ToArray();


        [Fact]
        public async Task Should_refuse_nested_portable_patch_before_touching_destinations()
        {
            var nested = CreateArchive("detached.zip", zip => zip.AddEntry(".irony-patch.json",
                """{"ironyFormat":"irony-v2-patch","ironyFormatVersion":1}"""));
            var archive = CreateArchive("legacy-with-attachment.zip", zip =>
                zip.AddEntry("irony_exported_mods/detached.zip", File.ReadAllBytes(nested)));
            var patch = Directory.CreateDirectory(Path.Combine(testDirectory, "mod")).FullName;
            File.WriteAllText(Path.Combine(patch, "state.irony"), "existing patch");
            var before = SnapshotTree(testDirectory);
            var exporter = CreateCollectionExporter();
            Func<Task> extract = () => exporter.ImportModDirectoryAsync(new ModCollectionExporterParams
            {
                File = archive, ModDirectory = patch, ExportModDirectory = Path.Combine(testDirectory, "exported")
            });
            await extract.Should().ThrowAsync<PatchCompatibilityException>();
            SnapshotTree(testDirectory).Should().Equal(before);
        }

        [Fact]
        public async Task Should_preserve_archive_if_its_location_would_be_purged()
        {
            var patch = Directory.CreateDirectory(Path.Combine(testDirectory, "mod")).FullName;
            var archive = CreateArchive("mod/source.zip", zip => zip.AddEntry("common/new.txt", "incoming"));
            File.WriteAllText(Path.Combine(patch, "state.irony"), "existing patch");
            var before = SnapshotTree(testDirectory);
            var exporter = CreateCollectionExporter();
            Func<Task> extract = () => exporter.ImportModDirectoryAsync(new ModCollectionExporterParams
            {
                File = archive, ModDirectory = patch, ExportModDirectory = Path.Combine(testDirectory, "exported")
            });
            await extract.Should().ThrowAsync<PatchCompatibilityException>();
            SnapshotTree(testDirectory).Should().Equal(before);
        }

        [Fact]
        public async Task Dual_lease_deduplicates_a_shared_custom_root_and_keeps_both_lock_classes_until_nested_release()
        {
            var firstData = Directory.CreateDirectory(Path.Combine(testDirectory, "first")).FullName;
            var secondData = Directory.CreateDirectory(Path.Combine(testDirectory, "second")).FullName;
            var custom = Directory.CreateDirectory(Path.Combine(testDirectory, "custom")).FullName;
            var standard = Path.Combine(firstData, "mod");
            var first = new PatchTarget(custom, "one", GameData: firstData);
            var second = new PatchTarget(custom, "two", GameData: secondData);
            var bootstrap = new PatchTarget(standard, "one", GameData: firstData, ProvisionStandard: true);

            var guard = new PatchCompatibility();
            using var outer = guard.Acquire(second, bootstrap, first);
            using var nested = guard.Acquire(first, second, bootstrap);
            outer.Dispose();
            Directory.Exists(standard).Should().BeTrue();
            Task verifyExcluded;
            using (System.Threading.ExecutionContext.SuppressFlow())
            {
                verifyExcluded = Task.Run(() =>
                {
                    Assert.Throws<PatchCompatibilityException>(() => guard.Acquire(first).Dispose());
                    Assert.Throws<PatchCompatibilityException>(() => guard.Acquire(second).Dispose());
                    // An independent caller with only the physical root still contends on the inner lock.
                    Assert.Throws<PatchCompatibilityException>(() => guard.Acquire(new PatchTarget(custom, "one")).Dispose());
                });
            }
            await verifyExcluded;

            nested.Dispose();
            using var released = guard.Acquire(first, bootstrap, second);
            File.Exists(Path.Combine(firstData, PatchCompatibility.GameDirectory, PatchCompatibility.LockFile)).Should().BeTrue();
            File.Exists(Path.Combine(secondData, PatchCompatibility.GameDirectory, PatchCompatibility.LockFile)).Should().BeTrue();
            File.Exists(Path.Combine(custom, PatchCompatibility.OwnershipDirectory, PatchCompatibility.LockFile)).Should().BeTrue();
        }

        [WindowsTheory]
        [InlineData(true)]
        [InlineData(false)]
        public async Task Should_refuse_patch_writes_while_another_process_holds_a_shared_lock(bool holdMain)
        {
            var modRoot = Path.Combine(testDirectory, "mod");
            var target = new PatchTarget(modRoot, "patch", GameData: testDirectory, ProvisionStandard: true);
            var main = Directory.CreateDirectory(Path.Combine(testDirectory, PatchCompatibility.GameDirectory));
            var directory = holdMain ? main : Directory.CreateDirectory(Path.Combine(modRoot, PatchCompatibility.OwnershipDirectory));
            if (!holdMain)
            {
                File.WriteAllBytes(Path.Combine(main.FullName, PatchCompatibility.LockFile), []);
            }
            var lockPath = Path.Combine(directory.FullName, PatchCompatibility.LockFile);
            const string script = "$file = [IO.File]::Open($env:IRONY_TEST_LOCK, 'OpenOrCreate', 'ReadWrite', 'None'); try { [Console]::WriteLine('held'); [Console]::ReadLine() | Out-Null } finally { $file.Dispose() }";
            var startup = new System.Diagnostics.ProcessStartInfo(Path.Combine(Environment.SystemDirectory, @"WindowsPowerShell\v1.0\powershell.exe"))
            {
                UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardInput = true
            };
            foreach (var argument in new[] { "-NoLogo", "-NoProfile", "-Command", script })
            {
                startup.ArgumentList.Add(argument);
            }
            startup.Environment["IRONY_TEST_LOCK"] = lockPath;
            using var child = System.Diagnostics.Process.Start(startup)!;
            try
            {
                (await child.StandardOutput.ReadLineAsync().WaitAsync(TimeSpan.FromSeconds(15))).Should().Be("held");
                var before = SnapshotTree(testDirectory, lockPath);
                Action takeLock = () => new PatchCompatibility().Acquire(target).Dispose();
                takeLock.Should().Throw<PatchCompatibilityException>();
                SnapshotTree(testDirectory, lockPath).Should().Equal(before);
                Directory.Exists(modRoot).Should().Be(!holdMain);
                child.StandardInput.Close();
                await child.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(15));
                child.ExitCode.Should().Be(0);
                takeLock.Should().NotThrow();
            }
            finally
            {
                if (!child.HasExited)
                {
                    child.Kill();
                    await child.WaitForExitAsync();
                }
            }
        }

        public sealed class WindowsTheoryAttribute : TheoryAttribute
        {
            public WindowsTheoryAttribute()
            {
                Skip = OperatingSystem.IsWindows() ? null : "Exercises Windows exclusive open interoperability.";
            }
        }

        [Theory]
        [InlineData(true)]
        [InlineData(false)]
        public async Task Whole_collection_should_preserve_payloads_and_manifest_members(bool withMissingAndDuplicateName)
        {
            DISetup.SetupContainer();
            var configuration = new Mock<IDomainConfiguration>();
            configuration.Setup(p => p.GetOptions()).Returns(new DomainConfigurationOptions());
            DISetup.Container.RegisterInstance(configuration.Object);
            var exportMods = new List<IMod>();
            var folderNames = withMissingAndDuplicateName ? new[] { "first", "second", "missing" } : ["first", "second"];
            var modPaths = folderNames.Select(p => Path.Combine(testDirectory, p)).ToArray();
            var payloads = new[] { "name=First", "name=Second" };
            for (var index = 0; index < modPaths.Length; index++)
            {
                if (index < payloads.Length)
                {
                    Directory.CreateDirectory(modPaths[index]);
                    File.WriteAllText(Path.Combine(modPaths[index], "descriptor.mod"), payloads[index]);
                }
                var mod = new Mock<IMod>();
                mod.SetupGet(p => p.FullPath).Returns(modPaths[index]);
                mod.SetupGet(p => p.Name).Returns(withMissingAndDuplicateName ? "Same Name" : folderNames[index]);
                exportMods.Add(mod.Object);
            }

            var members = folderNames.Select(p => $"mod/{p}.mod").ToArray();
            var collection = new ExportCollection { Name = "Mods", Mods = members };
            var output = Path.Combine(testDirectory, "all.zip");
            var bus = new Mock<IMessageBus>();
            var progress = new List<ModExportProgressEvent>();
            bus.Setup(p => p.Publish(It.IsAny<ModExportProgressEvent>())).Callback<ModExportProgressEvent>(progress.Add);
            var exporter = new ModCollectionExporter(Mock.Of<IModWriter>(), Mock.Of<ILogger>(), bus.Object, Mock.Of<IMapper>());

            (await exporter.ExportAsync(new ModCollectionExporterParams
            {
                File = output,
                Mod = collection,
                ModDirectory = Path.Combine(testDirectory, "patch"),
                DescriptorType = DescriptorType.DescriptorMod,
                ExportMods = exportMods,
                ModNameOverride = "(Mods) "
            })).Should().BeTrue();

            using var archive = System.IO.Compression.ZipFile.OpenRead(output);
            var descriptors = archive.Entries.Where(p => p.FullName.EndsWith("/descriptor.mod", StringComparison.Ordinal)).ToList();
            descriptors.Select(p => p.FullName).Should().OnlyHaveUniqueItems().And.HaveCount(2);
            descriptors.Select(p =>
            {
                using var reader = new StreamReader(p.Open());
                return reader.ReadToEnd();
            }).Should().BeEquivalentTo(payloads);
            using var manifest = new StreamReader(archive.GetEntry("exported.json")!.Open());
            using var json = System.Text.Json.JsonDocument.Parse(manifest.ReadToEnd());
            json.RootElement.GetProperty("Mods").EnumerateArray().Select(p => p.GetString()).Should().Equal(members);
            progress.Should().NotBeEmpty();
            File.ReadAllText(Path.Combine(modPaths[0], "descriptor.mod")).Should().Be(payloads[0]);
            File.ReadAllText(Path.Combine(modPaths[1], "descriptor.mod")).Should().Be(payloads[1]);
            Directory.Exists(Path.Combine(testDirectory, "missing")).Should().BeFalse();
        }

        public void Dispose()
        {
            if (Directory.Exists(testDirectory))
            {
                Directory.Delete(testDirectory, true);
            }
        }

        private sealed class ExportCollection : IModCollection
        {
            public string Game { get; set; }
            public bool IsSelected { get; set; }
            public string MergedFolderName { get; set; }
            public IEnumerable<IModCollectionSourceInfo> ModIds { get; set; }
            public IEnumerable<string> ModNames { get; set; }
            public IEnumerable<string> ModPaths { get; set; }
            public IEnumerable<string> Mods { get; set; }
            public string Name { get; set; }
            public bool PatchModEnabled { get; set; }
            public event PropertyChangedEventHandler PropertyChanged;
            public event PropertyChangingEventHandler PropertyChanging;
            public void OnPropertyChanged(string methodName) => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(methodName));
            public void OnPropertyChanging(string methodName) => PropertyChanging?.Invoke(this, new PropertyChangingEventArgs(methodName));
            public bool IsMatch(string term) => false;
        }

        private string CreateArchive(string name, Action<ZipFile> configure)
        {
            var path = Path.Combine(testDirectory, name);
            using var zip = new ZipFile
            {
                AlternateEncoding = Encoding.UTF8,
                AlternateEncodingUsage = ZipOption.AsNecessary
            };
            configure(zip);
            zip.Save(path);
            return path;
        }

        private static ModCollectionExporter CreateCollectionExporter()
        {
            var messageBus = new Mock<IMessageBus>();
            return new ModCollectionExporter(Mock.Of<IModWriter>(), Mock.Of<ILogger>(), messageBus.Object, Mock.Of<IMapper>());
        }

        private static void CorruptStoredPayload(string path, string content)
        {
            var bytes = File.ReadAllBytes(path);
            var payload = Encoding.UTF8.GetBytes(content);
            var index = bytes.AsSpan().IndexOf(payload);
            index.Should().BeGreaterThanOrEqualTo(0);
            bytes[index] ^= 0xff;
            File.WriteAllBytes(path, bytes);
        }
    }
}
