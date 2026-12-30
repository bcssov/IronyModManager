using System.IO;
using NLog;
using NLog.Targets;

namespace IronyModManager.Headless;

// The folder comes from the target that writes the files, so it cannot name another one.
internal sealed class EngineLogFolder
{
    public string Find()
    {
        var file = LogManager.Configuration?.FindTargetByName<FileTarget>("engineFile")?.FileName?.Render(LogEventInfo.CreateNullEvent());
        var folder = string.IsNullOrEmpty(file) ? null : Path.GetDirectoryName(Path.GetFullPath(file));
        return Directory.Exists(folder) ? folder : null;
    }
}
