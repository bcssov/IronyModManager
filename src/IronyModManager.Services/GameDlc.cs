using System;
using System.IO;
using System.Linq;
using System.Threading;
using IronyModManager.DI;
using IronyModManager.IO.Common;
using IronyModManager.IO.Common.DLC;
using IronyModManager.Models.Common;
using IronyModManager.Parser.Common.DLC;
using IronyModManager.Services.Common;
using IronyModManager.Services.Resolver;
using IronyModManager.Shared.Models;

namespace IronyModManager.Services;

public partial class ModService
{
    public DlcReview ReviewDlc(IGame game, string profile, string expected, bool[] enabled,
        Func<bool> current, Action commit, CancellationToken token)
    {
        var publishing = false;
        var writing = false;
        try
        {
            if (string.IsNullOrWhiteSpace(game.ExecutableLocation) || !Path.IsPathFullyQualified(game.ExecutableLocation))
                return new("unavailable");
            var resolver = new GameRootPathResolver();
            string DirectoryRoot()
            {
                var root = resolver.GetPath(game);
                return root == null ? null : Path.Combine(root, game.DLCContainer ?? "");
            }
            var root = DirectoryRoot();
            if (root == null) return new("unavailable");
            var work = new CollectionPatchWork(profile);
            using var lease = work.LockForRun(game);
            if (work.Pending || !current()) return new("stale");
            var io = DIResolver.Get<IDLCExporter>();
            var parser = DIResolver.Get<IDLCParser>();
            var source = io.Discover(root, token);
            var parameters = new DLCParameters
            {
                RootPath = game.UserDirectory, DescriptorType = MapDescriptorType(game.ModDescriptorType)
            };
            var state = io.Observe(parameters);
            var evidence = source.Digest + ":" + state.Digest;
            if (expected != null && expected != evidence) return new("stale");
            string Key(IDLCObject d) => parameters.DescriptorType == DescriptorType.DescriptorMod ? d.Path : d.AppId;
            var all = source.Files.Select(f =>
            {
                token.ThrowIfCancellationRequested();
                return parser.Parse(f.Path, f.Lines, MapDescriptorModType(game.ModDescriptorType));
            }).ToArray();
            var hidden = all.Where(x => !x.IsVisible).Select(Key).ToHashSet(StringComparer.OrdinalIgnoreCase);
            var rows = all.Where(x => x.IsVisible).OrderBy(x => x.Name).ToArray();
            if (rows.Any(x => hidden.Contains(Key(x)))) return new("invalid");
            if (rows.Length == 0) return new("empty");
            if (rows.Any(x => string.IsNullOrWhiteSpace(x.Name) || string.IsNullOrWhiteSpace(Key(x))) ||
                rows.Sum(x => (long)x.Name.Length) > 60000) return new("invalid");
            DlcRow[] Project(DlcState snapshot)
            {
                var disabled = snapshot.Disabled.ToHashSet(StringComparer.OrdinalIgnoreCase);
                return rows.Select(d => new DlcRow(d.Name, !disabled.Contains(Key(d)))).ToArray();
            }
            var original = Project(state);
            if (enabled == null) return new("ready", evidence, original);
            if (enabled.Length != rows.Length || expected == null) return new("stale");
            if (enabled.SequenceEqual(original.Select(x => x.Enabled))) return new("unchanged", evidence, original);
            if (rows.Select((item, index) => (Key: Key(item), Enabled: enabled[index]))
                .GroupBy(x => x.Key, StringComparer.OrdinalIgnoreCase).Any(g => g.Any(x => x.Enabled != g.First().Enabled)))
                return new("invalid");
            if (LauncherBusy()) return new("launcher");
            parameters.DLC = rows.Where((_, i) => !enabled[i]).ToArray();
            writing = true;
            io.Publish(parameters, state.Digest, rows.Select(Key).ToArray(), () =>
            {
                if (DirectoryRoot() != root || io.Discover(root, token).Digest != source.Digest ||
                    work.Pending || !current() || LauncherBusy()) throw new IOException();
                token.ThrowIfCancellationRequested();
                commit();
                publishing = true;
            });
            writing = false;
            var after = io.Observe(parameters);
            var actual = Project(after);
            if (!enabled.SequenceEqual(actual.Select(x => x.Enabled))) return new("unconfirmed");
            return new("saved", source.Digest + ":" + after.Digest, actual);
        }
        catch (OperationCanceledException) { return new("cancelled"); }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            logger.Error(ex);
            // As in v1, a file that cannot be written locks the game.
            var locked = writing && ex.IsFileFailure();
            if (locked) gameStateSafetyService.Lock(game, GameStateLockReason.WriteAccessFailure, game.UserDirectory, ex);
            return new(publishing ? "unconfirmed" : enabled == null ? "invalid" : "failed", Locked: locked);
        }
    }
}
