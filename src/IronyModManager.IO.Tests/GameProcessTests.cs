using System;
using System.IO;
using System.Threading;
using IronyModManager.IO.Platforms;
using IronyModManager.Models.Common;
using IronyModManager.Shared;
using Moq;
using Xunit;

namespace IronyModManager.IO.Tests;

// As in v1, steam_appid.txt lies beside the game at every direct start.
public sealed class GameProcessTests : IDisposable
{
    private readonly string folder = Directory.CreateTempSubdirectory("irony-start-").FullName;
    private readonly Mock<ILogger> logger = new();
    private string Program => Path.Combine(folder, "game.exe");
    private string AppId => Path.Combine(folder, "steam_appid.txt");

    private bool Start()
    {
        // A system program that prints one line stands in for the game.
        File.Copy(Path.Combine(Environment.SystemDirectory, "hostname.exe"), Program);
        var game = new Mock<IGame>();
        game.SetupGet(g => g.SteamAppId).Returns(281990);
        return new GameProcess(logger.Object).Start(game.Object, Program, "");
    }

    [Fact]
    public void A_direct_start_writes_the_number_of_the_game()
    {
        if (!OperatingSystem.IsWindows()) return;
        Assert.True(Start());
        Assert.Equal("281990" + Environment.NewLine, File.ReadAllText(AppId));
        logger.Verify(l => l.Error(It.IsAny<Exception>(), It.IsAny<string>()), Times.Never);
    }

    [Fact]
    public void An_existing_file_stays_as_it_is()
    {
        if (!OperatingSystem.IsWindows()) return;
        File.WriteAllText(AppId, "own");
        Assert.True(Start());
        Assert.Equal("own", File.ReadAllText(AppId));
    }

    [Fact]
    public void A_failure_is_logged_and_the_game_still_starts()
    {
        if (!OperatingSystem.IsWindows()) return;
        Directory.CreateDirectory(AppId);
        Assert.True(Start());
        logger.Verify(l => l.Error(It.IsAny<Exception>(), It.IsAny<string>()), Times.Once);
    }

    public void Dispose() => Assert.True(SpinWait.SpinUntil(() =>
    {
        try { Directory.Delete(folder, true); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return false; }
        return true;
    }, 10000));
}
