namespace IronyModManager.Services.Common;

// Two or more folders hold a mod for one descriptor. Only the used one is registered.
public sealed record DuplicateMod(string Name, string Used, string[] Ignored);

// A mod that Irony did not add, with the reason. The other mods were added.
public sealed record SkippedMod(string Name, string Reason,
    [property: System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)] string Cause = null);

// What the user should know after an installation: the mod (or folder) that was refused with the reason,
// and the first duplicates with their full number. Reasons: changed, protected, blocked, access.
// Cause says more about blocked, if it is known: protected, link or unusable.
// Skipped names each mod that was left out, Invalid each mod folder or archive that could not be read.
public sealed record InstallNote(string Problem = null, string Reason = null, DuplicateMod[] Duplicates = null, int DuplicateCount = 0,
    [property: System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)] SkippedMod[] Skipped = null,
    [property: System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingDefault)] int SkippedCount = 0,
    [property: System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)] string[] Invalid = null,
    [property: System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingDefault)] int InvalidCount = 0,
    [property: System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)] string Cause = null);

public sealed record ReloadEffects(string Status, string Evidence = null, int Delete = 0, int Create = 0,
    int Update = 0, int WithoutReplacement = 0, int Deleted = 0, int Created = 0, int Updated = 0,
    string Problem = null, int Unchanged = 0, string[] Losses = null, InstallNote Note = null, // Set only when the file system itself refused access. Never sent to the desktop.
    [property: System.Text.Json.Serialization.JsonIgnore] GameStateLockReason? AccessFailure = null,
    // Mods whose descriptor was really deleted: Lost had no source for a new one, for Unwritten the new one was not written.
    [property: System.Text.Json.Serialization.JsonIgnore] IronyModManager.Models.Common.IMod[] Lost = null,
    [property: System.Text.Json.Serialization.JsonIgnore] IronyModManager.Models.Common.IMod[] Unwritten = null);
// The mods that the game no longer sees. The user agreed to lose those in Names, but not those in Unwritten.
// Complete: every descriptor that could be written is there, so nothing from an earlier action is missing either.
public sealed record LostMods(string[] Names, int Count, string[] Unwritten, int UnwrittenCount, bool Complete);
