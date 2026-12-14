using System;
using System.Threading;

namespace IronyModManager.Headless.Ipc;

internal sealed class PendingRequest(RpcRequest request) : IDisposable
{
    private readonly CancellationTokenSource cancellation = new();
    private readonly object gate = new();
    private bool cancellationClosed;

    public long Admitted { get; init; }
    public RpcRequest Request { get; } = request;

    public CancellationToken Token => cancellation.Token;

    public void Cancel()
    {
        lock (gate)
        {
            if (!cancellationClosed)
                cancellation.Cancel();
        }
    }

    // Order the last checkpoint against intake and EOF without holding the gate during IO.
    public void BeginCommit()
    {
        lock (gate)
        {
            Token.ThrowIfCancellationRequested();
            cancellationClosed = true;
        }
    }

    public void Dispose()
    {
        lock (gate)
        {
            cancellationClosed = true;
            cancellation.Dispose();
        }
    }
}
