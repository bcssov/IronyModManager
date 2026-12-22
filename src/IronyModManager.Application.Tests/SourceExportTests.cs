using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using IronyModManager.Models.Common;
using IronyModManager.Shared;
using Xunit;

namespace IronyModManager.Application.Tests;

public sealed partial class GameWorkspaceProfileTests
{
    private static async Task<string> ExportFile(SourceGame game, GameWorkspaceProfileTests owner, string format)
    {
        await game.Healthy();
        var file = Path.Combine(owner.profile.FullName, "export-" + format + ".bin");
        using var output = File.Create(file);
        Assert.Equal("ready", game.Workspace.ReviewFile(Scope(game), null, owner.profile.FullName, format, null, null, output, default).Status);
        return file;
    }

    private static IEnumerable<string> Contents(Stream stream)
    {
        using var copy = new MemoryStream();
        stream.CopyTo(copy);
        var bytes = copy.ToArray();
        yield return Encoding.UTF8.GetString(bytes);
        yield return Encoding.Unicode.GetString(bytes);
        if (bytes.Length < 4 || bytes[0] != 'P' || bytes[1] != 'K') yield break;
        using var zip = new ZipArchive(new MemoryStream(bytes));
        foreach (var entry in zip.Entries)
        {
            yield return entry.FullName;
            using var inner = entry.Open();
            foreach (var text in Contents(inner)) yield return text;
        }
    }

    // V1 never exported stored folders, because they are private and useless elsewhere.
    [Theory]
    [InlineData(ModDescriptorType.JsonMetadata)]
    [InlineData(ModDescriptorType.JsonMetadataV2)]
    [InlineData(ModDescriptorType.DescriptorMod)]
    public async Task Exported_files_name_no_local_folder(ModDescriptorType type)
    {
        using var game = new SourceGame(this, type);
        var workshop = Path.Combine(game.Workshop, "111");
        var lost = Path.Combine(game.Workshop, "222");
        if (type == ModDescriptorType.DescriptorMod)
        {
            Directory.CreateDirectory(Path.Combine(workshop, "common"));
            File.WriteAllText(Path.Combine(workshop, "common", "a.txt"), "a");
            File.WriteAllText(Path.Combine(workshop, "descriptor.mod"), "name=\"Alpha\"\nremote_file_id=\"111\"\n");
            File.WriteAllText(Path.Combine(game.Local, "ugc_111.mod"), "name=\"Alpha\"\nremote_file_id=\"111\"\npath=\"" + workshop.Replace('\\', '/') + "\"\n");
            game.Collection(("mod/ugc_111.mod", workshop), ("mod/ugc_222.mod", lost));
        }
        else
        {
            game.Add(game.Workshop, "111", "Alpha");
            game.Collection(("irony-mod/ugc_111.json", workshop), ("irony-mod/ugc_222.json", lost));
        }
        var row = game.Storage.GetModCollections().Single();
        PatchOf(game, row);
        row.PatchModEnabled = true;
        Assert.True(game.Storage.SetModCollections([row]));
        MapLauncher(game);
        await ApplyOrder(game);

        foreach (var format in new[] { "order", "native", "whole", "launcher", "launcherOld" })
        {
            var file = await ExportFile(game, this, format);
            using var input = File.OpenRead(file);
            var texts = Contents(input).ToArray();
            foreach (var text in texts)
            {
                var plain = text.Replace("\\\\", "/").Replace('\\', '/');
                Assert.DoesNotContain(profile.Name, plain, StringComparison.OrdinalIgnoreCase);
                Assert.DoesNotContain("ModPaths", plain, StringComparison.Ordinal);
            }
            if (format is "order" or "native" or "whole") Assert.Contains(texts, t => t.Contains("ugc_222", StringComparison.Ordinal));
        }
        // Apply leaves the descriptor read-only, which would stop the cleanup of this fixture.
        foreach (var item in Directory.EnumerateFiles(game.Data, "*", SearchOption.AllDirectories)) File.SetAttributes(item, FileAttributes.Normal);
        Assert.Equal([workshop, lost], game.Storage.GetModCollections().Single().ModPaths);
    }

    // The other machine has other folders and only one of the two copies that share a name.
    [Theory]
    [InlineData(ModDescriptorType.JsonMetadata, "order")]
    [InlineData(ModDescriptorType.JsonMetadata, "native")]
    [InlineData(ModDescriptorType.JsonMetadataV2, "order")]
    [InlineData(ModDescriptorType.JsonMetadataV2, "native")]
    public async Task Json_export_resolves_on_another_profile(ModDescriptorType type, string format)
    {
        string file, prefixed;
        using (var first = new SourceGame(this, type))
        {
            var mods = new[] { first.Add(first.Workshop, "111", "Steam"), first.Add(first.Local, "pdx_456", "Paradox"), first.Add(first.Local, "plain", "Plain"),
                first.Add(first.Local, "same", "Same"), first.Add(first.Custom, "same", "Same copy") };
            var keys = first.Keys();
            prefixed = keys["custom/same"];
            Assert.StartsWith("irony-mod/@custom-", prefixed, StringComparison.Ordinal);
            Assert.Equal(["irony-mod/ugc_111.json", "irony-mod/pdx_456.json", "irony-mod/plain.json", "irony-mod/same.json"],
                new[] { "workshop/111", "data/mod/pdx_456", "data/mod/plain", "data/mod/same" }.Select(k => keys[k]));
            first.Collection(mods.Select(m => (keys[Path.GetRelativePath(profile.FullName, m).Replace('\\', '/')], m)).ToArray());
            file = await ExportFile(first, this, format);
        }

        using var other = new GameWorkspaceProfileTests();
        using var second = new SourceGame(other, type);
        string[] folders = [second.Add(second.Workshop, "111", "Steam"), second.Add(second.Custom, "pdx_456", "Paradox"), second.Add(second.Custom, "plain", "Plain"),
            second.Add(second.Custom, "same", "Same")];
        MapLauncher(second);
        second.Collection();
        await second.Healthy();
        Assert.Equal("preview", second.Workspace.ReviewFile(Scope(second), null, other.profile.FullName, null, file, "Imported", null, default).Status);
        Assert.Equal("changed", (await other.ApplyReviewed(second)).Status);
        await second.Healthy();
        Assert.Equal(["available", "available", "available", "available", "missing"], second.Page().Rows.Select(r => r.Availability));
        Assert.Equal(prefixed, second.Storage.GetModCollections().Single(c => c.IsSelected).Mods.Last());
        var page = second.Page();
        Assert.Equal("applied", (await second.Workspace.RunAsync(new(page.WorkspaceId, "test", page.Revision, second.Scan, page.Inspection), null,
            other.profile.FullName, "apply", null, () => { }, _ => { }, default)).Status);
        Assert.Equal(folders, Exported(second, type, folders));
        var written = File.ReadAllText(Path.Combine(second.Data, type == ModDescriptorType.JsonMetadata ? "content_load.json" : "playsets.json"))
            .Replace("\\\\", "/");
        Assert.All(folders, f => Assert.Equal(2, written.Split("\"" + f.Replace('\\', '/').TrimEnd('/')).Length));
    }

    // A prefixed key alone stands for the only copy there is.
    [Fact]
    public async Task Json_prefixed_key_without_a_folder_falls_back_to_its_base_key()
    {
        using var game = new SourceGame(this);
        game.Add(game.Local, "same", "Same");
        game.Collection(("irony-mod/@custom-0123456789abcdef/same.json", null));
        await game.Healthy();
        Assert.Equal("available", Assert.Single(game.Page().Rows).Availability);
    }
}
