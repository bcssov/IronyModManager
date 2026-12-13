using System;
using System.Buffers.Binary;
using System.IO;
using System.IO.Pipes;
using System.Runtime.Versioning;
using System.Security.AccessControl;
using System.Security.Principal;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Threading;
using System.Threading.Tasks;

namespace IronyModManager.Implementation.Migration;

internal sealed class MigrationCoordinationEndpoint : IDisposable
{
    private const int ProtocolVersion = 1;
    private const int MaximumPayload = 4096;
    private readonly string session = Guid.NewGuid().ToString("N");
    private readonly JsonSerializerOptions serialization = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        AllowDuplicateProperties = false,
        UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow,
        MaxDepth = 4
    };
    private readonly string registration;
    private readonly NamedPipeServerStream server;
    private readonly CancellationTokenSource stop = new();
    private readonly Task receive;
    private readonly string profileIdentity;
    private readonly Action<Exception> onFailure;
    private readonly MigrationCloseCoordinator close;

    public MigrationCoordinationEndpoint(string directory, string profileIdentity, MigrationCloseCoordinator close, Action<Exception> onFailure)
    {
        this.profileIdentity = profileIdentity;
        this.onFailure = onFailure;
        this.close = close;
        registration = Path.Combine(directory, session + ".instance");
        var name = OperatingSystem.IsWindows() ? $"irony-v1-migration-{session}" : Path.Combine(directory, session);
        server = OperatingSystem.IsWindows() ? CreateWindowsServer(name) : new NamedPipeServerStream(name, PipeDirection.InOut,
            1, PipeTransmissionMode.Byte, PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
        var temporary = registration + ".new";
        var ownTemporary = false;
        try
        {
            using (var stream = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                ownTemporary = true;
                JsonSerializer.Serialize(stream, new { Protocol = ProtocolVersion, Session = session }, serialization);
            }
            File.Move(temporary, registration);
        }
        catch
        {
            server.Dispose();
            stop.Dispose();
            if (ownTemporary)
            {
                TryDelete(temporary);
            }
            throw;
        }

        receive = ReceiveAsync();
    }

    [SupportedOSPlatform("windows")]
    private NamedPipeServerStream CreateWindowsServer(string name)
    {
        using var identity = WindowsIdentity.GetCurrent();
        var user = identity.User ?? throw new IOException("The migration endpoint user is unavailable.");
        var security = new PipeSecurity();
        security.SetOwner(user);
        security.SetAccessRuleProtection(isProtected: true, preserveInheritance: false);
        security.AddAccessRule(new PipeAccessRule(new SecurityIdentifier(WellKnownSidType.NetworkSid, null),
            PipeAccessRights.FullControl, AccessControlType.Deny));
        security.AddAccessRule(new PipeAccessRule(user, PipeAccessRights.FullControl, AccessControlType.Allow));
        return NamedPipeServerStreamAcl.Create(name, PipeDirection.InOut, 1, PipeTransmissionMode.Byte,
            PipeOptions.Asynchronous | PipeOptions.FirstPipeInstance, 0, 0, security);
    }

    private async Task ReceiveAsync()
    {
        try
        {
            while (!stop.IsCancellationRequested)
            {
                try
                {
                    await server.WaitForConnectionAsync(stop.Token).ConfigureAwait(false);
                }
                catch (UnauthorizedAccessException)
                {
                    // The Unix same-user peer check has already disconnected this client.
                    continue;
                }

                try
                {
                    using var deadline = CancellationTokenSource.CreateLinkedTokenSource(stop.Token);
                    deadline.CancelAfter(TimeSpan.FromSeconds(5));
                    await HandleSessionAsync(server, deadline.Token).ConfigureAwait(false);
                }
                catch (Exception ex) when (ex is IOException or InvalidDataException or JsonException or OperationCanceledException)
                {
                    // A client may time out, disconnect, or send invalid input.
                }
                finally
                {
                    server.Disconnect();
                }
            }
        }
        catch (OperationCanceledException) when (stop.IsCancellationRequested)
        {
        }
        catch (Exception ex)
        {
            onFailure(ex);
        }
        finally
        {
            server.Dispose();
            TryDelete(registration);
        }
    }

    private async Task HandleSessionAsync(Stream stream, CancellationToken token)
    {
        var hello = await ReadAsync(stream, token).ConfigureAwait(false);
        var error = Validate(hello) ?? (hello.Operation == "Handshake" && hello.Profile == null && hello.RequestId == null ? null : "handshakeRequired");
        if (error != null)
        {
            await WriteAsync(stream, new { Error = error }, token).ConfigureAwait(false);
            return;
        }
        await WriteAsync(stream, new
        {
            Protocol = ProtocolVersion,
            Session = session,
            Capabilities = new[] { "status", "consentedCloseUnconfirmed" }
        }, token).ConfigureAwait(false);

        var request = await ReadAsync(stream, token).ConfigureAwait(false);
        error = Validate(request);
        if (error == null && request.Profile != null && !string.Equals(request.Profile, profileIdentity, StringComparison.Ordinal))
        {
            error = "profileMismatch";
        }

        object response = error != null ? new { Error = error } : request.Operation switch
        {
            "GetStatus" when request.RequestId == null => GetStatus(),
            "RequestGracefulClose" when Guid.TryParseExact(request.RequestId, "N", out var id) && id != Guid.Empty
                && request.RequestId == id.ToString("N") => new
                {
                    Protocol = ProtocolVersion, Session = session, request.RequestId,
                    Outcome = close.Request(request.RequestId, stop.Token), WriterCompletion = "unconfirmed"
                },
            "GetStatus" or "RequestGracefulClose" => new { Error = "invalidRequest" },
            _ => new { Error = "unsupportedOperation" }
        };
        await WriteAsync(stream, response, token).ConfigureAwait(false);
    }

    private object GetStatus()
    {
        var current = close.Current;
        var closing = current?.Outcome == "closingUnconfirmed";
        return new
        {
            Protocol = ProtocolVersion, Session = session, ProfileIdentity = profileIdentity,
            State = closing ? "closing" : "available", AcceptingWork = (bool?)null,
            ShutdownInProgress = closing, WriterCompletion = "unconfirmed", CloseRequest = current
        };
    }

    private string Validate(Request request)
    {
        if (request?.Operation == null || request.Session == null || request.Protocol == 0)
        {
            return "invalidRequest";
        }
        if (request.Protocol != ProtocolVersion)
        {
            return "unsupportedVersion";
        }
        return string.Equals(request.Session, session, StringComparison.Ordinal) ? null : "sessionMismatch";
    }

    private async Task<Request> ReadAsync(Stream stream, CancellationToken token)
    {
        var prefix = new byte[sizeof(int)];
        await stream.ReadExactlyAsync(prefix, token).ConfigureAwait(false);
        var size = BinaryPrimitives.ReadInt32BigEndian(prefix);
        if (size <= 0 || size > MaximumPayload)
        {
            throw new InvalidDataException("Invalid migration message length.");
        }
        var body = new byte[size];
        await stream.ReadExactlyAsync(body, token).ConfigureAwait(false);
        return JsonSerializer.Deserialize<Request>(body, serialization);
    }

    private async Task WriteAsync(Stream stream, object message, CancellationToken token)
    {
        var body = JsonSerializer.SerializeToUtf8Bytes(message, serialization);
        if (body.Length > MaximumPayload)
        {
            throw new InvalidDataException("Migration response too large.");
        }
        var prefix = new byte[sizeof(int)];
        BinaryPrimitives.WriteInt32BigEndian(prefix, body.Length);
        await stream.WriteAsync(prefix, token).ConfigureAwait(false);
        await stream.WriteAsync(body, token).ConfigureAwait(false);
    }

    private void TryDelete(string path)
    {
        try
        {
            File.Delete(path);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            onFailure(ex);
        }
    }

    public void Dispose()
    {
        try
        {
            stop.Cancel();
            receive.GetAwaiter().GetResult();
        }
        finally
        {
            stop.Dispose();
        }
    }

    private sealed record Request(string Operation, int Protocol, string Session, string Profile, string RequestId);
}
