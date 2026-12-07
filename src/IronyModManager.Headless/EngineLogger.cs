using System;
using IronyModManager.Shared;

namespace IronyModManager.Headless;

internal sealed class EngineLogger : ILogger
{
    private string fatalMessage = string.Empty;

    public void Error(Exception ex, string message = Constants.EmptyParam) =>
        Console.Error.WriteLine($"{message} {ex}".TrimStart());

    public void Fatal(Exception ex, string message = Constants.EmptyParam)
    {
        fatalMessage = ex.Message;
        Error(ex, message);
    }

    public string GetLastFatalExceptionMessage() => fatalMessage;

    public void Info(string message) => Console.Error.WriteLine(message);

    public void Trace(string message) => System.Diagnostics.Trace.WriteLine(message);
}
