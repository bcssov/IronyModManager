using System.Collections.Generic;
using System.IO;
using System.Linq;
using IronyModManager.Models.Common;
using IronyModManager.Storage.Common;

namespace IronyModManager.Headless.Migration;

// Only schema names and one-based row numbers may cross the desktop bridge.
internal sealed record IdentityProblem(string Field, int Row)
{
    public string DescribeLegacy() => $"Missing {Field} in row {Row}. Restore a valid v1 backup or correct a copy and preview it again.";
}

internal sealed class ProfileIdentityException(IdentityProblem problem) : IOException(
    $"Missing {problem.Field} in row {problem.Row}. Keep this profile and restore a valid backup or import a corrected v1 copy into a new profile root.")
{
    public IdentityProblem Problem { get; } = problem;
}

internal sealed class ProfileIdentityValidator
{
    public IdentityProblem Check(LegacyProfile profile) => Check(
        profile.GameSettings.Select(game => game?.Type),
        profile.ModAliases.Select(alias => (alias?.Game, alias?.DescriptorFile)),
        profile.ModCollection.Select(collection => (collection?.Game, collection?.Name, (IEnumerable<string>)collection?.Mods)));

    public IdentityProblem Check(IDatabase database) => Check(
        database.GameSettings.Select(game => game?.Type),
        database.ModAliases.Select(alias => (alias?.Game, alias?.DescriptorFile)),
        database.ModCollection.Select(collection => (collection?.Game, collection?.Name,
            collection?.Members?.Where(slot => slot.Fields.HasFlag(MemberFields.Descriptor) && !NameOnly(slot))
                .Select(slot => slot.Descriptor))));

    // Only v2 can encode an explicitly unbound named occurrence. Legacy Mods still require keys.
    private bool NameOnly(StoredMember slot) => slot.Descriptor == null && (slot.Path == null || slot.Fields == (MemberFields)15 && !string.IsNullOrWhiteSpace(slot.Path)) && slot.Source == null &&
        slot.Fields.HasFlag(MemberFields.Name) && !string.IsNullOrWhiteSpace(slot.Name);

    private IdentityProblem Check(IEnumerable<string> gameTypes,
        IEnumerable<(string Game, string DescriptorFile)> aliases,
        IEnumerable<(string Game, string Name, IEnumerable<string> Mods)> collections)
    {
        // These are lookup keys, not a check against the currently installed games.
        var row = 0;
        foreach (var type in gameTypes)
        {
            row++;
            if (string.IsNullOrWhiteSpace(type))
                return new("GameSettings.Type", row);
        }

        row = 0;
        foreach (var alias in aliases)
        {
            row++;
            if (string.IsNullOrWhiteSpace(alias.Game))
                return new("ModAliases.Game", row);
            if (string.IsNullOrWhiteSpace(alias.DescriptorFile))
                return new("ModAliases.DescriptorFile", row);
        }

        row = 0;
        foreach (var collection in collections)
        {
            row++;
            if (string.IsNullOrWhiteSpace(collection.Game))
                return new("ModCollection.Game", row);
            if (string.IsNullOrWhiteSpace(collection.Name))
                return new("ModCollection.Name", row);
            if (collection.Mods?.Any(string.IsNullOrWhiteSpace) == true)
                return new("ModCollection.Mods", row);
        }

        return null;
    }
}
