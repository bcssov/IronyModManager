using IronyModManager.Models.Common;

namespace IronyModManager.Services.Common;

public sealed record SaveProgress(long Working, long Checkpoint, long Saving, long Persisted, string State);

public interface IWorkingCollections
{
    SaveProgress Status { get; }
    void Accept(IModCollection row);
    bool CanAlias(IMod mod);
    void ApplyAliases(System.Collections.Generic.IEnumerable<IMod> mods);
    string Alias(IMod mod, System.Collections.Generic.IEnumerable<IMod> installed, string input, System.Action beginCommit);
    bool Flush();
}
