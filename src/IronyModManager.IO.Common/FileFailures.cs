using System;
using System.ComponentModel;
using System.IO;
using System.Linq;
using System.Security;
using System.Threading;
using IronyModManager.Shared;

namespace IronyModManager.IO.Common;

/// <summary>Another program uses the launcher database. As in v1, this never locks the game.</summary>
public sealed class LauncherDatabaseException(Exception inner) : IOException("The launcher database is in use.", inner);

public static class FileFailures
{
    // Only a missing permission or a write-protected disk. A folder that another program uses is something else.
    public static bool IsWriteRefused(this Exception error)
    {
        for (; error != null; error = error.InnerException)
        {
            if (error is UnauthorizedAccessException or SecurityException) return true;
            // ERROR_ACCESS_DENIED and ERROR_WRITE_PROTECT, or EPERM, EACCES and EROFS.
            if (OperatingSystem.IsWindows() ? Code(error) is 5 or 19 : Code(error) is 1 or 13 or 30) return true;
        }
        return false;
    }

    // Every failure that the system reported for a file, as in v1. The checks of Irony throw exceptions without a system
    // code: something changed or is protected, which is no problem of the folder.
    public static bool IsFileFailure(this Exception error)
    {
        for (; error != null; error = error.InnerException)
        {
            if (error is LauncherDatabaseException) return false;
            if (error is PatchCompatibilityException) return error.IsWriteRefused();
            if (error is AggregateException all) return all.Flatten().InnerExceptions.Any(IsFileFailure);
            if (error is UnauthorizedAccessException or SecurityException || Code(error) != 0) return true;
        }
        return false;
    }

    private static int Code(Exception error) => error switch
    {
        Win32Exception native => native.NativeErrorCode,
        // Windows failures carry the facility of the system. Elsewhere the code is the number of the system itself.
        IOException when OperatingSystem.IsWindows() => (uint)error.HResult >> 16 == 0x8007 ? error.HResult & 0xFFFF : 0,
        IOException => (uint)error.HResult >> 16 == 0x8013 ? 0 : error.HResult & 0xFFFF,
        _ => 0
    };
}

/// <summary>As in v1, waits for a program that holds a file for a moment.</summary>
public sealed class FileRetry(CancellationToken token)
{
    private readonly RetryStrategy strategy = new();

    public T Run<T>(Func<T> action)
    {
        for (var attempt = 1; ; attempt++)
        {
            try { return action(); }
            catch (Exception ex) when (attempt < strategy.Attempts && ex.IsFileFailure())
            {
                token.WaitHandle.WaitOne(strategy.Delay);
                token.ThrowIfCancellationRequested();
            }
        }
    }

    public void Run(Action action) => Run(() =>
    {
        action();
        return true;
    });
}
