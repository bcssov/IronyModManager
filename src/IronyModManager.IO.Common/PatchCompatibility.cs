using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using IronyModManager.Shared;

namespace IronyModManager.IO.Common;

public readonly record struct PatchTarget(string Root, string Leaf, bool OptionalRoot = false, bool InspectTree = false, string GameData = null, bool ProvisionStandard = false, bool RequireAbsent = false, bool Source = false, bool ReadOnly = false)
{
    public PatchTarget(string directory) : this(Path.GetDirectoryName(Path.TrimEndingDirectorySeparator(directory)),
        Path.GetFileName(Path.TrimEndingDirectorySeparator(directory))) { }
}

// Shared scope for a workflow and its lower-level operations on the same physical roots.
public sealed class PatchCompatibility
{
    public const string GameDirectory = ".irony-game-v1";
    public const string OwnershipDirectory = ".irony-ownership-v1";
    public const string LockFile = "guard.lock";
    public const string PendingFile = "pending.json";
    public const string OwnerFile = "owner.json";
    public const string EmbeddedFile = ".irony-patch.json";
    public const string PatchIdentity = "irony-v2-patch";

    private static readonly AsyncLocal<Lease> active = new();

    public IDisposable Acquire(params PatchTarget[] targets) => Acquire(targets, false);

    // Only the ownership coordinator may inspect pending evidence under a held lock.
    internal IDisposable Coordinate(PatchTarget[] targets) => Acquire(targets, true);

    public IDisposable TryAcquireForStandardProvisioning(Func<bool> ownsProvisioning, params PatchTarget[] targets)
    {
        ArgumentNullException.ThrowIfNull(ownsProvisioning);
        if (!ownsProvisioning()) return null;
        return Acquire(targets, false, ownsProvisioning);
    }

    private IDisposable Acquire(PatchTarget[] targets, bool recover, Func<bool> ownsProvisioning = null)
    {
        try
        {
            var resolved = targets.Select(Normalize).ToArray();
            var gameRoots = GetRoots(resolved.Where(target => target.GameData != null).Select(target => target.GameData));
            var current = active.Value;
            if (current != null)
            {
                if (current.Disposed || gameRoots.Values.Any(identity => !current.GameRoots.ContainsValue(identity)))
                {
                    throw new PatchCompatibilityException();
                }
                Recheck(resolved, current.Roots, allowHeldAlias: true, recover: recover);
                // A folder that is only read can be held without a lock. That never allows a write into it.
                if (current.Unlocked.Count > 0 && resolved.Any(target => !target.ReadOnly && CheckPath(target.Root, target.OptionalRoot) &&
                    current.Unlocked.Contains(PatchRootLock.IdentifyDirectory(target.Root))))
                {
                    throw new PatchCompatibilityException(new UnauthorizedAccessException());
                }
                return current.Borrow();
            }

            var lease = new Lease(gameRoots);
            try
            {
                ValidateOverlap(gameRoots, GetRoots(resolved.Where(target => CheckPath(target.Root, target.OptionalRoot || target.ProvisionStandard))
                    .Select(target => target.Root)), resolved);
                LockRoots(gameRoots, GameDirectory, lease);
                foreach (var target in resolved)
                {
                    if (target.GameData != null && PatchRootLock.IdentifyDirectory(target.GameData) != gameRoots[target.GameData])
                    {
                        throw new PatchCompatibilityException();
                    }
                }

                // Verify existing roots and reservations before provisioning an absent standard root.
                var roots = GetRoots(resolved.Where(target => CheckPath(target.Root, target.OptionalRoot || target.ProvisionStandard))
                    .Select(target => target.Root));
                ValidateOverlap(gameRoots, roots, resolved);
                foreach (var target in resolved.Where(target => roots.ContainsKey(target.Root) || ownsProvisioning != null && target.ProvisionStandard))
                {
                    InspectExisting(target, recover);
                }

                // Bootstrap holds D, then the existing R leases before creating the missing
                // standard R. All locks are nonblocking. Never borrow recovery privileges.
                if (ownsProvisioning != null && roots.Count != 0)
                {
                    LockRoots(roots, OwnershipDirectory, lease, readOnly: ReadOnlyRoots(resolved, roots));
                    Recheck(resolved.Where(target => roots.ContainsKey(target.Root)), roots);
                }

                foreach (var target in resolved.Where(target => target.ProvisionStandard && !roots.ContainsKey(target.Root)))
                {
                    if (ownsProvisioning?.Invoke() == false)
                    {
                        lease.Dispose();
                        return null;
                    }
                    if (PatchRootLock.IdentifyDirectory(target.GameData) != gameRoots[target.GameData])
                    {
                        throw new PatchCompatibilityException();
                    }
                    Directory.CreateDirectory(target.Root);
                    CheckPath(target.Root, false);
                }

                var finalRoots = GetRoots(resolved.Where(target => CheckPath(target.Root, target.OptionalRoot)).Select(target => target.Root));
                if (roots.Any(pair => !finalRoots.TryGetValue(pair.Key, out var identity) || identity != pair.Value))
                {
                    throw new PatchCompatibilityException();
                }
                ValidateOverlap(gameRoots, finalRoots, resolved);
                LockRoots(finalRoots, OwnershipDirectory, lease, ownsProvisioning == null ? null : roots, ReadOnlyRoots(resolved, finalRoots));
                if (gameRoots.Any(pair => PatchRootLock.IdentifyDirectory(pair.Key) != pair.Value))
                {
                    throw new PatchCompatibilityException();
                }
                lease.Roots = finalRoots;
                Recheck(resolved, finalRoots, recover: recover);
                active.Value = lease;
                return lease;
            }
            catch
            {
                lease.Dispose();
                throw;
            }
        }
        catch (PatchCompatibilityException)
        {
            throw;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or
                                   EntryPointNotFoundException or DllNotFoundException or NotSupportedException)
        {
            throw new PatchCompatibilityException(ex);
        }
    }

    private static SortedDictionary<string, PatchRootLock.Identity> GetRoots(IEnumerable<string> paths)
    {
        var roots = new SortedDictionary<string, PatchRootLock.Identity>(StringComparer.Ordinal);
        foreach (var path in paths.Distinct(StringComparer.Ordinal))
        {
            CheckPath(path, false);
            roots.Add(path, PatchRootLock.IdentifyDirectory(path));
        }
        return roots;
    }

    private static void ValidateOverlap(SortedDictionary<string, PatchRootLock.Identity> gameRoots,
        SortedDictionary<string, PatchRootLock.Identity> modRoots, IEnumerable<PatchTarget> targets)
    {
        if (gameRoots.Values.Intersect(modRoots.Values).Any() ||
            gameRoots.Keys.Any(game => targets.Any(target => IsBelow(game, target.Root))) ||
            targets.Any(target => targets.Any(other => IsBelow(target.Root, other.Root))))
        {
            throw new PatchCompatibilityException();
        }
    }

    // One target that writes is enough to need the lock.
    private static HashSet<PatchRootLock.Identity> ReadOnlyRoots(PatchTarget[] targets, SortedDictionary<string, PatchRootLock.Identity> roots)
    {
        var known = targets.Where(target => roots.ContainsKey(target.Root)).ToLookup(target => roots[target.Root], target => target.ReadOnly);
        return known.Where(group => group.All(readOnly => readOnly)).Select(group => group.Key).ToHashSet();
    }

    private static void LockRoots(SortedDictionary<string, PatchRootLock.Identity> roots, string lockDirectory, Lease lease,
        SortedDictionary<string, PatchRootLock.Identity> held = null, HashSet<PatchRootLock.Identity> readOnly = null)
    {
        foreach (var (root, identity) in roots.GroupBy(pair => pair.Value).Select(group => group.First()))
        {
            if (PatchRootLock.IdentifyDirectory(root) != identity)
            {
                throw new PatchCompatibilityException();
            }
            if (held?.ContainsValue(identity) == true) continue;
            var control = Path.Combine(root, lockDirectory);
            var present = CheckPath(control, true);
            PatchRootLock.Identity controlIdentity;
            try
            {
                if (!present) Directory.CreateDirectory(control);
                CheckPath(control, false);
                controlIdentity = PatchRootLock.IdentifyDirectory(control);
                lease.Locks.Add(new PatchRootLock(control));
            }
            catch (Exception ex) when (readOnly?.Contains(identity) == true && ex.IsWriteRefused())
            {
                // Irony only reads here and may not write, so it cannot leave its lock file. The evidence of the owner is
                // still checked, and whoever uses the content reads it again before the result is written elsewhere.
                lease.Unlocked.Add(identity);
                continue;
            }
            if (PatchRootLock.IdentifyDirectory(control) != controlIdentity || PatchRootLock.IdentifyDirectory(root) != identity)
            {
                throw new PatchCompatibilityException();
            }
        }
    }

    private static void Recheck(IEnumerable<PatchTarget> targets, SortedDictionary<string, PatchRootLock.Identity> roots, bool allowHeldAlias = false, bool recover = false)
    {
        foreach (var target in targets)
        {
            var exists = CheckPath(target.Root, target.OptionalRoot);
            if (!roots.TryGetValue(target.Root, out var identity))
            {
                if (!exists)
                {
                    CheckPath(Path.GetDirectoryName(target.Root)!, false);
                    continue;
                }

                if (!allowHeldAlias || !roots.ContainsValue(PatchRootLock.IdentifyDirectory(target.Root)))
                {
                    throw new PatchCompatibilityException();
                }
            }
            else if (!exists || PatchRootLock.IdentifyDirectory(target.Root) != identity)
            {
                throw new PatchCompatibilityException();
            }
            InspectExisting(target, recover);
        }
    }

    private static PatchTarget Normalize(PatchTarget target) => Normalize(target, []);

    // Many targets share a root. Each is resolved once for one acquisition, before any lock is taken.
    private static PatchTarget Normalize(PatchTarget target, Dictionary<string, string> known)
    {
        string Real(string path)
        {
            if (!known.TryGetValue(path, out var real)) known.Add(path, real = Physical(path));
            return real;
        }
        if (string.IsNullOrWhiteSpace(target.Root) || !Path.IsPathFullyQualified(target.Root) ||
            target.Leaf == null && target.GameData == null ||
            target.Leaf != null && (string.IsNullOrWhiteSpace(target.Leaf) || target.Leaf is "." or ".." ||
             target.Leaf.EndsWith(' ') || target.Leaf.EndsWith('.') || target.Leaf.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0 ||
             target.Leaf.Contains('\\') || target.Leaf.Contains('/') || IsReserved(target.Leaf)))
        {
            throw new PatchCompatibilityException();
        }

        if (target.Root.StandardizeDirectorySeparator().Split(Path.DirectorySeparatorChar).Any(segment => segment is "." or ".." || IsReserved(segment)))
        {
            throw new PatchCompatibilityException();
        }
        var root = Path.TrimEndingDirectorySeparator(Path.GetFullPath(target.Root));
        var configured = root;
        root = Real(root);
        if (root.Split(Path.DirectorySeparatorChar).Any(IsReserved))
        {
            throw new PatchCompatibilityException();
        }
        var gameData = target.GameData;
        if (gameData != null)
        {
            if (!Path.IsPathFullyQualified(gameData) || gameData.StandardizeDirectorySeparator().Split(Path.DirectorySeparatorChar)
                .Any(segment => segment is "." or ".." || IsReserved(segment)))
            {
                throw new PatchCompatibilityException();
            }
            gameData = Path.TrimEndingDirectorySeparator(Path.GetFullPath(gameData));
        }
        if (target.ProvisionStandard && (gameData == null || target.OptionalRoot ||
            !string.Equals(configured, Path.Combine(gameData, Shared.Constants.ModDirectory), PathComparison)))
        {
            throw new PatchCompatibilityException();
        }
        if (gameData != null)
        {
            gameData = Real(gameData);
            if (gameData.Split(Path.DirectorySeparatorChar).Any(IsReserved)) throw new PatchCompatibilityException();
        }
        return target with { Root = root, GameData = gameData };
    }

    // A link is a symbolic link or a junction. Any other reparse point, such as cloud storage, is an ordinary entry.
    public static bool IsLink(FileAttributes attributes, string target) =>
        attributes.HasFlag(FileAttributes.ReparsePoint) && target != null;

    // Reparse tags of the two link types on Windows.
    public static bool IsLinkTag(uint tag) => tag is 0xA000000C or 0xA0000003;

    public static bool IsLink(FileSystemInfo entry) =>
        entry.Attributes.HasFlag(FileAttributes.ReparsePoint) && IsLink(entry.Attributes, entry.LinkTarget);

    private static bool IsLink(string path, FileAttributes attributes) =>
        attributes.HasFlag(FileAttributes.ReparsePoint) && IsLink(attributes, Entry(path, attributes).LinkTarget);

    private static FileSystemInfo Entry(string path, FileAttributes attributes) =>
        attributes.HasFlag(FileAttributes.Directory) ? new DirectoryInfo(path) : new FileInfo(path);

    // The location every name of one folder or file shares. A link without a target stays in the result,
    // so the strict checks below still refuse it.
    public static string Physical(string path)
    {
        path = Path.TrimEndingDirectorySeparator(Path.GetFullPath(path));
        for (var hops = 0; hops < 40; hops++)
        {
            FileSystemInfo link = null;
            for (var current = path; current != null; current = Path.GetDirectoryName(current))
            {
                if (Probe(current) is { } attributes && IsLink(current, attributes)) link = Entry(current, attributes);
            }
            if (link == null) return path;
            // .NET drops the device prefix of a disk that is mounted into a folder.
            var target = link.LinkTarget.StartsWith("Volume{", StringComparison.Ordinal) && OperatingSystem.IsWindows()
                ? @"\\?\" + link.LinkTarget : link.ResolveLinkTarget(false)?.FullName;
            if (target == null || Probe(target) == null) return path;
            var tail = Path.GetRelativePath(link.FullName, path);
            path = Path.TrimEndingDirectorySeparator(tail == "." ? target : Path.Combine(target, tail));
        }
        return path;
    }

    // Identity of a configured folder, which may be a link. Folders that Irony creates, replaces or deletes use DirectoryId.
    public static string RootId(string path) => DirectoryId(Physical(path));

    // Only the last component can still be a link.
    private static string Locate(string path)
    {
        path = Path.TrimEndingDirectorySeparator(Path.GetFullPath(path));
        return Path.GetDirectoryName(path) is { } parent ? Path.Combine(Physical(parent), Path.GetFileName(path)) : path;
    }

    // Both names of a linked source, so that neither can hide a protected folder.
    private static string[] Names(string path)
    {
        path = Path.TrimEndingDirectorySeparator(Path.GetFullPath(path));
        var target = Physical(path);
        return target == path ? [path] : [target, Locate(path)];
    }

    public static string DirectoryId(string path)
    {
        CheckPath(path, false);
        var id = PatchRootLock.IdentifyDirectory(path);
        return $"{id.Device:X16}:{id.Node:X16}";
    }

    public static bool IsReserved(string segment) =>
        segment.StartsWith(".irony-stage-", StringComparison.OrdinalIgnoreCase) ||
        segment.StartsWith(".irony-copy-", StringComparison.OrdinalIgnoreCase) ||
        segment.Equals(".irony-v1-m", StringComparison.OrdinalIgnoreCase) ||
        segment.Equals(GameDirectory, StringComparison.OrdinalIgnoreCase) ||
        segment.Equals(OwnershipDirectory, StringComparison.OrdinalIgnoreCase) || segment.Equals(EmbeddedFile, StringComparison.OrdinalIgnoreCase);

    private static StringComparison PathComparison => OperatingSystem.IsWindows() || OperatingSystem.IsMacOS() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;

    private static bool IsBelow(string path, string root) => path.StartsWith(
        Path.EndsInDirectorySeparator(root) ? root : root + Path.DirectorySeparatorChar, PathComparison) && path.Length > root.Length;

    private static bool CheckPath(string path, bool optional, bool resolved = false)
    {
        var attributes = Probe(path);
        for (var directory = path; directory != null; directory = Path.GetDirectoryName(directory))
        {
            var entry = Probe(directory);
            if (entry == null) continue;
            var link = IsLink(directory, entry.Value);
            // Resolving costs a walk of its own, so it waits for a parent that really is a link.
            // It is resolved once. A path that still leads through a link after that is a loop.
            if (link && !resolved && directory != path) return CheckPath(Locate(path), optional, true);
            if (link) throw PatchCompatibilityException.Link();
            if (!entry.Value.HasFlag(FileAttributes.Directory)) throw PatchCompatibilityException.Unusable();
        }
        if (attributes == null && !optional)
        {
            throw PatchCompatibilityException.Unusable();
        }
        return attributes.HasValue;
    }

    private static void InspectExisting(PatchTarget target, bool recover)
    {
        var control = Path.Combine(target.Root, OwnershipDirectory);
        for (var parent = target.Root; parent != null; parent = Path.GetDirectoryName(parent))
        {
            if (Probe(Path.Combine(parent, EmbeddedFile)) != null ||
                (parent != target.Root && Probe(Path.Combine(parent, OwnershipDirectory)) != null))
            {
                throw PatchCompatibilityException.Protected(); // Nested in a protected scope.
            }
        }
        if (CheckPath(control, true) &&
            (!recover && Probe(Path.Combine(control, PendingFile)) != null || target.Leaf != null && HasOwnerSlot(control, target.Leaf)))
        {
            throw PatchCompatibilityException.Protected();
        }
        if (target.Leaf == null)
        {
            return;
        }
        var directory = Path.Combine(target.Root, target.Leaf);
        if (target.Source) directory = Physical(directory);
        if (CheckPath(directory, true))
        {
            if (target.RequireAbsent || HasReservedEntry(directory))
            {
                throw PatchCompatibilityException.Protected();
            }
            if (target.InspectTree)
            {
                InspectDescendants(directory);
            }
        }
    }

    private static bool HasReservedEntry(string directory) => Directory.EnumerateFileSystemEntries(directory)
        .Any(entry => IsReserved(Path.GetFileName(entry)));

    // Descriptor batches share the same small set of roots. Acquire D/R once per root,
    // then check every protected leaf under the held leases without acquiring N times.
    public IDisposable AcquireDescriptorRoots(IEnumerable<PatchTarget> targets, CancellationToken token)
    {
        var known = new Dictionary<string, string>(StringComparer.Ordinal);
        var normalized = targets.Select(target => Normalize(target, known)).Distinct().ToArray();
        var roots = normalized.Select(t => t with { Leaf = null }).Distinct().ToArray();
        var lease = Acquire(roots);
        try
        {
            foreach (var target in normalized)
            {
                token.ThrowIfCancellationRequested();
                if (target.RequireAbsent || target.Leaf == null) throw new PatchCompatibilityException();
                if (!active.Value.Roots.ContainsKey(target.Root))
                {
                    if (!target.OptionalRoot || Probe(target.Root) != null) throw new PatchCompatibilityException();
                    continue;
                }
                var control = Path.Combine(target.Root, OwnershipDirectory);
                if (HasOwnerSlot(control, target.Leaf)) throw PatchCompatibilityException.Protected();
                var directory = Path.Combine(target.Root, target.Leaf);
                // The root is already real, so only the folder itself can still be a link.
                if (target.Source && Probe(directory) is { } entry && IsLink(directory, entry)) directory = Physical(directory);
                if (Probe(directory) is { } attributes)
                {
                    if (IsLink(directory, attributes)) throw PatchCompatibilityException.Link();
                    if (!attributes.HasFlag(FileAttributes.Directory)) throw PatchCompatibilityException.Unusable();
                    if (HasReservedEntry(directory)) throw PatchCompatibilityException.Protected();
                }
            }
            Recheck(roots, active.Value.Roots);
            return lease;
        }
        catch
        {
            lease.Dispose();
            throw;
        }
    }

    // Read-only observation. Never create a control directory or a lock file.
    public void CheckReportRoot(string path, bool patch)
    {
        if (!Path.IsPathFullyQualified(path) || path.Split(Path.DirectorySeparatorChar).Any(IsReserved))
            throw new PatchCompatibilityException();
        foreach (var name in patch ? [Locate(path)] : Names(path)) CheckReportName(name, patch);
    }

    private static void CheckReportName(string path, bool patch)
    {
        if (path.Split(Path.DirectorySeparatorChar).Any(IsReserved)) throw new PatchCompatibilityException();
        var directory = Directory.Exists(path) && (patch || !IsLink(path, File.GetAttributes(path))) ? path : Path.GetDirectoryName(path);
        CheckPath(directory, false);
        for (var p = directory; p != null; p = Path.GetDirectoryName(p))
        {
            if ((!patch || p != path) && Probe(Path.Combine(p, EmbeddedFile)) != null)
                throw new PatchCompatibilityException();
            var control = Path.Combine(p, OwnershipDirectory);
            if (!CheckPath(control, true)) continue;
            var leaf = Path.GetRelativePath(p, path).Split(Path.DirectorySeparatorChar)[0];
            if (Probe(Path.Combine(control, PendingFile)) != null ||
                (!patch || Path.GetDirectoryName(path) != p) && (leaf == "." || HasOwnerSlot(control, leaf)))
                throw new PatchCompatibilityException();
        }
    }

    public FileStream OpenReportInput(string path)
    {
        CheckPath(Physical(Path.GetDirectoryName(path)), false);
        var handle = PatchRootLock.OpenDescriptor(path, readOnly: true);
        try
        {
            PatchRootLock.DescriptorIdentity(handle);
            return new FileStream(handle, FileAccess.Read, 32768);
        }
        catch
        {
            handle.Dispose();
            throw;
        }
    }

    public void CheckReportInput(FileStream stream, string path)
    {
        using var entry = OpenReportInput(path);
        if (PatchRootLock.DescriptorIdentity(entry.SafeFileHandle) != PatchRootLock.DescriptorIdentity(stream.SafeFileHandle))
            throw new IOException("Report input replaced.");
    }

    public void VerifyDescriptorEntry(string path)
    {
        // The held roots are real locations, and the identity below proves that this one still is.
        var root = Path.GetDirectoryName(path);
        if (active.Value?.Roots?.ContainsKey(root) != true) root = Physical(root);
        var control = Path.Combine(root, OwnershipDirectory);
        if (active.Value?.Roots?.TryGetValue(root, out var identity) != true ||
            PatchRootLock.IdentifyDirectory(root) != identity) throw new PatchCompatibilityException();
        if (Probe(Path.Combine(control, PendingFile)) != null ||
            HasOwnerSlot(control, Path.GetFileName(path)) || HasOwnerSlot(control, Path.GetFileNameWithoutExtension(path)) ||
            IsReserved(Path.GetFileName(path)) || Probe(Path.Combine(root, EmbeddedFile)) != null)
            throw PatchCompatibilityException.Protected();
    }

    // Metadata changes never read archive contents. Inspect each ancestor up to an
    // already validated lease root. External sources require the complete walk.
    public void VerifyAttributeSource(string path)
    {
        if (string.IsNullOrEmpty(path)) return;
        if (!Path.IsPathFullyQualified(path)) throw new PatchCompatibilityException();
        if (Unreachable(path)) return;
        foreach (var name in Names(path)) VerifyAttributeName(name);
    }

    private static void VerifyAttributeName(string path)
    {
        if (path.Split(Path.DirectorySeparatorChar).Any(IsReserved)) throw PatchCompatibilityException.Protected();
        var attributes = Probe(path);
        var directory = attributes?.HasFlag(FileAttributes.Directory) == true && !IsLink(path, attributes.Value) ? path : Path.GetDirectoryName(path);
        for (; directory != null; directory = Path.GetDirectoryName(directory))
        {
            var entry = Probe(directory);
            if (entry == null) continue;
            if (IsLink(directory, entry.Value)) throw PatchCompatibilityException.Link();
            if (!entry.Value.HasFlag(FileAttributes.Directory)) throw PatchCompatibilityException.Unusable();
            if (Probe(Path.Combine(directory, EmbeddedFile)) != null) throw PatchCompatibilityException.Protected();
            var control = Path.Combine(directory, OwnershipDirectory);
            if (Probe(control) == null) continue;
            var leaf = Path.GetRelativePath(directory, path).Split(Path.DirectorySeparatorChar)[0];
            if (leaf == "." || active.Value?.Roots?.ContainsValue(PatchRootLock.IdentifyDirectory(directory)) != true || Probe(Path.Combine(control, PendingFile)) != null ||
                HasOwnerSlot(control, leaf)) throw PatchCompatibilityException.Protected();
            return;
        }
    }

    // A registered path that cannot be reached leaves nothing to read or to protect.
    private static bool Unreachable(string path)
    {
        try
        {
            if (Probe(path) != null) return false;
            // The path may lead through a link whose disk is gone.
            for (var current = Physical(path); current != null; current = Path.GetDirectoryName(current))
                if (Probe(current) is { } attributes) return IsLink(current, attributes);
            return false;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return !File.Exists(path) && !Directory.Exists(path);
        }
    }

    public void VerifyDescriptorSource(string path)
    {
        if (string.IsNullOrWhiteSpace(path) || !Path.IsPathFullyQualified(path))
        {
            return;
        }

        if (Unreachable(path)) return;
        foreach (var name in Names(path)) VerifySourceName(name);
    }

    // Checks this folder only. The caller goes through all parents, so walking the whole path each time would repeat the work.
    private static bool CheckFolder(string path)
    {
        if (Probe(path) is not { } attributes) return false;
        if (IsLink(path, attributes)) throw PatchCompatibilityException.Link();
        if (!attributes.HasFlag(FileAttributes.Directory)) throw PatchCompatibilityException.Unusable();
        return true;
    }

    private static void VerifySourceName(string path)
    {
        if (path.Split(Path.DirectorySeparatorChar).Any(IsReserved))
        {
            throw PatchCompatibilityException.Protected();
        }
        var attributes = Probe(path);
        var linked = attributes.HasValue && IsLink(path, attributes.Value);
        var directory = attributes?.HasFlag(FileAttributes.Directory) == true && !linked ? path : Path.GetDirectoryName(path);
        for (; directory != null; directory = Path.GetDirectoryName(directory))
        {
            if (!CheckFolder(directory))
            {
                continue;
            }

            if (Probe(Path.Combine(directory, EmbeddedFile)) != null)
            {
                throw PatchCompatibilityException.Protected();
            }
            var control = Path.Combine(directory, OwnershipDirectory);
            if (CheckFolder(control))
            {
                var leaf = Path.GetRelativePath(directory, path).Split(Path.DirectorySeparatorChar)[0];
                if (active.Value?.Roots?.ContainsValue(PatchRootLock.IdentifyDirectory(directory)) != true ||
                    Probe(Path.Combine(control, PendingFile)) != null || leaf != "." && HasOwnerSlot(control, leaf))
                {
                    throw PatchCompatibilityException.Protected();
                }
            }
        }

        if (attributes != null && !linked && !attributes.Value.HasFlag(FileAttributes.Directory) &&
            (Path.GetExtension(path).Equals(".zip", StringComparison.OrdinalIgnoreCase) ||
             Path.GetExtension(path).Equals(".bin", StringComparison.OrdinalIgnoreCase)))
        {
            try
            {
                using var input = File.OpenRead(path);
                using var archive = new System.IO.Compression.ZipArchive(input);
                if (archive.Entries.Any(entry => entry.FullName.Split('/', '\\').Any(IsReserved)))
                {
                    throw PatchCompatibilityException.Protected();
                }
            }
            catch (Exception exception) when (exception is InvalidDataException || exception is IOException and not PatchCompatibilityException)
            {
                throw new PatchCompatibilityException(exception);
            }
        }
    }

    public void VerifyDetachedDirectory(string root) => InspectDescendants(root);

    private static void InspectDescendants(string root)
    {
        var remaining = new Stack<string>();
        remaining.Push(root);
        while (remaining.TryPop(out var directory))
        {
            foreach (var entry in Directory.EnumerateFileSystemEntries(directory))
            {
                var attributes = File.GetAttributes(entry);
                if (IsReserved(Path.GetFileName(entry)) || IsLink(entry, attributes))
                {
                    throw new PatchCompatibilityException();
                }
                if (attributes.HasFlag(FileAttributes.Directory))
                {
                    remaining.Push(entry);
                }
            }
        }
    }

    // A folder that is held without a lock can be without the control folder.
    private static bool HasOwnerSlot(string control, string leaf) => Probe(Path.Combine(control, leaf)) != null ||
        Probe(control) != null && Directory.EnumerateFileSystemEntries(control)
            .Any(entry => Path.GetFileName(entry).Equals(leaf, StringComparison.OrdinalIgnoreCase));

    private static FileAttributes? Probe(string path)
    {
        try { return File.GetAttributes(path); }
        catch (DirectoryNotFoundException) { return null; }
        catch (FileNotFoundException) { return null; }
    }

    private sealed class BorrowedLease(Lease lease) : IDisposable
    {
        private Lease owner = lease;
        public void Dispose() => Interlocked.Exchange(ref owner, null)?.Release();
    }

    private sealed class Lease(SortedDictionary<string, PatchRootLock.Identity> gameRoots) : IDisposable
    {
        private int references = 1;
        private int ownerReleased;

        internal SortedDictionary<string, PatchRootLock.Identity> GameRoots => gameRoots;
        internal SortedDictionary<string, PatchRootLock.Identity> Roots { get; set; }
        internal List<PatchRootLock> Locks { get; } = [];
        internal HashSet<PatchRootLock.Identity> Unlocked { get; } = [];
        internal bool Disposed => Volatile.Read(ref references) == 0;

        internal IDisposable Borrow()
        {
            int observed;
            do
            {
                observed = Volatile.Read(ref references);
                if (observed == 0)
                {
                    throw new PatchCompatibilityException();
                }
            } while (Interlocked.CompareExchange(ref references, observed + 1, observed) != observed);

            return new BorrowedLease(this);
        }

        public void Dispose()
        {
            if (Interlocked.Exchange(ref ownerReleased, 1) != 0)
            {
                return;
            }
            if (ReferenceEquals(active.Value, this))
            {
                active.Value = null;
            }
            Release();
        }

        internal void Release()
        {
            if (Interlocked.Decrement(ref references) != 0)
            {
                return;
            }
            for (var i = Locks.Count - 1; i >= 0; i--)
            {
                Locks[i].Dispose();
            }
        }
    }
}
