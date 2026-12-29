using System;
using System.Linq;
using System.Text.Json.Serialization;
using System.Threading;
using System.Threading.Tasks;
using IronyModManager.Models.Common;
using IronyModManager.Services.Common;

namespace IronyModManager.Application;

public sealed record ModRegistration([property: JsonRequired] Guid WorkspaceId, [property: JsonRequired] string Stamp,
    [property: JsonRequired] string GameId, [property: JsonRequired] long Scan);

// Unchanged: nothing is new and nothing was written. Changed: a new scan replaces the list.
public sealed record RegistrationReport(string Status,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] InstallNote Note = null);

public sealed partial class GameWorkspace
{
    // V1 adds new mods after each change of the collection too. The change itself is already done and does not wait
    // for this. The list, the collection and its Undo history stay as they are when nothing is new.
    public async Task<RegistrationReport> RegisterAsync(ModRegistration command, DiscoveryRoot root, Action beginCommit, CancellationToken token)
    {
        if (command == null || command.WorkspaceId == Guid.Empty || command.Scan <= 0 || !ValidId(command.Stamp) ||
            command.GameId is not { Length: > 0 and <= 64 })
            throw new DiscoveryException("invalid", "Invalid mod registration.");
        IGame game;
        InstalledDataset dataset;
        InstallNote note = null;
        var locked = false;
        bool Current() => installed == dataset && !reconciling && dataset is { Authoritative: true, LockReason: null, Plan: not null };
        lock (selectionLock)
        {
            var context = Context(root, out game);
            dataset = installed;
            if (catalogProfile == null || !Current() || command.WorkspaceId != workspaceId || game?.Abrv != command.GameId ||
                command.Stamp != context.Stamp || dataset.Revision != command.Scan || !dataset.IsGame(command.GameId) ||
                safety.IsLocked(game)) return new("stale");
            RequireCurrentSources(dataset, game, root);
            if (game.HasDescriptorFiles)
            {
                ReloadEffects Install(string evidence, Func<bool> current) => mods.ReloadDescriptors(game, dataset.Plan,
                    dataset.Mods.ToArray(), [], evidence, current, _ => { }, token);
                var effects = Install(null, Current);
                token.ThrowIfCancellationRequested();
                note = Quiet(effects.Note);
                if (effects.Status == "planned" && effects.Create + effects.Update > 0)
                {
                    beginCommit();
                    reconciling = true;
                    effects = Install(effects.Evidence, () => installed == dataset);
                    note = effects.Note;
                }
                locked = LockRefusingFolder(game, effects);
                if (!locked && effects.Status == "planned") return new("unchanged", note);
            }
        }

        // These games have no descriptor files. Only a read shows whether a mod is new.
        if (!game.HasDescriptorFiles)
        {
            var scan = await mods.InspectCatalogAsync(game, catalogProfile, false, token);
            if (scan.IsAuthoritative && dataset.Matches(scan.Mods)) return new("unchanged");
        }

        // Written files need a new scan. So does a refusal, because it may come from a source that is gone.
        try
        {
            var snapshot = await InspectAsync(command.GameId, true, root, CancellationToken.None, recheck: locked, replacing: command.Scan);
            if (snapshot.LockReason != null) return new("changed");
            if (snapshot.Discovery?.Authoritative == true) return new("changed", note);
        }
        catch (Exception ex) when (ex is not OutOfMemoryException) { }
        // The old list is gone and the new one could not be read. The desktop has to read it again.
        return new("recovery", note);
    }

    private sealed partial class InstalledDataset
    {
        public bool Matches(System.Collections.Generic.IEnumerable<IMod> other)
        {
            static string Key(IMod m) => string.Join('\0', m.DescriptorFile, m.FullPath, m.Name, m.Version, m.ModVersion, m.IsValid, m.RemoteId);
            return Mods.Select(Key).Order(StringComparer.Ordinal).SequenceEqual(other.Select(Key).Order(StringComparer.Ordinal));
        }
    }
}
