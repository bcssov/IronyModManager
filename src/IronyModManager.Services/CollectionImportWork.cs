using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text.Json;
using System.Threading;
using IronyModManager.IO.Common;
using IronyModManager.IO.Common.Mods;
using IronyModManager.Models.Common;
using IronyModManager.Services.Common;
using IronyModManager.Shared;

namespace IronyModManager.Services;

internal sealed partial class CollectionPatchWork
{
    internal sealed record ImportPlan(Guid ImportToken, string Game, PhysicalRoot Root, string Id, Guid Owner,
        string Key, string Previous, Guid Record, string Bundle, string ExistingDigest, string InputDigest = null, string PatchStage = null, string ModsStage = null, MergePlan Merge = null);
    private ImportPlan pendingImport;

    // Ordinary mod payloads have a fresh, exclusive destination. Only patches use ownership records.
    public ImportPlan InspectImport(IGame game, IModCollection model, bool patch, bool mods, Guid transaction, CancellationToken token, string location = null)
    {
        var existing = patch ? Find(game, model.PatchDirectoryName) : null;
        // Without descriptor files <data>/mod may be absent. The review then names it without an identity
        // and only a confirmed operation creates it. An unreadable folder fails in Roots.
        var path = existing != null ? Path.GetDirectoryName(existing) : location ?? (game.HasDescriptorFiles ? Roots(game).Last() : Roots(game).LastOrDefault());
        // One operation covers one folder. The patch and the merged mod can lie in different ones.
        if (location != null && PatchCompatibility.RootId(path) != PatchCompatibility.RootId(location)) throw new IOException().Because("apart");
        var root = new PhysicalRoot(game.UserDirectory, PatchCompatibility.RootId(game.UserDirectory),
            path ?? Path.Combine(game.UserDirectory, Shared.Constants.ModDirectory), path == null ? null : PatchCompatibility.RootId(path));
        var key = patch ? model.PatchDirectoryName : null;
        var bundle = mods ? "imm_" + transaction.ToString("N") : null;
        var record = Guid.Empty;
        if (patch)
        {
            var target = new OwnershipSlot(root, key, model.OwnershipId, null);
            if (existing != null || model.OwnershipRoot != null)
            {
                if (model.OwnershipRoot != root.Id) throw new PatchMismatchException();
                record = ownership.VerifyCommitted(target);
                if (existing != null) CheckTree(existing, token);
            }
            else if (root.Id != null) ownership.CheckSlot(target, true);
            var normalized = Path.GetFullPath(profile);
            if (normalized.Equals(target.Patch, StringComparison.OrdinalIgnoreCase) ||
                normalized.StartsWith(target.Patch + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase))
                throw new IOException();
        }
        if (mods && root.Id != null)
        {
            PatchOwnership.CheckRootName(path, bundle, true);
            PatchOwnership.CheckName(Path.Combine(path, PatchCompatibility.OwnershipDirectory), bundle, true);
        }
        return new(transaction, game.Type, root, model.CollectionId, model.OwnershipId, key,
            existing == null ? null : PatchCompatibility.DirectoryId(existing), record, bundle,
            existing == null ? null : Fingerprint(existing,token));
    }

    // Creates the destination a review found absent, through the same guarded provisioning as the standard
    // descriptor folder. The returned lease stays held for the whole operation.
    public IDisposable ProvideOutput(IGame game, ImportPlan job, Func<bool> current, Action provided, out bool ready)
    {
        ready = true;
        if (job == null || job.Root.Id != null) return null;
        ready = false;
        if (Pending || Roots(game).Any()) return null;
        var lease = new PatchCompatibility().TryAcquireForStandardProvisioning(current,
            new PatchTarget(job.Root.Path, null, GameData: job.Root.Data, ProvisionStandard: true));
        if (lease == null) return null;
        provided?.Invoke();
        ready = true;
        return lease;
    }

    public ImportPlan BindOutput(ImportPlan job) => job == null || job.Root.Id != null ? job : job with { Root = locked.Single() };

    private string Fingerprint(string root, CancellationToken token)
    {
        var guard = new PatchCompatibility();
        using var result = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        var buffer = new byte[131072];
        void Visit(string directory, int depth)
        {
            if (depth > 96) throw new IOException();
            foreach (var item in new DirectoryInfo(directory).EnumerateFileSystemInfos().OrderBy(x => x.Name,StringComparer.Ordinal))
            {
                token.ThrowIfCancellationRequested();
                if (PatchCompatibility.IsLink(item)) throw new IOException();
                result.AppendData(JsonSerializer.SerializeToUtf8Bytes(Path.GetRelativePath(root,item.FullName)));
                if (item is DirectoryInfo) Visit(item.FullName,depth+1);
                else
                {
                    using var file = guard.OpenReportInput(item.FullName);
                    using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
                    int n;
                    while ((n = file.Read(buffer)) > 0)
                    {
                        token.ThrowIfCancellationRequested();
                        hash.AppendData(buffer,0,n);
                    }
                    guard.CheckReportInput(file,item.FullName);
                    result.AppendData(hash.GetHashAndReset());
                }
            }
        }
        Visit(root,0);
        return Convert.ToHexString(result.GetHashAndReset());
    }

    private string Temporary(ImportPlan job, string suffix) =>
        Path.Combine(job.Root.Path, ".irony-stage-" + job.ImportToken.ToString("N") + suffix);

    private void VerifyRegistry(string path, string identity)
    {
        if (identity == null || PatchCompatibility.RootId(path) != identity) throw new IOException("Registration directory changed.");
    }

    private void VerifyFolder(string path, string identity)
    {
        if (identity == null || !Exists(path, true) || PatchCompatibility.DirectoryId(path) != identity)
            throw new IOException("Import directory changed.");
    }

    public void StageImport(ImportPlan job, ICollectionFiles files, string file, PortableOrder order, CancellationToken token, Dictionary<string,string> rename, Action<string> stageMerge = null)
    {
        if (!locked.Contains(job.Root) || Pending) throw new IOException();
        job.Root.Verify();
        string CreateStage(string suffix)
        {
            var path = Temporary(job, suffix);
            PatchOwnership.CheckRootName(job.Root.Path, Path.GetFileName(path), true);
            Directory.CreateDirectory(path);
            return PatchCompatibility.DirectoryId(path);
        }
        var patch = job.Key == null || job.Merge?.DropPatch == true ? null : Temporary(job, "-patch");
        var mods = job.Bundle == null ? null : Temporary(job, "-mods");
        job = job with { InputDigest = order.Digest, PatchStage = patch == null ? null : CreateStage("-patch"),
            ModsStage = mods == null ? null : CreateStage("-mods") };
        if (job.Merge != null) job = PrepareMerge(job);
        var temp = journal + "." + job.ImportToken.ToString("N");
        using (var stream = new FileStream(temp, FileMode.CreateNew, FileAccess.Write, FileShare.None))
        {
            JsonSerializer.Serialize(stream, job);
            stream.Flush(true);
        }
        File.Move(temp, journal);
        pendingImport = job;
        if (patch != null)
        {
            VerifyFolder(patch, job.PatchStage);
            if (job.Record == Guid.Empty)
                ownership.Reserve(new(job.Root, job.Key, job.Owner, null), job.ImportToken);
            PatchOwnership.Create(Path.Combine(patch, PatchCompatibility.EmbeddedFile), ownership.Marker);
        }
        if (mods != null) VerifyFolder(mods, job.ModsStage);
        if (stageMerge != null) { stageMerge(patch); return; }
        files.Unpack(file, order, patch, mods, token);
        foreach (var (source, destination) in rename)
        {
            token.ThrowIfCancellationRequested();
            var original = Path.Combine(mods, source);
            var target = Path.Combine(mods, destination);
            if (Directory.Exists(original)) Directory.Move(original, target);
            else if (Path.GetExtension(source).ToLowerInvariant() is ".zip" or ".bin") File.Move(original, target);
            else throw new InvalidDataException();
        }
    }

    public bool StillReviewed(CancellationToken token) =>
        pendingImport?.Previous == null ||
        Fingerprint(Path.Combine(pendingImport.Root.Path,pendingImport.Key),token) == pendingImport.ExistingDigest;

    public void PublishImport()
    {
        var job = pendingImport;
        if (job == null) return;
        job.Root.Verify();
        if (job.Key != null)
        {
            var target = new OwnershipSlot(job.Root, job.Key, job.Owner, null);
            if (job.Record != Guid.Empty)
            {
                if (ownership.VerifyCommitted(target) != job.Record) throw new IOException();
            }
            else if (!PatchOwnership.Matches(target.OwnerPath, ownership.Record(target, job.ImportToken, true)))
                throw new IOException();
            if (job.PatchStage != null) VerifyFolder(Temporary(job, "-patch"), job.PatchStage);
            if (job.Previous != null)
            {
                VerifyFolder(target.Patch, job.Previous);
                Directory.Move(target.Patch, Temporary(job, "-backup"));
            }
            if (job.PatchStage != null)
            {
                Directory.Move(Temporary(job, "-patch"), target.Patch);
                VerifyFolder(target.Patch, job.PatchStage);
            }
        }
        if (job.Merge != null) PublishMerge(job);
        if (job.Bundle != null)
        {
            var path = Path.Combine(job.Root.Path, job.Bundle);
            VerifyFolder(Temporary(job, "-mods"), job.ModsStage);
            PatchOwnership.CheckRootName(job.Root.Path, job.Bundle, true);
            Directory.Move(Temporary(job, "-mods"), path);
            VerifyFolder(path, job.ModsStage);
        }
    }

    private void RecoverImport(ImportPlan job, IGame game, IEnumerable<IModCollection> rows,
        Func<string, string, string, bool> exclusive)
    {
        if (job.ImportToken == Guid.Empty || job.Game != game.Type || !locked.Contains(job.Root) ||
            job.Id is not { Length: 64 } || !job.Id.All(char.IsAsciiHexDigitUpper) || job.Owner == Guid.Empty ||
            job.Bundle != null && job.Bundle != "imm_" + job.ImportToken.ToString("N") ||
            job.Key != null && (!CollectionPatch.Valid(job.Key) || !exclusive(job.Id, job.Key, Path.Combine(job.Root.Path, job.Key))))
            throw new IOException();
        using var store = JsonDocument.Parse(File.ReadAllBytes(Directory.GetFiles(profile, "irony-v2-*.json").Single()));
        var done = store.RootElement.TryGetProperty("collectionCommit", out var receipt) &&
            receipt.GetString() == Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(journal)));
        var row = rows.SingleOrDefault(r => r.CollectionId == job.Id);
        if (done && (row == null) != (job.Merge?.Delete == true) || row != null && (row.OwnershipId != job.Owner ||
            job.Key != null && (row.PatchDirectoryName != job.Key || (done && job.Merge?.DropPatch == true ? row.OwnershipRoot != null : (done || job.Record != Guid.Empty) && row.OwnershipRoot != job.Root.Id))) ||
            job.Bundle != null && (done != (row?.MergedFolderName == job.Bundle) ||
                rows.Any(r => r.CollectionId != job.Id && r.MergedFolderName == job.Bundle))) throw new IOException();
        if (job.Merge is { } merge && (!ValidRegistry(game,merge.Registry) || job.Bundle != null || merge.DropPatch && job.Previous == null ||
            done && !merge.Delete && row?.MergedFolderName != merge.Leaf ||
            rows.Any(other=>other.CollectionId!=job.Id && StringComparer.OrdinalIgnoreCase.Equals(other.MergedFolderName,merge.Leaf))))
            throw new IOException("Merged destination ownership changed.");
        // The registrations disappeared with their folder. The merged folders still carry their own proof.
        if (!game.HasDescriptorFiles && job.Merge?.Registry != null && !Exists(PatchCompatibility.Physical(Registry(job)),true)) job = WithoutRegistrations(job);
        pendingImport = job;
        FinishImport(done);
    }

    // Windows refuses to delete a read-only file or folder. The change is stored already, so this must not stop its end.
    private static void Unprotect(DirectoryInfo folder)
    {
        folder.Attributes &= ~FileAttributes.ReadOnly;
        foreach (var item in folder.EnumerateFileSystemInfos())
            if (item is DirectoryInfo inner) Unprotect(inner);
            else if (item.Attributes.HasFlag(FileAttributes.ReadOnly)) item.Attributes &= ~FileAttributes.ReadOnly;
    }

    public void FinishImport(bool committed)
    {
        var job = pendingImport;
        if (job == null) return;
        job.Root.Verify();
        // Never retire a backup based only on an in-memory setter result.
        using var store = JsonDocument.Parse(File.ReadAllBytes(Directory.GetFiles(profile, "irony-v2-*.json").Single()));
        var durable = store.RootElement.TryGetProperty("collectionCommit", out var receipt) &&
            receipt.GetString() == Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(journal)));
        if (committed != durable) throw new IOException("Import receipt mismatch.");
        void Clean(string path, string identity)
        {
            if (!Exists(path, true)) return;
            VerifyFolder(path, identity);
            CheckTree(path, CancellationToken.None);
            VerifyFolder(path, identity);
            if (committed) Unprotect(new DirectoryInfo(path));
            Directory.Delete(path, true);
        }
        void Resolve(string leaf, string suffix, string identity, string previous)
        {
            var live = Path.Combine(job.Root.Path, leaf);
            var stage = Temporary(job, suffix);
            var backup = Temporary(job, "-backup");
            if (committed)
            {
                VerifyFolder(live, identity);
                if (Exists(stage, true)) throw new IOException();
                if (previous != null) Clean(backup, previous);
                return;
            }
            if (Exists(live, true) && PatchCompatibility.DirectoryId(live) != previous)
            {
                VerifyFolder(live, identity);
                Directory.Move(live, stage);
            }
            if (previous != null)
            {
                if (!Exists(live, true))
                {
                    VerifyFolder(backup, previous);
                    Directory.Move(backup, live);
                }
                VerifyFolder(live, previous);
            }
            Clean(stage, identity);
        }
        if (job.Merge != null) FinishMerge(job, committed);
        if (job.Merge?.DropPatch == true)
        {
            var target = new OwnershipSlot(job.Root, job.Key, job.Owner, null);
            var backup = Temporary(job, "-backup");
            if (committed)
            {
                if (Exists(target.Patch, true)) throw new IOException();
                Clean(backup, job.Previous);
                ownership.Release(target, job.Record, false);
            }
            else
            {
                if (ownership.VerifyCommitted(target) != job.Record) throw new IOException();
                if (Exists(backup,true))
                {
                    VerifyFolder(backup,job.Previous);
                    Directory.Move(backup,target.Patch);
                }
                VerifyFolder(target.Patch,job.Previous);
            }
        }
        else if (job.Key != null)
        {
            var target = new OwnershipSlot(job.Root, job.Key, job.Owner, null);
            ownership.CheckSlot(target, false);
            if (job.Record != Guid.Empty && ownership.VerifyCommitted(target) != job.Record) throw new IOException();
            if (job.Record == Guid.Empty && committed) ownership.Commit(target, job.ImportToken);
            if (committed && !PatchOwnership.Matches(target.Marker, ownership.Marker)) throw new IOException();
            Resolve(job.Key, "-patch", job.PatchStage, job.Previous);
            if (job.Record == Guid.Empty && !committed) ownership.Release(target, job.ImportToken, true);
        }
        if (job.Bundle != null) Resolve(job.Bundle, "-mods", job.ModsStage, null);
        File.Delete(journal);
        pendingImport = null;
    }
}
