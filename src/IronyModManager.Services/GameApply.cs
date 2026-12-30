using System;
using IronyModManager.IO.Common.Platforms;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Threading;
using IronyModManager.DI;
using IronyModManager.IO.Common;
using IronyModManager.IO.Common.Mods;
using IronyModManager.IO.Common.Readers;
using IronyModManager.Models.Common;
using IronyModManager.Parser.Common.Mod;
using IronyModManager.Services.Common;
using IronyModManager.Shared;
using IronyModManager.Shared.Configuration;

namespace IronyModManager.Services;

public partial class ModService
{
    private bool LauncherBusy() => DIResolver.Get<IExternalProcessHandlerService>().IsParadoxLauncherRunningAsync().GetAwaiter().GetResult();

    public string CheckDispatch(IGame game, string mode)
    {
        if (LauncherBusy()) return "launcher";
        if (mode == "apply") return null;
        var path = game.ExecutableLocation;
        if (string.IsNullOrWhiteSpace(path) || !Path.IsPathFullyQualified(path) || !File.Exists(path) ||
            OperatingSystem.IsWindows() && !path.EndsWith(".exe", StringComparison.OrdinalIgnoreCase))
            return "executable";
        return null;
    }

    public GameRun LaunchFailure(IGame game, IModCollection active, string profile)
    {
        var work = new CollectionPatchWork(profile);
        using var lease = work.LockForRun(game);
        if (work.Pending) return new("ownership", Reason: "pending");
        if (active == null) return null;
        var path = GetPatchModDirectory(game, active);
        var probe = Reader.ProbeSource(path);
        if (probe.Kind == SourceKind.Absent) return null;
        if (probe.Kind != SourceKind.Directory) return new("ownership");
        return PatchFailure(game, active, path);
    }

    private GameRun PatchFailure(IGame game, IModCollection active, string path)
    {
        try
        {
            CheckReportPatch(game, active, path);
            new PatchCompatibility().CheckReportRoot(path, true);
            return null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            logger.Error(ex);
            return ex is PatchMismatchException ? new("mismatch") : new("ownership", Reason: ex.Cause().Reason);
        }
    }

    public bool Dispatch(IGame game, string profile, bool resume, Func<bool> current)
    {
        var work = new CollectionPatchWork(profile);
        using var lease = work.LockForRun(game);
        if (work.Pending || !current() || CheckDispatch(game, "launch") != null) return false;
        var settings = GameService.GetLaunchSettings(game, resume);
        var steam = GameService.IsSteamGame(settings);
        if (steam)
            DIResolver.Get<IExternalProcessHandlerService>().LaunchSteamAsync(game, GameService.IsFlatpakSteamGame(settings))
                .GetAwaiter().GetResult();
        if (!current() || LauncherBusy()) return false;
        return DIResolver.Get<IGameProcess>().Start(game, settings.ExecutableLocation, settings.LaunchArguments);
    }

    public GameRun ApplyOrder(IGame game, IModCollection active, IMod[] enabled, IMod[] installed,
        string profile, Func<bool> current, Action commit, Action<string> phase, CancellationToken token)
    {
        var result = new GameRun("failed");
        var work = new CollectionPatchWork(profile);
        var publishing = false;
        var retry = new FileRetry(token);
        var folder = GetModDirectoryRootPath(game);
        try
        {
            using var lease = work.LockForRun(game);
            folder = game.UserDirectory;
            if (work.Pending || !current()) return new("stale");
            var type = MapDescriptorType(game.ModDescriptorType);
            var ids = enabled.Select(m => m.DescriptorFile).ToHashSet(StringComparer.Ordinal);
            var order = new ModWriterParameters
            {
                RootDirectory = game.UserDirectory, DescriptorType = type, EnabledMods = enabled,
                OtherMods = installed.Where(m => !ids.Contains(m.DescriptorFile)).ToArray()
            };
            var leaf = CollectionPatch.Leaf(active);
            var path = GetPatchModDirectory(game, active);
            var probe = Reader.ProbeSource(path);
            Action publishPatch = null;
            IMod patch = null;
            var include = false;
            if (probe.Kind != SourceKind.Absent)
            {
                if (probe.Kind != SourceKind.Directory) return new("ownership");
                if (PatchFailure(game, active, path) is { } refused) return refused;
                if (ModWriter.ModDirectoryExists(new ModWriterParameters { RootDirectory = path }))
                {
                    patch = GeneratePatchModDescriptor(installed, game, leaf);
                    include = active.PatchModEnabled && enabled.Length > 0;
                    if (include) order.TopPriorityMods = [patch];
                    var external = Path.Combine(game.UserDirectory, patch.DescriptorFile);
                    var inner = Path.Combine(path, type == DescriptorType.DescriptorMod ?
                        Shared.Constants.DescriptorFile : Shared.Constants.DescriptorJsonMetadata);
                    // Without descriptor files the game loads the patch by its folder.
                    var outside = game.HasDescriptorFiles ? PrepareRegistration(external, false) : null;
                    var inside = include ? PrepareRegistration(inner, true) : null;
                    publishPatch = () =>
                    {
                        CheckReportPatch(game, active, path);
                        inside?.Invoke();
                        outside?.Invoke();
                    };
                }
            }
            else if (game.HasDescriptorFiles && Directory.Exists(Path.GetDirectoryName(path)))
            {
                // As in v1, the registration of a patch whose folder is gone is removed.
                // A file that is not proven to be that registration stays.
                patch = GeneratePatchModDescriptor(installed, game, leaf);
                Action leftover = null;
                try { leftover = PrepareRegistration(Path.Combine(game.UserDirectory, patch.DescriptorFile), false); }
                catch (IOException ex) when (!ex.IsFileFailure()) { logger.Error(ex); }
                if (leftover != null) publishPatch = () =>
                {
                    if (Reader.ProbeSource(path).Kind != SourceKind.Absent) throw new IOException();
                    leftover();
                };
            }
            ModWriter.PublishOrder(order, () =>
            {
                if (!current() || LauncherBusy()) throw new IOException();
                token.ThrowIfCancellationRequested();
                commit();
                publishing = true;
                publishPatch?.Invoke();
            }, changed => result = changed ? result with { Written = result.Written + 1 } :
                result with { Unchanged = result.Unchanged + 1 }, phase, token);
            return result with { Status = "applied", Applied = true };

            Action PrepareRegistration(string file, bool internalFile)
            {
                var parent = Path.GetDirectoryName(file);
                var guard = new PatchCompatibility();
                // The patch must be a real folder. The registration folder may be a configured link.
                void VerifyParent() => _ = internalFile ? PatchCompatibility.DirectoryId(parent) : PatchCompatibility.RootId(parent);
                if (Directory.Exists(parent)) VerifyParent();
                DescriptorProof prior = null;
                FileAttributes attributes = 0;
                if (PatchOwnership.Exists(file, false)) retry.Run(() =>
                {
                    using var stream = guard.OpenReportInput(file);
                    if (stream.Length > 4194304) throw new IOException();
                    var text = DescriptorProof.Read(file, out prior);
                    if (prior == null) throw new IOException();
                    using var pin = prior.Pin(file);
                    attributes = pin.Attributes;
                    if (!internalFile)
                    {
                        // The patch folder is already proven. After a move its registration still holds the old path.
                        var parsed = Mapper.Map<IMod>(ModParser.Parse(text.Split('\n'), MapDescriptorModType(game.ModDescriptorType), new ModParserArgs()));
                        if (parsed.Name != leaf || string.IsNullOrEmpty(parsed.FileName)) throw new IOException();
                        var target = Path.TrimEndingDirectorySeparator(Path.GetFullPath(parsed.FileName, game.UserDirectory));
                        if (Path.GetFileName(target) != leaf || probe.Kind == SourceKind.Absent && Directory.Exists(target)) throw new IOException();
                    }
                });
                // Writing into the patch needs the lock of its folder too. The other file lies in the game data.
                void Writing(Action write)
                {
                    folder = parent;
                    using var writing = internalFile ? work.Lock(game) : null;
                    result = result with { PatchChanged = true };
                    Exception refused = null;
                    // Every attempt checks the file again, so a write that already began is never repeated.
                    try
                    {
                        retry.Run(() =>
                        {
                            try { write(); }
                            catch (Exception ex) when (ex.IsFileFailure()) { refused ??= ex; throw; }
                        });
                    }
                    catch (Exception ex) when (refused != null && !ex.IsFileFailure())
                    {
                        throw new IOException(ex.Message, refused);
                    }
                    folder = game.UserDirectory;
                }
                if (!include) return () =>
                {
                    if (prior != null) Writing(() => DescriptorPin.Remove(file, prior, attributes));
                };
                using var buffer = new MemoryStream();
                if (!ModWriter.WriteDescriptorToStreamAsync(new ModWriterParameters { Mod = patch, DescriptorType = type },
                        buffer, internalFile).GetAwaiter().GetResult()) throw new IOException();
                var bytes = buffer.ToArray();
                var locked = !internalFile || attributes.HasFlag(FileAttributes.ReadOnly);
                return () =>
                {
                    if (prior != null)
                    {
                        using var pin = retry.Run(() => prior.Pin(file));
                        if (pin.Attributes != attributes) throw new IOException();
                        if (prior.Digest == Convert.ToHexString(SHA256.HashData(bytes)) &&
                            locked == attributes.HasFlag(FileAttributes.ReadOnly)) return;
                    }
                    Writing(() =>
                    {
                        if (internalFile) Directory.CreateDirectory(parent);
                        VerifyParent();
                        DescriptorPin.Publish(file, prior, attributes, bytes, locked);
                    });
                };
            }
        }
        catch (OperationCanceledException) when (!publishing) { return new("cancelled"); }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            logger.Error(ex);
            // As in v1, a file that cannot be written locks the game.
            var locked = ex.IsFileFailure();
            if (locked) gameStateSafetyService.Lock(game, GameStateLockReason.WriteAccessFailure, folder, ex);
            return result with { Status = result.Written > 0 || result.PatchChanged ? "partial" : "failed", Locked = locked };
        }
    }
}
