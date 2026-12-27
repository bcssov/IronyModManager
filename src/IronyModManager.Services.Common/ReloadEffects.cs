namespace IronyModManager.Services.Common;

// Two or more folders hold a mod for one descriptor. Only the used one is registered.
public sealed record DuplicateMod(string Name, string Used, string[] Ignored);

// What the user should know after an installation: the mod (or folder) that was refused with the reason,
// and the first duplicates with their full number. Reasons: changed, protected, blocked, access.
public sealed record InstallNote(string Problem = null, string Reason = null, DuplicateMod[] Duplicates = null, int DuplicateCount = 0);

public sealed record ReloadEffects(string Status, string Evidence = null, int Delete = 0, int Create = 0,
    int Update = 0, int WithoutReplacement = 0, int Deleted = 0, int Created = 0, int Updated = 0,
    string Problem = null, int Unchanged = 0, string[] Losses = null, InstallNote Note = null, // Set only when the file system itself refused access. Never sent to the desktop.
    [property: System.Text.Json.Serialization.JsonIgnore] GameStateLockReason? AccessFailure = null);
