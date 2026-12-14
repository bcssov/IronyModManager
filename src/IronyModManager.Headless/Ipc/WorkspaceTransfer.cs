using System;
using System.Collections.Generic;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Threading;
using IronyModManager.Application;

namespace IronyModManager.Headless.Ipc;

internal sealed partial class RpcEngine
{
    private sealed record SnapshotRequest<T>([property: JsonRequired] T Query, [property: JsonRequired] Guid? Base);
    private sealed record Continuation(string Panel, Guid Generation, int Offset);

    private readonly Transfer<MemberRow> memberStream = new(row => row with { Position = 0 });
    private readonly Transfer<InstalledRow> installedStream = new(row => row);

    // One generation per panel, scoped to this RPC connection. A missed delta
    // invalidates its base and causes a complete transfer on the next read.
    private sealed class Transfer<T>(Func<T, T> metadata) where T : class
    {
        private const int Chunk = 512 * 1024;
        private readonly JsonSerializerOptions options = new(JsonSerializerDefaults.Web);
        private Guid generation;
        private Dictionary<T, int> previous = [];
        private int offset;
        private byte[] bytes;

        public object Start(Guid? basis, object header, T[] rows, CancellationToken token)
        {
            var match = basis == generation && generation != Guid.Empty;
            var index = new Dictionary<T, int>();
            var delta = new object[rows.Length];
            for (var i = 0; i < rows.Length; i++)
            {
                token.ThrowIfCancellationRequested();
                var key = metadata(rows[i]);
                index.TryAdd(key, i);
                if (match && previous.TryGetValue(key, out var from))
                    delta[i] = rows[i] is MemberRow row ? new[] { from, row.Position } : from;
                else delta[i] = rows[i];
            }

            var payload = JsonSerializer.SerializeToUtf8Bytes(new { header, delta, basis = match ? basis : null }, options);
            token.ThrowIfCancellationRequested();
            if (payload.Length > 64 * 1024 * 1024) throw new RpcMethodException(new(-32002, "Snapshot too large."));
            bytes = payload;
            offset = 0;
            generation = Guid.NewGuid();
            previous = index;
            return Next(generation, 0);
        }

        public object Next(Guid id, int start)
        {
            if (bytes == null || id != generation || start != offset)
                throw new RpcMethodException(new(-32018, "Expired snapshot."));
            var total = bytes.Length;
            offset = Math.Min(start + Chunk, total);
            var data = Convert.ToBase64String(bytes, start, offset - start);
            if (offset == total) bytes = null;
            return new { generation, offset = start, total, data };
        }
    }
}
