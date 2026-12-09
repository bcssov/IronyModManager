using System;
using IronyModManager.Shared;
using NLog;
using ILogger = IronyModManager.Shared.ILogger;

namespace IronyModManager.Headless;

internal sealed class EngineLogger : ILogger
{
    private readonly Logger log = LogManager.GetLogger("IronyModManager.Engine");
    private string fatalMessage = string.Empty;

    public void Error(Exception ex, string message = Constants.EmptyParam) =>
        log.Error(ex, string.IsNullOrWhiteSpace(message) ? ex.GetType().Name : message);

    public void Fatal(Exception ex, string message = Constants.EmptyParam)
    {
        fatalMessage = ex.Message;
        log.Fatal(ex, string.IsNullOrWhiteSpace(message) ? ex.GetType().Name : message);
    }

    public string GetLastFatalExceptionMessage() => fatalMessage;

    public void Info(string message) => log.Info(message);

    public void Trace(string message) => log.Trace(message);
}
