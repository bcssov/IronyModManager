using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Threading;
using IronyModManager.Services.Common;

namespace IronyModManager.Services;

// v1's writable-property JSON representation. Neither paths nor names leave this codec as read instructions.
internal sealed class ReportCodec
{
    internal const int Limit = 32 * 1024 * 1024;
    private readonly JsonSerializerOptions options = new() { Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping };

    public byte[] Encode(List<ReportGroup> groups, CancellationToken token)
    {
        using var buffer = new MemoryStream();
        using var writer = new Utf8JsonWriter(buffer, new JsonWriterOptions { Encoder = options.Encoder });
        writer.WriteStartArray();
        foreach (var group in groups)
        {
            writer.WriteStartObject();
            writer.WriteString("Name", group.Name);
            writer.WriteStartArray("Reports");
            foreach (var item in group.Reports)
            {
                token.ThrowIfCancellationRequested();
                writer.WriteStartObject();
                writer.WriteString("File", item.File);
                writer.WriteString("Hash", item.Hash);
                writer.WriteEndObject();
                if (writer.BytesCommitted + writer.BytesPending > Limit) throw new InvalidDataException();
            }
            writer.WriteEndArray();
            writer.WriteNumber("ReportType", group.ReportType);
            writer.WriteEndObject();
        }
        writer.WriteEndArray();
        writer.Flush();
        if (buffer.Length > Limit) throw new InvalidDataException();
        return buffer.ToArray();
    }

    private string Field(JsonElement row, string key, int max)
    {
        if (!row.TryGetProperty(key, out var item) || item.ValueKind != JsonValueKind.String ||
            item.GetString() is not { } value || value.Length > max || string.IsNullOrWhiteSpace(value) || value.Any(char.IsControl))
            throw new JsonException();
        return value;
    }

    public List<ReportGroup> Parse(byte[] data, CancellationToken token)
    {
        if (data is not { Length: > 0 and <= Limit }) throw new JsonException();
        using var reader = new StreamReader(new MemoryStream(data), new UTF8Encoding(false, true), true);
        var text = reader.ReadToEnd();
        if (text.Contains('\uFFFD')) throw new JsonException();
        using var doc = JsonDocument.Parse(text, new JsonDocumentOptions { MaxDepth = 5, AllowDuplicateProperties = false });
        var result = new List<ReportGroup>();
        var count = 0;
        if (doc.RootElement.ValueKind != JsonValueKind.Array || doc.RootElement.GetArrayLength() is 0 or > 10000)
            throw new JsonException();
        foreach (var group in doc.RootElement.EnumerateArray())
        {
            token.ThrowIfCancellationRequested();
            if (group.ValueKind != JsonValueKind.Object || group.EnumerateObject().Any(p => p.Name is not ("Name" or "ReportType" or "Reports")) ||
                !group.TryGetProperty("Reports", out var reports) || reports.ValueKind != JsonValueKind.Array) throw new JsonException();
            var name = Field(group, "Name", 4096);
            var kind = 0; // Collection reports predate the optional discriminator.
            if (group.TryGetProperty("ReportType", out var type))
            {
                if (type.ValueKind == JsonValueKind.String)
                    kind = type.GetString() switch { "Game" => 1, "Collection" => 0, _ => throw new JsonException() };
                else if (type.ValueKind != JsonValueKind.Number || !type.TryGetInt32(out kind) || kind is not (0 or 1))
                    throw new JsonException();
            }
            var files = new List<ReportFile>();
            foreach (var file in reports.EnumerateArray())
            {
                token.ThrowIfCancellationRequested();
                if (++count > 300000 || file.ValueKind != JsonValueKind.Object ||
                    file.EnumerateObject().Any(p => p.Name is not ("File" or "Hash") && !(p.Name == "SecondHash" && p.Value.ValueKind == JsonValueKind.Null)))
                    throw new JsonException();
                var hash = Field(file, "Hash", 32);
                if (hash.Length != 32 || !hash.All(char.IsAsciiHexDigit)) throw new JsonException();
                files.Add(new(Field(file, "File", 4096), hash.ToLowerInvariant()));
            }
            result.Add(new(name, files, kind));
        }
        return result;
    }
}
