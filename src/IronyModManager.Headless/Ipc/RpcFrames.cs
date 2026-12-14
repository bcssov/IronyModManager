using IronyModManager.Application;
using System;
using System.Globalization;
using System.IO;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;

namespace IronyModManager.Headless.Ipc;

internal sealed class RpcFrames(Stream input, Stream output)
{
    internal const int MaximumHeaderBytes = 1024;
    internal const int MaximumPayloadBytes = 1024 * 1024;
    private readonly BufferedStream bufferedInput = new(input, 4096);
    private readonly SemaphoreSlim writeLock = new(1, 1);
    private readonly JsonSerializerOptions json = new(JsonSerializerDefaults.Web);
    private bool closed;

    public async Task<byte[]> ReadAsync()
    {
        var header = new byte[MaximumHeaderBytes];
        var length = 0;
        while (length < header.Length)
        {
            if (await bufferedInput.ReadAsync(header.AsMemory(length, 1)) == 0)
            {
                return length == 0 ? null : throw new RpcFrameException(false, "Incomplete frame header.");
            }

            length++;
            if (length >= 4 && header.AsSpan(length - 4, 4).SequenceEqual("\r\n\r\n"u8))
            {
                var count = ParseHeader(header.AsSpan(0, length - 4));
                var payload = new byte[count];
                try
                {
                    await bufferedInput.ReadExactlyAsync(payload);
                }
                catch (EndOfStreamException)
                {
                    throw new RpcFrameException(false, "Incomplete frame payload.");
                }
                return payload;
            }
        }

        throw new RpcFrameException(false, "Frame header exceeds the header limit.");
    }

    private int ParseHeader(ReadOnlySpan<byte> header)
    {
        foreach (var character in header)
        {
            if (character < 0x20 || character > 0x7e)
                throw new RpcFrameException(false, "Expected one ASCII Content-Length header.");
        }

        var line = Encoding.ASCII.GetString(header);
        const string prefix = "Content-Length:";
        if (!line.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
        {
            throw new RpcFrameException(false, "Missing Content-Length header.");
        }

        var digits = line.AsSpan(prefix.Length).Trim(' ');
        if (digits.IsEmpty)
        {
            throw new RpcFrameException(false, "Invalid Content-Length.");
        }

        foreach (var digit in digits)
        {
            if (!char.IsAsciiDigit(digit))
                throw new RpcFrameException(false, "Invalid Content-Length.");
        }

        if (!int.TryParse(digits, NumberStyles.None, CultureInfo.InvariantCulture, out var length) ||
            length > MaximumPayloadBytes)
        {
            throw new RpcFrameException(true, "Frame payload exceeds the message limit.");
        }

        if (length == 0)
        {
            throw new RpcFrameException(false, "Content-Length must be positive.");
        }
        return length;
    }

    internal sealed record Encoded(byte[] Bytes);

    public async Task WriteAsync(object message, JsonElement? id = null, bool final = false)
    {
        var encoding = OperationTiming.Start();
        var data = message is RpcSuccess { Result: Encoded ready } ? ready.Bytes : JsonSerializer.SerializeToUtf8Bytes(message, json);
        if (data.Length > MaximumPayloadBytes)
        {
            data = JsonSerializer.SerializeToUtf8Bytes(
                new RpcFailure(id, new(-32002, "Response exceeds the message limit.")), json);
        }

        var header = Encoding.ASCII.GetBytes("Content-Length: " +
            data.Length.ToString(CultureInfo.InvariantCulture) + "\r\n\r\n");
        OperationTiming.End("frame", encoding, data.Length);
        var queued = OperationTiming.Start();
        await writeLock.WaitAsync();
        try
        {
            if (closed)
                return;
            closed = final;
            OperationTiming.End("writer", queued);
            var drain = OperationTiming.Start();
            await output.WriteAsync(header);
            await output.WriteAsync(data);
            await output.FlushAsync();
            OperationTiming.End("drain", drain);
        }
        finally
        {
            writeLock.Release();
        }
    }
}

internal sealed class RpcFrameException(bool oversized, string message) : IOException(message)
{
    public bool Oversized { get; } = oversized;
}
