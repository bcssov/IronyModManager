using System.IO;
using System.Linq;
using System.Threading.Tasks;
using IronyModManager.Models.Common;
using IronyModManager.Services.Common;
using IronyModManager.Shared;
using Xunit;

namespace IronyModManager.Application.Tests;

// A game that was never run has no data folder. It stays locked, but the message says what to do.
public sealed partial class GameWorkspaceProfileTests
{
    private static readonly string missingSource = nameof(GameStateLockReason.ExpectedSourceMissing);

    [Theory]
    [InlineData(ModDescriptorType.DescriptorMod)]
    [InlineData(ModDescriptorType.JsonMetadata)]
    public async Task A_game_without_a_data_folder_was_never_run(ModDescriptorType type)
    {
        using var game = new SourceGame(this, type);
        Directory.Delete(game.Data, true);
        game.Restart();
        var locked = await Check(game);
        Assert.Equal((missingSource, game.Data, "new"), (locked.LockReason, locked.LockFolder, locked.DataFolder));
        Assert.False(Directory.Exists(game.Data));

        // The game was run and created its folder. A restart unlocks it.
        Directory.CreateDirectory(game.Data);
        game.Restart();
        var open = await Check(game);
        Assert.Equal((null, null), (open.LockReason, open.DataFolder));
        await game.Healthy();
    }

    [Theory]
    [InlineData(ModDescriptorType.DescriptorMod)]
    [InlineData(ModDescriptorType.JsonMetadata)]
    public async Task A_known_game_that_lost_its_data_folder_is_not_new(ModDescriptorType type)
    {
        using var game = new SourceGame(this, type);
        Assert.Null((await Check(game)).LockReason);
        await game.Healthy();
        Assert.Empty(game.Storage.GetModCollections());
        Directory.Move(game.Data, game.Data + "-gone");
        game.Restart();
        var locked = await Check(game);
        Assert.Equal((missingSource, game.Data, "known"), (locked.LockReason, locked.LockFolder, locked.DataFolder));
    }

    [Fact]
    public async Task A_collection_makes_the_game_known()
    {
        using var game = new SourceGame(this, ModDescriptorType.DescriptorMod);
        game.Collection(("mod/one.mod", ""));
        Directory.Delete(game.Data, true);
        game.Restart();
        Assert.Equal((missingSource, "known"), (await Check(game) is var locked ? locked.LockReason : null, locked.DataFolder));
    }

    [Fact]
    public async Task Another_missing_folder_keeps_its_message()
    {
        using var game = new SourceGame(this, ModDescriptorType.DescriptorMod);
        Directory.Delete(game.Custom, true);
        game.Restart();
        var locked = await Check(game);
        Assert.Equal((missingSource, game.Custom, null), (locked.LockReason, locked.LockFolder, locked.DataFolder));
    }
}
