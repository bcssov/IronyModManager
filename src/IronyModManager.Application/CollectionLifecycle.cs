using System;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text.Json.Serialization;
using System.Threading;
using IronyModManager.Models.Common;

namespace IronyModManager.Application;

public sealed record CollectionEdit(
    [property: JsonRequired] Guid Attempt,
    [property: JsonRequired] Guid WorkspaceId,
    [property: JsonRequired] string Stamp,
    [property: JsonRequired] string GameId,
    [property: JsonRequired] Guid Revision,
    [property: JsonRequired] string ActiveId,
    [property: JsonRequired] string CollectionId,
    [property: JsonRequired] string Operation,
    [property: JsonRequired] string Name);

public sealed record CollectionEditResult(CollectionEdit Command, string Status, Guid? Revision = null,
    string ActiveId = null, string TargetId = null);

public sealed partial class GameWorkspace
{
    private bool recoveryRequired;

    public void RecoverCollectionWork(string profile)
    {
        lock (selectionLock)
        {
            var work = new CollectionPatchWork(profile);
            if (!work.Pending) return;
            var game = games.GetSelected();
            if (game == null || safety.IsLocked(game)) throw new IOException("Collection recovery requires the original game.");
            work.Recover(game, collections.GetAll(), (id, key, path) => ExclusivePatch(game, id, key, path));
        }
    }

    private bool ExclusivePatch(IGame game, string id, string key, string path)
    {
        var owners = collections.CollectionLinks().Where(c =>
            (c.Id != id || c.Game != game.Type) && string.Equals(c.Patch, key, StringComparison.OrdinalIgnoreCase) ||
            string.Equals(c.Merge, key, StringComparison.OrdinalIgnoreCase)).ToArray();
        if (owners.Length == 0) return true;
        var catalog = games.GetWorkspaceGames();
        foreach (var owner in owners)
        {
            if (owner.Game == game.Type) return false;
            var other = catalog.Games.FirstOrDefault(e => e.Game.Type == owner.Game)?.Game;
            if (other == null || string.IsNullOrEmpty(other.UserDirectory)) return false;
            var parent = Path.GetDirectoryName(path);
            foreach (var root in new[] { Path.Combine(other.UserDirectory, "mod"), other.CustomModDirectory })
            {
                if (string.IsNullOrWhiteSpace(root)) continue;
                if (!Path.IsPathFullyQualified(root)) return false;
                var directory = new DirectoryInfo(root);
                if (string.Equals(Path.TrimEndingDirectorySeparator(directory.FullName), parent, StringComparison.OrdinalIgnoreCase))
                    return false;
                for (var current = directory; current != null; current = current.Parent)
                    if (current.LinkTarget != null) return false;
            }
        }
        return true;
    }

    public CollectionEditResult EditCollection(CollectionEdit command, DiscoveryRoot root, string profile,
        Action beginCommit, CancellationToken token)
    {
        lock (selectionLock)
        {
            try
            {
                var result = EditCore(command, root, profile, beginCommit, token);
                if (!recoveryRequired) return result;
                return new(command, result.Status == "changed" ? "cleanup" : "recovery");
            }
            catch (OperationCanceledException) when (recoveryRequired) { return new(command, "recovery"); }
        }
    }

    public bool RecoveryRequired => recoveryRequired;

    private CollectionEditResult EditCore(CollectionEdit command, DiscoveryRoot root, string profile,
        Action beginCommit, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        if (command.Attempt == Guid.Empty || command.WorkspaceId == Guid.Empty || command.Revision == Guid.Empty ||
            !ValidId(command.Stamp) || command.GameId is not { Length: > 0 and <= 64 } ||
            command.ActiveId != null && !ValidId(command.ActiveId) ||
            command.CollectionId != null && !ValidId(command.CollectionId) ||
            command.Operation is not ("create" or "rename" or "duplicate" or "delete") ||
            command.Operation != "create" && command.CollectionId == null ||
            (command.Operation is "create" or "rename") != (command.Name != null) || command.Name?.Length > 256)
            throw new DiscoveryException("invalid", "Invalid collection edit.");

        lock (selectionLock)
        {
            if (recoveryRequired) return new(command, "recovery");
            var context = Context(root, out var game);
            if (game == null || workspaceId != command.WorkspaceId || game.Abrv != command.GameId ||
                context.Stamp != command.Stamp || library?.Stamp != command.Stamp ||
                library.Revision != command.Revision || library.Active?.Info.Id != command.ActiveId)
                return new(command, "stale");

            var entries = library.Entries;
            var index = Array.FindIndex(entries, e => e.Info.Id == command.CollectionId);
            if (command.CollectionId != null && index < 0) return new(command, "stale");
            var source = index < 0 ? null : entries[index].Model;
            var name = command.Name?.Trim();
            if (name != null && (name.Length == 0 || name.Any(char.IsControl))) return new(command, "invalidName");
            if (command.Operation == "rename" && name == source.Name)
                return new(command, "unchanged", library.Revision, command.ActiveId, command.CollectionId);
            var names = entries.Select(e => e.Model.Name.Trim()).ToHashSet(StringComparer.OrdinalIgnoreCase);
            if (command.Operation == "duplicate")
            {
                var suffix = 1;
                do name = $"{source.Name.Trim()} ({suffix++})"; while (names.Contains(name));
            }
            else if (name != null && entries.Any(e => (command.Operation != "rename" || e.Model != source) &&
                string.Equals(e.Model.Name.Trim(), name, StringComparison.OrdinalIgnoreCase))) return new(command, "collision");

            var newId = Convert.ToHexString(RandomNumberGenerator.GetBytes(32));
            var newPatch = CollectionPatch.Prefix + Guid.NewGuid().ToString("N");
            var work = new CollectionPatchWork(profile);
            var committed = false;
            string checkedKey = null;
            string location = null;
            try
            {
                if (command.Operation is "duplicate" or "delete")
                {
                    var key = CollectionPatch.Leaf(source);
                    if (entries.Any(e => e.Model != source && string.Equals(CollectionPatch.Leaf(e.Model), key,
                        StringComparison.OrdinalIgnoreCase))) return new(command, "blocked");
                    if (context.OverrideDirectory != null) return new(command, "unavailable");
                    checkedKey = key;
                    location = work.Find(game, key);
                    if (location != null)
                    {
                        if (safety.IsLocked(game) || !ExclusivePatch(game, source.CollectionId, checkedKey, location)) return new(command, "blocked");
                        work.Prepare(game, location, command.Operation == "delete" ? null : newPatch,
                            command.Operation == "delete" ? source.CollectionId : newId, token);
                    }
                }

                var next = collections.EditStoredCollections(game.Type,
                    entries.Select(e => (e.Info.Id, e.Model.Name, e.Info.Selected)).ToArray(), index,
                    command.Operation, name, newId, newPatch, () =>
                    {
                        token.ThrowIfCancellationRequested();
                        if (Context(root, out _).Stamp != command.Stamp || library?.Revision != command.Revision)
                            throw new DiscoveryException("expired", "Collection context changed.");
                        if (checkedKey != null && work.Find(game, checkedKey) != location ||
                            work.Prepared && (safety.IsLocked(game) || !ExclusivePatch(game, source.CollectionId, checkedKey, location)))
                            throw new IOException("Patch ownership changed.");
                        beginCommit();
                        work.Publish();
                    });
                if (next == null) return new(command, "stale");
                committed = true;
                projection = null;
                library = BuildLibrary(next, command.Stamp, root, CancellationToken.None);
                var target = command.Operation switch
                {
                    "delete" => library.Active?.Info.Id,
                    "rename" => command.CollectionId,
                    _ => newId
                };
                return new(command, "changed", library.Revision, library.Active?.Info.Id, target);
            }
            catch (DiscoveryException) { return new(command, "stale"); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException or System.Text.Json.JsonException)
            {
                return new(command, work.Admitted ? "failed" : "unavailable");
            }
            finally
            {
                if (!work.Finish(committed)) recoveryRequired = true;
            }
        }
    }
}
