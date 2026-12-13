using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.IO.Pipes;
using System.Linq;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using IronyModManager.IO.Common;

namespace IronyModManager.Headless.Migration;

// Advisory only. A successful response never substitutes for the exclusive user gate.
internal sealed class MigrationCoordination
{
    private const int Limit = 4096;
    private readonly Dictionary<string, string> requests = new();
    private HashSet<string> reviewed = [];

    public async Task<string> InspectAsync(bool close, CancellationToken token)
    {
        var path = MigrationUserGate.CoordinationPath();
        MigrationUserGate.VerifyDirectory(path);
        var sessions = Directory.EnumerateFiles(path, "*.instance").Take(65).ToList();
        if (sessions.Count > 64) return "unavailable";
        using var budget = CancellationTokenSource.CreateLinkedTokenSource(token);
        budget.CancelAfter(TimeSpan.FromSeconds(7));
        var active = new HashSet<string>();
        var status = "busy";
        foreach (var registration in sessions)
        {
            var id = Path.GetFileNameWithoutExtension(registration);
            if (!Guid.TryParseExact(id, "N", out var guid) || guid == Guid.Empty || guid.ToString("N") != id) continue;
            try
            {
                if (File.GetAttributes(registration).HasFlag(FileAttributes.ReparsePoint)) continue;
                using (var input = File.OpenRead(registration))
                {
                    if (input.Length is <= 0 or > Limit) continue;
                    var bytes = new byte[(int)input.Length];
                    input.ReadExactly(bytes);
                    Check(Parse(bytes), id);
                }
                requests.TryGetValue(id, out var previous);
                var ask = close && reviewed.Contains(id) && previous == null;
                var request = ask ? Guid.NewGuid().ToString("N") : null;
                if (ask) requests[id] = request;
                var outcome = await QueryAsync(path, id, request, previous, budget.Token).ConfigureAwait(false);
                active.Add(id);
                if (outcome is "busy" or "declined" or "cancelled" or "persistenceFailure" or "unavailable")
                {
                    status = outcome;
                    requests.Remove(id);
                }
                else if (status == "busy") status = outcome;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException or
                InvalidOperationException or TimeoutException or OperationCanceledException or KeyNotFoundException or InvalidDataException)
            {
                token.ThrowIfCancellationRequested();
                status = "unavailable";
                if (budget.IsCancellationRequested) break;
            }
        }
        reviewed = active;
        foreach (var id in requests.Keys.Where(k => !active.Contains(k)).ToArray()) requests.Remove(id);
        return status;
    }

    private static async Task<string> QueryAsync(string directory, string session, string requestId, string previous, CancellationToken token)
    {
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(token);
        deadline.CancelAfter(TimeSpan.FromSeconds(5));
        var name = OperatingSystem.IsWindows() ? "irony-v1-migration-" + session : Path.Combine(directory, session);
        using var pipe = new NamedPipeClientStream(".", name, PipeDirection.InOut, PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly,
            System.Security.Principal.TokenImpersonationLevel.Identification);
        await pipe.ConnectAsync(500, deadline.Token).ConfigureAwait(false);
        var hello = await Call(new { operation = "Handshake", protocol = 1, session });
        var caps = hello.GetProperty("capabilities").EnumerateArray().Select(c => c.GetString()).ToArray();
        if (!caps.Contains("status") || !caps.Contains("consentedCloseUnconfirmed")) throw new InvalidDataException();
        var reply = requestId == null
            ? await Call(new { operation = "GetStatus", protocol = 1, session })
            : await Call(new { operation = "RequestGracefulClose", protocol = 1, session, requestId });
        if (reply.GetProperty("writerCompletion").GetString() != "unconfirmed") throw new InvalidDataException();
        if (requestId == null)
        {
            var state = reply.GetProperty("state").GetString();
            if (state is not ("available" or "closing") || reply.GetProperty("shutdownInProgress").GetBoolean() != (state == "closing"))
                throw new InvalidDataException();
            if (previous == null) return state == "closing" ? "closingUnconfirmed" : "active";
            reply = reply.GetProperty("closeRequest");
        }
        if (reply.GetProperty("requestId").GetString() != (requestId ?? previous)) throw new InvalidDataException();
        var result = reply.GetProperty("outcome").GetString();
        return result is "awaitingConsent" or "declined" or "busy" or "cancelled" or "persistenceFailure" or "closingUnconfirmed"
            ? result : "unavailable";

        async Task<JsonElement> Call(object message)
        {
            var body = JsonSerializer.SerializeToUtf8Bytes(message);
            var prefix = new byte[4];
            BinaryPrimitives.WriteInt32BigEndian(prefix, body.Length);
            await pipe.WriteAsync(prefix, deadline.Token);
            await pipe.WriteAsync(body, deadline.Token);
            await pipe.ReadExactlyAsync(prefix, deadline.Token);
            var length = BinaryPrimitives.ReadInt32BigEndian(prefix);
            if (length is <= 0 or > Limit) throw new InvalidDataException();
            var response = new byte[length];
            await pipe.ReadExactlyAsync(response, deadline.Token);
            var value = Parse(response);
            Check(value, session);
            return value;
        }
    }

    private static JsonElement Parse(byte[] bytes)
    {
        using var document = JsonDocument.Parse(bytes, new JsonDocumentOptions { MaxDepth = 4, AllowDuplicateProperties = false });
        return document.RootElement.Clone();
    }

    private static void Check(JsonElement value, string session)
    {
        if (value.GetProperty("protocol").GetInt32() != 1 || value.GetProperty("session").GetString() != session)
            throw new InvalidDataException();
    }
}
