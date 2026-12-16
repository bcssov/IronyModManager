using IronyModManager.Models.Common;

namespace IronyModManager.IO.Common.Platforms;

public interface IGameProcess
{
    bool Start(IGame game, string path, string arguments, bool generateAppId);
}
