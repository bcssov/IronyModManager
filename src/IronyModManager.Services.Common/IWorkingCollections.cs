using IronyModManager.Models.Common;

namespace IronyModManager.Services.Common;

public sealed record SaveProgress(long Working, long Checkpoint, long Saving, long Persisted, string State);

public interface IWorkingCollections
{
    SaveProgress Status { get; }
    void Accept(IModCollection row);
    bool Flush();
}
