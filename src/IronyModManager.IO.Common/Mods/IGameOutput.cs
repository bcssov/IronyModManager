using System;
using System.Threading;

namespace IronyModManager.IO.Common.Mods;

public interface IGameOutput
{
    void PublishOrder(ModWriterParameters order, Action beforePublish, Action<bool> completed,
        Action<string> phase, CancellationToken token);
}
