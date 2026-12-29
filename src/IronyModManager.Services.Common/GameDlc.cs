using System;
using System.Threading;
using IronyModManager.Models.Common;

namespace IronyModManager.Services.Common;

public sealed record DlcRow(string Name, bool Enabled);
// Locked means that the write was refused and the game is locked now.
public sealed record DlcReview(string Status, string Evidence = null, DlcRow[] Rows = null, bool Locked = false);

public interface IGameDlc
{
    DlcReview ReviewDlc(IGame game, string profile, string expected, bool[] enabled,
        Func<bool> current, Action commit, CancellationToken token);
}
