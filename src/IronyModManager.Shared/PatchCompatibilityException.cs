using System;
using System.IO;

namespace IronyModManager.Shared;

public class PatchCompatibilityException(Exception inner = null)
    : IOException("The patch is protected or its ownership could not be verified.", inner)
{
    private string cause;

    // What stands in the way, if it is known: protected (by Irony), link or unusable.
    public string Cause => cause ?? (InnerException as PatchCompatibilityException)?.Cause;

    public static PatchCompatibilityException Protected() => new() { cause = "protected" };
    public static PatchCompatibilityException Link() => new() { cause = "link" };
    public static PatchCompatibilityException Unusable() => new() { cause = "unusable" };
}
