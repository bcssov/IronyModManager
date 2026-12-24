using System;
using System.IO;

namespace IronyModManager.Shared;

public class PatchCompatibilityException(Exception inner = null)
    : IOException("The patch is protected or its ownership could not be verified.", inner);
