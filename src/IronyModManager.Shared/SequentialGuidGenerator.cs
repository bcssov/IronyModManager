using System;
using System.Buffers.Binary;
using System.Security.Cryptography;
using System.Threading;

namespace IronyModManager.Shared;

/// <summary>
/// Process-local UUIDv8 sequence for persisted identities. The high 48 bits are logical Unix milliseconds.
/// A fresh 74-bit random counter seed separates generators and restarts. IDs are not credentials.
/// </summary>
public sealed class SequentialGuidGenerator(TimeProvider clock)
{
    public static SequentialGuidGenerator Shared { get; } = new(TimeProvider.System);

    private const ulong TailMask = (1UL << 62) - 1;
    private readonly Lock sync = new();
    private long milliseconds = -1;
    private ushort high;
    private ulong low;

    public Guid Next()
    {
        Span<byte> bytes = stackalloc byte[16];
        lock (sync)
        {
            var now = clock.GetUtcNow().ToUnixTimeMilliseconds();
            if (now > milliseconds || milliseconds < 0 || (high == 0xfff && low == TailMask))
            {
                milliseconds = Math.Max(now, milliseconds + 1);
                RandomNumberGenerator.Fill(bytes[6..]);
                high = (ushort)(BinaryPrimitives.ReadUInt16BigEndian(bytes[6..]) & 0xfff);
                low = BinaryPrimitives.ReadUInt64BigEndian(bytes[8..]) & TailMask;
            }
            else if (low == TailMask)
            {
                high++;
                low = 0;
            }
            else low++;

            BinaryPrimitives.WriteUInt64BigEndian(bytes, ((ulong)milliseconds << 16) | 0x8000UL | high);
            BinaryPrimitives.WriteUInt64BigEndian(bytes[8..], (2UL << 62) | low);
            return new Guid(bytes, bigEndian: true);
        }
    }
}
