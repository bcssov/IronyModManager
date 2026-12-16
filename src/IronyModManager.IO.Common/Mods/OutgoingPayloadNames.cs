using System;
using System.Collections.Generic;
using System.Globalization;

namespace IronyModManager.IO.Common.Mods;

/// <summary>One reservation per outgoing physical payload, before any of its entries are written.</summary>
public sealed class OutgoingPayloadNames
{
    private readonly HashSet<string> reserved = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, int> next = new(StringComparer.OrdinalIgnoreCase);

    public string Reserve(string stem, string extension = "")
    {
        var name = stem + extension;
        var key = name.Normalize();
        if (reserved.Add(key)) return name;

        // A previous payload may itself be named with a suffix. Probe the complete namespace.
        var suffix = next.GetValueOrDefault(key, 2);
        do
        {
            name = stem + "_" + suffix.ToString(CultureInfo.InvariantCulture) + extension;
            suffix++;
        } while (!reserved.Add(name.Normalize()));

        next[key] = suffix;
        return name;
    }
}
