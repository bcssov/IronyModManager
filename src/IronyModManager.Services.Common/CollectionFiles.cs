using System;
using System.IO;
using System.Threading;
using IronyModManager.Models.Common;

namespace IronyModManager.Services.Common;

public sealed record FileReview(string Format, string SourceName, string SourceGame, string Game, string Name,
    int Members, int Resolved, int Missing, int Ambiguous, int Repeated, bool Enabled, bool Patch,
    long PatchBytes, int Bundles, long ModBytes, bool Replace, bool ReplacePatch, bool Compatible, int Omitted = 0);

public sealed record FileProposal(FileReview Review, object Authority, string Bundle, string[] Assets);

public interface ICollectionFileService
{
    FileProposal Preview(IGame game, string path, string format, string name, IModCollection[] rows,
        IMod[] installed, string profile, CancellationToken token);
    FileReview Export(IGame game, IModCollection model, IMod[] members, string format, Stream target, CancellationToken token);
    CollectionEditOutcome Import(IGame game, FileProposal offer, IModCollection[] expected, string profile,
        Func<bool> current, Action beginCommit, CancellationToken token);
}
