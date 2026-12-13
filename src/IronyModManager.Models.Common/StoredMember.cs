using System;
using System.Collections.Generic;

namespace IronyModManager.Models.Common;

[Flags]
public enum MemberFields { None = 0, Descriptor = 1, Name = 2, Path = 4, Source = 8 }

/// <summary>One ordered slot. Presence is independent of null. A metadata-only tail has no descriptor bit.</summary>
public sealed class StoredMember
{
    public static IEqualityComparer<StoredMember> ContentComparer { get; } = EqualityComparer<StoredMember>.Create(
        (left, right) => ReferenceEquals(left, right) || left != null && right != null &&
            left.Fields == right.Fields && left.Descriptor == right.Descriptor && left.Path == right.Path && left.Name == right.Name &&
            (ReferenceEquals(left.Source, right.Source) || left.Source != null && right.Source != null &&
             left.Source.SteamId == right.Source.SteamId && left.Source.ParadoxId == right.Source.ParadoxId));

    public MemberFields Fields { get; set; }
    public string Descriptor { get; set; }
    public string Name { get; set; }
    public string Path { get; set; }
    public IModCollectionSourceInfo Source { get; set; }
}
