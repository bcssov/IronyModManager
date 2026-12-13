using System;
using System.IO;
using IronyModManager.Shared;

namespace IronyModManager.Models.Common;

/// <summary>A physical leaf, never an absolute path or a display label.</summary>
public static class CollectionPatch
{
    public const string Prefix = "IronyModManager_";

    public static string Legacy(string name) => (Prefix + name).GenerateValidFileName();

    public static string Leaf(IModCollection row)
    {
        var key = row.PatchDirectoryName;
        return Valid(key) ? key : throw new InvalidDataException("Invalid collection patch identity.");
    }

    public static bool Valid(string key) => key != null && key.StartsWith(Prefix, StringComparison.Ordinal) &&
        key.IndexOfAny(['/', '\\', ':', '\0']) < 0 &&
        key.IndexOfAny(Path.GetInvalidFileNameChars()) < 0;
}
