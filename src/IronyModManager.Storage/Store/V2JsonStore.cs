using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using IronyModManager.Shared.Configuration;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

namespace IronyModManager.Storage.Store;

internal sealed class V2JsonStore(string profilePath, JsonConverter[] converters, V2ProfileOpen existing = null)
{
    private const string Identity = "irony-v2";
    private const int Schema = 2;

    public IDictionary<string, object> GetData(string id)
    {
        try
        {
            return ReadStore(id);
        }
        catch when (existing != null)
        {
            existing.ReadFailed = true;
            throw;
        }
    }

    private IDictionary<string, object> ReadStore(string id)
    {
        var path = GetPath(id);
        if (!File.Exists(path))
        {
            if (existing != null)
            {
                existing.Missing = true;
                throw new InvalidDataException("A v2 store is required.");
            }
            SetData(id, []);
            return new Dictionary<string, object>();
        }

        using var stream = File.OpenRead(path);
        if (existing != null)
        {
            existing.Fingerprint = Convert.ToHexString(SHA256.HashData(stream));
            stream.Position = 0;
        }
        using var reader = new StreamReader(stream);
        var document = JObject.Parse(reader.ReadToEnd());
        if (document.Value<string>("identity") != Identity ||
            document["schema"]?.Type != JTokenType.Integer || document.Value<int>("schema") != Schema ||
            document["items"] is not JArray items)
        {
            throw new InvalidDataException("This is not a supported Irony v2 store.");
        }

        var serializer = JsonSerializer.Create(new JsonSerializerSettings { Converters = converters });
        return items.ToObject<List<StoreItem>>(serializer)!
            .Where(item => item.Type != Constants.StoreDateId)
            .ToDictionary(item => item.Name, item => item.Value);
    }

    public void SetData(string id, IReadOnlyList<StoreItem> items)
    {
        var path = GetPath(id);
        if (existing?.ReadOnly == true)
            throw new InvalidOperationException("Profile inspection is read-only.");
        var temporaryPath = $"{path}.{Guid.NewGuid():N}.tmp";
        var document = new { identity = Identity, schema = Schema, items };
        try
        {
            using (var stream = new FileStream(temporaryPath, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                using var writer = new StreamWriter(stream);
                writer.Write(JsonConvert.SerializeObject(document, new JsonSerializerSettings { TypeNameHandling = TypeNameHandling.None }));
                writer.Flush();
                stream.Flush(flushToDisk: true);
            }

            File.Move(temporaryPath, path, overwrite: true);
        }
        catch
        {
            File.Delete(temporaryPath);
            throw;
        }
    }

    private string GetPath(string id)
    {
        if (string.IsNullOrEmpty(id) || id.Any(ch => !char.IsAsciiLetterOrDigit(ch) && ch is not ('.' or '-' or '_')))
        {
            throw new ArgumentException("Invalid v2 store identifier.", nameof(id));
        }

        var path = Path.Combine(profilePath, $"{Identity}-{id}.json");
        if (new FileInfo(path).LinkTarget != null)
        {
            throw new IOException("The v2 store file must not be a link.");
        }

        return path;
    }
}
