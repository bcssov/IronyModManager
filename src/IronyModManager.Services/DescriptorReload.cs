using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text.Json;
using System.Threading;
using IronyModManager.IO.Common;
using IronyModManager.IO.Common.Mods;
using IronyModManager.IO.Common.Readers;
using IronyModManager.Models.Common;
using IronyModManager.Parser.Common.Mod;
using IronyModManager.Services.Common;
using IronyModManager.Shared;

namespace IronyModManager.Services;

public partial class ModService
{
    private sealed record ReloadFile(string Path, IMod Before, IMod After, bool Delete, DescriptorProof Proof,
        FileAttributes Flags, byte[] Bytes, bool Locked, PhysicalSource Source);

    // A review retains only the digest. Repeat discovery and serialization under D/R
    // before comparing the exact effects. No handles survive the confirmation dialog.
    public ReloadEffects ReloadDescriptors(IGame game, ISourceCensus scan, IMod[] installed, IMod[] delete,
        string confirmation, Func<bool> current, Action<string> progress, CancellationToken token, string[] package = null,
        GameStateLockInfo revalidationLock = null)
    {
        if (!game.HasDescriptorFiles) return new("unsupported");
        var report = new ReloadEffects("refused");
        var attempted = false;
        string problem = null;
        if (scan is not SourceCensus census || delete.Any(m => m.IsVirtual || IsPatchModInternal(m))) return report;
        void Require(bool valid)
        {
            if (!valid) throw new PatchCompatibilityException();
        }
        void Check()
        {
            token.ThrowIfCancellationRequested();
            Require(current() && (revalidationLock == null ? !gameStateSafetyService.IsLocked(game) :
                gameStateSafetyService.IsCurrentRevalidation(game, revalidationLock)) && census.RootsCurrent(game));
        }

        try
        {
            using var mutex = modReadLock.Lock(token);
            Check();
            var guard = new PatchCompatibility();
            var json = game.ModDescriptorType != ModDescriptorType.DescriptorMod;
            var directory = Path.Combine(game.UserDirectory, json ? Shared.Constants.JsonModDirectory : Shared.Constants.ModDirectory);
            var comparer = OperatingSystem.IsWindows() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal;
            var workshop = (game.WorkshopDirectory ?? []).Where(x => !string.IsNullOrWhiteSpace(x)).ToArray();
            var args = new ModParserArgs { BaseSteamDirectory = game.BaseSteamGameDirectory,
                IsProton = !string.IsNullOrWhiteSpace(game.LinuxProtonVersion), SteamAppId = game.SteamAppId };
            var roots = new[] { directory, Path.Combine(game.UserDirectory, Shared.Constants.ModDirectory), GetModDirectoryRootPath(game) }
                .Distinct(comparer).Select(x => new PatchTarget(x, null, GameData: game.UserDirectory)).ToArray();
            using var scope = guard.Acquire(roots);
            var sources = new List<IModInstallationResult>();
            var discovered = new HashSet<string>(StringComparer.Ordinal);
            void Discover(string root, ModSource kind)
            {
                Check();
                var probe = Reader.ProbeModSource(root);
                Require(probe.Present);
                // Two names of one folder hold the same mods.
                if (!discovered.Add(probe.Identity)) return;
                guard.VerifyDescriptorSource(root);
                sources.AddRange(GetAllModDescriptors(root, kind, game.ModDescriptorType, game.Type, args, true));
                Require(sources.Count <= 50000);
            }
            Discover(Path.Combine(game.UserDirectory, Shared.Constants.ModDirectory), ModSource.Local);
            if (!string.IsNullOrWhiteSpace(game.CustomModDirectory)) Discover(GetModDirectoryRootPath(game), ModSource.Local);
            if (package == null) foreach (var root in workshop) Discover(root, ModSource.Steam);
            else
            {
                var wanted = package.Select(PatchCompatibility.Physical).ToHashSet(comparer);
                sources.RemoveAll(x => x.Mod == null || !wanted.Contains(PatchCompatibility.Physical(x.Mod.FullPath)));
                Require(sources.Count == package.Length && wanted.SetEquals(sources.Select(x => PatchCompatibility.Physical(x.Mod.FullPath))));
            }

            string PathOf(IMod mod)
            {
                var path = ResolveRefreshDescriptor(game, mod);
                Require(Path.GetExtension(path).Equals(json ? Shared.Constants.JsonExtension : Shared.Constants.ModExtension,
                    StringComparison.OrdinalIgnoreCase));
                return path;
            }
            var old = installed.ToDictionary(PathOf, comparer);
            var remove = delete.Select(PathOf).ToHashSet(comparer);
            Require(remove.Count == delete.Length);
            var actual = Reader.DescriptorInventory(directory) ?? throw new IOException();
            Require(census.RegisteredNames.SequenceEqual(actual.Select(i => i.FileName).Order(StringComparer.Ordinal)));
            var live = actual.ToDictionary(x => Path.Combine(directory, x.FileName), comparer);
            foreach (var (path, mod) in old)
                Require(live.TryGetValue(path, out var item) && census.Proofs.TryGetValue(mod, out var proof) &&
                    proof == item.DescriptorProof);

            var writes = new Dictionary<string, IMod>(comparer);
            var unchanged = 0;
            foreach (var group in sources.GroupBy(x => x.ParentDirectory)
                .SelectMany(g => g.Where(x => !x.IsFile || g.All(y => y.IsFile)))
                .Where(x => x.Mod != null).GroupBy(x => PathOf(x.Mod), comparer))
            {
                token.ThrowIfCancellationRequested();
                var path = group.Key;
                old.TryGetValue(path, out var before);
                if (package != null) Require(before == null && !live.ContainsKey(path));
                // The display catalog intentionally omits dependencies, replace_path,
                // user_dir and JSON IDs. Compare against freshly parsed definitions.
                IMod existing = null;
                if (before != null && !remove.Contains(path))
                {
                    existing = Mapper.Map<IMod>(ModParser.Parse(live[path].Content, MapDescriptorModType(game.ModDescriptorType), args));
                    existing.Name ??= string.Empty;
                    existing.Version ??= string.Empty;
                    existing.DescriptorFile = before.DescriptorFile;
                }
                var choices = group.Where(x => !AreModDefinitionsEquivalent(existing, x.Mod)).ToArray();
                if (choices.Length == 0) { unchanged++; continue; }
                var first = choices.Where(x => workshop.Length > 0 && x.Path.StartsWith(
                    Path.TrimEndingDirectorySeparator(workshop[0]) + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase)).ToArray();
                var candidate = (first.Length == 0 ? choices : first).Single().Mod;
                if (IsPatchModInternal(candidate)) continue;
                Require(before == null || !IsPatchModInternal(before) && (!before.IsValid || comparer.Equals(before.FullPath, candidate.FullPath) ||
                    comparer.Equals(PatchCompatibility.Physical(before.FullPath), PatchCompatibility.Physical(candidate.FullPath))));
                writes.Add(path, candidate);
            }

            if (package != null) Require(writes.Count == package.Length);
            var affected = delete.Concat(writes.Values).Concat(writes.Keys.Where(old.ContainsKey).Select(k => old[k])).ToArray();
            var targets = GetDescriptorPatchTargets(game, affected).ToList();
            if (json)
                targets.AddRange(GuardStoredPatchLeaves(affected.Select(m => new PatchTarget(directory,
                    Path.GetFileNameWithoutExtension(m.DescriptorFile), GameData: game.UserDirectory))));
            Require(!targets.Any(t => t.RequireAbsent));
            using var lease = targets.Count == 0 ? null : guard.AcquireDescriptorRoots(targets, token);
            Check();
            foreach (var parent in targets.Select(t => t.Root).Distinct(comparer)) guard.VerifyDescriptorSource(parent);
            var files = new List<ReloadFile>();
            long bytes = 0;
            foreach (var path in remove.Union(writes.Keys, comparer).Order(StringComparer.Ordinal))
            {
                token.ThrowIfCancellationRequested();
                guard.VerifyDescriptorEntry(path);
                old.TryGetValue(path, out var before);
                writes.TryGetValue(path, out var after);
                DescriptorProof proof = null;
                FileAttributes flags = 0;
                if (before == null) DescriptorPin.RequireAbsent(path);
                else
                {
                    Require(!before.IsValid || census.IsCurrent(before));
                    guard.VerifyDescriptorSource(before.FullPath);
                    proof = census.Proofs[before];
                    using var pin = proof.Pin(path);
                    flags = pin.Attributes;
                }
                byte[] content = null;
                PhysicalSource source = default;
                if (after != null)
                {
                    guard.VerifyDescriptorSource(after.FullPath);
                    source = Reader.ProbeModSource(after.FullPath);
                    Require(source.Present);
                    using var buffer = new MemoryStream();
                    Require(ModWriter.WriteDescriptorToStreamAsync(new ModWriterParameters
                    {
                        Mod = after, DescriptorType = MapDescriptorType(game.ModDescriptorType)
                    }, buffer).GetAwaiter().GetResult());
                    bytes += buffer.Length;
                    Require(buffer.Length is > 0 and <= 4194304 && bytes <= 67108864);
                    content = buffer.ToArray();
                }
                files.Add(new(path, before, after, remove.Contains(path), proof, flags, content,
                    flags.HasFlag(FileAttributes.ReadOnly) || after != null && CheckIfModShouldBeLocked(game, after), source));
            }

            Check();
            var evidence = Convert.ToHexString(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(files.Select(f => new
            {
                f.Path, f.Proof, f.Flags, f.Delete, f.Locked, f.Source, f.After?.FullPath,
                Output = f.Bytes == null ? null : Convert.ToHexString(SHA256.HashData(f.Bytes))
            }))));
            var create = files.Count(f => f.After != null && (f.Before == null || f.Delete));
            report = new("planned", evidence, remove.Count, create, writes.Count - create,
                files.Count(f => f.Delete && f.After == null), Unchanged: unchanged,
                Losses: files.Where(f => f.Delete && f.After == null).Select(f => Path.GetFileName(f.Path)).ToArray());
            if (confirmation == null) return report;
            if (confirmation != evidence) return new("stale");

            void Validate(ReloadFile file)
            {
                problem = Path.GetFileName(file.Path);
                Check();
                guard.VerifyDescriptorEntry(file.Path);
                if (file.Before != null)
                {
                    guard.VerifyAttributeSource(file.Before.FullPath);
                    Require(!file.Before.IsValid || census.IsCurrent(file.Before));
                }
                if (file.After != null)
                {
                    guard.VerifyAttributeSource(file.After.FullPath);
                    Require(Reader.ProbeModSource(file.After.FullPath) == file.Source);
                }
                token.ThrowIfCancellationRequested();
            }

            if (remove.Count > 0) progress("deleting");
            foreach (var file in files.Where(f => f.Delete))
            {
                Validate(file);
                attempted = true;
                DescriptorPin.Remove(file.Path, file.Proof, file.Flags);
                report = report with { Deleted = report.Deleted + 1 };
                attempted = false;
            }
            progress("installing");
            foreach (var file in files.Where(f => f.After != null))
            {
                Validate(file);
                attempted = true;
                var prior = file.Delete ? null : file.Proof;
                DescriptorPin.Publish(file.Path, prior, file.Flags, file.Bytes, file.Locked);
                report = prior == null ? report with { Created = report.Created + 1 } : report with { Updated = report.Updated + 1 };
                attempted = false;
            }
            return report with { Status = report.WithoutReplacement == 0 ? "complete" : "missing" };
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested)
        {
            return report with { Status = "cancelled" };
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            logger.Error(ex);
            // The guard wraps an access failure of its own files. Those are written, so writing failed there.
            GameStateLockReason? AccessFailure(Exception error) =>
                error is PatchCompatibilityException ? fileSystemStateProbe.IsFileSystemAccessFailure(error.InnerException) ? GameStateLockReason.WriteAccessFailure : null :
                !fileSystemStateProbe.IsFileSystemAccessFailure(error) ? null :
                report.Status == "planned" ? GameStateLockReason.WriteAccessFailure : GameStateLockReason.DiscoveryUnavailable;
            return report with { Status = attempted ? "uncertain" : report.Status == "planned" ? "failed" : "refused",
                Problem = problem, AccessFailure = AccessFailure(ex) };
        }
    }
}
