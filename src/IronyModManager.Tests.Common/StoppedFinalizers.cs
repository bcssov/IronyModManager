using System;
using System.Runtime.CompilerServices;
using System.Threading;

namespace IronyModManager.Tests.Common;

// Collects all the time, while the finalizer thread stands still. An object that nobody closed keeps its file.
public sealed class StoppedFinalizers : IDisposable
{
    private readonly ManualResetEventSlim go = new();
    private readonly Thread collector;

    public StoppedFinalizers()
    {
        using var stopped = new ManualResetEventSlim();
        Leave(stopped);
        GC.Collect();
        if (!stopped.Wait(TimeSpan.FromSeconds(20))) throw new TimeoutException();
        // A command is lost only when the collection comes before the connection closes.
        collector = new Thread(() => { while (!go.Wait(1)) GC.Collect(); });
        collector.Start();
    }

    public void Dispose()
    {
        go.Set();
        collector.Join();
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private void Leave(ManualResetEventSlim stopped) => _ = new Stop(stopped, go);

    private sealed class Stop(ManualResetEventSlim stopped, ManualResetEventSlim go)
    {
        ~Stop()
        {
            stopped.Set();
            go.Wait(TimeSpan.FromSeconds(60));
        }
    }
}
