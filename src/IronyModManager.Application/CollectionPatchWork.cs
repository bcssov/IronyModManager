using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading;
using IronyModManager.Models.Common;

namespace IronyModManager.Application;

// One outstanding directory effect under the profile lock. The atomic profile is the commit record.
internal sealed class CollectionPatchWork(string profile)
{
    private sealed record Plan(Guid Token, string Game, string Root, string Key, string Id, bool Delete);
    private readonly string journal = Path.Combine(profile, "collection-work.json");
    private Plan plan;
    private bool published;
    private bool stagedCopy;
    private string Live => Path.Combine(plan.Root, plan.Key);
    private string Stage => Path.Combine(plan.Root, ".irony-stage-" + plan.Token.ToString("N"));
    private string Proof => ".irony-copy-" + plan.Token.ToString("N");
    public bool Pending => Exists(journal, false);
    public bool Prepared => plan != null;
    public bool Admitted { get; private set; }

    private bool Exists(string path, bool directory)
    {
        try
        {
            var flags = File.GetAttributes(path);
            if ((flags & FileAttributes.ReparsePoint) != 0 || flags.HasFlag(FileAttributes.Directory) != directory)
                throw new IOException("Unexpected patch artifact.");
            return true;
        }
        catch (FileNotFoundException) { return false; }
    }

    private IEnumerable<string> Roots(IGame game)
    {
        string Root(string path)
        {
            if (string.IsNullOrWhiteSpace(path) || !Path.IsPathFullyQualified(path))
                throw new IOException("The patch root is unknown.");
            var directory = new DirectoryInfo(path);
            for (var current = directory; current != null; current = current.Parent)
                if (!Exists(current.FullName, true)) throw new IOException("Patch root not accessible.");
            // Directory.Exists alone cannot distinguish a missing child from an inaccessible parent.
            using var entries = directory.EnumerateFileSystemInfos().GetEnumerator();
            entries.MoveNext();
            return Path.TrimEndingDirectorySeparator(directory.FullName);
        }

        var user = Root(game.UserDirectory);
        var standard = Path.Combine(user, "mod");
        if (Exists(standard, true)) yield return Root(standard);
        if (!string.IsNullOrWhiteSpace(game.CustomModDirectory)) yield return Root(game.CustomModDirectory);
    }

    public string Find(IGame game, string key)
    {
        if (!CollectionPatch.Valid(key) || key.Length == CollectionPatch.Prefix.Length || key.EndsWith('.'))
            throw new IOException("Ambiguous physical name.");
        string result = null;
        foreach (var root in Roots(game).Distinct(OperatingSystem.IsWindows() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal))
        {
            var candidate = Path.Combine(root, key);
            if (!Exists(candidate, true)) continue;
            if (result != null) throw new IOException("Multiple patch locations.");
            result = candidate;
        }
        return result;
    }

    public void Prepare(IGame game, string source, string destinationKey, string id, CancellationToken token)
    {
        var root = Path.GetDirectoryName(source);
        var pending = new Plan(Guid.NewGuid(), game.Type, root, destinationKey ?? Path.GetFileName(source), id, destinationKey == null);
        if (Exists(Path.Combine(root, ".irony-stage-" + pending.Token.ToString("N")), true)) throw new IOException("Occupied staging path.");
        if (Path.GetFullPath(profile).StartsWith(Path.TrimEndingDirectorySeparator(source) + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase) ||
            string.Equals(Path.TrimEndingDirectorySeparator(Path.GetFullPath(profile)), source, StringComparison.OrdinalIgnoreCase))
            throw new IOException("Patch overlaps the profile.");
        var temp = journal + "." + pending.Token.ToString("N");
        try
        {
            using (var stream = new FileStream(temp, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                JsonSerializer.Serialize(stream, pending);
                stream.Flush(true);
            }
            File.Move(temp, journal);
        }
        finally { File.Delete(temp); }
        plan = pending;
        if (!plan.Delete)
        {
            if (Exists(Live, true)) throw new IOException("Occupied copy destination.");
            Directory.CreateDirectory(Stage);
            stagedCopy = true;
            Copy(source, Stage, source, token);
            using var proof = new FileStream(Path.Combine(Stage, Proof), FileMode.CreateNew);
        }
        else CheckTree(source, token);
    }

    private void CheckTree(string root, CancellationToken token)
    {
        foreach (var item in new DirectoryInfo(root).EnumerateFileSystemInfos())
        {
            token.ThrowIfCancellationRequested();
            if ((item.Attributes & FileAttributes.ReparsePoint) != 0) throw new IOException("Linked patch content.");
            if (item is DirectoryInfo) CheckTree(item.FullName, token);
        }
    }

    private void Copy(string source, string target, string original, CancellationToken token)
    {
        foreach (var entry in new DirectoryInfo(source).EnumerateFileSystemInfos())
        {
            token.ThrowIfCancellationRequested();
            if ((entry.Attributes & FileAttributes.ReparsePoint) != 0) throw new IOException("Linked patch content.");
            var output = Path.Combine(target, entry.Name);
            if (entry is DirectoryInfo)
            {
                Directory.CreateDirectory(output);
                Copy(entry.FullName, output, original, token);
                continue;
            }
            using var input = File.OpenRead(entry.FullName);
            using var file = new FileStream(output, FileMode.CreateNew, FileAccess.Write);
            if (source == original && entry.Name is "state.json" or "state.irony" or "state.irony.bak" or "state.irony.tmp" && input.Length != 0)
            {
                var gzip = entry.Name != "state.json";
                using var unpack = gzip ? new GZipStream(input, CompressionMode.Decompress, true) : null;
                if (JsonNode.Parse((Stream)unpack ?? input) is not JsonObject state) throw new InvalidDataException();
                Rebind(state, original, token);
                using var pack = gzip ? new GZipStream(file, CompressionMode.Compress, true) : null;
                JsonSerializer.Serialize((Stream)pack ?? file, state);
            }
            else input.CopyTo(file);
            file.Flush(true);
        }
    }

    private void Rebind(JsonNode node, string original, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        var old = Path.GetFileName(original);
        if (node is JsonObject obj)
        {
            if ((string)obj["ModName"] == old)
            {
                obj["ModName"] = plan.Key;
                if (obj["ModPath"] != null) obj["ModPath"] = Live.Replace('\\', '/');
            }
            if (obj["LoadOrder"] is JsonArray order)
                for (var i = 0; i < order.Count; i++)
                    if (order[i] is JsonValue value && value.TryGetValue<string>(out var name) && name == old) order[i] = plan.Key;
            foreach (var pair in obj) Rebind(pair.Value, original, token);
        }
        else if (node is JsonArray array)
            foreach (var child in array) Rebind(child, original, token);
    }

    public void Publish()
    {
        Admitted = true;
        if (!Prepared) return;
        if (plan.Delete) Directory.Move(Live, Stage);
        else Directory.Move(Stage, Live);
        published = true;
    }

    public void Recover(IGame game, IEnumerable<IModCollection> rows, Func<string, string, string, bool> exclusive)
    {
        plan = JsonSerializer.Deserialize<Plan>(File.ReadAllBytes(journal)) ?? throw new InvalidDataException();
        if (plan.Token == Guid.Empty || plan.Game != game.Type || !Roots(game).Contains(plan.Root) ||
            !CollectionPatch.Valid(plan.Key) || plan.Key.Length == CollectionPatch.Prefix.Length || plan.Key.EndsWith('.') ||
            !exclusive(plan.Id, plan.Key, Live) || plan.Id is not { Length: 64 } || !plan.Id.All(char.IsAsciiHexDigitUpper))
            throw new IOException("Cannot verify collection recovery.");
        var owners = rows.Where(c => c.CollectionId == plan.Id ||
            string.Equals(c.PatchDirectoryName, plan.Key, StringComparison.OrdinalIgnoreCase)).ToArray();
        if (owners.Length > 1 || owners.Any(c => c.CollectionId != plan.Id || c.PatchDirectoryName != plan.Key))
            throw new IOException("Changed patch ownership.");
        using var store = JsonDocument.Parse(File.ReadAllBytes(Directory.GetFiles(profile, "irony-v2-*.json").Single()));
        var committed = store.RootElement.TryGetProperty("collectionCommit", out var receipt) &&
            receipt.GetString() == Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(journal)));
        if (committed != (plan.Delete ? owners.Length == 0 : owners.Length == 1))
            throw new IOException("Collection receipt and ownership disagree.");
        var staged = Exists(Stage, true);
        var live = Exists(Live, true);
        if (live && staged || committed && live == plan.Delete || !committed && plan.Delete && !live && !staged)
            throw new IOException("Uncertain patch location.");
        published = plan.Delete ? staged : live;
        stagedCopy = !plan.Delete && (staged || live);
        if (!Finish(committed)) throw new IOException("Patch recovery pending.");
    }

    public bool Finish(bool committed)
    {
        if (!Prepared) return true;
        try
        {
            if (published && !committed)
            {
                if (plan.Delete) Directory.Move(Stage, Live);
                else
                {
                    if (!Exists(Path.Combine(Live, Proof), false)) return false;
                    Directory.Move(Live, Stage);
                }
            }
            if (!plan.Delete && committed) File.Delete(Path.Combine(Live, Proof));
            if ((plan.Delete ? published && committed : stagedCopy && !committed) && Exists(Stage, true))
            {
                CheckTree(Stage, CancellationToken.None);
                Directory.Delete(Stage, true);
            }
            File.Delete(journal);
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return false; }
    }
}
