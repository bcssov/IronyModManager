using System;
using System.IO;
using IronyModManager.DI;
using IronyModManager.IO.Common;
using IronyModManager.IO.Common.Mods;
using IronyModManager.IO.Common.Readers;
using IronyModManager.Models.Common;
using IronyModManager.Services.Common;

namespace IronyModManager.Services;

public partial class ModCollectionService
{
    /// <inheritdoc />
    public virtual bool PatchExists(IGame game, IModCollection row)
    {
        if (string.IsNullOrEmpty(game.UserDirectory) || !CollectionPatch.Valid(row.PatchDirectoryName)) return false;
        var path = GetPatchModDirectory(game, row);
        try { return ModWriter.ModDirectoryExists(new ModWriterParameters { RootDirectory = path }); }
        // It exists, but it cannot be read now.
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return Directory.Exists(path); }
    }

    // The patch folder is already gone. Its registration goes with it, as in v1. A file that cannot be
    // proven or removed stays and is named. The next Apply tries it again.
    private CollectionEditOutcome ForgetPatch(IGame game, IModCollection row, string folder, IModCollection[] rows)
    {
        var patches = DIResolver.Get<IModPatchCollectionService>();
        patches.InvalidatePatchModState(row.Name);
        patches.ResetPatchStateCache();
        var result = new CollectionEditOutcome("changed", rows);
        if (!game.HasDescriptorFiles) return result;
        var leaf = Path.GetFileName(folder);
        var file = Path.GetFullPath(Path.Combine(game.UserDirectory, GeneratePatchModDescriptor([], game, leaf).DescriptorFile));
        try
        {
            if (!PatchOwnership.Exists(file, false)) return result;
            var proof = ReadPatchRegistration(game, leaf, file, true, out var attributes);
            new FileRetry(default).Run(() => DescriptorPin.Remove(file, proof, attributes));
            return result;
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            return result with { Reason = "left", Detail = file };
        }
    }
}
