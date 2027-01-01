using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using IronyModManager.IO.Common;
using IronyModManager.IO.Common.DLC;
using IronyModManager.IO.Common.Readers;
using IronyModManager.IO.Mods;
using IronyModManager.Shared;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using Paths = IronyModManager.IO.Mods.Constants;

namespace IronyModManager.IO.DLC;

public partial class DLCExporter
{
    private readonly PatchCompatibility guard = new();

    public DlcSource Discover(string root, CancellationToken token)
    {
        guard.CheckReportRoot(root, false);
        var files = new List<DlcFile>();
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        void Add(string value) => hash.AppendData(SHA256.HashData(Encoding.UTF8.GetBytes(value)));
        Add(PatchCompatibility.RootId(root));
        var remaining = 32 << 20;
        var entries = 0;
        foreach (var folder in new[] { "dlc", "builtin_dlc" })
        {
            var directory = Path.Combine(root, folder);
            if (folder == "builtin_dlc" && !Directory.Exists(directory))
            {
                DescriptorPin.RequireAbsent(directory);
                continue;
            }

            var candidates = new List<string>();
            void Walk(string path, int depth)
            {
                token.ThrowIfCancellationRequested();
                if (depth > 64) throw new InvalidDataException();
                // The ancestor chain above the catalog was checked once. Reject reserved children as we descend.
                Add(PatchCompatibility.DirectoryId(path));
                foreach (var child in Directory.EnumerateFileSystemEntries(path))
                {
                    token.ThrowIfCancellationRequested();
                    if (++entries > 100000 || PatchCompatibility.IsReserved(Path.GetFileName(child))) throw new InvalidDataException();
                    var flags = File.GetAttributes(child);
                    if (flags.HasFlag(FileAttributes.ReparsePoint) && PatchCompatibility.IsLink(flags.HasFlag(FileAttributes.Directory) ? new DirectoryInfo(child) : new System.IO.FileInfo(child))) throw new IOException();
                    if (flags.HasFlag(FileAttributes.Directory)) Walk(child, depth + 1);
                    else if (Is(child, ".json") || Is(child, ".dlc")) candidates.Add(child);
                }
            }

            bool Is(string path, string extension) => path.EndsWith(extension,
                OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal);
            Walk(directory, 0);
            var suffix = candidates.Any(f => Is(f, ".json")) ? ".json" : ".dlc";
            foreach (var file in candidates.Where(f => Is(f, suffix)).Order(StringComparer.Ordinal))
            {
                token.ThrowIfCancellationRequested();
                using var stream = guard.OpenReportInput(file);
                if (stream.Length > 4194304 || stream.Length > remaining || files.Count >= 2048) throw new InvalidDataException();
                remaining -= (int)stream.Length;
                var bytes = new byte[stream.Length];
                stream.ReadExactly(bytes);
                guard.CheckReportInput(stream, file);
                var relative = Path.GetRelativePath(root, file).Replace('\\', '/');
                Add(relative);
                hash.AppendData(SHA256.HashData(bytes));
                using var reader = new StreamReader(new MemoryStream(bytes), new UTF8Encoding(false, true), true);
                files.Add(new(relative, reader.ReadToEnd().SplitOnNewLine(false).ToArray()));
            }
        }
        return new(Convert.ToHexString(hash.GetHashAndReset()), files.ToArray());
    }

    private string Filename(DescriptorType type) => type switch
    {
        DescriptorType.DescriptorMod => Paths.DLC_load_path,
        DescriptorType.JsonMetadata => Paths.Content_load_path,
        DescriptorType.JsonMetadataV2 => Paths.Playsets_path,
        _ => throw new InvalidDataException()
    };

    // As in v1, a program that holds the file for a moment does not stop the save.
    private (JObject Data, string Digest) ReadPatiently(string root, string name) =>
        new FileRetry(CancellationToken.None).Run(() => Read(root, name));

    private (JObject Data, string Digest) Read(string root, string name)
    {
        var path = Path.Combine(root, name);
        var id = PatchCompatibility.RootId(root);
        if (!File.Exists(path))
        {
            DescriptorPin.RequireAbsent(path);
            return (null, id + ":absent");
        }
        using var stream = guard.OpenReportInput(path);
        if (stream.Length > 64L << 20) throw new InvalidDataException();
        var bytes = new byte[stream.Length];
        stream.ReadExactly(bytes);
        guard.CheckReportInput(stream, path);
        using var input = new StreamReader(new MemoryStream(bytes), new UTF8Encoding(false, true), true);
        using var json = new JsonTextReader(input) { DateParseHandling = DateParseHandling.None };
        var data = JObject.Load(json, new JsonLoadSettings { DuplicatePropertyNameHandling = DuplicatePropertyNameHandling.Error });
        if (json.Read()) throw new InvalidDataException();
        return (data, id + ":" + Convert.ToHexString(SHA256.HashData(bytes)));
    }

    private JProperty Property(JToken data, string key) =>
        ((JObject)data).Properties().SingleOrDefault(p => p.Name.Equals(key, StringComparison.OrdinalIgnoreCase));

    private JArray List(JObject data, string key)
    {
        var field = Property(data, key);
        if (field == null) data[key] = new JArray();
        return (field?.Value ?? data[key]) as JArray ?? throw new InvalidDataException();
    }

    private JObject Irony(JObject data) => List(data, "playsets").Cast<JObject>().SingleOrDefault(p =>
        string.Equals((string)Property(p, "name")?.Value, Common.Constants.JsonV2PlaysetName, StringComparison.OrdinalIgnoreCase));

    private JArray Entries(JObject data, DescriptorType type)
    {
        if (type == DescriptorType.DescriptorMod) return List(data, "disabled_dlcs");
        if (type == DescriptorType.JsonMetadata) return List(data, "disabledDLC");
        var playset = Irony(data);
        return playset == null ? new JArray() : List(playset, "DLC");
    }

    private string Key(JToken entry)
    {
        var key = entry.Type == JTokenType.String ? entry : Property(entry, "paradoxAppId")?.Value;
        if (key?.Type is not (JTokenType.String or JTokenType.Integer) || string.IsNullOrWhiteSpace((string)key))
            throw new InvalidDataException();
        return (string)key;
    }

    public DlcState Observe(DLCParameters parameters)
    {
        var type = parameters.DescriptorType;
        var (data, digest) = Read(parameters.RootPath, Filename(type));
        if (data == null) return new(digest, []);
        var disabled = new List<string>();
        foreach (var item in Entries(data, type))
        {
            if (item.Type != (type == DescriptorType.DescriptorMod ? JTokenType.String : JTokenType.Object))
                throw new InvalidDataException();
            var id = Key(item);
            if (type != DescriptorType.JsonMetadataV2 || !((bool?)Property(item, "isEnabled")?.Value ?? false))
                disabled.Add(id);
        }
        return new(digest, disabled.ToArray());
    }

    // Generate the native shape in isolation. Transfer only DLC decisions into the original document.
    public void Publish(DLCParameters parameters, string expected, string[] visible, Action commit)
    {
        var type = parameters.DescriptorType;
        var root = parameters.RootPath;
        var name = Filename(type);
        var target = Path.Combine(root, name);
        var (original, digest) = ReadPatiently(root, name);
        if (digest != expected || original != null && File.GetAttributes(target).HasFlag(FileAttributes.ReadOnly))
            throw new IOException();
        var identity = PatchCompatibility.RootId(root);
        var folder = new PrivateFolder(logger, ".irony-dlc-", [Paths.DLC_load_path, Paths.Content_load_path, Paths.Playsets_path]);
        folder.RemoveOld(root, identity);
        var stage = folder.NewPath(root);
        DescriptorPin.RequireAbsent(stage);
        Directory.CreateDirectory(stage);
        var stageId = PatchCompatibility.DirectoryId(stage);
        var file = Path.Combine(stage, name);
        try
        {
            if (!ExportDLCAsync(new DLCParameters { DescriptorType = type, RootPath = stage, DLC = parameters.DLC })
                .GetAwaiter().GetResult()) throw new IOException();
            var generated = Read(stage, name).Data ?? throw new IOException();
            if (original != null)
            {
                var wanted = Entries(generated, type);
                if (type == DescriptorType.JsonMetadataV2 && Irony(original) == null)
                    List(original, "playsets").Add(Irony(generated));
                else
                {
                    var existing = Entries(original, type);
                    var known = visible.ToHashSet(StringComparer.OrdinalIgnoreCase);
                    var disabled = wanted.Select(Key).ToHashSet(StringComparer.OrdinalIgnoreCase);
                    var retained = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                    foreach (var entry in existing.ToArray())
                    {
                        var id = Key(entry);
                        if (!known.Contains(id)) continue;
                        if (type == DescriptorType.JsonMetadataV2) entry[Property(entry, "isEnabled")?.Name ?? "isEnabled"] = !disabled.Contains(id);
                        else if (!disabled.Contains(id)) entry.Remove();
                        retained.Add(id);
                    }
                    foreach (var entry in wanted)
                        if (retained.Add(Key(entry))) existing.Add(entry);
                }
                File.WriteAllText(file, original.ToString(Formatting.None));
            }
            var output = Read(stage, name).Digest;
            if (stageId != PatchCompatibility.DirectoryId(stage) || ReadPatiently(root, name).Digest != expected ||
                Read(stage, name).Digest != output || File.Exists(target) && File.GetAttributes(target).HasFlag(FileAttributes.ReadOnly))
                throw new IOException();
            commit();
            if (ReadPatiently(root, name).Digest != expected) throw new IOException();
            new FileRetry(CancellationToken.None).Run(() => File.Move(file, target, original != null));
            if (!ReadPatiently(root, name).Digest.EndsWith(output[^64..], StringComparison.Ordinal)) throw new IOException();
        }
        finally
        {
            folder.Remove(stage, () =>
            {
                if (identity != PatchCompatibility.RootId(root) || stageId != PatchCompatibility.DirectoryId(stage)) throw new IOException();
            });
        }
    }
}
