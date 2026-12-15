using System;
using System.IO;
using System.Threading;
using IronyModManager.Application;
using IronyModManager.Services.Common;

namespace IronyModManager.Headless.Ipc;

internal sealed partial class RpcEngine
{
    internal volatile string ReportPhase;
    private const int ReportChunk = 384 * 1024;
    private sealed record ReportRequest(Guid Id, ReportScope Scope, string Operation, int Offset, int Size, byte[] Data);
    private sealed class ReportTransfer(Guid id, ReportScope scope, byte[] bytes)
    {
        public Guid Id => id;
        public ReportScope Scope => scope;
        public byte[] Bytes => bytes;
        public int Offset;
        public long Started { get; } = Environment.TickCount64;
        public ReportResult Result;
    }
    private ReportTransfer reportTransfer;

    private object Report(ReportRequest request, CancellationToken token)
    {
        if (request.Id == Guid.Empty || request.Scope == null) throw InvalidParameters();
        var transfer = reportTransfer;
        var current = transfer?.Id == request.Id && transfer.Scope == request.Scope &&
            Environment.TickCount64 - transfer.Started < 120000;
        if (request.Operation == "discard")
        {
            if (transfer?.Id == request.Id) reportTransfer = null;
            return new { status = "discarded" };
        }
        try
        {
            if (request.Operation == "upload")
            {
                if (request.Size is <= 0 or > 33554432 || request.Data == null ||
                    request.Offset < 0 || request.Offset >= request.Size ||
                    request.Data.Length != Math.Min(ReportChunk, request.Size - request.Offset)) throw InvalidParameters();
                if (request.Offset == 0)
                    transfer = reportTransfer = new(request.Id, request.Scope, new byte[request.Size]);
                else if (!current) throw InvalidParameters();
                if (transfer.Result != null || transfer.Offset != request.Offset || transfer.Bytes.Length != request.Size)
                    throw InvalidParameters();
                request.Data.CopyTo(transfer.Bytes, transfer.Offset);
                transfer.Offset += request.Data.Length;
                return new { status = "uploaded", offset = transfer.Offset };
            }
            if (request.Operation is "collection" or "game" or "verify")
            {
                var verify = request.Operation == "verify";
                if (request.Offset != 0 || request.Data != null ||
                    verify && (!current || transfer.Result != null || transfer.Offset != transfer.Bytes.Length)) throw InvalidParameters();
                reportTransfer = null;
                var result = operations.Workspace.MakeReport(request.Scope, discoveryRoot, request.Operation,
                    verify ? transfer.Bytes : null, phase => { ReportPhase = phase; SourceChanged(); }, token);
                if (result.Content.Length > 33554432) throw InvalidParameters();
                transfer = new(request.Id, request.Scope, result.Content) { Result = result };
                if (result.Content.Length > 0) reportTransfer = transfer;
                return new { result.Status, result.Stats, size = result.Content.Length, result.ProtectedRoots };
            }
            if (request.Operation != "read" || !current || transfer.Result == null || request.Offset != transfer.Offset ||
                !operations.Workspace.CanPublishReport(request.Scope, discoveryRoot)) throw InvalidParameters();
            var data = transfer.Bytes.AsSpan(transfer.Offset, Math.Min(ReportChunk, transfer.Bytes.Length - transfer.Offset)).ToArray();
            transfer.Offset += data.Length;
            if (transfer.Offset == transfer.Bytes.Length) reportTransfer = null;
            return new { status = "part", offset = request.Offset, data };
        }
        catch (Exception ex) when (ex is not (OperationCanceledException or RpcMethodException or OutOfMemoryException))
        {
            reportTransfer = null;
            return new { status = "failed" };
        }
        finally
        {
            if (ReportPhase != null) { ReportPhase = null; SourceChanged(); }
        }
    }
}
