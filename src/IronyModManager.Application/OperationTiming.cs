using System;
using System.Diagnostics;
using System.Threading;

namespace IronyModManager.Application;

/// <summary>Opt-in local timing samples. Only fixed stage names and numeric measurements.</summary>
public sealed class OperationTiming
{
    private static int remaining = Environment.GetEnvironmentVariable("IRONY_IPC_TIMING") == "1" ? 8192 : 0;

    public static long Start() => Volatile.Read(ref remaining) > 0 ? Stopwatch.GetTimestamp() : 0;

    public static void End(string stage, long start, long count = 0)
    {
        if (start == 0 || Interlocked.Decrement(ref remaining) < 0) return;
        var elapsed = Stopwatch.GetElapsedTime(start).Ticks;
        try { Console.Error.WriteLine($"timing {stage} {elapsed} {count}"); }
        catch (System.IO.IOException) { }
    }
}
