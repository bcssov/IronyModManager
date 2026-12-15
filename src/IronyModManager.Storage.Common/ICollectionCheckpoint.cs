using IronyModManager.Models.Common;

namespace IronyModManager.Storage.Common;

public interface ICollectionCheckpoint
{
    void Recover();
    void Stage(IModCollection row, long revision, IModAlias[] aliases = null);
    void Publish();
}
