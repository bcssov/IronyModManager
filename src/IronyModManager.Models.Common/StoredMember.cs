using System;

namespace IronyModManager.Models.Common;

[Flags]
public enum MemberFields { None = 0, Descriptor = 1, Name = 2, Path = 4, Source = 8 }

/// <summary>One ordered slot. Presence is independent of null. A metadata-only tail has no descriptor bit.</summary>
public sealed class StoredMember
{
    public MemberFields Fields { get; set; }
    public string Descriptor { get; set; }
    public string Name { get; set; }
    public string Path { get; set; }
    public IModCollectionSourceInfo Source { get; set; }
}
