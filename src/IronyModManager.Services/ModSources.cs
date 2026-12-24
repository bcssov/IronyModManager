using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using IronyModManager.IO.Common;
using IronyModManager.IO.Common.Readers;
using IronyModManager.Models.Common;
using IronyModManager.Shared;

namespace IronyModManager.Services;

// Physical sources of a game without descriptor files. Read-only: no lease, no directory
// creation, and an existing irony-mod folder is never opened.
internal sealed class ModSources(IReader reader, IGame game, CancellationToken token)
{
    // An absent <data>/mod is an observation of its own. Its later appearance must
    // invalidate everything derived from it.
    internal const string Missing = "absent";

    internal sealed record Root(string Name, string Path, ModSource Source, bool Optional, string Scope);
    internal sealed record Entry(Root Root, string Relative, MetadataFolder Folder);

    private readonly ModKeys keys = new();

    // Legacy-key precedence: first Workshop root, <data>/mod, custom, then any further Workshop roots.
    public Root[] Roots()
    {
        var workshop = (game.WorkshopDirectory ?? []).Where(p => !string.IsNullOrWhiteSpace(p))
            .Select(p => new Root("workshop", p, ModSource.Steam, false, keys.Folder(p) + "|")).ToArray();
        var roots = new List<Root>(workshop.Take(1)) { new("mod", Path.Combine(game.UserDirectory, Shared.Constants.ModDirectory), ModSource.Local, true, "") };
        if (!string.IsNullOrWhiteSpace(game.CustomModDirectory)) roots.Add(new("custom", game.CustomModDirectory, ModSource.Local, false, ""));
        roots.AddRange(workshop.Skip(1));
        var comparer = OperatingSystem.IsWindows() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal;
        // A root configured twice stays required if either use requires it.
        // Two names of one folder are one root. The first name stays.
        return roots.GroupBy(r => keys.Folder(PatchCompatibility.Physical(r.Path)), comparer)
            .Select(g => g.First() with { Path = keys.Folder(g.First().Path), Optional = g.All(r => r.Optional) }).ToArray();
    }

    public string Identify(Root root)
    {
        var observed = reader.ProbeModSource(root.Path);
        if (observed.Kind == SourceKind.Directory) return observed.Identity;
        // Absent is trusted only below a data folder that is itself there.
        if (root.Optional && observed.Kind == SourceKind.Absent &&
            reader.ProbeModSource(game.UserDirectory).Kind is SourceKind.Directory) return Missing;
        throw new IOException($"Unavailable mod source ({observed.Kind}).");
    }

    public string[] Identities() => Roots().Select(Identify).ToArray();

    public IReadOnlyList<Entry> Read()
    {
        var comparer = OperatingSystem.IsWindows() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal;
        var seen = new HashSet<string>(comparer);
        var result = new List<Entry>();
        foreach (var root in Roots())
        {
            token.ThrowIfCancellationRequested();
            if (Identify(root) == Missing) continue;
            var location = PatchCompatibility.Physical(root.Path);
            // The top-level folder precedes a nested one; the ordinally first path wins at equal depth.
            foreach (var folder in reader.MetadataInventory(root.Path, Shared.Constants.DescriptorJsonMetadata, token)
                .OrderBy(f => f.Depth).ThenBy(f => f.Path, StringComparer.Ordinal))
            {
                // Overlapping roots expose one physical folder once.
                if (seen.Add(keys.Folder(Path.Combine(location, Path.GetRelativePath(root.Path, folder.Path)))))
                    result.Add(new(root, root.Scope + Path.GetRelativePath(root.Path, folder.Path), folder));
            }
        }

        return result;
    }

    // Expects precedence order. The first owner keeps the legacy key; others are qualified.
    public void Assign(IEnumerable<(Entry Source, IMod Mod)> mods)
    {
        var used = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var (source, mod) in mods)
        {
            if (used.Add(mod.DescriptorFile)) continue;
            mod.DescriptorFile = keys.Qualify(mod.DescriptorFile, source.Root.Name, source.Relative);
            used.Add(mod.DescriptorFile);
        }
    }
}
