using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading;
using IronyModManager.IO.Common;
using IronyModManager.IO.Common.Readers;
using IronyModManager.Models.Common;

namespace IronyModManager.Services;

internal sealed partial class CollectionPatchWork
{
    internal sealed record Registration(string File, DescriptorProof Proof);
    internal sealed record Artifact(string Game, string Collection, Guid Owner, PhysicalRoot Root, string Leaf,
        string Directory, string Digest, string RegistryId, Registration[] Registrations);
    internal sealed record MergePlan(string Leaf, string Registry, string RegistryId, Artifact Old,
        bool Delete, bool DropPatch, string Stage = null, string NewFiles = null, string SavedFiles = null, Artifact Next = null);

    public string TreeDigest(string folder,CancellationToken token) => Fingerprint(folder,token);
    private string Manifest(ImportPlan job) => Path.Combine(profile, "merged-" + job.Owner.ToString("N") + ".json");
    private string Registry(ImportPlan job) => Path.Combine(job.Root.Data,job.Merge.Registry);
    private string Registrations(ImportPlan job,bool saved) => Path.Combine(Registry(job),
        ".irony-stage-" + job.ImportToken.ToString("N") + (saved ? "-prior" : "-new"));
    private string Output(ImportPlan job) => Path.Combine(job.Root.Path,job.Merge.Leaf);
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

    private void VerifyArtifact(ImportPlan job,Artifact item)
    {
        if (item.Game != job.Game || item.Collection != job.Id || item.Owner != job.Owner || item.Root != job.Root ||
            item.Leaf != job.Merge.Leaf || item.RegistryId != job.Merge.RegistryId || item.Registrations.Length is 0 or > 50000)
            throw new IOException();
        foreach (var registration in item.Registrations)
        {
            CheckLeaf(registration.File);
            if (!registration.File.EndsWith(job.Merge.Registry == "mod" ? ".mod" : ".json",StringComparison.Ordinal))
                throw new IOException();
        }
    }

    public ImportPlan InspectMerge(ImportPlan job, IModCollection model, string leaf, string registry,
        string[] descriptors,bool delete,bool dropPatch,CancellationToken token)
    {
        CheckLeaf(leaf);
        if (registry is not ("mod" or "irony-mod") || !locked.Contains(job.Root)) throw new IOException();
        var directory = Path.Combine(job.Root.Data,registry);
        var guard = new PatchCompatibility();
        guard.VerifyDescriptorSource(directory);
        var plan = new MergePlan(leaf,registry,PatchCompatibility.DirectoryId(directory),null,delete,dropPatch);
        job = job with { Merge = plan };
        var location = Output(job);
        var receipt = Manifest(job);
        if (Path.GetFullPath(profile).StartsWith(location + Path.DirectorySeparatorChar,StringComparison.OrdinalIgnoreCase)
            || string.Equals(Path.GetFullPath(profile),location,StringComparison.OrdinalIgnoreCase)) throw new IOException();
        foreach (var root in locked.DistinctBy(x=>x.Id))
        {
            PatchOwnership.CheckName(root.Path,leaf,root.Id != job.Root.Id);
            PatchOwnership.CheckName(Path.Combine(root.Path,PatchCompatibility.OwnershipDirectory),leaf,true);
        }
        var previous = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        if (Exists(receipt,false))
        {
            using var input = guard.OpenReportInput(receipt);
            if (input.Length > 32 << 20 || model.MergedFolderName != leaf) throw new IOException();
            var old = JsonSerializer.Deserialize<Artifact>(input) ?? throw new IOException();
            VerifyArtifact(job,old);
            VerifyFolder(location,old.Directory);
            CheckTree(location,token);
            if (old.Digest != Fingerprint(location,token)) throw new IOException();
            foreach (var entry in old.Registrations)
            {
                token.ThrowIfCancellationRequested();
                if (!previous.Add(entry.File) || Observe(directory,entry.File) != entry) throw new IOException();
            }
            plan = plan with { Old = old };
        }
        else if (delete || Exists(location,true) || model.MergedFolderName != null && model.MergedFolderName != leaf) throw new IOException();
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

    private ImportPlan PrepareMerge(ImportPlan job)
    {
        string Create(string path)
        {
            PatchOwnership.CheckName(Path.GetDirectoryName(path),Path.GetFileName(path),true);
            Directory.CreateDirectory(path);
            return PatchCompatibility.DirectoryId(path);
        }
        return job with { Merge = job.Merge with {
            Stage = job.Merge.Delete ? null : Create(Temporary(job,"-payload")),
            NewFiles = Create(Registrations(job,false)), SavedFiles = Create(Registrations(job,true)) } };
    }

    public void GenerateMerge(Action<string,string> generate,string[] names,CancellationToken token)
    {
        var job = pendingImport;
        var folder = Temporary(job,"-payload");
        var files = Registrations(job,false);
        VerifyFolder(folder,job.Merge.Stage);
        VerifyFolder(files,job.Merge.NewFiles);
        generate(folder,files);
        CheckTree(folder,token);
        var next = new Artifact(job.Game,job.Id,job.Owner,job.Root,job.Merge.Leaf,job.Merge.Stage,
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
        VerifyFolder(registry,plan.RegistryId);
        VerifyFolder(Registrations(job,true),plan.SavedFiles);
        VerifyFolder(Registrations(job,false),plan.NewFiles);
        if (plan.Old != null)
        {
            VerifyFolder(Output(job),plan.Old.Directory);
            foreach (var item in plan.Old.Registrations) MoveRegistration(item,registry,Registrations(job,true));
            Directory.Move(Output(job),Temporary(job,"-old"));
            if (Fingerprint(Temporary(job,"-old"),CancellationToken.None) != plan.Old.Digest)
                throw new IOException("Merged output changed.");
        }
        if (plan.Delete) return;
        VerifyFolder(Temporary(job,"-payload"),plan.Stage);
        Directory.Move(Temporary(job,"-payload"),Output(job));
        VerifyFolder(Output(job),plan.Stage);
        foreach (var item in plan.Next.Registrations) MoveRegistration(item,Registrations(job,false),registry);
    }

    private void FinishMerge(ImportPlan job,bool committed)
    {
        var plan = job.Merge;
        CheckLeaf(plan.Leaf);
        if (plan.Registry is not ("mod" or "irony-mod")) throw new IOException();
        var registry = Registry(job);
        VerifyFolder(registry,plan.RegistryId);
        var saved = Registrations(job,true);
        var created = Registrations(job,false);
        var live = Output(job);
        var previous = Temporary(job,"-old");
        var stage = Temporary(job,"-payload");
        if (plan.Old != null) VerifyArtifact(job,plan.Old);
        if (plan.Next != null) VerifyArtifact(job,plan.Next);
        if (Exists(saved,true)) VerifyFolder(saved,plan.SavedFiles);
        if (Exists(created,true)) VerifyFolder(created,plan.NewFiles);
        void Retire(string path,string id)
        {
            if (!Exists(path,true)) return;
            VerifyFolder(path,id);
            CheckTree(path,CancellationToken.None);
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
