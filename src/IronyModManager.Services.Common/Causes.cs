using System;
using System.ComponentModel;
using System.IO;

namespace IronyModManager.Services.Common;

/// <summary>Carries a known cause from the check that refused an operation to the message for the user.</summary>
public static class Causes
{
    private const string Key = "irony.cause";

    public static T Because<T>(this T exception, string reason, string detail = null) where T : Exception
    {
        exception.Data[Key] = new[] { reason, detail };
        return exception;
    }

    // Null means that the cause is not known.
    public static (string Reason, string Detail) Cause(this Exception exception)
    {
        for (; exception != null; exception = exception.InnerException)
        {
            if (exception.Data[Key] is string[] known) return (known[0], known[1]);
            if (exception.SaveProblem() is { } problem) return (problem, null);
        }
        return default;
    }

    // Names a failed file operation for the user. Null means that the cause is not known.
    public static string SaveProblem(this Exception exception) => exception switch
    {
        UnauthorizedAccessException => "denied",
        IOException when OperatingSystem.IsWindows() => (exception.HResult & 0xFFFF) switch
        {
            39 or 112 => "diskFull",
            32 or 33 => "inUse",
            _ => null
        },
        // The patch folder and import files are opened with system calls, which report the cause this way.
        Win32Exception native when OperatingSystem.IsWindows() => native.NativeErrorCode switch
        {
            2 or 3 => "missing",
            5 => "denied",
            32 or 33 => "inUse",
            39 or 112 => "diskFull",
            _ => null
        },
        _ => null
    };
}

public sealed class MergeSpaceException(string disk, long needed, long free) : InvalidOperationException("space")
{
    public string Disk { get; } = disk;
    public long Needed { get; } = needed;
    public long Free { get; } = free;
}
