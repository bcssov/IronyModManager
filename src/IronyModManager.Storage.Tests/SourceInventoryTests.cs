using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using IronyModManager.Models.Common;
using Xunit;

namespace IronyModManager.Storage.Tests;

public sealed class SourceInventoryTests : IDisposable
{
    private readonly DirectoryInfo root = Directory.CreateTempSubdirectory("inventory-");
    private readonly string key = new('A', 64), other = new('B', 64);
    private SourceInventory Open(int version = 1) => new(root.FullName, key, new(version, key, 1));
    private string Folder => Path.Combine(root.FullName, "source-inventory-v1", key);
    private void Publish(SourceInventory store) => store.Publish(new HashSet<string> { key, other }, default);

    [Fact]
    public void Preserves_exact_multisets_and_reuses_data_across_rule_changes()
    {
        string[] names = ["GFX/a", "a", "a", "x\\b", "é"];
        using (var first = Open())
        {
            Assert.Equal(5, first.Observe(key, key, names, AchievementStatus.Compatible).Added);
            Publish(first);
        }
        var original = Directory.GetFiles(Folder, "*.seg").Single();
        using (var next = Open())
        {
            Assert.Equal(names, next.Read(key, key));
            Assert.Null(next.Read(key, other));
            Assert.Equal(AchievementStatus.Compatible, next.LastKnown(key, key));
            Assert.True(next.Observe(key, key, names, AchievementStatus.Compatible).Reused);
            Publish(next);
            Assert.Equal(0, next.Statistics.BytesWritten);
        }
        using (var rule = Open(2))
        {
            Assert.Null(rule.LastKnown(key, key));
            Assert.Equal(names, rule.Read(key, key));
            rule.Classify(key, key, AchievementStatus.NotCompatible);
            Publish(rule);
        }
        Assert.Equal(original, Directory.GetFiles(Folder, "*.seg").Single());
        using var updated = Open(2);
        var delta = updated.Observe(key, key, ["a", "gfx/a", "x\\b", "é"], AchievementStatus.NotCompatible);
        Assert.Equal(1, delta.Added);
        Assert.Equal(2, delta.Removed);
    }

    [Fact]
    public void Interrupted_writer_cannot_publish_or_retire_reachable_evidence()
    {
        using (var first = Open())
        {
            first.Observe(key, key, ["keep"], AchievementStatus.Compatible);
            Publish(first);
        }
        using (var cancelled = Open())
        {
            cancelled.Observe(key, key, ["uncommitted"], AchievementStatus.Compatible);
            Assert.Throws<IOException>(() => Open());
            Assert.Throws<OperationCanceledException>(() => cancelled.Publish(new HashSet<string> { key }, new CancellationToken(true)));
        }
        File.WriteAllText(Path.Combine(Folder, "achievements.json"), "{");
        using (var recovery = Open())
        {
            Assert.Equal(["keep"], recovery.Read(key, key));
            Assert.Null(recovery.LastKnown(key, key));
            Publish(recovery);
        }
        var segment = Directory.GetFiles(Folder, "*.seg").Single();
        File.WriteAllText(segment, "[]");
        using (var corrupted = Open())
        {
            Assert.Null(corrupted.Read(key, key));
            Assert.False(corrupted.Observe(key, key, ["keep"], AchievementStatus.Compatible).Reused);
            Publish(corrupted);
        }
        File.WriteAllText(Path.Combine(Folder, "manifest.json"), "null");
        using var invalid = Open();
        Assert.Null(invalid.Read(key, key));
    }

    [Fact]
    public void Chunks_large_lists_and_compacts_dead_space()
    {
        string[] rows = Enumerable.Repeat(new string('t', 1024), 8400).ToArray();
        using (var first = Open())
        {
            first.Observe(key, key, rows, AchievementStatus.Compatible);
            first.Observe(other, other, ["still here"], AchievementStatus.Compatible);
            Publish(first);
            Assert.Equal(2, first.Statistics.Segments);
        }
        using (var second = Open())
        {
            Assert.Equal(rows, second.Read(key, key));
            second.Observe(key, key, ["small"], AchievementStatus.Compatible);
            Publish(second);
            Assert.True(second.Statistics.RetiredBytes >= 8388608);
        }
        using var last = Open();
        Assert.Equal(["small"], last.Read(key, key));
        Assert.Equal(["still here"], last.Read(other, other));
    }

    public void Dispose() => root.Delete(true);
}
