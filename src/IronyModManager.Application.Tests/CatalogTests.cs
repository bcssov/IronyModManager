using System;
using System.Diagnostics;
using System.Linq;
using System.Security.Cryptography;
using System.Threading.Tasks;
using IronyModManager.Models.Common;
using IronyModManager.Shared;
using Xunit;

namespace IronyModManager.Application.Tests;

// One list with all collections of the game.
public sealed partial class GameWorkspaceProfileTests
{
    [Fact]
    public async Task All_collections_are_read_in_bounded_parts()
    {
        using var game = new SourceGame(this, ModDescriptorType.DescriptorMod);
        game.Collection();
        var first = game.Storage.GetModCollections().Single();
        var rows = Enumerable.Range(1, 500).Select(n =>
        {
            var row = game.Get<IModCollection>();
            (row.Game, row.Name, row.Mods, row.ModNames) = (first.Game, "Collection " + n.ToString("000"), [], []);
            (row.CollectionId, row.OwnershipId) = (Convert.ToHexString(RandomNumberGenerator.GetBytes(32)), Guid.NewGuid());
            return row;
        }).Prepend(first).ToList();
        Assert.True(game.Storage.SetModCollections(rows));
        game.Restart();
        await game.Healthy();
        var page = game.Page();
        Assert.Equal((501, 80), (page.Count, page.Choices.Length));

        CatalogPart Read(int offset, Guid? revision = null) => game.Workspace.ReadCatalog(
            new(page.WorkspaceId, page.Stamp, page.GameId, revision ?? page.Revision, offset), null, default);
        var watch = Stopwatch.StartNew();
        var parts = new[] { Read(0), Read(250), Read(500) };
        Assert.True(watch.ElapsedMilliseconds < 1000, watch.ElapsedMilliseconds + " ms");
        Assert.Equal([250, 250, 1], parts.Select(p => p.Choices.Length));
        Assert.All(parts, p => Assert.Equal((501, page.Revision), (p.Count, p.Revision)));
        var all = parts.SelectMany(p => p.Choices).ToArray();
        Assert.Equal(501, all.Select(c => c.Id).Distinct().Count());
        Assert.Equal(page.Choices, all.Take(80));
        Assert.Empty(Read(501).Choices);
        Assert.Equal("expired", Assert.Throws<DiscoveryException>(() => Read(0, Guid.NewGuid())).Code);
        Assert.Equal("invalid", Assert.Throws<DiscoveryException>(() => Read(-1)).Code);
    }
}
