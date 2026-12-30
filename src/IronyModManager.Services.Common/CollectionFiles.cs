using System;
using System.Collections.Generic;
using System.IO;
using System.Threading;
using IronyModManager.Models.Common;

namespace IronyModManager.Services.Common;

public sealed record FileReview(string Format, string SourceName, string SourceGame, string Game, string Name,
    int Members, int Resolved, int Missing, int Ambiguous, int Repeated, bool Enabled, bool Patch,
    long PatchBytes, int Bundles, long ModBytes, bool Replace, bool ReplacePatch, bool Compatible, int Omitted = 0, string Artifact = null, int PreviousDescriptors = 0, string[] Skipped = null, string[] Outputs = null,
    // The collection had a patch, but the result has none: "gone", or "earlier" when its mod folder is not used any more.
    [property: System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)] string PatchMissing = null);

// A file of another game names the game that it belongs to, when Irony knows it.
public sealed record FileProposal(FileReview Review, object Authority, string Bundle, string[] Assets, string Target = null);

public interface ICollectionFileService
{
    /// <summary>The full path of the merged mod that the profile names, or null when its folder does not exist.</summary>
    string FindMergedFolder(IGame game, IModCollection row);
    /// <summary>The files that v1 also offers for this game.</summary>
    string[] ListFormats(IGame game);
    /// <summary>The number of registered mods that are this folder or lie inside it.</summary>
    int CountMods(string folder, IEnumerable<IMod> installed);
    FileProposal ReviewMerge(IGame game, string mode, string prefix, string modPrefix, IModCollection source,
        IMod[] members, IModCollection[] rows, IMod[] installed, string profile, Action<string> phase, CancellationToken token);
    CollectionEditOutcome Merge(IGame game, FileProposal offer, IModCollection[] expected, string profile,
        Func<bool> current, Action beginCommit, Action<string> phase, CancellationToken token, Action provided = null);
    FileProposal Preview(IGame game, string path, string format, string name, IModCollection[] rows,
        IMod[] installed, string profile, CancellationToken token);
    FileReview Export(IGame game, IModCollection model, IMod[] members, string format, Stream target, CancellationToken token);
    CollectionEditOutcome Import(IGame game, FileProposal offer, IModCollection[] expected, string profile,
        Func<bool> current, Action beginCommit, CancellationToken token, Action provided = null);
}
