using System;
using System.Collections.Generic;
using System.Threading;
using IronyModManager.Models.Common;

namespace IronyModManager.Storage.Common;

public sealed record InventoryDifference(int Added, int Removed, bool Reused);
public sealed record InventoryStatistics(long BytesWritten, long RetiredBytes, int SourceCount, int Segments);

/// <summary>Single writer. Reads return detached validated arrays. No stream escapes its lease.</summary>
public interface ISourceInventory : IDisposable
{
    Guid? Generation(string id);
    AchievementStatus? LastKnown(string id, string binding);
    void Classify(string id, string binding, AchievementStatus status);
    string[] Read(string id, string binding);
    InventoryDifference Observe(string id, string binding, string[] sorted, AchievementStatus status);
    void Publish(IReadOnlySet<string> retained, CancellationToken token);
    InventoryStatistics Statistics { get; }
}
