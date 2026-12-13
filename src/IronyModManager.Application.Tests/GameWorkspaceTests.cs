using System;
using System.IO;
using System.Linq;
using System.Text.Json;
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
    [Fact]
    public void Workspace_depends_on_service_contracts_without_lower_layer_assemblies()
    {
        var references = typeof(GameWorkspace).Assembly.GetReferencedAssemblies().Select(a => a.Name).ToArray();
        Assert.Contains("IronyModManager.Services.Common", references);
        Assert.DoesNotContain(references, name =>
            new[] { "IO", "Parser", "Storage" }.Any(layer => name == "IronyModManager." + layer ||
                name.StartsWith("IronyModManager." + layer + ".", StringComparison.Ordinal)));
    }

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
        var workspace = new GameWorkspace(orderedGames.Object, mods.Object, safety.Object, Mock.Of<IModCollectionService>());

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

    [Fact]
    public async Task Inspection_skips_invalid_paths_and_never_switches_game()
    {
        games.Setup(g => g.GetWorkspaceGames()).Returns(new GameCatalog("Stellaris",
            [new(stellaris, true, true), new(hoi4, false, false)]));
        mods.Setup(m => m.InspectSources(hoi4)).Returns(new DiscoverySources("invalid", "invalid", "unset", "unset"));
        var workspace = CreateWorkspace();
        var snapshot = await workspace.InspectAsync("hoi4", true, null, default);
        Assert.False(snapshot.Configuration.CanRefresh);
        Assert.Null(snapshot.Discovery);
        Assert.Equal("stellaris", snapshot.ActiveGameId);
        await Assert.ThrowsAsync<DiscoveryException>(() => workspace.InspectAsync("missing", false, null, default));
        mods.Verify(m => m.RefreshInstalledModsReadOnlyAsync(It.IsAny<IGame>()), Times.Never);
        VerifyNoSelection();
    }

    [Fact]
    public async Task Only_a_bounded_preview_crosses_the_workspace_boundary_and_cancellation_suppresses_it()
    {
        games.Setup(g => g.GetWorkspaceGames()).Returns(new GameCatalog(null, [new(hoi4, false, true)]));
        mods.Setup(m => m.InspectSources(hoi4)).Returns(new DiscoverySources("available", "available", "available", "unset"));
        using var cancel = new CancellationTokenSource();
        var label = new string('ž', 254) + "🎮" + new string('日', 2000);
        var rows = Enumerable.Repeat<IMod>(new Mod { Name = label }, 100000).ToArray();
        var result = new InstalledModsResult { Mods = rows, IsAuthoritative = true };
        mods.SetupSequence(m => m.RefreshInstalledModsReadOnlyAsync(hoi4)).ReturnsAsync(result)
            .Returns(() => { cancel.Cancel(); return Task.FromResult(result); });
        var workspace = CreateWorkspace();
        var snapshot = await workspace.InspectAsync("hoi4", true, null, cancel.Token);
        Assert.Equal("steam", snapshot.Configuration.Executable);
        Assert.Equal(100000, snapshot.Discovery.Total);
        Assert.Equal(50, snapshot.Discovery.Preview.Length);
        Assert.All(snapshot.Discovery.Preview, item => Assert.Equal(label[..254] + "…", item));
        Assert.True(System.Text.Json.JsonSerializer.SerializeToUtf8Bytes(snapshot).Length < 100000);
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => workspace.InspectAsync("hoi4", true, null, cancel.Token));
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => workspace.InspectAsync("hoi4", true, null, cancel.Token));
        mods.Verify(m => m.RefreshInstalledModsReadOnlyAsync(hoi4), Times.Exactly(2));
        VerifyNoSelection();
    }

    [Fact]
    public async Task Installed_pages_bind_identity_order_and_authority_to_one_scan()
    {
        games.Setup(g => g.GetWorkspaceGames()).Returns(new GameCatalog(null, [new(hoi4, false, false)]));
        mods.Setup(m => m.InspectSources(hoi4)).Returns(new DiscoverySources("available", "available", "available", "available"));
        var rows = Enumerable.Range(0, 551).Select(i => (IMod)new Mod
        {
            Name = "Duplicate", DescriptorFile = $"mod/{i:D4}.mod", Source = (ModSource)(i % 3),
            RemoteId = 42, Version = i == 0 ? "" : i % 2 == 0 ? "2.0" : "10.0", IsValid = true
        }).Reverse().ToArray();
        rows[0].NameOverride = "Alias";
        mods.Setup(m => m.RefreshInstalledModsReadOnlyAsync(hoi4)).ReturnsAsync(new InstalledModsResult { Mods = rows, IsAuthoritative = true });
        var workspace = CreateWorkspace();
        var scan = await workspace.InspectAsync("hoi4", true, null, default);
        var q = new InstalledQuery(scan.WorkspaceId, scan.Revision, "hoi4", "", "name", false, 0, 80);
        InstalledPage Page(InstalledQuery query) => workspace.BrowseInstalled(query, default);
        var all = Enumerable.Range(0, 7).SelectMany(i => Page(q with { Offset = i * 80 }).Rows).ToArray();
        Assert.Equal(551, all.Length);
        Assert.Equal(551, all.Select(r => r.Id).Distinct().Count());
        Assert.Equal("mod/0000.mod", all[0].Descriptor);
        Assert.Equal("Alias", all[^1].Alias);
        Assert.Null(all[0].Version);
        Assert.Equal(3, all.Select(r => r.Source).Distinct().Count());
        var sorted = Page(q with { Sort = "version", Descending = true });
        Assert.All(sorted.Rows, r => Assert.Equal("10.0", r.Version));
        Assert.Equal(all[1].Id, sorted.Rows[0].Id);
        await workspace.InspectAsync("hoi4", false, null, default);
        Assert.Equal(551, Page(q).Total);
        foreach (var bad in new[] { q with { Offset = 551 }, q with { Limit = 81 }, q with { Search = new string('x', 257) },
                     q with { Sort = "selected" }, q with { Offset = -1 }, q with { GameId = "other" }, q with { WorkspaceId = Guid.NewGuid() } })
            Assert.Throws<DiscoveryException>(() => Page(bad));
        Assert.ThrowsAny<OperationCanceledException>(() => workspace.BrowseInstalled(q, new CancellationToken(true)));

        rows[0].DescriptorFile = rows[0].DescriptorFile.ToUpperInvariant();
        rows[1].DescriptorFile = "MOD/0000.mod";
        mods.Setup(m => m.RefreshInstalledModsReadOnlyAsync(hoi4)).ReturnsAsync(new InstalledModsResult { Mods = rows, FromCache = true });
        var next = await workspace.InspectAsync("hoi4", true, null, default);
        Assert.Equal("expired", Assert.Throws<DiscoveryException>(() => Page(q)).Code);
        var newer = q with { Revision = next.Revision };
        Assert.True(Page(newer).Cached);
        Assert.False(Page(newer).Authoritative);
        Assert.Equal(2, Page(newer).Rows.Count(r => r.Id == null));
        Assert.Equal(all[^1].Id, Page(newer with { Offset = 550 }).Rows.Single().Id);
        await workspace.InspectAsync(null, false, null, default);
        Assert.Throws<DiscoveryException>(() => Page(newer));
        VerifyNoSelection();
    }

    [Fact]
    public async Task Long_unicode_metadata_is_bounded_independently_of_exact_descriptor_identity()
    {
        games.Setup(g => g.GetWorkspaceGames()).Returns(new GameCatalog(null, [new(hoi4, false, false)]));
        mods.Setup(m => m.InspectSources(hoi4)).Returns(new DiscoverySources("available", "available", "unset", "unset"));
        var text = new string('日', 254) + "🎮" + new string('日', 4096);
        var rows = Enumerable.Range(0, 80).Select(i => new Mod { Name = text, NameOverride = text, Version = text, DescriptorFile = text + i }).ToArray();
        mods.Setup(m => m.RefreshInstalledModsReadOnlyAsync(hoi4)).ReturnsAsync(new InstalledModsResult { Mods = rows, IsAuthoritative = true });
        var workspace = CreateWorkspace();
        var snapshot = await workspace.InspectAsync("hoi4", true, null, default);
        var page = workspace.BrowseInstalled(new(snapshot.WorkspaceId, snapshot.Revision, "hoi4", "", "name", false, 0, 80), default);
        Assert.Equal(80, page.Rows.Select(row => row.Id).Distinct().Count());
        Assert.All(page.Rows, row => Assert.Equal(text[..254] + "…", row.Name));
        Assert.True(JsonSerializer.SerializeToUtf8Bytes(page).Length < 600000);
    }

    [Fact]
    public async Task Repeated_pages_reuse_a_single_ordering_for_ten_thousand_rows()
    {
        games.Setup(g => g.GetWorkspaceGames()).Returns(new GameCatalog(null, [new(hoi4, false, false)]));
        mods.Setup(m => m.InspectSources(hoi4)).Returns(new DiscoverySources("available", "available", "unset", "unset"));
        var rows = Enumerable.Range(0, 10000).Select(i => (IMod)new Mod
        {
            Name = $"Example {i:D5}", DescriptorFile = $"mod/{i:D5}.mod", AchievementStatus = AchievementStatus.Compatible
        }).Reverse().ToArray();
        mods.Setup(m => m.RefreshInstalledModsReadOnlyAsync(hoi4)).ReturnsAsync(new InstalledModsResult { Mods = rows, IsAuthoritative = true });
        var workspace = CreateWorkspace();
        var scan = await workspace.InspectAsync("hoi4", true, null, default);
        var query = new InstalledQuery(scan.WorkspaceId, scan.Revision, "hoi4", "", "name", false, 0, 80);
        var timer = System.Diagnostics.Stopwatch.StartNew();
        var start = GC.GetAllocatedBytesForCurrentThread();
        var first = workspace.BrowseInstalled(query, default);
        var allocated = GC.GetAllocatedBytesForCurrentThread() - start;
        var elapsed = timer.Elapsed.TotalMilliseconds;
        timer.Restart();
        var count = first.Rows.Length;
        for (var offset = 80; offset < rows.Length; offset += 80)
            count += workspace.BrowseInstalled(query with { Offset = offset }, default).Rows.Length;
        Console.WriteLine($"10000 rows, first page {elapsed:F2}ms, {allocated} allocated bytes, remaining 124 pages {timer.Elapsed.TotalMilliseconds:F2}ms, first payload {JsonSerializer.SerializeToUtf8Bytes(first).Length} bytes");
        Assert.Equal(10000, count);
        mods.Verify(m => m.RefreshInstalledModsReadOnlyAsync(hoi4), Times.Once);
    }

    private GameWorkspace CreateWorkspace() => new(games.Object, mods.Object, safety.Object, Mock.Of<IModCollectionService>());

    private void VerifyNoSelection() =>
        games.Verify(service => service.SetSelected(It.IsAny<IGame[]>(), It.IsAny<IGame>()), Times.Never);
}
