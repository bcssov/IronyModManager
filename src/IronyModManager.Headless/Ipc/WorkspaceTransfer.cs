using System;
using System.Collections.Generic;
using System.IO;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Threading;
using IronyModManager.Application;

namespace IronyModManager.Headless.Ipc;

internal sealed partial class RpcEngine
{
    internal sealed record Publication(Func<object> Prepare);
    private sealed record SnapshotRequest<T>([property: JsonRequired] T Query, [property: JsonRequired] Guid? Base);
    private sealed record Continuation(string Panel, Guid Generation, int Offset);
    private sealed record Credit(string Panel, Guid Generation, [property: JsonRequired] int Offset, [property: JsonRequired] int Sequence);
    private readonly Transfer<MemberRow> memberStream = new("members", row => row with { Position = 0 });
    private readonly Transfer<InstalledRow> installedStream = new("installed", row => row);
    private long watermark;
    internal bool Subscribed { get; private set; }
    internal long Watermark => Interlocked.Read(ref watermark);

    private void Invalidate()
    {
        if (transferFile != null) ClearFile();
        memberStream.Reset();
        installedStream.Reset();
        Interlocked.Increment(ref watermark);
    }

    private sealed class LimitedStream : MemoryStream
    {
        public override void Write(ReadOnlySpan<byte> buffer)
        {
            if (Position + buffer.Length > Limit) throw TooLarge();
            base.Write(buffer);
        }

        public override void Write(byte[] buffer, int offset, int count)
        {
            if (Position + count > Limit) throw TooLarge();
            base.Write(buffer, offset, count);
        }
    }

    private const int Limit = 64 * 1024 * 1024;
    private static RpcMethodException TooLarge() => new(new(-32002, "Snapshot too large."));
    private static RpcMethodException Expired() => new(new(-32018, "Expired snapshot."));

    // One speculative dictionary per panel. Only a subsequent validated Base can
    // authorize references. No delta points to another delta or retains its bytes.
    private sealed class Transfer<T>(string panel, Func<T, T> metadata) : IDisposable where T : class
    {
        private const int Chunk = 512 * 1024;
        private readonly JsonSerializerOptions options = new(JsonSerializerDefaults.Web);
        private readonly object gate = new();
        private Timer expiry;
        private Guid current;
        private Guid offered;
        private Dictionary<T, int> previous = [];
        private Packet packet;

        public void Reset()
        {
            lock (gate)
            {
                current = default;
                packet = null;
                expiry?.Dispose();
                expiry = null;
            }
        }

        public void Dispose() => Reset();

        private sealed class Packet(Guid id, Guid? basis, byte[] bytes, int length, int headerEnd, int[] ends, bool direct)
        {
            public readonly Guid Id = id;
            public readonly Guid? Basis = basis;
            public readonly byte[] Bytes = bytes;
            public readonly int Length = length;
            public readonly int HeaderEnd = headerEnd;
            public readonly int[] Ends = ends;
            public readonly bool Direct = direct;
            public int Offset;
            public int Sequence;
            public bool Binary;
        }

        public object Start(Guid? basis, object header, T[] rows, CancellationToken token, JsonElement? requestId)
        {
            if (rows.Length > 100_000) throw TooLarge();
            Reset();
            var id = Guid.NewGuid();
            var direct = requestId.HasValue;
            Dictionary<T, int> lookup;
            lock (gate)
            {
                current = id;
                lookup = basis == offered && offered != Guid.Empty ? previous : null;
                if (lookup == null) basis = null;
            }

            object Prepare()
            {
                var timer = OperationTiming.Start();
                var allocation = timer == 0 ? 0 : GC.GetAllocatedBytesForCurrentThread();
                var index = new Dictionary<T, int>(rows.Length);
                var delta = new object[rows.Length];
                for (var i = 0; i < rows.Length; i++)
                {
                    if ((i & 127) == 0) Check();
                    var key = metadata(rows[i]);
                    index.TryAdd(key, i);
                    if (lookup != null && lookup.TryGetValue(key, out var from))
                        delta[i] = rows[i] is MemberRow row ? new[] { from, row.Position } : from;
                    else delta[i] = rows[i];
                }
                OperationTiming.End("delta", timer);
                timer = OperationTiming.Start();
                using var buffer = new LimitedStream();
                using var json = new Utf8JsonWriter(buffer);
                json.WriteStartObject();
                json.WritePropertyName("header");
                JsonSerializer.Serialize(json, header, options);
                var headerEnd = checked((int)(json.BytesCommitted + json.BytesPending));
                json.WritePropertyName("basis");
                JsonSerializer.Serialize(json, basis, options);
                json.WriteStartArray("delta");
                var ends = new int[rows.Length + 1];
                for (var i = 0; i <= rows.Length; i++)
                {
                    if ((i & 127) == 0) Check();
                    ends[i] = checked((int)(json.BytesCommitted + json.BytesPending));
                    if (i < rows.Length) JsonSerializer.Serialize(json, delta[i], options);
                }
                json.WriteEndArray();
                json.WriteEndObject();
                json.Flush();
                OperationTiming.End("serialize", timer, buffer.Length);
                OperationTiming.End("allocation", timer, GC.GetAllocatedBytesForCurrentThread() - allocation);
                lock (gate)
                {
                    Check();
                    packet = new(id, basis, buffer.GetBuffer(), (int)buffer.Length, headerEnd, ends, direct);
                    // Reserve space for any legal continuation request ID.
                    for (int i = 1; i < ends.Length; i++)
                        if (ends[i] - ends[i - 1] > RpcFrames.MaximumPayloadBytes - 4096) packet.Binary = true;
                    previous = index;
                    offered = default;
                    expiry = new Timer(_ =>
                    {
                        lock (gate) if (current == id) Reset();
                    }, null, 30000, Timeout.Infinite);
                    return Next(id, 0, 0, requestId);
                }
            }

            void Check()
            {
                token.ThrowIfCancellationRequested();
                lock (gate) if (id != current) throw Expired();
            }

            return direct ? new Publication(Prepare) : Prepare();
        }

        public object Next(Guid id, int start, int sequence = 0, JsonElement? requestId = null)
        {
            lock (gate)
            {
                var p = packet;
                if (p == null || p.Id != id || p.Offset != start || p.Direct != requestId.HasValue ||
                    (p.Direct && p.Sequence != sequence)) throw Expired();
                object result = null;
                if (p.Direct && (!p.Binary || sequence == 0)) result = Frame(p, requestId.Value);
                if (result == null)
                {
                    if (p.Direct && !p.Binary) throw TooLarge();
                    var total = p.Length;
                    p.Offset = Math.Min(start + Chunk, total);
                    var data = Convert.ToBase64String(p.Bytes, start, p.Offset - start);
                    if (p.Direct)
                        result = new { panel, generation = id, sequence, offset = start, total, data, complete = p.Offset == total, basis = p.Basis };
                    else result = new { generation = id, offset = start, total, data };
                }
                p.Sequence++;
                if (p.Offset == (p.Direct && !p.Binary ? p.Ends.Length - 1 : p.Length))
                {
                    offered = id;
                    Reset();
                }
                return result;
            }
        }

        // Splice only serializer-produced UTF-8 at known JSON value boundaries.
        // Include the actual JSON-RPC ID and completion flag in the byte budget.
        private object Frame(Packet p, JsonElement request)
        {
            var total = p.Ends.Length - 1;
            var first = p.Offset == 0;
            var start = p.Ends[p.Offset] + (first ? 0 : 1);
            var header = first ? p.Bytes.AsSpan("{\"header\":"u8.Length, p.HeaderEnd - "{\"header\":"u8.Length) : "null"u8;
            byte[] Envelope(bool complete) => JsonSerializer.SerializeToUtf8Bytes(new RpcSuccess(request,
                new { panel, generation = p.Id, basis = p.Basis, sequence = p.Sequence, offset = p.Offset, total, complete,
                    header = (object)null, delta = Array.Empty<int>() }), options);

            var shell = Envelope(true);
            var space = RpcFrames.MaximumPayloadBytes - shell.Length - header.Length + 4;
            int end = total;
            if (p.Ends[total] - start > space)
            {
                if (p.Binary || space <= 1) return Fallback(p);
                shell = Envelope(false);
                end = Array.BinarySearch(p.Ends, start + space - 1);
                if (end < 0) end = ~end - 1;
                if (end <= p.Offset) return Fallback(p);
            }
            p.Binary = false;
            var body = p.Bytes.AsSpan(start, p.Ends[end] - start);
            var response = new byte[shell.Length - 4 + header.Length + body.Length];
            var slot = shell.AsSpan().IndexOf("\"header\":null"u8) + "\"header\":"u8.Length;
            var list = shell.AsSpan().IndexOf("\"delta\":["u8) + "\"delta\":["u8.Length;
            shell.AsSpan(0, slot).CopyTo(response);
            header.CopyTo(response.AsSpan(slot));
            shell.AsSpan(slot + 4, list - slot - 4).CopyTo(response.AsSpan(slot + header.Length));
            var cursor = list + header.Length - 4;
            body.CopyTo(response.AsSpan(cursor));
            shell.AsSpan(list).CopyTo(response.AsSpan(cursor + body.Length));
            p.Offset = end;
            return new RpcFrames.Encoded(response);
        }

        private static object Fallback(Packet p)
        {
            if (p.Offset != 0) throw TooLarge();
            p.Binary = true;
            return null;
        }
    }
}
