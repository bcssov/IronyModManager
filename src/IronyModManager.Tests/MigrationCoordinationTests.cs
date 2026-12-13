using System;
using System.Buffers.Binary;
using System.IO;
using System.IO.Pipes;
using System.Linq;
using System.Reflection;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using AwesomeAssertions;
using IronyModManager.IO.Common;
using IronyModManager.Localization;
using IronyModManager.Views;
using Moq;
using Xunit;

namespace IronyModManager.Tests;

public class MigrationCoordinationTests : IDisposable
{
    private readonly string directory = Path.Combine(Path.GetTempPath(), "irm-" + Guid.NewGuid().ToString("N")[..8]);

    [Fact]
    public void Shared_admission_blocks_exclusive_until_the_last_lease_ends()
    {
        using (var first = Acquire(exclusive: false))
        {
            using (var second = Acquire(exclusive: false))
            {
                AssertContended(exclusive: true);
            }
            AssertContended(exclusive: true);
        }
        using (var exclusive = Acquire(exclusive: true))
        {
            AssertContended(exclusive: false);
        }
        using var shared = Acquire(exclusive: false);
        File.Exists(Path.Combine(directory, "guard.lock")).Should().BeTrue();
    }

    [Fact]
    public async Task Discovery_binds_to_a_live_session_and_status_does_not_confirm_writer_completion()
    {
        using var gate = Acquire(exclusive: false);
        string registration;
        using (var endpoint = RunEndpoint("profile-token"))
        {
            registration = Directory.GetFiles(directory, "*.instance").Single();
            var session = Path.GetFileNameWithoutExtension(registration);
            using (var client = await ConnectAsync(session))
            {
                await SendAsync(client, new { operation = "Handshake", protocol = 1, session });
                var hello = await ReadAsync(client);
                hello.GetProperty("session").GetString().Should().Be(session);
                hello.GetProperty("capabilities").EnumerateArray().Select(c => c.GetString())
                    .Should().Equal("status", "consentedCloseUnconfirmed");
                await SendAsync(client, new { operation = "GetStatus", protocol = 1, session });
                var status = await ReadAsync(client);
                status.GetProperty("profileIdentity").GetString().Should().Be("profile-token");
                status.GetProperty("writerCompletion").GetString().Should().Be("unconfirmed");
                status.GetProperty("acceptingWork").ValueKind.Should().Be(JsonValueKind.Null);
                status.GetProperty("shutdownInProgress").GetBoolean().Should().BeFalse();
            }

            using var invalid = await ConnectAsync(session);
            await SendAsync(invalid, new { operation = "Handshake", protocol = 1, session = Guid.NewGuid().ToString("N") });
            (await ReadAsync(invalid)).GetProperty("error").GetString().Should().Be("sessionMismatch");
        }
        File.Exists(registration).Should().BeFalse();
        AssertContended(exclusive: true);
    }

    [Fact]
    public async Task Oversized_malformed_and_mismatched_requests_leave_the_endpoint_usable()
    {
        using var gate = Acquire(exclusive: false);
        using var endpoint = RunEndpoint("profile-token");
        var session = Path.GetFileNameWithoutExtension(Directory.GetFiles(directory, "*.instance").Single());
        using (var client = await ConnectAsync(session))
        {
            var prefix = new byte[4];
            BinaryPrimitives.WriteInt32BigEndian(prefix, 4097);
            await client.WriteAsync(prefix);
        }
        using (var client = await ConnectAsync(session))
        {
            await SendBytesAsync(client, Encoding.UTF8.GetBytes("""{"operation":"Handshake","protocol":1,"protocol":2}"""));
        }
        using (var client = await ConnectAsync(session))
        {
            await SendAsync(client, new { operation = "Handshake", protocol = 2, session });
            (await ReadAsync(client)).GetProperty("error").GetString().Should().Be("unsupportedVersion");
        }
        using (var client = await ConnectAsync(session))
        {
            await SendAsync(client, new { operation = "Handshake", protocol = 1, session });
            _ = await ReadAsync(client);
            await SendAsync(client, new { operation = "RequestGracefulClose", protocol = 1, session, profile = "wrong" });
            (await ReadAsync(client)).GetProperty("error").GetString().Should().Be("profileMismatch");
        }
    }

    [Fact]
    public async Task Silent_client_is_disconnected_at_the_io_deadline()
    {
        using var gate = Acquire(exclusive: false);
        using var endpoint = RunEndpoint("profile-token");
        var session = Path.GetFileNameWithoutExtension(Directory.GetFiles(directory, "*.instance").Single());
        using (var silent = await ConnectAsync(session))
        {
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(15));
            (await silent.ReadAsync(new byte[1], timeout.Token)).Should().Be(0);
        }
        using var client = await ConnectAsync(session);
        await SendAsync(client, new { operation = "Handshake", protocol = 1, session });
        (await ReadAsync(client)).GetProperty("session").GetString().Should().Be(session);
    }

    private IDisposable RunEndpoint(string profile)
    {
        var desktop = typeof(MainWindow).Assembly;
        var closeType = desktop.GetType("IronyModManager.Implementation.Migration.MigrationCloseCoordinator", throwOnError: true);
        Action<Exception> onFailure = ex => throw new InvalidOperationException("The endpoint stopped unexpectedly.", ex);
        var close = Activator.CreateInstance(closeType!, Mock.Of<ILocalizationManager>(), onFailure);
        var endpoint = desktop.GetType("IronyModManager.Implementation.Migration.MigrationCoordinationEndpoint", throwOnError: true);
        return (IDisposable)Activator.CreateInstance(endpoint!, directory, profile, close, onFailure)!;
    }

    private IDisposable Acquire(bool exclusive)
    {
        var method = typeof(MigrationUserGate).GetMethod("Acquire", BindingFlags.Static | BindingFlags.NonPublic);
        return (IDisposable)method!.Invoke(null, [directory, exclusive])!;
    }

    private void AssertContended(bool exclusive)
    {
        var failure = Assert.Throws<TargetInvocationException>(() => Acquire(exclusive));
        MigrationUserGate.IsContended(Assert.IsType<IOException>(failure.InnerException)).Should().BeTrue();
    }

    private async Task<NamedPipeClientStream> ConnectAsync(string session)
    {
        var pipe = OperatingSystem.IsWindows() ? $"irony-v1-migration-{session}" : Path.Combine(directory, session);
        var client = new NamedPipeClientStream(".", pipe, PipeDirection.InOut, PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
        try
        {
            await client.ConnectAsync(5000);
            return client;
        }
        catch
        {
            client.Dispose();
            throw;
        }
    }

    private static Task SendAsync(Stream stream, object message) => SendBytesAsync(stream, JsonSerializer.SerializeToUtf8Bytes(message));

    private static async Task SendBytesAsync(Stream stream, byte[] body)
    {
        var prefix = new byte[4];
        BinaryPrimitives.WriteInt32BigEndian(prefix, body.Length);
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        await stream.WriteAsync(prefix, deadline.Token);
        await stream.WriteAsync(body, deadline.Token);
    }

    private static async Task<JsonElement> ReadAsync(Stream stream)
    {
        var prefix = new byte[4];
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        await stream.ReadExactlyAsync(prefix, deadline.Token);
        var size = BinaryPrimitives.ReadInt32BigEndian(prefix);
        size.Should().BeInRange(1, 4096);
        var body = new byte[size];
        await stream.ReadExactlyAsync(body, deadline.Token);
        using var message = JsonDocument.Parse(body);
        return message.RootElement.Clone();
    }

    public void Dispose()
    {
        if (Directory.Exists(directory))
        {
            Directory.Delete(directory, recursive: true);
        }
    }
}
