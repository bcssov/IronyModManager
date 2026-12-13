using System.IO;

namespace IronyModManager.Shared;

public sealed class IncompatibleCollectionArchiveException() : IOException("Unsupported or ambiguous native collection archive.");
