using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using IronyModManager.Models.Common;
using IronyModManager.Shared;
using IronyModManager.Storage.Common;

namespace IronyModManager.Services;

// Identity of a mod without descriptor files. The key is opaque: it names no file and is
// never resolved to a path. The legacy form irony-mod/<leaf>.json is what v1 stored.
// Copies that share a legacy key are qualified by root while the collision exists:
//   irony-mod/@<root>-<16 hex of SHA-256 over the root-relative folder>/<leaf>.json
// Several Workshop roots can exist, so their hash also covers the root path (ModSources.Root.Scope).
// A legacy key has exactly two segments, so a qualified key can never equal one.
internal sealed class ModKeys
{
    private const string Prefix = Shared.Constants.JsonModDirectory + "/";
    private const string Mark = Prefix + "@";

    public string Create(ModDescriptorType type, string stem) => type == ModDescriptorType.DescriptorMod
        ? $"{Shared.Constants.ModDirectory}/{stem}{Shared.Constants.ModExtension}"
        : $"{Prefix}{stem}{Shared.Constants.JsonExtension}";

    public string Qualify(string key, string root, string relative)
    {
        var hash = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(relative.Replace('\\', '/'))))[..16].ToLowerInvariant();
        return $"{Mark}{root}-{hash}/{key[Prefix.Length..]}";
    }

    public bool IsSourceKey(string key) => key?.StartsWith(Prefix, StringComparison.OrdinalIgnoreCase) == true;

    public bool IsQualified(string key) => key?.StartsWith(Mark, StringComparison.OrdinalIgnoreCase) == true &&
        key.IndexOf('/', Mark.Length) is var slash and > 0 && slash == key.LastIndexOf('/') && slash < key.Length - 1;

    // The qualifier is not an identity of its own.
    public string Base(string key) => IsQualified(key) ? Prefix + key[(key.LastIndexOf('/') + 1)..] : key;

    public string Folder(string path) => string.IsNullOrWhiteSpace(path) ? string.Empty :
        Path.TrimEndingDirectorySeparator(path.StandardizeDirectorySeparator());

    public bool SameFolder(string left, string right) => !string.IsNullOrWhiteSpace(left) &&
        string.Equals(Folder(left), Folder(right), StringComparison.OrdinalIgnoreCase);
}

// Read-time resolution of stored members. Stored slots are never rewritten.
internal sealed class ModLookup
{
    private readonly ModKeys keys = new();
    private readonly ILookup<string, IMod> bases;
    private readonly ILookup<string, IMod> folders;
    private readonly ILookup<string, IMod> paths;

    public ModLookup(IReadOnlyCollection<IMod> installed)
    {
        var named = installed.Where(m => !string.IsNullOrWhiteSpace(m.DescriptorFile)).ToArray();
        Descriptors = named.ToLookup(m => m.DescriptorFile, StringComparer.OrdinalIgnoreCase);
        bases = named.Where(m => keys.IsSourceKey(m.DescriptorFile)).ToLookup(m => keys.Base(m.DescriptorFile), StringComparer.OrdinalIgnoreCase);
        var located = installed.Where(m => !string.IsNullOrWhiteSpace(m.FullPath)).ToArray();
        paths = located.ToLookup(m => m.FullPath, StringComparer.OrdinalIgnoreCase);
        folders = located.ToLookup(m => keys.Folder(m.FullPath), StringComparer.OrdinalIgnoreCase);
    }

    public ILookup<string, IMod> Descriptors { get; }

    // Members that lost their folder and would fall back to a copy another member stands for.
    // They stay missing, so a fallback never applies one folder twice. A member stands for a copy by
    // its path, or by the exact key when no path was stored. Otherwise the exact key goes before the
    // base key, then the earlier position. Repeats of one mod, stored with the same folder, stay together.
    public HashSet<int> Displaced(IReadOnlyList<string> descriptors, IReadOnlyList<string> storedPaths)
    {
        var claims = new Dictionary<IMod, List<(int Rank, int Index, string Key, string Folder)>>(System.Collections.Generic.ReferenceEqualityComparer.Instance);
        for (var index = 0; index < descriptors.Count; index++)
        {
            var key = descriptors[index] ?? string.Empty;
            if (!keys.IsSourceKey(key)) continue;
            var folder = keys.Folder(storedPaths.Count == descriptors.Count ? storedPaths[index] : null);
            var found = Find(key, folder).Take(2).ToArray();
            if (found.Length != 1) continue;
            var exact = string.Equals(key, found[0].DescriptorFile, StringComparison.OrdinalIgnoreCase);
            var rank = folder.Length > 0 && keys.SameFolder(folder, found[0].FullPath) || exact && folder.Length == 0 ? 0 : exact ? 1 : 2;
            if (!claims.TryGetValue(found[0], out var members)) claims[found[0]] = members = [];
            members.Add((rank, index, key, folder));
        }

        var result = new HashSet<int>();
        foreach (var members in claims.Values.Where(m => m.Count > 1))
        {
            var owner = members.MinBy(m => (m.Rank, m.Index));
            result.UnionWith(members.Where(m => m.Rank > 0 && !(string.Equals(m.Folder, owner.Folder, StringComparison.OrdinalIgnoreCase) &&
                (m.Folder.Length > 0 || string.Equals(m.Key, owner.Key, StringComparison.OrdinalIgnoreCase)))).Select(m => m.Index));
        }

        return result;
    }

    public IEnumerable<IMod> Find(string descriptor, string path)
    {
        descriptor ??= string.Empty;
        path ??= string.Empty;
        if (!keys.IsSourceKey(descriptor)) return Descriptors.Contains(descriptor) ? Descriptors[descriptor] : paths[path];

        var key = keys.Base(descriptor);
        // 1. A member stays with the copy it actually pointed at.
        var copies = bases[key].Where(m => keys.SameFolder(path, m.FullPath)).ToArray();
        if (copies.Length > 1)
        {
            // Case-sensitive file systems can hold folders that differ only by case.
            var exact = copies.Where(m => string.Equals(keys.Folder(path), keys.Folder(m.FullPath), StringComparison.Ordinal)).ToArray();
            if (exact.Length > 0) copies = exact;
        }
        if (copies.Length > 0) return copies;
        // 2. Exact key.
        if (Descriptors.Contains(descriptor)) return Descriptors[descriptor];
        // 3. The qualified copy is gone. v1 had one key, so another copy still resolves.
        if (keys.IsQualified(descriptor) && Descriptors.Contains(key)) return Descriptors[key];
        // 4. A renamed key at the same location.
        return path.Length == 0 ? [] : folders[keys.Folder(path)];
    }
}

// Aliases carry no path. They follow keys, and a qualified alias whose copy is gone
// applies to the legacy-key mod only while that mod has no alias of its own.
internal sealed class ModAliases
{
    private readonly ModKeys keys = new();
    private readonly ILookup<string, IModAlias> exact;
    private readonly ILookup<string, IModAlias> orphans;

    public ModAliases(IEnumerable<IModAlias> aliases, IEnumerable<string> installed)
    {
        var rows = aliases.Where(a => !string.IsNullOrWhiteSpace(a.DescriptorFile)).ToArray();
        exact = rows.ToLookup(a => a.DescriptorFile, StringComparer.OrdinalIgnoreCase);
        var live = installed.Where(d => d != null).ToHashSet(StringComparer.OrdinalIgnoreCase);
        orphans = rows.Where(a => keys.IsQualified(a.DescriptorFile) && !live.Contains(a.DescriptorFile))
            .OrderBy(a => a.DescriptorFile, StringComparer.Ordinal).ToLookup(a => keys.Base(a.DescriptorFile), StringComparer.OrdinalIgnoreCase);
    }

    public IModAlias Find(string descriptor)
    {
        if (string.IsNullOrWhiteSpace(descriptor)) return null;
        return exact[descriptor].FirstOrDefault() ?? orphans[descriptor].FirstOrDefault();
    }
}
