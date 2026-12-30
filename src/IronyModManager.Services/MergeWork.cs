using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading;
using IronyModManager.IO.Common;
using IronyModManager.Shared;
using IronyModManager.IO.Common.Readers;
using IronyModManager.Models.Common;
using IronyModManager.Services.Common;

namespace IronyModManager.Services;

internal sealed partial class CollectionPatchWork
{
    internal sealed record Registration(string File, DescriptorProof Proof);
    internal sealed record Artifact(string Game, string Collection, Guid Owner, PhysicalRoot Root, string Leaf,
        string Directory, string Digest, string RegistryId, Registration[] Registrations);
    internal sealed record MergePlan(string Leaf, string Registry, string RegistryId, Artifact Old,
        bool Delete, bool DropPatch, string Stage = null, string NewFiles = null, string SavedFiles = null, Artifact Next = null, PhysicalRoot Root = null);

    public string MergedFolder(ImportPlan job) => Output(job);
    public string TreeDigest(string folder,CancellationToken token) => Fingerprint(folder,token);
    private string Manifest(ImportPlan job) => Path.Combine(profile, "merged-" + job.Owner.ToString("N") + ".json");
    // Games without descriptor files have no registry. Journals and manifests written before
    // direct source discovery still name irony-mod.
    private bool ValidRegistry(IGame game,string registry) => game.HasDescriptorFiles ? registry == "mod" : registry is null or "irony-mod";
    private Artifact WithoutRegistrations(Artifact item) => item == null ? null : item with { RegistryId = null, Registrations = [] };
    private ImportPlan WithoutRegistrations(ImportPlan job) => job with { Merge = job.Merge with { Registry = null, RegistryId = null,
        NewFiles = null, SavedFiles = null, Old = WithoutRegistrations(job.Merge.Old), Next = WithoutRegistrations(job.Merge.Next) } };
    private string Registry(ImportPlan job) => job.Merge.Registry == null ? null : Path.Combine(job.Root.Data,job.Merge.Registry);
    private string Registrations(ImportPlan job,bool saved) => job.Merge.Registry == null ? null : Path.Combine(Registry(job),
        ".irony-stage-" + job.ImportToken.ToString("N") + (saved ? "-prior" : "-new"));
    // Null in the plan means the folder of the patch, as in every journal before the two could differ.
    private PhysicalRoot MergeRoot(ImportPlan job) => job.Merge.Root ?? job.Root;
    private string Output(ImportPlan job) => Path.Combine(MergeRoot(job).Path,job.Merge.Leaf);
    // Beside the merged mod, because a move must stay on one disk.
    private string MergeTemporary(ImportPlan job,string suffix) => Path.Combine(MergeRoot(job).Path,Path.GetFileName(Temporary(job,suffix)));

    /// <summary>As in v1, an existing merged mod keeps its folder, found first in the data folder of the game. A new one goes to the custom folder.</summary>
    public PhysicalRoot FindMergeRoot(ImportPlan job,string leaf)
    {
        CheckLeaf(leaf);
        // Without a mod folder there is one planned place for everything.
        if (job.Root.Id == null) return job.Root;
        var root = locked.FirstOrDefault(r => Exists(Path.Combine(r.Path,leaf),true)) ?? locked[^1];
        return root.Id == job.Root.Id ? job.Root : root;
    }

    private void CheckLeaf(string leaf)
    {
        if (string.IsNullOrWhiteSpace(leaf) || leaf is "." or ".." || leaf.Length > 255 || leaf.EndsWith('.') ||
            leaf.EndsWith(' ') || leaf.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0 || leaf.Contains('\\') ||
            leaf.Contains(':') || leaf.StartsWith(".irony-",StringComparison.OrdinalIgnoreCase) || PatchCompatibility.IsReserved(leaf))
            throw new IOException();
    }

    private Registration Observe(string folder, string file)
    {
        CheckLeaf(file);
        var path = Path.Combine(folder,file);
        using var input = new PatchCompatibility().OpenReportInput(path);
        if (input.Length > 16 << 20) throw new IOException();
        DescriptorProof.Read(path,out var evidence);
        return new(file,evidence ?? throw new IOException());
    }

    private void VerifyArtifact(ImportPlan job,Artifact item) => VerifyArtifact(job,item,job.Merge.Registry,job.Merge.RegistryId);

    private void VerifyArtifact(ImportPlan job,Artifact item,string registry,string registryId)
    {
        if (item.Game != job.Game || item.Collection != job.Id || item.Owner != job.Owner || item.Root != MergeRoot(job) ||
            item.Leaf != job.Merge.Leaf || item.RegistryId != registryId || (registry == null) != (registryId == null) ||
            registry == null && item.Registrations.Length != 0 ||
            registry != null && item.Registrations.Length == 0 && !job.Merge.Delete || item.Registrations.Length > 50000)
            throw new IOException();
        foreach (var registration in item.Registrations)
        {
            CheckLeaf(registration.File);
            if (!registration.File.EndsWith(registry == "mod" ? ".mod" : ".json",StringComparison.Ordinal))
                throw new IOException();
        }
    }

    public ImportPlan InspectMerge(IGame game, ImportPlan job, IModCollection model, string leaf,
        string[] descriptors,bool delete,bool dropPatch,CancellationToken token,string[] legacy = null,string shown = null)
    {
        CheckLeaf(leaf);
        var registry = game.HasDescriptorFiles ? "mod" : null;
        if ((registry == null) != (descriptors.Length == 0) && !delete || job.Root.Id != null && !locked.Contains(job.Root)) throw new IOException();
        var directory = registry == null ? null : Path.Combine(job.Root.Data,registry);
        var guard = new PatchCompatibility();
        if (directory != null) guard.VerifyDescriptorSource(directory);
        var place = FindMergeRoot(job,leaf);
        // The folder without a record is the one that the user saw.
        if (shown != null && PatchCompatibility.RootId(shown) != place.Id) throw new IOException();
        var plan = new MergePlan(leaf,registry,directory == null ? null : PatchCompatibility.RootId(directory),null,delete,dropPatch,
            Root: place == job.Root ? null : place);
        job = job with { Merge = plan };
        var location = Output(job);
        var receipt = Manifest(job);
        if (Path.GetFullPath(profile).StartsWith(location + Path.DirectorySeparatorChar,StringComparison.OrdinalIgnoreCase)
            || string.Equals(Path.GetFullPath(profile),location,StringComparison.OrdinalIgnoreCase)) throw new IOException();
        foreach (var root in locked.DistinctBy(x=>x.Id))
        {
            // Irony never guesses which of two folders belongs to the collection.
            if (root.Id != place.Id && Exists(Path.Combine(root.Path,leaf),true)) throw new PatchCompatibilityException().Because("twice",leaf);
            PatchOwnership.CheckRootName(root.Path,leaf,root.Id != place.Id);
            PatchOwnership.CheckName(Path.Combine(root.Path,PatchCompatibility.OwnershipDirectory),leaf,true);
        }
        var previous = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        if (Exists(receipt,false))
        {
            using var input = guard.OpenReportInput(receipt);
            if (input.Length > 32 << 20 || model.MergedFolderName != leaf) throw new IOException();
            var old = JsonSerializer.Deserialize<Artifact>(input) ?? throw new IOException();
            old = Relocate(job,old,directory,location);
            if (registry == null && old.RegistryId != null)
            {
                // The folder alone proves the output. Its old registration files stay untouched.
                VerifyArtifact(job,old,"irony-mod",old.RegistryId);
                old = WithoutRegistrations(old);
            }
            VerifyArtifact(job,old);
            VerifyFolder(location,old.Directory);
            CheckTree(location,token);
            if (old.Digest != Fingerprint(location,token)) throw new PatchMismatchException();
            foreach (var entry in old.Registrations)
            {
                token.ThrowIfCancellationRequested();
                if (!previous.Add(entry.File) || Observe(directory,entry.File) != entry) throw new IOException();
            }
            plan = plan with { Old = old };
        }
        else if (legacy != null)
        {
            // V1 left no record. The caller checked the folder, and this proof binds the deletion to what was found there.
            CheckTree(location,token);
            // Windows reports an open file as missing access when its folder is renamed. This finds the real cause first.
            foreach (var file in Directory.EnumerateFiles(location,"*",SearchOption.AllDirectories))
            {
                token.ThrowIfCancellationRequested();
                using var alone = new FileStream(file,FileMode.Open,FileAccess.Read,FileShare.None);
            }
            foreach (var file in legacy)
                if (!previous.Add(file)) throw new IOException();
            plan = plan with { Old = new(job.Game,job.Id,job.Owner,place,leaf,PatchCompatibility.DirectoryId(location),
                Fingerprint(location,token),plan.RegistryId,[.. legacy.Select(file => Observe(directory,file))]) };
            VerifyArtifact(job with { Merge = plan },plan.Old);
        }
        else if (delete || job.Root.Id != null && Exists(location,true) || model.MergedFolderName != null && model.MergedFolderName != leaf) throw new IOException();
        if (registry == null) return job with { Merge = plan };
        foreach (var file in descriptors.Concat(previous).Distinct(StringComparer.OrdinalIgnoreCase))
        {
            CheckLeaf(file);
            guard.VerifyDescriptorEntry(Path.Combine(directory,file));
            foreach (var root in locked)
                PatchOwnership.CheckName(Path.Combine(root.Path,PatchCompatibility.OwnershipDirectory),Path.GetFileNameWithoutExtension(file),true);
        }
        var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var present = Directory.EnumerateFileSystemEntries(directory).Select(Path.GetFileName).ToLookup(x => x,StringComparer.OrdinalIgnoreCase);
        foreach (var file in descriptors)
        {
            CheckLeaf(file);
            if (!names.Add(file) || present[file].Any(x=>x!=file || !previous.Contains(x))) throw new IOException();
        }
        return job with { Merge = plan };
    }

    // The recorded folder identities change when any part of the data folder is moved or restored, so they are read again.
    // The caller still compares the owner, the name and the complete content. The profile record is replaced when the operation commits.
    private Artifact Relocate(ImportPlan job,Artifact old,string directory,string location)
    {
        if (!Exists(location,true) || old.Owner != job.Owner || old.Leaf != job.Merge.Leaf) throw new PatchMismatchException();
        return old with
        {
            Root = MergeRoot(job), Directory = PatchCompatibility.DirectoryId(location),
            RegistryId = directory == null || old.RegistryId == null ? old.RegistryId : job.Merge.RegistryId,
            Registrations = directory == null ? old.Registrations : [.. old.Registrations.Select(item =>
            {
                CheckLeaf(item.File);
                if (!Exists(Path.Combine(directory,item.File),false)) throw new PatchMismatchException();
                var present = Observe(directory,item.File);
                return present.Proof.Digest == item.Proof.Digest ? present : throw new PatchMismatchException();
            })]
        };
    }

    private ImportPlan PrepareMerge(ImportPlan job)
    {
        string Create(string path)
        {
            PatchOwnership.CheckRootName(Path.GetDirectoryName(path),Path.GetFileName(path),true);
            Directory.CreateDirectory(path);
            return PatchCompatibility.DirectoryId(path);
        }
        if (!locked.Contains(MergeRoot(job))) throw new IOException();
        MergeRoot(job).Verify();
        return job with { Merge = job.Merge with {
            Stage = job.Merge.Delete ? null : Create(MergeTemporary(job,"-payload")),
            NewFiles = job.Merge.Registry == null ? null : Create(Registrations(job,false)),
            SavedFiles = job.Merge.Registry == null ? null : Create(Registrations(job,true)) } };
    }

    public void GenerateMerge(Action<string,string> generate,string[] names,CancellationToken token)
    {
        var job = pendingImport;
        var folder = MergeTemporary(job,"-payload");
        var files = Registrations(job,false);
        VerifyFolder(folder,job.Merge.Stage);
        if (files != null) VerifyFolder(files,job.Merge.NewFiles);
        generate(folder,files);
        CheckTree(folder,token);
        var next = new Artifact(job.Game,job.Id,job.Owner,MergeRoot(job),job.Merge.Leaf,job.Merge.Stage,
            Fingerprint(folder,token),job.Merge.RegistryId,names.Select(n => Observe(files,n)).ToArray());
        VerifyArtifact(job,next);
        job = job with { Merge = job.Merge with { Next = next } };
        var temp = journal + "." + job.ImportToken.ToString("N");
        PatchOwnership.Create(temp,JsonSerializer.SerializeToUtf8Bytes(job));
        File.Move(temp,journal,true);
        pendingImport = job;
    }

    private void MoveRegistration(Registration item,string source,string target)
    {
        if (Observe(source,item.File) != item) throw new IOException();
        File.Move(Path.Combine(source,item.File),Path.Combine(target,item.File));
        if (Observe(target,item.File) != item) throw new IOException();
    }

    private void PublishMerge(ImportPlan job)
    {
        var plan = job.Merge;
        var registry = Registry(job);
        MergeRoot(job).Verify();
        if (registry != null)
        {
            VerifyRegistry(registry,plan.RegistryId);
            VerifyFolder(Registrations(job,true),plan.SavedFiles);
            VerifyFolder(Registrations(job,false),plan.NewFiles);
        }
        if (plan.Old != null)
        {
            VerifyFolder(Output(job),plan.Old.Directory);
            foreach (var item in plan.Old.Registrations) MoveRegistration(item,registry,Registrations(job,true));
            Directory.Move(Output(job),MergeTemporary(job,"-old"));
            if (Fingerprint(MergeTemporary(job,"-old"),CancellationToken.None) != plan.Old.Digest)
                throw new IOException("Merged output changed.");
        }
        if (plan.Delete) return;
        VerifyFolder(MergeTemporary(job,"-payload"),plan.Stage);
        Directory.Move(MergeTemporary(job,"-payload"),Output(job));
        VerifyFolder(Output(job),plan.Stage);
        foreach (var item in plan.Next.Registrations) MoveRegistration(item,Registrations(job,false),registry);
    }

    private void FinishMerge(ImportPlan job,bool committed)
    {
        var plan = job.Merge;
        CheckLeaf(plan.Leaf);
        MergeRoot(job).Verify();
        if (plan.Registry is not (null or "mod" or "irony-mod")) throw new IOException();
        var registry = Registry(job);
        if (registry != null) VerifyRegistry(registry,plan.RegistryId);
        var saved = Registrations(job,true);
        var created = Registrations(job,false);
        var live = Output(job);
        var previous = MergeTemporary(job,"-old");
        var stage = MergeTemporary(job,"-payload");
        if (plan.Old != null) VerifyArtifact(job,plan.Old);
        if (plan.Next != null) VerifyArtifact(job,plan.Next);
        if (saved != null && Exists(saved,true)) VerifyFolder(saved,plan.SavedFiles);
        if (created != null && Exists(created,true)) VerifyFolder(created,plan.NewFiles);
        void Retire(string path,string id)
        {
            if (!Exists(path,true)) return;
            VerifyFolder(path,id);
            CheckTree(path,CancellationToken.None);
            if (plan.Delete) Unprotect(new DirectoryInfo(path));
            Directory.Delete(path,true);
        }
        if (committed)
        {
            var file = Manifest(job);
            if (plan.Delete)
            {
                if (Exists(live,true)) throw new IOException();
                if (Exists(file,false)) File.Delete(file);
            }
            else
            {
                VerifyFolder(live,plan.Next.Directory);
                if (Fingerprint(live,CancellationToken.None) != plan.Next.Digest) throw new IOException();
                foreach (var item in plan.Next.Registrations)
                    if (Observe(registry,item.File) != item) throw new IOException();
                var tmp = file + "." + job.ImportToken.ToString("N");
                var content = JsonSerializer.SerializeToUtf8Bytes(plan.Next);
                if (!Exists(tmp,false)) PatchOwnership.Create(tmp,content);
                if (!File.ReadAllBytes(tmp).SequenceEqual(content)) throw new IOException();
                File.Move(tmp,file,true);
            }
            if (plan.Old != null) Retire(previous,plan.Old.Directory);
        }
        else
        {
            if (plan.Next != null)
            {
                foreach (var item in plan.Next.Registrations)
                    if (!Exists(Path.Combine(created,item.File),false) && Exists(Path.Combine(registry,item.File),false)
                        && Observe(registry,item.File) == item) MoveRegistration(item,registry,created);
                if (Exists(live,true) && PatchCompatibility.DirectoryId(live) == plan.Stage)
                    Directory.Move(live,stage);
            }
            if (plan.Old != null)
            {
                if (Exists(previous,true))
                {
                    VerifyFolder(previous,plan.Old.Directory);
                    Directory.Move(previous,live);
                }
                VerifyFolder(live,plan.Old.Directory);
                foreach (var item in plan.Old.Registrations)
                {
                    if (Exists(Path.Combine(saved,item.File),false)) MoveRegistration(item,saved,registry);
                    if (Observe(registry,item.File) != item) throw new IOException();
                }
            }
            if (!plan.Delete) Retire(stage,plan.Stage);
        }
        if (registry == null) return;
        foreach (var dir in new[]{created,saved})
        {
            if (!Exists(dir,true)) continue;
            foreach (var entry in Directory.EnumerateFiles(dir))
            {
                var reg = Observe(dir,Path.GetFileName(entry));
                if (dir == saved && (!committed || plan.Old?.Registrations.Contains(reg) != true)) throw new IOException();
                DescriptorPin.Remove(entry,reg.Proof,File.GetAttributes(entry));
            }
            Directory.Delete(dir);
        }
    }
}
