using System;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using IronyModManager.Application;
using IronyModManager.Services.Common;
using IronyModManager.Shared;

namespace IronyModManager.Headless.Ipc;

internal sealed partial class RpcEngine
{
    private sealed record FileRequest(Guid Id, ReportScope Scope, string Operation, string Format,
        string Path, string Name, long Offset, Guid? Ticket);
    private sealed class TransferFile(Guid id, ReportScope scope, FileStream output)
    {
        public Guid Id => id;
        public ReportScope Scope => scope;
        public FileStream Output => output;
        public Guid Ticket { get; } = Guid.NewGuid();
        public long Access = Environment.TickCount64;
    }
    private TransferFile transferFile;
    private FileRequest lastImport;
    private FileOperation importResult;

    private void ClearFile()
    {
        transferFile?.Output?.Dispose();
        transferFile = null;
        operations?.Workspace.ForgetFile();
    }

    // The review shows the name that the user knows, not the one that v1, a launcher or Steam stores.
    private FileOperation Named(FileOperation result)
    {
        if (result.Review == null) return result;
        var games = operations.Workspace.GetGames();
        string Name(string id) => id == null ? null : games.FirstOrDefault(g => id.Equals(g.Type, StringComparison.OrdinalIgnoreCase) ||
            id.Equals(g.ParadoxGameId, StringComparison.OrdinalIgnoreCase) ||
            id == g.SteamAppId.ToString(System.Globalization.CultureInfo.InvariantCulture))?.Name is { Length: > 0 } name ? name : id;
        return result with { Review = result.Review with { SourceGame = Name(result.Review.SourceGame), Game = Name(result.Review.Game) } };
    }

    private async Task<object> FileCommand(FileRequest request, PendingRequest work)
    {
        if (request.Id == Guid.Empty || request.Scope == null || request.Path?.Length > 32768 || request.Name?.Length > 256)
            throw InvalidParameters();
        var transfer = transferFile;
        var current = transfer?.Id == request.Id && transfer.Scope == request.Scope &&
            Environment.TickCount64 - transfer.Access < 600000;
        var workspace = operations.Workspace;
        long timing = 0;
        void Phase(string phase)
        {
            OperationTiming.End("files-" + ReportPhase,timing);
            timing = OperationTiming.Start();
            ReportPhase = phase;
            SourceChanged();
        }
        if (request.Operation == "result")
            return lastImport?.Id == request.Id && request.Ticket == lastImport.Ticket && request.Scope == lastImport.Scope ?
                importResult : new FileOperation("unconfirmed");
        if (workspace.RecoveryRequired && request.Operation != "discard") return new FileOperation("recovery");
        if (request.Operation == "discard")
        {
            if (transfer?.Id == request.Id) ClearFile();
            return new FileOperation("discarded");
        }
        try
        {
            if (request.Operation == "read")
            {
                if (!current || transfer.Output == null || transfer.Output.Position != request.Offset ||
                    !workspace.CanPublishReport(request.Scope, discoveryRoot)) throw InvalidParameters();
                var stream = transfer.Output;
                var data = new byte[Math.Min(ReportChunk, stream.Length - stream.Position)];
                stream.ReadExactly(data);
                transfer.Access = Environment.TickCount64;
                if (stream.Position == stream.Length) ClearFile();
                return new { status = "part", request.Offset, data };
            }
            if (request.Operation == "apply")
            {
                if (!current || transfer.Output != null || transfer.Ticket != request.Ticket) return new FileOperation("stale");
                transferFile = null;
                lastImport = request;
                importResult = new("unconfirmed");
                Invalidate();
                Phase("import");
                return importResult = Named(await workspace.ApplyFile(request.Scope,discoveryRoot,profilePath,work.BeginCommit,Phase,work.Token));
            }
            if (request.Operation is not ("export" or "preview")) throw InvalidParameters();
            ClearFile();
            Phase(request.Operation);
            FileStream streamOut = null;
            if (request.Operation == "export")
                streamOut = new FileStream(Path.Combine(Path.GetTempPath(), Path.GetRandomFileName()),
                    FileMode.CreateNew, FileAccess.ReadWrite, FileShare.None, 131072, FileOptions.DeleteOnClose);
            transferFile = new(request.Id, request.Scope, streamOut);
            var result = workspace.ReviewFile(request.Scope,discoveryRoot,profilePath,request.Format,
                request.Path,request.Name,streamOut,work.Token,Phase,
                key => operations.MergeLabel(host.Preferences.GetLocale().Locale,key));
            if (result.Status is not ("preview" or "ready")) ClearFile();
            else
            {
                transferFile.Access = Environment.TickCount64;
                if (streamOut != null) streamOut.Position = 0;
            }
            return Named(result) with { Ticket = transferFile?.Ticket };
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            ClearFile();
            if (request == lastImport && ex is OperationCanceledException && work.Token.IsCancellationRequested)
                return importResult = new("cancelled");
            if (ex is OperationCanceledException or RpcMethodException) throw;
            if (ex is PatchMismatchException && request.Operation != "apply") return new FileOperation("mismatch");
            if (request.Operation == "apply") return new FileOperation("unconfirmed");
            var (reason, detail) = ex.Cause();
            if (ex is MergeSpaceException space) return new FileOperation("space", Detail: space.Disk, Needed: space.Needed, Free: space.Free);
            if (request.Operation == "preview" && request.Format is "merge" or "compress" or "purgeMerge" or "purgeMergeKeep")
                return new FileOperation(ex is InvalidDataException || ex is InvalidOperationException && ex.Message == "sources" ?
                    "sources" : "destination", Reason: reason, Detail: detail);
            if (request.Operation == "preview" && ex is InvalidDataException) reason ??= "format";
            // An export reads mods and patch files here. Only the desktop knows about the destination.
            if (request.Operation == "export" && reason != "diskFull") return new FileOperation("failed");
            return new FileOperation("failed", Reason: reason, Detail: detail);
        }
        finally { if (ReportPhase != null) { OperationTiming.End("files-" + ReportPhase,timing); ReportPhase = null; SourceChanged(); } }
    }
}
