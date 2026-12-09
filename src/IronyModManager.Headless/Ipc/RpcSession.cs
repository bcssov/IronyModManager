using System;
using System.Collections.Concurrent;
using System.IO;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Channels;
using System.Threading.Tasks;

namespace IronyModManager.Headless.Ipc;

internal sealed class RpcSession(RpcFrames frames, RpcEngine engine)
{
    internal const int MaximumPendingRequests = 16;
    private static readonly UTF8Encoding StrictUtf8 = new(false, true);
    private readonly ConcurrentDictionary<string, PendingRequest> pending = new(StringComparer.Ordinal);
    // Intake enforces the limit across queued and running requests.
    private readonly Channel<PendingRequest> queue = Channel.CreateUnbounded<PendingRequest>(
        new UnboundedChannelOptions { SingleReader = true, SingleWriter = true });
    private readonly EngineLogger logger = new();
    private volatile bool disconnected;

    public async Task<int> RunAsync()
    {
        // A synchronous engine operation must not hold up the reader accepting cancellations.
        var worker = Task.Run(ProcessAsync);
        var intake = ReadAsync();
        if (await Task.WhenAny(intake, worker) == worker && worker.IsFaulted)
        {
            // An output pipe failure can occur while stdin is still open.
            await worker;
        }
        try
        {
            return await intake;
        }
        finally
        {
            await worker;
        }
    }

    private async Task<int> ReadAsync()
    {
        var draining = false;
        try
        {
            while (await frames.ReadAsync() is { } bytes)
            {
                if (await HandleAsync(bytes))
                {
                    draining = true;
                    break;
                }
            }
            return 0;
        }
        catch (RpcFrameException exception)
        {
            disconnected = true;
            logger.Error(exception, "IPC framing error: " + exception.Message);
            await frames.WriteAsync(new RpcFailure(null, new(exception.Oversized ? -32002 : -32001, exception.Message)), final: true);
            return 1;
        }
        finally
        {
            if (!draining)
            {
                disconnected = true;
                foreach (var request in pending.Values)
                {
                    request.Cancel();
                }
            }
            queue.Writer.TryComplete();
        }
    }

    private async Task<bool> HandleAsync(byte[] payload)
    {
        RpcRequest request;
        try
        {
            StrictUtf8.GetCharCount(payload);
            using var document = JsonDocument.Parse(payload);
            if (!RpcRequest.TryParse(document.RootElement, out request))
            {
                await frames.WriteAsync(new RpcFailure(null, new(-32600, "Invalid request.")));
                return false;
            }
        }
        catch (Exception exception) when (exception is JsonException or DecoderFallbackException)
        {
            await frames.WriteAsync(new RpcFailure(null, new(-32700, "Parse error.")));
            return false;
        }

        if (request.Id == null)
        {
            if (request.Method == "$/cancelRequest")
            {
                Cancel(request.Parameters);
            }
            return false;
        }

        var shutdown = request.Method == "session.shutdown";
        if (shutdown && !RpcEngine.HasNoParameters(request.Parameters))
        {
            await frames.WriteAsync(new RpcFailure(request.Id, new(-32602, "Invalid parameters.")));
            return false;
        }

        if (pending.ContainsKey(request.Key))
        {
            await frames.WriteAsync(new RpcFailure(null, new(-32600, "Request ID is already in use.")));
            return false;
        }
        if (pending.Count >= MaximumPendingRequests)
        {
            await frames.WriteAsync(new RpcFailure(request.Id, new(-32003, "Too many pending requests.")));
            return false;
        }

        var work = new PendingRequest(request);
        pending.TryAdd(request.Key, work);
        queue.Writer.TryWrite(work);
        return shutdown;
    }

    private void Cancel(JsonElement parameters)
    {
        if (parameters.ValueKind == JsonValueKind.Object && parameters.TryGetProperty("id", out var id) &&
            RpcRequest.TryId(id, out var key) && pending.TryGetValue(key, out var request) &&
            request.Request.Method is not ("session.initialize" or "session.shutdown"))
        {
            request.Cancel();
        }
    }

    private async Task ProcessAsync()
    {
        await foreach (var work in queue.Reader.ReadAllAsync())
        {
            object result = null;
            RpcError error = null;
            try
            {
                result = await engine.InvokeAsync(work.Request, work.Token);
            }
            catch (RpcMethodException exception)
            {
                error = exception.Error;
            }
            catch (OperationCanceledException) when (work.Token.IsCancellationRequested)
            {
                error = new(-32800, "Request cancelled.");
            }
            catch (Exception exception)
            {
                logger.Error(exception, "IPC engine operation failed: " + exception.GetType().Name);
                error = new(-32603, "Internal error.");
            }

            if (work.Complete())
                error = new(-32800, "Request cancelled.");

            // Release the ID before any response bytes become visible to a client reusing it.
            pending.TryRemove(work.Request.Key, out _);
            if (!disconnected)
            {
                var id = work.Request.Id!.Value;
                object response = error == null ? new RpcSuccess(id, result) : new RpcFailure(id, error);
                await frames.WriteAsync(response, id);
            }
        }
    }

    private sealed class PendingRequest(RpcRequest request)
    {
        private readonly CancellationTokenSource cancellation = new();
        private readonly object gate = new();
        private bool completed;

        public RpcRequest Request { get; } = request;

        public CancellationToken Token => cancellation.Token;

        public void Cancel()
        {
            lock (gate)
            {
                if (!completed)
                    cancellation.Cancel();
            }
        }

        public bool Complete()
        {
            lock (gate)
            {
                completed = true;
                var cancelled = cancellation.IsCancellationRequested;
                cancellation.Dispose();
                return cancelled;
            }
        }
    }
}
