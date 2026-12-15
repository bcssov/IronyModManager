using System;
using System.Collections.Generic;
using IronyModManager.Models.Common;

namespace IronyModManager.Services;

// One pass over phase-one registrations. NameOverride, validity, payload
// identity and collection occurrence have no bearing on the registered name.
internal sealed class RegisteredNames
{
    public (int Group, IMod Mod)[] Find(IEnumerable<IMod> mods)
    {
        var first = new Dictionary<string, IMod>(StringComparer.Ordinal);
        var groups = new Dictionary<string, List<IMod>>(StringComparer.Ordinal);
        foreach (var mod in mods)
        {
            if (mod.IsVirtual || string.IsNullOrWhiteSpace(mod.DescriptorFile) ||
                string.IsNullOrWhiteSpace(mod.Name) || mod.Name.Contains('\uFFFD') || mod.Name.Contains('\0')) continue;
            if (first.TryAdd(mod.Name, mod)) continue;
            if (!groups.TryGetValue(mod.Name, out var group))
                groups.Add(mod.Name, group = [first[mod.Name]]);
            group.Add(mod);
        }

        var rows = new List<(int, IMod)>();
        var number = 0;
        foreach (var group in groups.Values)
        {
            var start = rows.Count;
            var seen = new HashSet<string>(StringComparer.Ordinal);
            foreach (var mod in group)
                if (seen.Add(mod.DescriptorFile)) rows.Add((number + 1, mod));
            if (rows.Count == start + 1) rows.RemoveAt(start);
            else number++;
        }
        return rows.ToArray();
    }
}
