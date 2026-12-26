namespace IronyModManager.Services.Common;

public sealed record ReloadEffects(string Status, string Evidence = null, int Delete = 0, int Create = 0,
    int Update = 0, int WithoutReplacement = 0, int Deleted = 0, int Created = 0, int Updated = 0,
    string Problem = null, int Unchanged = 0, string[] Losses = null, // Set only when the file system itself refused access. Never sent to the desktop.
    [property: System.Text.Json.Serialization.JsonIgnore] GameStateLockReason? AccessFailure = null);
