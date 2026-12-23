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
using IronyModManager.Shared;
using IronyModManager.Shared.MessageBus;
using IronyModManager.Models.Common;
using IronyModManager.Shared.Configuration;
using IronyModManager.Tests.Common;
using Moq;
using Xunit;

namespace IronyModManager.IO.Tests
{
    [CollectionDefinition("Native archive compatibility", DisableParallelization = true)]
    public sealed class NativeArchiveCompatibilityCollection { }

    /// <summary>
    /// Characterizes Irony's supported ZIP behavior independently of the archive implementation.
    /// </summary>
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
        [InlineData("future")]
        [InlineData("alias")]
        [InlineData("versionMissing")]
        [InlineData("unmarkedPayload")]
        [InlineData("markerOnly")]
        public async Task Refuse_ambiguous_native_archive_before_destination_changes(string example)
        {
            const string valid = """{"ironyFormat":"irony-v2-collection","ironyFormatVersion":1}""";
            var archive = CreateArchive("invalid.zip", zip =>
            {
                if (example != "markerOnly")
                    zip.AddEntry("exported.json", example switch
                    {
                        "future" => valid.Replace(":1", ":2"),
                        "versionMissing" => """{"ironyFormat":"irony-v2-collection"}""",
                        "alias" => "{}",
                        _ => valid
                    });
                if (example == "alias") zip.AddEntry("EXPORTED.JSON", valid);
                if (example == "markerOnly") zip.AddEntry(".irony-patch.json", """{"ironyFormat":"irony-v2-patch","ironyFormatVersion":1}""");
                if (example == "unmarkedPayload") zip.AddEntry("payload.txt", "data");
            });
            var target = Directory.CreateDirectory(Path.Combine(testDirectory, "target")).FullName;
            var sentinel = Path.Combine(target, "old.txt");
            File.WriteAllText(sentinel, "old");
            var parameters = new ModCollectionExporterParams { File = archive, ModDirectory = target };
            var exporter = CreateCollectionExporter();
            await Assert.ThrowsAsync<IncompatibleCollectionArchiveException>(() => exporter.ImportModDirectoryAsync(parameters));
            File.ReadAllText(sentinel).Should().Be("old");
        }

        [Theory]
        [InlineData(true)]
        [InlineData(false)]
        public async Task Native_writer_separates_portable_markers_from_local_ownership(bool orderOnly)
        {
            var output = Path.Combine(testDirectory, orderOnly ? "order.zip" : "full.zip");
            var patch = Directory.CreateDirectory(Path.Combine(testDirectory, "patch")).FullName;
            File.WriteAllBytes(Path.Combine(patch, PatchCompatibility.EmbeddedFile), new PatchOwnership().Marker);
            File.WriteAllText(Path.Combine(patch, "payload.txt"), "test");
            var row = new Mock<IronyModManager.Models.Common.IModCollection>();
            row.SetupAllProperties();
            row.Object.Name = "Example";
            row.Object.Game = "Stellaris";
            row.Object.CollectionId = new string('A', 64);
            row.Object.OwnershipId = Guid.NewGuid();
            row.Object.Mods = new[] { "mod/a.mod", "mod/a.mod" };
            var parameters = new ModCollectionExporterParams
            {
                File = output, ModDirectory = patch, Mod = row.Object,
                ExportModOrderOnly = orderOnly, DescriptorType = DescriptorType.DescriptorMod
            };
            Assert.True(await CreateCollectionExporter().ExportAsync(parameters));
            var destination = Directory.CreateDirectory(Path.Combine(testDirectory, "existing")).FullName;
            var sentinel = Path.Combine(destination, "keep.txt");
            File.WriteAllText(sentinel, "retained");
            var request = new ModCollectionExporterParams { File = output, ModDirectory = destination, ProfileOnly = true };
            if (orderOnly) Assert.True(await CreateCollectionExporter().ImportModDirectoryAsync(request));
            else await Assert.ThrowsAsync<PatchCompatibilityException>(() => CreateCollectionExporter().ImportModDirectoryAsync(request));
            Assert.Equal("retained", File.ReadAllText(sentinel));
            using var zip = System.IO.Compression.ZipFile.OpenRead(output);
            using var stream = zip.GetEntry("exported.json").Open();
            using var doc = System.Text.Json.JsonDocument.Parse(stream);
            var manifest = doc.RootElement;
            Assert.Equal("irony-v2-collection", manifest.GetProperty("ironyFormat").GetString());
            Assert.Equal(1, manifest.GetProperty("ironyFormatVersion").GetInt32());
            Assert.Equal(2, manifest.GetProperty("Mods").GetArrayLength());
            Assert.False(manifest.TryGetProperty("OwnershipId", out _));
            Assert.False(manifest.TryGetProperty("CollectionId", out _));
            Assert.Equal(orderOnly ? 0 : 1, zip.Entries.Count(e => e.FullName == PatchCompatibility.EmbeddedFile));
            Assert.Equal(orderOnly ? 1 : 3, zip.Entries.Count);
        }

        public void Dispose()
        {
            if (Directory.Exists(testDirectory))
            {
                Directory.Delete(testDirectory, true);
            }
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

        [Theory]
        [InlineData("../out")]
        [InlineData("CON.txt")]
        [InlineData(".irony-patch.json")]
        [InlineData("x/.irony-ownership-v1/owner")]
        [InlineData("x/a.")]
        public void Inspection_rejects_nonportable_destinations(string key)
        {
            var archive = CreateArchive("unsafe.zip", zip =>
            {
                zip.AddEntry("exported.json", """{"Name":"A","Game":"Stellaris","Mods":[]}""");
                zip.AddEntry(key, "not a control");
            });
            Action inspect = () => CreateCollectionExporter().Inspect(archive, null, default);
            inspect.Should().Throw<Exception>();
        }

        [Fact]
        public void Whole_collection_separates_mods_and_patch_and_pins_reviewed_bytes()
        {
            var path = CreateArchive("full.zip", zip =>
            {
                zip.AddEntry("exported.json", """{"Name":"A","Game":"Stellaris","Mods":["mod/a.mod","mod/a.mod"]}""");
                zip.AddEntry("common/test.txt", "patch");
                zip.AddEntry("irony_exported_mods/a/common/test.txt", "payload");
            });
            var codec = CreateCollectionExporter();
            var preview = codec.Inspect(path, null, default);
            preview.Members.Should().HaveCount(2);
            preview.Patch.Should().BeTrue();
            preview.Bundles.Should().Equal("a");
            var patch = Directory.CreateDirectory(Path.Combine(testDirectory, "patch")).FullName;
            var mods = Directory.CreateDirectory(Path.Combine(testDirectory, "mods")).FullName;
            codec.Unpack(path,preview,patch,mods,default);
            File.ReadAllText(Path.Combine(patch,"common","test.txt")).Should().Be("patch");
            File.ReadAllText(Path.Combine(mods,"a","common","test.txt")).Should().Be("payload");
            File.AppendAllText(path, "changed");
            Action extract = () => codec.Unpack(path,preview,patch,mods,default);
            extract.Should().Throw<InvalidDataException>();
        }

        private static void ConfigureArchiveExport()
        {
            DISetup.SetupContainer();
            var configuration = new Mock<IDomainConfiguration>();
            configuration.Setup(p => p.GetOptions()).Returns(new DomainConfigurationOptions());
            DISetup.Container.RegisterInstance(configuration.Object);
        }

        [Theory]
        [InlineData(true)]
        [InlineData(false)]
        public async Task Whole_collection_should_preserve_payloads_and_manifest_members(bool withMissingAndDuplicateName)
        {
            ConfigureArchiveExport();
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
                mod.SetupGet(p => p.Name).Returns(withMissingAndDuplicateName ? "Better Faction Info" : folderNames[index]);
                exportMods.Add(mod.Object);
            }

            var members = folderNames.Select(p => $"mod/{p}.mod").ToArray();
            var collection = new Mock<IModCollection>();
            collection.SetupGet(m => m.Name).Returns("Mods");
            collection.SetupGet(m => m.Mods).Returns(members);
            var output = Path.Combine(testDirectory, "all.zip");
            var bus = new Mock<IMessageBus>();
            var progress = new List<ModExportProgressEvent>();
            bus.Setup(p => p.Publish(It.IsAny<ModExportProgressEvent>())).Callback<ModExportProgressEvent>(progress.Add);
            var exporter = new ModCollectionExporter(Mock.Of<IModWriter>(), Mock.Of<ILogger>(), bus.Object, Mock.Of<IMapper>());

            (await exporter.ExportAsync(new ModCollectionExporterParams
            {
                File = output,
                Mod = collection.Object,
                ModDirectory = Path.Combine(testDirectory, "patch"),
                DescriptorType = DescriptorType.DescriptorMod,
                ExportMods = exportMods,
                ModNameOverride = "(Mods) "
            })).Should().BeTrue();

            using var archive = System.IO.Compression.ZipFile.OpenRead(output);
            var descriptors = archive.Entries.Where(p => p.FullName.EndsWith("/descriptor.mod", StringComparison.Ordinal)).ToList();
            descriptors.Select(p => p.FullName).Should().OnlyHaveUniqueItems().And.HaveCount(2);
            if (withMissingAndDuplicateName)
            {
                Assert.Equal("irony_exported_mods/d5f4_3312c566/descriptor.mod", descriptors[0].FullName);
                Assert.Equal("irony_exported_mods/d5f4_3312c566_2/descriptor.mod", descriptors[1].FullName);
            }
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

        [Fact]
        public void Outgoing_names_reserve_normalized_paths_and_existing_suffixes_per_export()
        {
            var names = new OutgoingPayloadNames();
            Assert.Equal("Café.ZIP", names.Reserve("Café", ".ZIP"));
            Assert.Equal("CAFÉ_2.zip", names.Reserve("CAFÉ_2", ".zip"));
            Assert.Equal("cafe\u0301_3.Zip", names.Reserve("cafe\u0301", ".Zip"));
            Assert.Equal("Café_4.zip", names.Reserve("Café", ".zip"));
            Assert.Equal("Café.bin", names.Reserve("Café", ".bin"));
            Assert.Equal("Café.ZIP", new OutgoingPayloadNames().Reserve("Café", ".ZIP"));
        }

        [Theory]
        [InlineData(".zip")]
        [InlineData(".bin")]
        public async Task Legacy_whole_preserves_each_archive_with_the_same_stem(string extension)
        {
            ConfigureArchiveExport();
            var mods = new List<IMod>();
            for (var i = 0; i < 3; i++)
            {
                var folder = Directory.CreateDirectory(Path.Combine(testDirectory, "src" + i));
                var path = Path.Combine(folder.FullName, "shared" + extension);
                using (var zip = new ZipFile())
                {
                    zip.AddEntry("descriptor.mod", "name=Example" + i);
                    zip.Save(path);
                }
                var mod = new Mock<IMod>();
                mod.SetupGet(x => x.FullPath).Returns(path);
                mods.Add(mod.Object);
            }

            var collection = new Mock<IModCollection>();
            collection.SetupGet(x => x.Name).Returns("Mods");
            var output = Path.Combine(testDirectory, "all.zip");
            Assert.True(await CreateCollectionExporter().ExportAsync(new ModCollectionExporterParams
            {
                File = output, Mod = collection.Object, ModDirectory = Path.Combine(testDirectory, "patch"),
                DescriptorType = DescriptorType.DescriptorMod, ExportMods = mods, ModNameOverride = "(Mods) "
            }));
            using var archive = System.IO.Compression.ZipFile.OpenRead(output);
            var entries = archive.Entries.Where(x => x.FullName.EndsWith(extension, StringComparison.Ordinal)).ToArray();
            Assert.Equal(3, entries.Length);
            var stem = entries[0].FullName[..^extension.Length];
            for (var i = 0; i < mods.Count; i++)
            {
                Assert.Equal(stem + (i == 0 ? "" : "_" + (i + 1)) + extension, entries[i].FullName);
                using var buffer = new MemoryStream();
                using var input = entries[i].Open();
                input.CopyTo(buffer);
                Assert.Equal(File.ReadAllBytes(mods[i].FullPath), buffer.ToArray());
            }
        }

        [Fact]
        public void Native_whole_roundtrips_distinct_payloads_repeats_and_missing_slots()
        {
            var codec = CreateCollectionExporter();
            var assets = Enumerable.Range(0, 3).Select(i =>
            {
                var dir = Directory.CreateDirectory(Path.Combine(testDirectory, "source" + i)).FullName;
                File.WriteAllBytes(Path.Combine(dir, "descriptor.mod"), [(byte)i, 255, 0]);
                return new PortableAsset("mod_" + i.ToString("D6"), dir);
            }).ToArray();
            PortableMember Member(int i) => new($"mod/{i}.mod", "Better Faction Info", null, null, null, Bundle: assets[i].Key);
            PortableMember[] members = [Member(0), new("mod/gone.mod", "Missing", null, null, null), Member(1), Member(0), Member(2)];
            var file = Path.Combine(testDirectory, "whole.zip");
            using (var stream = File.Create(file))
                codec.Write(stream, new("whole", "Mods", "Stellaris", members), null, assets, default);
            var review = codec.Inspect(file, null, default);
            Assert.Equal("native", review.Format);
            Assert.Equal(members.Select(x => (x.Descriptor, x.Bundle)), review.Members.Select(x => (x.Descriptor, x.Bundle)));
            var target = Directory.CreateDirectory(Path.Combine(testDirectory, "unpack")).FullName;
            codec.Unpack(file, review, null, target, default);
            foreach (var asset in assets)
                Assert.Equal(File.ReadAllBytes(Path.Combine(asset.Path, "descriptor.mod")),
                    File.ReadAllBytes(Path.Combine(target, asset.Key, "descriptor.mod")));
        }

        // Workshop archives often store descriptor.mod with BZip2.
        [Theory]
        [InlineData(CompressionMethod.Deflate)]
        [InlineData(CompressionMethod.BZip2)]
        public void Whole_collection_keeps_archived_mods_with_any_descriptor_compression(CompressionMethod method)
        {
            // Long enough that the writer keeps the requested method.
            var tags = Enumerable.Repeat("\"Graphics\"", 200).ToArray();
            var text = "name=\"Galaxy é\"\n" + string.Join('\n', tags);
            var mod = CreateArchive("packed.zip", zip =>
            {
                zip.AddEntry("events/a.txt", "event"u8.ToArray());
                zip.AddEntry("other.mod", "name=\"Other\""u8.ToArray());
                zip.AddEntry("descriptor.mod", Encoding.UTF8.GetBytes(text)).CompressionMethod = method;
            });
            using (var zip = ZipFile.Read(mod)) Assert.Equal(method, zip["descriptor.mod"].CompressionMethod);
            var codec = CreateCollectionExporter();
            var asset = new PortableAsset("mod_000000.zip", mod);
            PortableMember member = new("mod/ugc_12.mod", "Galaxy é", null, 12, null, Bundle: asset.Key);
            var file = Path.Combine(testDirectory, "whole.zip");
            using (var stream = File.Create(file))
                codec.Write(stream, new("whole", "Mods", "Stellaris", [member]), null, [asset], default);
            var review = codec.Inspect(file, null, default);
            Assert.Equal(["name=\"Galaxy é\"", .. tags], review.ArchiveDescriptors[asset.Key]);
            var target = Directory.CreateDirectory(Path.Combine(testDirectory, "unpack")).FullName;
            codec.Unpack(file, review, null, target, default);
            Assert.Equal(File.ReadAllBytes(mod), File.ReadAllBytes(Path.Combine(target, asset.Key)));
        }

        [Fact]
        public void Legacy_whole_collection_with_a_BZip2_descriptor_is_readable()
        {
            var mod = CreateArchive("packed.zip", zip =>
                zip.AddEntry("descriptor.mod", "name=\"Galaxy\""u8.ToArray()).CompressionMethod = CompressionMethod.BZip2);
            var file = CreateArchive("legacy.zip", zip =>
            {
                zip.AddEntry("exported.json", """{"Name":"Mods","Game":"Stellaris","Mods":["mod/ugc_12.mod"],"ModNames":["Galaxy"]}""");
                zip.AddEntry("irony_exported_mods/abc.zip", File.ReadAllBytes(mod));
            });
            Assert.Equal(["name=\"Galaxy\""], CreateCollectionExporter().Inspect(file, null, default).ArchiveDescriptors["abc.zip"]);
        }

        [Fact]
        public void Incoming_case_collisions_are_rejected_without_renaming()
        {
            var path = Path.Combine(testDirectory, "bad.zip");
            using (var archive = System.IO.Compression.ZipFile.Open(path, System.IO.Compression.ZipArchiveMode.Create))
            {
                using (var output = new StreamWriter(archive.CreateEntry("exported.json").Open()))
                    output.Write("""{"Name":"Mods","Game":"Stellaris","Mods":["mod/a.mod"]}""");
                archive.CreateEntry("irony_exported_mods/a/descriptor.mod");
                archive.CreateEntry("irony_exported_mods/A/Descriptor.mod");
            }
            Assert.Throws<InvalidDataException>(() => CreateCollectionExporter().Inspect(path, null, default));
        }

        [Theory]
        [InlineData("launcher")]
        [InlineData("launcherOld")]
        public void Launcher_roundtrip_preserves_provider_and_duplicate_order(string format)
        {
            var path = Path.Combine(testDirectory,"playset.json");
            var codec = CreateCollectionExporter();
            PortableMember steam = new(null,"Š",null,12,null);
            PortableMember paradox = new(null,"Š",null,null,12);
            using (var file = File.Create(path))
                codec.Write(file,new(format,"Playset","stellaris",[steam,paradox,steam]),null,[],default);
            var result = codec.Inspect(path,null,default);
            result.Format.Should().Be(format);
            result.Members.Should().Equal(steam,paradox,steam);
        }

        [Theory]
        [InlineData("zip")]
        [InlineData("bin")]
        public void Merge_reads_real_archives_and_honours_precedence_and_replace_path(string extension)
        {
            var archive = CreateArchive("legacy." + extension, z =>
            {
                z.AddEntry("common/old.txt", "old"u8.ToArray());
                z.AddEntry("common/winner.txt", "old"u8.ToArray());
                z.AddEntry("events/é.txt", "event"u8.ToArray());
                z.AddEntry("not_game.txt", "ignored"u8.ToArray());
            });
            var before = File.ReadAllBytes(archive);
            var source = Path.Combine(testDirectory, "local");
            Directory.CreateDirectory(Path.Combine(source, "common"));
            File.WriteAllText(Path.Combine(source, "common", "winner.txt"), "new");
            var output = Directory.CreateDirectory(Path.Combine(testDirectory,"stage")).FullName;
            IMergePayload io = CreateCollectionExporter();
            MergeInput[] sources = [new(archive,false,null,null,[]), new(source,false,null,null,["common"])];
            string[] prefixes = ["COMMON","events"];
            var preview = io.Generate(sources,prefixes,null,default);
            Assert.Equal(preview,io.Generate(sources,prefixes,output,default));
            Assert.False(File.Exists(Path.Combine(output,"common","old.txt")));
            Assert.False(File.Exists(Path.Combine(output,"not_game.txt")));
            Assert.Equal("new",File.ReadAllText(Path.Combine(output,"common","winner.txt")));
            Assert.Equal("event",File.ReadAllText(Path.Combine(output,"events","é.txt")));
            var inner = "name=\"Sample\""u8.ToArray();
            io.Generate([new(archive,false,"test.zip",inner,[])],prefixes,output,default);
            using var zip = System.IO.Compression.ZipFile.OpenRead(Path.Combine(output,"test.zip"));
            Assert.Equal(4,zip.Entries.Count);
            using var descriptor = new StreamReader(zip.GetEntry("descriptor.mod").Open());
            Assert.Equal(Encoding.UTF8.GetString(inner),descriptor.ReadToEnd());
            Assert.Equal(before,File.ReadAllBytes(archive));
            Assert.Throws<OperationCanceledException>(() => io.Generate(sources,prefixes,null,new(true)));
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
