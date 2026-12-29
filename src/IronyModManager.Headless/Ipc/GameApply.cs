using System;
using System.Threading.Tasks;
using IronyModManager.Application;
using IronyModManager.Services.Common;

namespace IronyModManager.Headless.Ipc;

internal sealed partial class RpcEngine
{
    private sealed record RunRequest(Guid Id, ReportScope Scope, string Operation, string Mode, Guid? Ticket, bool ShowMissing = false);
    private RunRequest armedRun;
    private RunRequest lastRun;
    private GameRun runOutcome;

    private async Task<GameRun> RunGame(RunRequest request, PendingRequest work)
    {
        if (request.Id == Guid.Empty || request.Scope == null || request.Mode is not ("apply" or "launch" or "resume"))
            throw InvalidParameters();
        var workspace = operations.Workspace;
        if (request.Operation == "result")
            return lastRun == (request with { Operation = "execute" }) ? runOutcome : new("unconfirmed");
        if (workspace.RecoveryRequired) return new("recovery");
        if (request.Operation == "resumeAvailable")
            return new(workspace.CanResume(request.Scope, discoveryRoot) ? "available" : "hidden");
        if (request.Operation == "arm")
        {
            armedRun = null;
            if (request.Ticket != null || lastRun?.Id == request.Id ||
                !workspace.CanPublishReport(request.Scope, discoveryRoot)) return new("stale");
            armedRun = request with { Operation = "execute", Ticket = Guid.NewGuid() };
            return new("armed", Ticket: armedRun.Ticket);
        }
        if (request.Operation == "discard")
        {
            if (armedRun?.Id == request.Id) armedRun = null;
            return new("cancelled");
        }
        if (request.Operation != "execute" || request.Ticket == null) throw InvalidParameters();
        if (request == lastRun) return runOutcome;
        if (request != armedRun) return new("stale");
        var confirmation = lastRun?.Id == request.Id && runOutcome?.Status is "warning" or "missing" ? request.Ticket : null;
        armedRun = null;
        lastRun = request;
        runOutcome = new("unconfirmed");
        var timing = OperationTiming.Start();
        var started = timing;
        var allocated = started == 0 ? 0 : GC.GetTotalAllocatedBytes();
        void Phase(string phase)
        {
            if (ReportPhase != null) OperationTiming.End("run-" + ReportPhase, timing);
            timing = OperationTiming.Start();
            ReportPhase = phase;
            SourceChanged();
        }
        try
        {
            runOutcome = await workspace.RunAsync(request.Scope, discoveryRoot, profilePath, request.Mode,
                confirmation, work.BeginCommit, Phase, work.Token, request.ShowMissing);
            if (runOutcome.Status is "warning" or "missing") armedRun = request with { Ticket = runOutcome.Ticket };
            if (runOutcome.Refresh) Invalidate();
            return runOutcome;
        }
        finally
        {
            Phase(null);
            if (started != 0) OperationTiming.End("run-total", started, GC.GetTotalAllocatedBytes() - allocated);
        }
    }
}
