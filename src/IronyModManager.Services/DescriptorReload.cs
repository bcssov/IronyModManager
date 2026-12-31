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

    // The folder of the descriptors, when it does not even take a new file: no permission or a read-only disk.
    // Asked only after a write failed, so nothing is tried when there is nothing to write.
    public string RefusingModFolder(IGame game)
    {
        var folder = Path.Combine(game.UserDirectory, game.ModDescriptorType == ModDescriptorType.DescriptorMod ? Shared.Constants.ModDirectory : Shared.Constants.JsonModDirectory);
        if (!Directory.Exists(folder)) return null;
        try
        {
            using var file = new FileStream(Path.Combine(folder, $".irony-{Guid.NewGuid():N}.tmp"), FileMode.CreateNew, FileAccess.Write,
                FileShare.None, 1, FileOptions.DeleteOnClose);
            return null;
        }
        catch (DirectoryNotFoundException) { return null; }
        catch (Exception ex) when (fileSystemStateProbe.IsFileSystemAccessFailure(ex))
        {
            logger.Error(ex);
            return folder;
        }
    }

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
        string subject = null, reason = null, cause = null;
        // Something has to be written, and the file system refused it.
        bool writing = false, denied = false;
        var duplicates = new List<DuplicateMod>();
        var skipped = new List<string>();
        // Only an installation that deletes nothing and has no folder to release goes on after a mod that fails.
        var eachMod = delete.Length == 0 && package == null && revalidationLock == null;
        var left = new List<SkippedMod>();
        var invalid = new List<string>();
        // Mods whose descriptor was deleted, with the file that will bring each one back, if there is one.
        var gone = new List<(IMod Mod, ReloadFile New)>();
        ReloadEffects Told(ReloadEffects effects) => gone.Count == 0 ? effects : effects with
        {
            Lost = gone.Where(x => x.New == null).Select(x => x.Mod).ToArray(),
            Unwritten = gone.Where(x => x.New != null).Select(x => x.Mod).ToArray()
        };
        InstallNote Note()
        {
            if (reason == null && skipped.Count == 0 && duplicates.Count == 0 && left.Count == 0 && invalid.Count == 0) return null;
            return new(reason != null ? Short(subject) : skipped.Count > 0 ? Short(string.Join(", ", skipped)) : null,
                reason ?? (skipped.Count > 0 ? "protected" : null), duplicates.Take(50).ToArray(), duplicates.Count,
                left.Count == 0 ? null : left.Take(50).ToArray(), left.Count,
                invalid.Count == 0 ? null : invalid.Take(50).ToArray(), invalid.Count, reason == "blocked" ? cause : null);
        }
        static string Short(string text) => text is { Length: > 512 } ? text[..512] : text;
        if (scan is not SourceCensus census) return report with { Note = new(Reason: "changed") };
        if (delete.FirstOrDefault(m => m.IsVirtual || IsPatchModInternal(m)) is { } fixture) return report with { Note = new(Short(fixture.Name), "protected") };
        void Require(bool valid, string why = "changed")
        {
            if (valid) return;
            reason ??= why;
            throw why == "blocked" ? PatchCompatibilityException.Unusable() : new PatchCompatibilityException();
        }
        void Check()
        {
            token.ThrowIfCancellationRequested();
            Require(current() && (revalidationLock == null ? !gameStateSafetyService.IsLocked(game) :
                gameStateSafetyService.IsCurrentRevalidation(game, revalidationLock)) && census.RootsCurrent(game));
        }
        // Names the mod and goes on, unless the whole installation has lost its basis.
        bool Leave(Exception error, string name)
        {
            if (!eachMod || error is OutOfMemoryException || token.IsCancellationRequested) return false;
            var why = reason ?? (IsAccess(error) ? "access" : "blocked");
            try
            {
                reason = null;
                Check();
            }
            catch (PatchCompatibilityException) { return false; }
            logger.Error(error);
            denied |= writing && why == "access";
            left.Add(new(Short(name), why, why == "blocked" ? Cause(error) : null));
            return true;
        }
        static string Cause(Exception error) => (error as PatchCompatibilityException)?.Cause;
        bool IsAccess(Exception error) => fileSystemStateProbe.IsFileSystemAccessFailure(
            error is PatchCompatibilityException ? error.InnerException : error);

        // The mods that wait to be written. A refusal of the whole installation concerns each of them.
        var waiting = new List<string>();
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
            var standard = new[] { directory, Path.Combine(game.UserDirectory, Shared.Constants.ModDirectory) };
            // As in v1, a custom folder is only read here, so missing write permission in it does not matter.
            var roots = standard.Append(GetModDirectoryRootPath(game)).Distinct(comparer)
                .Select(x => new PatchTarget(x, null, GameData: game.UserDirectory, ReadOnly: !standard.Contains(x, comparer))).ToArray();
            // Looking for new mods writes nothing, not even the files of the guard. It is taken when a mod is new.
            var looking = eachMod && confirmation == null;
            IDisposable held = null;
            Exception refused = null;
            try { held = looking ? null : guard.Acquire(roots); }
            catch (Exception ex) when (eachMod && ex is not (OutOfMemoryException or OperationCanceledException))
            {
                // Without the guard nothing is written. The read still finds out whether a mod is new, and which one.
                refused = ex;
            }
            using var scope = held;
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
                if (held != null) guard.VerifyDescriptorSource(root);
                // The folders are read in parallel. Sorted, the first one found is always the same.
                sources.AddRange(GetAllModDescriptors(root, kind, game.ModDescriptorType, game.Type, args, !eachMod, eachMod).OrderBy(x => x.Path, StringComparer.Ordinal));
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

            // A folder that went away during the read looks like many damaged mods.
            if (eachMod) Check();
            invalid.AddRange(sources.Where(x => x.Invalid).Select(x => x.Path).Distinct(comparer).Order(StringComparer.Ordinal));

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

            var failed = false;
            var writes = new Dictionary<string, IMod>(comparer);
            var unchanged = 0;
            var found = new List<(IModInstallationResult Source, string Path)>();
            foreach (var source in sources.GroupBy(x => x.ParentDirectory)
                .SelectMany(g => g.Where(x => !x.IsFile || g.All(y => y.IsFile))).Where(x => x.Mod != null))
            {
                try { found.Add((source, PathOf(source.Mod))); }
                catch (Exception ex) when (Leave(ex, Subject(source.Mod))) { }
            }
            foreach (var group in found.GroupBy(x => x.Path, x => x.Source, comparer))
            {
                token.ThrowIfCancellationRequested();
                try { Choose(group); }
                catch (Exception ex) when (Leave(ex, Subject(group.First().Mod))) { }
            }

            void Choose(IGrouping<string, IModInstallationResult> group)
            {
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
                // The copy in use cannot be read now. That is no reason to change to another one.
                if (eachMod && registered != null && invalid.Any(x => Same(registered, x))) return;
                var candidate = (registered == null ? null : copies.FirstOrDefault(m => Same(registered, m.FullPath))) ??
                    group.FirstOrDefault(x => workshop.Length > 0 && x.Path.StartsWith(
                        Path.TrimEndingDirectorySeparator(workshop[0]) + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase))?.Mod ?? copies[0];
                if (IsPatchModInternal(candidate)) return;
                subject = Subject(candidate);
                var ignored = copies.Select(m => m.FullPath).Append(registered).Where(x => x != null && !Same(x, candidate.FullPath))
                    .Distinct(comparer).ToArray();
                if (ignored.Length > 0) duplicates.Add(new(Short(subject), candidate.FullPath, ignored.Take(8).ToArray()));
                if (AreModDefinitionsEquivalent(existing, candidate)) { unchanged++; return; }
                // The file belongs to a patch of Irony. Only this mod stays out.
                if (before != null ? IsPatchModInternal(before) : live.TryGetValue(path, out var file) && OfPatch(file))
                {
                    skipped.Add(subject);
                    if (eachMod) left.Add(new(Short(subject), "protected"));
                    return;
                }
                writes.Add(path, candidate);
            }

            if (package != null) Require(writes.Count == package.Length);
            void Unprotected(params IMod[] mods) => Require(!GetDescriptorPatchTargets(game, mods).Any(t => t.RequireAbsent), "protected");
            if (eachMod)
            {
                try { Unprotected([.. writes.Values]); }
                catch (Exception ex) when (ex is not OutOfMemoryException)
                {
                    reason = null;
                    foreach (var (path, mod) in writes.ToArray())
                    {
                        try { Unprotected(mod); }
                        catch (Exception error) when (Leave(error, Subject(mod))) { writes.Remove(path); }
                    }
                }
            }
            waiting.AddRange(writes.Values.Select(Subject));
            writing = writes.Count > 0;
            subject = directory;
            if (refused != null && writes.Count > 0) System.Runtime.ExceptionServices.ExceptionDispatchInfo.Throw(refused);
            using var late = looking && writes.Count > 0 ? guard.Acquire(roots) : null;
            IEnumerable<IMod> Written(IEnumerable<string> paths) => paths.Select(p => writes[p]).Concat(paths.Where(old.ContainsKey).Select(p => old[p]));
            List<PatchTarget> Targets(IMod[] mods)
            {
                var result = GetDescriptorPatchTargets(game, mods).ToList();
                if (json)
                    result.AddRange(GuardStoredPatchLeaves(mods.Select(m => new PatchTarget(directory,
                        Path.GetFileNameWithoutExtension(m.DescriptorFile), GameData: game.UserDirectory))));
                return result;
            }
            if (eachMod && writes.Count > 1)
            {
                // One folder that Irony must not change stays out alone.
                try { using var all = guard.AcquireDescriptorRoots(Targets([.. Written(writes.Keys)]), token); }
                catch (Exception ex) when (ex is not (OutOfMemoryException or OperationCanceledException))
                {
                    foreach (var path in writes.Keys.ToArray())
                    {
                        var name = Subject(writes[path]);
                        try { using var one = guard.AcquireDescriptorRoots(Targets([.. Written([path])]), token); }
                        catch (Exception error) when (Leave(error, name))
                        {
                            writes.Remove(path);
                            waiting.Remove(name);
                        }
                    }
                }
            }
            subject = directory;
            var affected = delete.Concat(Written(writes.Keys)).ToArray();
            var targets = Targets(affected);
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
                try { Prepare(path); }
                catch (Exception ex) when (Leave(ex, subject)) { waiting.Remove(subject); }
            }

            void Prepare(string path)
            {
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
                    Require(buffer.Length is > 0 and <= 4194304 && bytes + buffer.Length <= 67108864, "blocked");
                    content = buffer.ToArray();
                    // Some descriptors never read back as they were written. The same bytes need no write.
                    if (eachMod && proof?.Digest == Convert.ToHexString(SHA256.HashData(content)))
                    {
                        unchanged++;
                        waiting.Remove(subject);
                        return;
                    }
                    bytes += buffer.Length;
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
            // A descriptor can have another name than its mod. The mod is not lost while another descriptor leads to it.
            var replaced = new Dictionary<ReloadFile, ReloadFile>(ReferenceEqualityComparer.Instance);
            var unmatched = files.Where(f => f.Delete && f.After == null).ToArray();
            if (unmatched.Length > 0)
            {
                var others = new Dictionary<string, ReloadFile>(comparer);
                void Leads(string source, ReloadFile file)
                {
                    if (string.IsNullOrWhiteSpace(source)) return;
                    others.TryAdd(source, file);
                    others.TryAdd(PatchCompatibility.Physical(source), file);
                }
                foreach (var (_, mod) in old.Where(x => x.Value.IsValid && !remove.Contains(x.Key) && !writes.ContainsKey(x.Key))) Leads(mod.FullPath, null);
                foreach (var file in files.Where(f => f.After != null)) Leads(file.After.FullPath, file);
                foreach (var file in unmatched.Where(f => f.Before.IsValid))
                    if (others.TryGetValue(file.Before.FullPath, out var other) || others.TryGetValue(PatchCompatibility.Physical(file.Before.FullPath), out other))
                        replaced.Add(file, other);
            }
            var losses = unmatched.Where(f => !replaced.ContainsKey(f)).Select(f => Path.GetFileName(f.Path)).ToArray();
            var create = files.Count(f => f.After != null && (f.Before == null || f.Delete));
            report = new("planned", evidence, remove.Count, create, files.Count(f => f.After != null) - create,
                losses.Length, Unchanged: unchanged, Losses: losses, Note: Note(),
                AccessFailure: denied ? GameStateLockReason.WriteAccessFailure : null);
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
                if (file.After != null) gone.Add((file.Before, file));
                else if (!replaced.TryGetValue(file, out var other)) gone.Add((file.Before, null));
                else if (other != null) gone.Add((file.Before, other));
                report = report with { Deleted = report.Deleted + 1 };
                attempted = false;
            }
            progress("installing");
            foreach (var file in files.Where(f => f.After != null))
            {
                try
                {
                    Validate(file);
                    attempted = true;
                    var prior = file.Delete ? null : file.Proof;
                    DescriptorPin.Publish(file.Path, prior, file.Flags, file.Bytes, file.Locked);
                    gone.RemoveAll(x => ReferenceEquals(x.New, file));
                    report = prior == null ? report with { Created = report.Created + 1 } : report with { Updated = report.Updated + 1 };
                }
                catch (Exception ex) when (Leave(ex, subject)) { failed = true; }
                attempted = false;
                waiting.Remove(subject);
            }
            // The planned note does not know the mods that failed while they were written.
            if (failed) report = report with { Note = Note(), AccessFailure = denied ? GameStateLockReason.WriteAccessFailure : null };
            return Told(report with { Status = failed ? "failed" : report.WithoutReplacement == 0 ? "complete" : "missing" });
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested)
        {
            return Told(report with { Status = "cancelled" });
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
            cause = Cause(ex);
            if (eachMod) left.AddRange(waiting.Select(name => new SkippedMod(Short(name), reason, reason == "blocked" ? cause : null)));
            return Told(report with { Status = attempted ? "uncertain" : report.Status == "planned" ? "failed" : "refused",
                Problem = problem, Note = Note(), AccessFailure = access });
        }
    }
}
