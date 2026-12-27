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
        // The mod, or else the folder, that a refusal names. A failed guard means that Irony must not change it.
        string subject = null, reason = null;
        var duplicates = new List<DuplicateMod>();
        var skipped = new List<string>();
        InstallNote Note() => reason == null && skipped.Count == 0 && duplicates.Count == 0 ? null :
            new(reason != null ? Short(subject) : skipped.Count > 0 ? Short(string.Join(", ", skipped)) : null,
                reason ?? (skipped.Count > 0 ? "protected" : null), duplicates.Take(50).ToArray(), duplicates.Count);
        static string Short(string text) => text is { Length: > 512 } ? text[..512] : text;
        if (scan is not SourceCensus census) return report with { Note = new(Reason: "changed") };
        if (delete.FirstOrDefault(m => m.IsVirtual || IsPatchModInternal(m)) is { } fixture) return report with { Note = new(Short(fixture.Name), "protected") };
        void Require(bool valid, string why = "changed")
        {
            if (valid) return;
            reason ??= why;
            throw new PatchCompatibilityException();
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
            subject = directory;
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
                subject = root;
                var probe = Reader.ProbeModSource(root);
                Require(probe.Present);
                // Two names of one folder hold the same mods.
                if (!discovered.Add(probe.Identity)) return;
                guard.VerifyDescriptorSource(root);
                // The folders are read in parallel. Sorted, the first one found is always the same.
                sources.AddRange(GetAllModDescriptors(root, kind, game.ModDescriptorType, game.Type, args, true).OrderBy(x => x.Path, StringComparer.Ordinal));
                Require(sources.Count <= 50000, "blocked");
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
                subject = Subject(mod);
                var path = ResolveRefreshDescriptor(game, mod);
                Require(Path.GetExtension(path).Equals(json ? Shared.Constants.JsonExtension : Shared.Constants.ModExtension,
                    StringComparison.OrdinalIgnoreCase), "blocked");
                return path;
            }
            string Subject(IMod mod) => string.IsNullOrWhiteSpace(mod.Name) ? Path.GetFileName(mod.DescriptorFile) : mod.Name;
            bool Same(string left, string right) => comparer.Equals(left, right) ||
                comparer.Equals(PatchCompatibility.Physical(left), PatchCompatibility.Physical(right));
            var old = installed.ToDictionary(PathOf, comparer);
            var remove = delete.Select(PathOf).ToHashSet(comparer);
            subject = directory;
            Require(remove.Count == delete.Length);
            var actual = Reader.DescriptorInventory(directory) ?? throw new IOException();
            Require(census.RegisteredNames.SequenceEqual(actual.Select(i => i.FileName).Order(StringComparer.Ordinal)));
            var live = actual.ToDictionary(x => Path.Combine(directory, x.FileName), comparer);
            foreach (var (path, mod) in old)
            {
                subject = Subject(mod);
                Require(live.TryGetValue(path, out var item) && census.Proofs.TryGetValue(mod, out var proof) &&
                    proof == item.DescriptorProof);
            }

            // Patches are not in the list of mods. Empty and damaged files are, and are written again as in v1.
            bool OfPatch(IFileInfo file) =>
                IsPatchModInternal(ModParser.Parse(file.Content, MapDescriptorModType(game.ModDescriptorType), args).Name);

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
                // As in v1, one copy is used for a descriptor: the one in the first Workshop folder, else the first one
                // found. In v1 the choice could change with every check. Here a valid descriptor keeps its copy.
                var copies = group.Select(x => x.Mod).ToArray();
                var registered = before is { IsValid: true } ? before.FullPath : null;
                var candidate = (registered == null ? null : copies.FirstOrDefault(m => Same(registered, m.FullPath))) ??
                    group.FirstOrDefault(x => workshop.Length > 0 && x.Path.StartsWith(
                        Path.TrimEndingDirectorySeparator(workshop[0]) + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase))?.Mod ?? copies[0];
                if (IsPatchModInternal(candidate)) continue;
                subject = Subject(candidate);
                var ignored = copies.Select(m => m.FullPath).Append(registered).Where(x => x != null && !Same(x, candidate.FullPath))
                    .Distinct(comparer).ToArray();
                if (ignored.Length > 0) duplicates.Add(new(Short(subject), candidate.FullPath, ignored.Take(8).ToArray()));
                if (AreModDefinitionsEquivalent(existing, candidate)) { unchanged++; continue; }
                // The file belongs to a patch of Irony. Only this mod stays out.
                if (before != null ? IsPatchModInternal(before) : live.TryGetValue(path, out var file) && OfPatch(file)) { skipped.Add(subject); continue; }
                writes.Add(path, candidate);
            }

            if (package != null) Require(writes.Count == package.Length);
            subject = directory;
            var affected = delete.Concat(writes.Values).Concat(writes.Keys.Where(old.ContainsKey).Select(k => old[k])).ToArray();
            var targets = GetDescriptorPatchTargets(game, affected).ToList();
            if (json)
                targets.AddRange(GuardStoredPatchLeaves(affected.Select(m => new PatchTarget(directory,
                    Path.GetFileNameWithoutExtension(m.DescriptorFile), GameData: game.UserDirectory))));
            if (targets.Any(t => t.RequireAbsent))
            {
                var owner = affected.FirstOrDefault(m => GetDescriptorPatchTargets(game, [m]).Any(t => t.RequireAbsent));
                if (owner != null) subject = Subject(owner);
                Require(false, "protected");
            }
            using var lease = targets.Count == 0 ? null : guard.AcquireDescriptorRoots(targets, token);
            Check();
            foreach (var parent in targets.Select(t => t.Root).Distinct(comparer)) guard.VerifyDescriptorSource(parent);
            var files = new List<ReloadFile>();
            long bytes = 0;
            foreach (var path in remove.Union(writes.Keys, comparer).Order(StringComparer.Ordinal))
            {
                token.ThrowIfCancellationRequested();
                old.TryGetValue(path, out var before);
                writes.TryGetValue(path, out var after);
                subject = Subject(after ?? before);
                guard.VerifyDescriptorEntry(path);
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
                    }, buffer).GetAwaiter().GetResult(), "blocked");
                    bytes += buffer.Length;
                    Require(buffer.Length is > 0 and <= 4194304 && bytes <= 67108864, "blocked");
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
                Losses: files.Where(f => f.Delete && f.After == null).Select(f => Path.GetFileName(f.Path)).ToArray(), Note: Note());
            if (confirmation == null) return report;
            if (confirmation != evidence) return new("stale");

            void Validate(ReloadFile file)
            {
                problem = Path.GetFileName(file.Path);
                subject = Subject(file.After ?? file.Before);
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
            var access = AccessFailure(ex);
            reason ??= access != null || ex is IOException and not PatchCompatibilityException or UnauthorizedAccessException ? "access" : "blocked";
            return report with { Status = attempted ? "uncertain" : report.Status == "planned" ? "failed" : "refused",
                Problem = problem, Note = Note(), AccessFailure = access };
        }
    }
}
