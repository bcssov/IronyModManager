using System.IO;
using IronyModManager.Models.Common;

namespace IronyModManager.Services.Common;

public sealed record NativeCollectionImportReview(IModCollection Collection, string ArchiveHash, string Game, string Name,
    string PatchDirectory, string ExportDirectory, bool Overwrites);

public sealed class CollectionImportChangedException() : IOException("The reviewed collection archive or destination changed.");
