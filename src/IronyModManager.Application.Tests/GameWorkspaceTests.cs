using System;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using IronyModManager.Models;
using IronyModManager.Models.Common;
using IronyModManager.Services.Common;
using Moq;
using Xunit;

namespace IronyModManager.Application.Tests;

public sealed class GameWorkspaceTests
{
    private readonly Mock<IGameService> games = new();
    private readonly Mock<IModService> mods = new();
    private readonly Mock<IGameStateSafetyService> safety = new();
    private readonly Game stellaris = new() { Abrv = "stellaris", Type = "Stellaris", IsSelected = true };
    private readonly Game hoi4 = new() { Abrv = "hoi4", Type = "Hearts of Iron IV" };

    [Fact]
    public void Reads_restored_game_context_and_reports_its_lock()
    {
        games.Setup(service => service.GetSelected()).Returns(stellaris);
        safety.Setup(service => service.IsLocked(stellaris)).Returns(true);

        Assert.Equal(new ActiveGameContext("stellaris", "Stellaris", false, true), CreateWorkspace().GetActiveGame());
        VerifyNoSelection();
    }

    [Fact]
    public void An_unavailable_saved_selection_has_no_active_context()
    {
        Assert.Null(CreateWorkspace().GetActiveGame());
        VerifyNoSelection();
    }

    [Fact]
    public void Selection_resolves_registered_id_saves_and_reads_back_in_order()
    {
        IGame[] available = [stellaris, hoi4];
        var sequence = new MockSequence();
        var orderedGames = new Mock<IGameService>(MockBehavior.Strict);
        orderedGames.InSequence(sequence).Setup(service => service.Get()).Returns(available);
        orderedGames.InSequence(sequence).Setup(service => service.GetSelected()).Returns(stellaris);
        orderedGames.InSequence(sequence).Setup(service => service.SetSelected(available, hoi4)).Returns(true);
        orderedGames.InSequence(sequence).Setup(service => service.GetSelected()).Returns(hoi4);
        var workspace = new GameWorkspace(orderedGames.Object, mods.Object, safety.Object);

        var result = workspace.SelectGame("HOI4");

        Assert.Equal(GameSelectionStatus.Changed, result.Status);
        Assert.Equal("hoi4", result.ActiveGame.GameId);
        orderedGames.Verify(service => service.SetSelected(available, hoi4), Times.Once);
    }

    [Theory]
    [InlineData("STELLARIS", GameSelectionStatus.Unchanged)]
    [InlineData("missing", GameSelectionStatus.UnknownGame)]
    [InlineData(null, GameSelectionStatus.UnknownGame)]
    public void Unchanged_or_unknown_selection_keeps_current_game_without_writes(string id, GameSelectionStatus status)
    {
        games.Setup(service => service.Get()).Returns([stellaris, hoi4]);
        games.Setup(service => service.GetSelected()).Returns(stellaris);

        var result = CreateWorkspace().SelectGame(id);

        Assert.Equal(status, result.Status);
        Assert.Equal("stellaris", result.ActiveGame.GameId);
        VerifyNoSelection();
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void A_transition_is_unsuccessful_if_the_service_has_not_published_the_requested_game(bool saved)
    {
        games.Setup(service => service.Get()).Returns([stellaris, hoi4]);
        games.SetupSequence(service => service.GetSelected()).Returns(stellaris).Returns(stellaris).Returns(stellaris);
        games.Setup(service => service.SetSelected(It.IsAny<IGame[]>(), hoi4))
            .Callback(() => hoi4.IsSelected = true)
            .Returns(saved);
        var workspace = CreateWorkspace();

        var result = workspace.SelectGame("hoi4");

        Assert.Equal(GameSelectionStatus.SelectionFailed, result.Status);
        Assert.Equal("stellaris", result.ActiveGame.GameId);
        Assert.Equal(result.ActiveGame, workspace.GetActiveGame());
    }

    [Theory]
    [InlineData(true, false)]
    [InlineData(false, true)]
    public async Task Discovery_preserves_service_authority_cached_data_and_lock_without_selecting_game(bool authoritative, bool locked)
    {
        var fixture = Path.Combine(Path.GetTempPath(), "irony-application-discovery");
        var mod = new Mod { Name = "Fixture", DescriptorFile = "mod/fixture.mod" };
        games.Setup(service => service.Get()).Returns([stellaris, hoi4]);
        mods.Setup(service => service.RefreshInstalledModsReadOnlyAsync(hoi4))
            .ReturnsAsync(new InstalledModsResult { IsAuthoritative = authoritative, Mods = [mod] });
        safety.Setup(service => service.IsLocked(hoi4)).Returns(locked);

        var result = await CreateWorkspace().DiscoverModsAsync("hoi4", new("HOI4", fixture), CancellationToken.None);

        Assert.Equal("hoi4", result.Game);
        Assert.Equal(authoritative, result.Authoritative);
        Assert.Equal(locked, result.Locked);
        Assert.Same(mod, Assert.Single(result.Mods));
        Assert.Equal(fixture, hoi4.UserDirectory);
        Assert.Empty(hoi4.WorkshopDirectory);
        games.Verify(service => service.GetSelected(), Times.Never);
        VerifyNoSelection();
    }

    [Theory]
    [InlineData("missing", "unknownGame")]
    [InlineData("stellaris", "gameDirectoryUnavailable")]
    public async Task Invalid_discovery_is_rejected_before_refresh(string id, string code)
    {
        games.Setup(service => service.Get()).Returns([stellaris]);

        var error = await Assert.ThrowsAsync<DiscoveryException>(() =>
            CreateWorkspace().DiscoverModsAsync(id, null, CancellationToken.None));

        Assert.Equal(code, error.Code);
        mods.Verify(service => service.RefreshInstalledModsReadOnlyAsync(It.IsAny<IGame>()), Times.Never);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Discovery_honors_cancellation_before_refresh_and_before_returning_results(bool cancelBeforeRefresh)
    {
        using var cancellation = new CancellationTokenSource();
        games.Setup(service => service.Get()).Returns([stellaris]);
        mods.Setup(service => service.RefreshInstalledModsReadOnlyAsync(stellaris)).ReturnsAsync(() =>
        {
            cancellation.Cancel();
            return new InstalledModsResult { IsAuthoritative = true, Mods = [] };
        });
        if (cancelBeforeRefresh)
        {
            cancellation.Cancel();
        }

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => CreateWorkspace().DiscoverModsAsync(
            "stellaris", new("stellaris", Path.GetTempPath()), cancellation.Token));

        mods.Verify(service => service.RefreshInstalledModsReadOnlyAsync(stellaris),
            cancelBeforeRefresh ? Times.Never() : Times.Once());
    }

    private GameWorkspace CreateWorkspace() => new(games.Object, mods.Object, safety.Object);

    private void VerifyNoSelection() =>
        games.Verify(service => service.SetSelected(It.IsAny<IGame[]>(), It.IsAny<IGame>()), Times.Never);
}
