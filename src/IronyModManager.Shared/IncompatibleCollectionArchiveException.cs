using System.IO;

namespace IronyModManager.Shared;

public sealed class IncompatibleCollectionArchiveException() : IOException("This collection archive requires Irony v2.");
