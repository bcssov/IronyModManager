using System;
using System.IO;

namespace IronyModManager.Application;

public static class SaveProblems
{
    // Names a failed profile write for the user. Null means that the cause is not known.
    public static string SaveProblem(this Exception exception) => exception switch
    {
        UnauthorizedAccessException => "denied",
        IOException when OperatingSystem.IsWindows() => (exception.HResult & 0xFFFF) switch
        {
            39 or 112 => "diskFull",
            32 or 33 => "inUse",
            _ => null
        },
        _ => null
    };
}
