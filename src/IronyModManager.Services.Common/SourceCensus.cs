using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using IronyModManager.Models.Common;

namespace IronyModManager.Services.Common;

public sealed record SourceObservation(IReadOnlyList<IMod> References, AchievementStatus Status, string State);
public sealed record CensusProgress(int Total, int Completed, int Failed, bool Degraded, bool Finished,
    long Names, int Added, int Removed, long Written, int Listings, int Archives)
{
    [System.Text.Json.Serialization.JsonIgnore]
    public bool CoverageReady { get; init; }
}

public interface ISourceCensus
{
    AchievementCompatibilitySchema Rules { get; }
    ISourceCensus WithRules(IGame game);
    // The local mod folder was absent and this workspace has just created it.
    ISourceCensus WithLocalRoot(IGame game);
    bool MatchesCatalog(IGame game, IEnumerable<IMod> mods, CancellationToken token);
    bool IsCurrent(IMod mod);
    // The folders that were scanned are still in place and readable.
    bool RootsCurrent(IGame game);
    // A linked mod lives outside the source roots, so protecting those roots does not protect its folder.
    // Mods whose real location is outside all of these folders.
    IReadOnlyList<string> LinkedMods(IEnumerable<string> roots);
    void PrioritizeCoverage();
    Task RunAsync(System.Action<SourceObservation> observe, System.Action<CensusProgress> publish, CancellationToken token);
}
