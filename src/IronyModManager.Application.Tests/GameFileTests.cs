using System.IO;
using System.Threading.Tasks;
using IronyModManager.Models.Common;
using IronyModManager.Services.Common;
using IronyModManager.Shared;
using IronyModManager.Storage.Common;
using Xunit;

namespace IronyModManager.Application.Tests;

// The files that a game can use, its active mods and files of another game.
public sealed partial class GameWorkspaceProfileTests
{
    [Theory]
    [InlineData(ModDescriptorType.DescriptorMod, GameAdvancedFeatures.Full, "native whole file active order launcher database beta launcherOld paradoxos")]
    [InlineData(ModDescriptorType.DescriptorMod, GameAdvancedFeatures.ReadOnly, "native whole file active launcher database beta launcherOld paradoxos")]
    [InlineData(ModDescriptorType.JsonMetadata, GameAdvancedFeatures.None, "native whole file active launcher database beta")]
    [InlineData(ModDescriptorType.JsonMetadataV2, GameAdvancedFeatures.None, "native whole file active")]
    public void Only_formats_of_the_game_are_offered(ModDescriptorType type, GameAdvancedFeatures features, string expected)
    {
        using var game = new SourceGame(this, type);
        var row = game.Game;
        row.AdvancedFeatures = features;
        Assert.Equal(expected, string.Join(' ', ((ICollectionFileService)game.Get<IModCollectionService>()).ListFormats(row)));
    }

    [Theory]
    [InlineData(ModDescriptorType.DescriptorMod, "dlc_load.json", "{\"enabled_mods\":[\"mod/one.mod\",\"mod/gone.mod\"]}", "{\"enabled_mods\":[]}")]
    [InlineData(ModDescriptorType.JsonMetadata, "content_load.json", "{\"enabledMods\":[{\"path\":\"@\"},{\"path\":\"C:/gone\"}]}", "{\"enabledMods\":[]}")]
    [InlineData(ModDescriptorType.JsonMetadataV2, "playsets.json",
        "{\"file_version\":\"1\",\"playsets\":[{\"isActive\":false,\"name\":\"x\",\"orderedListMods\":[]},{\"isActive\":true,\"name\":\"y\",\"orderedListMods\":[{\"path\":\"@\"},{\"path\":\"C:/gone\"}]}]}",
        "{\"playsets\":[{\"isActive\":true,\"name\":\"y\",\"orderedListMods\":[]}]}")]
    public async Task Active_mods_of_the_game_are_imported_without_choosing_a_file(ModDescriptorType type, string file, string list, string empty)
    {
        using var game = new SourceGame(this, type);
        var one = game.Add(game.Local, "one", "One");
        if (type == ModDescriptorType.DescriptorMod) File.WriteAllText(Path.Combine(game.Local, "one.mod"), "name=\"One\"\npath=\"mod/one\"\n");
        await game.Healthy();
        game.Page();
        FileOperation Review() => game.Workspace.ReviewFile(Scope(game), null, profile.FullName, "active", null, null, null, default);
        // V1 shows nothing here.
        Assert.Equal("inactive", Assert.ThrowsAny<IOException>(Review).Cause().Reason);
        var path = Path.Combine(game.Data, file);
        File.WriteAllText(path, empty);
        Assert.Equal("inactive", Assert.ThrowsAny<IOException>(Review).Cause().Reason);
        File.WriteAllText(path, list.Replace("@", Path.Combine(game.Local, "one").Replace('\\', '/')));
        var before = File.ReadAllBytes(path);
        var review = Review();
        Assert.Equal("preview", review.Status);
        Assert.Equal(("Paradox", 2, 1, 1), (review.Review.Name, review.Review.Members, review.Review.Resolved, review.Review.Missing));
        Assert.Equal("changed", (await game.Workspace.ApplyFile(Scope(game), null, profile.FullName, () => { }, _ => { }, default)).Status);
        Assert.Equal(before, File.ReadAllBytes(path));
        Assert.Equal("Paradox", game.Page().Active.Name);
    }

    [Fact]
    public async Task A_file_of_another_game_names_that_game_and_changes_nothing()
    {
        using var game = new SourceGame(this, ModDescriptorType.DescriptorMod);
        var other = game.Get<IGameType>();
        (other.Name, other.Abrv, other.ParadoxGameId, other.SteamAppId) = ("Other", "oth", "other_game", 77);
        (other.UserDirectory, other.WorkshopDirectory, other.GameFolders) = (game.Data, [], ["common"]);
        other.SupportedOperatingSystems = SupportedOperatingSystems.Windows | SupportedOperatingSystems.Linux | SupportedOperatingSystems.OSX;
        Assert.True(game.Storage.RegisterGame(other));
        game.Collection();
        await game.Healthy();
        var before = File.ReadAllBytes(StoreFile);
        var file = Path.Combine(profile.FullName, "order.json");
        FileOperation Review(string id)
        {
            File.WriteAllText(file, "{\"game\":\"" + id + "\",\"name\":\"Theirs\",\"mods\":[{\"displayName\":\"A\",\"enabled\":true,\"position\":0,\"steamId\":\"5\"}]}");
            game.Page();
            return game.Workspace.ReviewFile(Scope(game), null, profile.FullName, "file", file, null, null, default);
        }
        var found = Review("other_game");
        Assert.Equal(("incompatible", "oth", "Theirs", 1), (found.Status, found.Target, found.Review.Name, found.Review.Members));
        Assert.False(found.Review.Compatible);
        var unknown = Review("nobody");
        Assert.Equal(("incompatible", (string)null), (unknown.Status, unknown.Target));
        // Nothing was accepted, so nothing can be applied.
        Assert.Equal("stale", (await game.Workspace.ApplyFile(Scope(game), null, profile.FullName, () => { }, _ => { }, default)).Status);
        Assert.Equal(before, File.ReadAllBytes(StoreFile));
    }

    [Fact]
    public void Every_installed_mod_can_be_opened_but_no_other_file()
    {
        using var container = Open();
        var service = container.GetInstance<IModService>();
        var game = container.GetInstance<IGame>();
        game.UserDirectory = Directory.CreateDirectory(Path.Combine(profile.FullName, "data")).FullName;
        var mod = container.GetInstance<IMod>();
        mod.IsValid = true;
        // The launcher keeps this mod outside the folders of the game.
        mod.FullPath = Directory.CreateDirectory(Path.Combine(profile.FullName, "elsewhere", "mod")).FullName;
        Assert.Equal("directory", service.ResolveTargets(game, mod, false, true).Kind);
        foreach (var (name, kind) in new[] { ("a.zip", "file"), ("a.bin", "file"), ("a.exe", null), ("a.mod", null), ("a", null) })
        {
            mod.FullPath = Path.Combine(profile.FullName, "elsewhere", name);
            File.WriteAllText(mod.FullPath, "data");
            var targets = service.ResolveTargets(game, mod, false, true);
            Assert.Equal((kind, kind == null ? null : mod.FullPath), (targets.Kind, targets.Open));
        }
    }
}
