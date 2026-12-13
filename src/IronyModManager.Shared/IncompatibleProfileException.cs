using System.IO;

namespace IronyModManager.Shared;

public sealed class IncompatibleProfileException() : IOException("This profile requires Irony v2.");
