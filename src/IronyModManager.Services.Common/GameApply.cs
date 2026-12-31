using System;
using System.Threading;
using IronyModManager.Models.Common;

namespace IronyModManager.Services.Common;

public sealed record GameRun(string Status, int Written = 0, int Unchanged = 0, int Skipped = 0,
    int Deleted = 0, int Installed = 0, bool PatchChanged = false, bool Applied = false,
    bool Close = false, Guid? Ticket = null, int Missing = 0, string[] Losses = null, bool Refresh = false,
    [property: System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)] string Reason = null,
    [property: System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)] InstallNote Note = null,
    // A write was refused and the game is locked now.
    [property: System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingDefault)] bool Locked = false,
    // Names of the members that are not installed. Skipped counts all of them.
    [property: System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)] string[] MissingMods = null,
    // The folder or the collection that the reason is about.
    [property: System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)] string Detail = null,
    // Descriptors that the refresh before the start deleted for good.
    [property: System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)] LostMods Lost = null);

public interface IGameApply
{
    GameRun LaunchFailure(IGame game, IModCollection active, string profile);
    string CheckDispatch(IGame game, string mode);
    GameRun ApplyOrder(IGame game, IModCollection active, IMod[] enabled, IMod[] installed,
        string profile, Func<bool> current, Action commit, Action<string> phase, CancellationToken token);
    bool Dispatch(IGame game, string profile, bool resume, Func<bool> current);
}
