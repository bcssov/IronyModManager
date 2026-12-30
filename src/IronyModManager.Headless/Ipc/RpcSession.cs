using IronyModManager.Application;
using System;
using System.Collections.Concurrent;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json;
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

    // Intake waits for the FIFO barrier. A failed drain keeps the same session
    // available for a retry without accepting work behind a successful shutdown.
    private TaskCompletionSource<bool> shutdownDecision;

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

        if (request.Method is ("game.dlc.v1" or "game.run.v1" or "collections.files.v1" or "reports.v1" or "collections.edit" or "collections.select" or "mods.targets.v1" or "mods.review.v1" or "mods.alias.v1" or "mods.attributes.v1" or "mods.attributes.review.v1" or "mods.reload.review.v1" or "mods.reload.plan.v1" or "mods.reload.v1" or "mods.refresh.v1" or "mods.register.v1") && engine.GateClosed &&
                !(request.Method == "game.run.v1" && request.Parameters.ValueKind == JsonValueKind.Object &&
                  request.Parameters.TryGetProperty("operation", out var op) && op.ValueKind == JsonValueKind.String &&
                  op.GetString() == "result"))
        {
            await frames.WriteAsync(new RpcFailure(request.Id, new(-32018, "Reconciliation pending.")));
            return false;
        }
        var work = new PendingRequest(request) { Admitted = OperationTiming.Start() };
        pending.TryAdd(request.Key, work);
        if (shutdown) shutdownDecision = new(TaskCreationOptions.RunContinuationsAsynchronously);
        queue.Writer.TryWrite(work);
        return shutdown && await shutdownDecision.Task;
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
        // Two panels can prepare independently. Each continuation is one pull credit.
        var jobs = new System.Collections.Generic.List<Task>(2);
        var notices = Channel.CreateBounded<long>(new BoundedChannelOptions(1)
        {
            SingleReader = true, SingleWriter = false, FullMode = BoundedChannelFullMode.DropOldest
        });
        async Task NotifyAsync()
        {
            await foreach (var watermark in notices.Reader.ReadAllAsync())
                if (!disconnected)
                    await frames.WriteAsync(new { jsonrpc = "2.0", method = "workspace.changed.v1",
                        @params = new { watermark, inventory = engine.Inventory, reload = engine.ReloadPhase, report = engine.ReportPhase } });
        }
        void Changed() => notices.Writer.TryWrite(engine.Watermark);
        engine.SourceNotice += Changed;
        var notice = NotifyAsync();
        long sent = 0;
        try
        {
            await foreach (var work in queue.Reader.ReadAllAsync())
            {
                for (int i = jobs.Count - 1; i >= 0; i--)
                {
                    if (!jobs[i].IsCompleted) continue;
                    await jobs[i];
                    jobs.RemoveAt(i);
                }
                if (work.Request.Method == "session.shutdown")
                {
                    await Task.WhenAll(jobs);
                    if (notice.IsFaulted) await notice;
                }
                await ExecuteAsync(work, jobs);
                if (engine.Subscribed && !disconnected && sent != engine.Watermark &&
                    work.Request.Method != "session.shutdown")
                {
                    sent = engine.Watermark;
                    notices.Writer.TryWrite(sent);
                }
            }
        }
        finally
        {
            engine.SourceNotice -= Changed;
            notices.Writer.TryComplete();
            await Task.WhenAll(jobs.Append(notice));
        }
    }

    private async Task ExecuteAsync(PendingRequest work, System.Collections.Generic.List<Task> jobs,
        RpcEngine.Publication publication = null)
    {
        object result = null;
        RpcError error = null;
        try
        {
            // EOF can race the intake loop cancelling the other pending entries.
            if (disconnected)
                work.Cancel();
            if (publication == null) OperationTiming.End("queue", work.Admitted);
            var started = OperationTiming.Start();
            if (publication != null) result = publication.Prepare();
            else
            {
                result = await engine.InvokeAsync(work);
                if (result is RpcEngine.Publication prepare)
                {
                    // A refusal would leave the panel without its rows until the next read.
                    while (jobs.Count >= 2)
                    {
                        var free = await Task.WhenAny(jobs);
                        jobs.Remove(free);
                        await free;
                    }
                    OperationTiming.End("capture", started);
                    jobs.Add(Task.Run(() => ExecuteAsync(work, null, prepare)));
                    return;
                }
            }
            OperationTiming.End("invoke", started);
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

        // Only a cooperative checkpoint can cancel work. Never relabel a returned outcome.
        work.Dispose();

        // Release the ID before any response bytes become visible to a client reusing it.
        pending.TryRemove(work.Request.Key, out _);
        if (work.Request.Method == "session.shutdown") shutdownDecision.TrySetResult(error == null);
        if (!disconnected)
        {
            var id = work.Request.Id!.Value;
            object response = error == null ? new RpcSuccess(id, result) : new RpcFailure(id, error);
            await frames.WriteAsync(response, id);
        }
    }
}
