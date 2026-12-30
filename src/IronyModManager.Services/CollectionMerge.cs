using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text.Json;
using System.Threading;
using IronyModManager.DI;
using IronyModManager.IO.Common;
using IronyModManager.IO.Common.Mods;
using IronyModManager.Models.Common;
using IronyModManager.Parser.Common.Mod;
using IronyModManager.Parser.Common.Parsers;
using IronyModManager.Parser.Common.Parsers.Models;
using IronyModManager.Services.Common;
using IronyModManager.Shared;
using NaturalSort.Extension;

namespace IronyModManager.Services;

public partial class ModCollectionService
{
    private sealed record Product(string File, byte[] Body, byte[] Inner);
    private sealed record MergeOffer(IModCollection Source, IModCollection Draft, CollectionPatchWork.ImportPlan Job,
        MergeInput[] Inputs, Product[] Products, MergeEvidence Evidence, string Patch, string PatchProof,
        Dictionary<string,string> Names, string[] Templates, LegacyMerge Legacy, IMod[] Installed, string Kept);

    private string[] Templates()
    {
        var settings = StorageProvider.GetPreferences();
        return [settings.MergeCollectionModNameTemplate, settings.MergedCollectionNameTemplate];
    }

    private string FormatMergeName(string template,string prefix,string name)
    {
        var value = template?.Contains("{Name}") == true && template.Contains("{Merged}")
            ? IronyFormatter.Format(template,new { Name = name, Merged = prefix }) : $"{prefix} {name}";
        if (string.IsNullOrWhiteSpace(value) || value.Length > 256 || value.Any(char.IsControl))
            throw new InvalidDataException().Because("name");
        return value;
    }

    private List<IMod> DependencyOrder(List<IMod> mods)
    {
        var lookup = mods.ToLookup(x=>x.Name,StringComparer.Ordinal);
        var seen = new HashSet<IMod>(ReferenceEqualityComparer.Instance);
        var output = new List<IMod>();
        var pending = new Stack<(IMod Item,bool Emit)>();
        foreach (var mod in mods)
        {
            pending.Push((mod,false));
            while (pending.TryPop(out var next))
            {
                if (next.Emit) { output.Add(next.Item); continue; }
                if (!seen.Add(next.Item)) continue;
                pending.Push((next.Item,true));
                foreach (var dependency in (next.Item.Dependencies ?? []).Reverse())
                    if (lookup[dependency].FirstOrDefault() is { } child) pending.Push((child,false));
            }
        }
        return output;
    }

    private Product Render(IGame game,IMod mod)
    {
        byte[] Write(bool inner)
        {
            using var stream = new MemoryStream();
            if (!ModWriter.WriteDescriptorToStreamAsync(new ModWriterParameters {
                Mod = mod, DescriptorType = MapDescriptorType(game.ModDescriptorType)
            },stream,inner).GetAwaiter().GetResult() || stream.Length is 0 or > 16777216) throw new InvalidDataException();
            return stream.ToArray();
        }
        return new(Path.GetFileName(mod.DescriptorFile),Write(false),Write(true));
    }

    private string SourcePatch(IGame game,IModCollection source,out string absent) =>
        ResolveExportSource(game,source,GetPatchTargets(game,true,false,GetPatchModDirectory(game,source)),out absent);

    public FileProposal ReviewMerge(IGame game,string mode,string prefix,string modPrefix,IModCollection source,
        IMod[] members,IModCollection[] rows,IMod[] installed,string profile,Action<string> phase,CancellationToken token)
    {
        var compress = mode == "compress";
        // The user deletes the collection and its merged mod, but keeps the patch.
        var keep = mode == "purgeMergeKeep";
        if (keep) mode = "purgeMerge";
        var delete = mode == "purgeMerge";
        var legacy = delete && !File.Exists(Path.Combine(profile,"merged-" + source.OwnershipId.ToString("N") + ".json"));
        // Merged archives need descriptor files. Games without them load folders only.
        if (compress && !game.HasDescriptorFiles) throw new InvalidOperationException();
        if (gameStateSafetyService.IsLocked(game)) throw new InvalidOperationException().Because("locked");
        if (!source.IsSelected || source.Game != game.Type ||
            members.Length != source.Members.Count || members.Length > 50000 ||
            mode is not ("merge" or "compress" or "purgeMerge") ||
            !legacy && !game.SupportedMergeTypes.HasFlag(compress ? SupportedMergeTypes.Zip : SupportedMergeTypes.Basic))
            throw new InvalidOperationException();
        var templates = Templates();
        var name = delete ? source.Name : FormatMergeName(templates[0],prefix,source.Name);
        var old = rows.SingleOrDefault(r=>StringComparer.OrdinalIgnoreCase.Equals(r.Name.Trim(),name.Trim()));
        if (!delete && old?.CollectionId == source.CollectionId) throw new IOException().Because("sameName", source.Name);
        var row = Create();
        row.CollectionId = old?.CollectionId ?? Convert.ToHexString(RandomNumberGenerator.GetBytes(32));
        row.OwnershipId = old?.OwnershipId ?? Guid.NewGuid();
        row.PatchDirectoryName = old?.PatchDirectoryName ?? CollectionPatch.Prefix + Guid.NewGuid().ToString("N");
        row.OwnershipRoot = old?.OwnershipRoot;
        row.Name = old?.Name ?? name;
        row.MergedFolderName = old?.MergedFolderName;
        row.PatchModEnabled = !compress || source.PatchModEnabled;
        row.IsSelected = true;
        var inherited = legacy ? InspectLegacy(game,source,installed) : null;
        var leaf = legacy ? inherited.Leaf : delete ? source.MergedFolderName : row.Name.GenerateValidFileName();
        if (string.IsNullOrEmpty(leaf)) throw new IOException();
        if (rows.FirstOrDefault(r=>r.CollectionId != row.CollectionId &&
            string.Equals(r.MergedFolderName,leaf,StringComparison.OrdinalIgnoreCase)) is { } taken) throw new IOException().Because("taken",taken.Name);
        var work = new CollectionPatchWork(profile);
        using var held = work.Lock(game);
        if (work.Pending) throw new IOException().Because("pending");
        var inputs = new List<MergeInput>();
        var products = new List<Product>();
        var slots = new List<StoredMember>();
        var names = new Dictionary<string,string>(StringComparer.Ordinal);
        string absent = null;
        var patch = !delete && (compress || source.PatchModEnabled) ? SourcePatch(game,source,out absent) : null;
        string lost = null;
        var previousPatch = old == null ? null : SourcePatch(game,old,out lost);
        // The patch of the replaced collection is deleted with it, so it must not lie in a folder that is not used any more.
        if (lost == "earlier") throw new PatchMismatchException();
        var kept = keep ? previousPatch ?? throw new PatchMismatchException() : null;
        if (keep)
        {
            if (!IsExclusivePatch(game,source.CollectionId,source.PatchDirectoryName,kept,out var sharing))
                throw sharing == null ? new IOException() : new IOException().Because("shared",sharing);
            // An unreadable list is told before anything begins.
            new KeptPatchStore(profile).Read();
            previousPatch = null;
        }
        var copyPatch = compress && patch != null;
        var physical = work.InspectImport(game,row,copyPatch || previousPatch != null,false,Guid.NewGuid(),token);
        if (physical.Key != null && !IsExclusivePatch(game,row.CollectionId,physical.Key,Path.Combine(physical.Root.Path,physical.Key),out var shared))
            throw shared == null ? new IOException() : new IOException().Because("shared",shared);
        var folder = Path.Combine(work.FindMergeRoot(physical,leaf).Path,leaf);
        // For games without descriptor files this is only the prefix of the member key.
        var registry = game.HasDescriptorFiles ? "mod" : Shared.Constants.JsonModDirectory;
        var ext = registry == "mod" ? ".mod" : ".json";
        var sources = delete ? new List<IMod>() : members.Where(mod=> !mod.IsVirtual).ToList();
        if (!delete && sources.Count == 0) throw new InvalidOperationException("sources").Because("empty");
        if (!delete && sources.Find(mod=> !mod.IsValid || string.IsNullOrEmpty(mod.FullPath)) is { } unusable)
            throw new InvalidOperationException("sources").Because("mod",unusable.Name);
        // A source that cannot be read is reported as such. Only the output side blames the destination.
        T ReadSources<T>(Func<T> read)
        {
            try { return read(); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { throw new InvalidOperationException("sources",ex); }
        }
        ReadSources(() =>
        {
            foreach (var mod in sources)
            {
                token.ThrowIfCancellationRequested();
                try
                {
                    new PatchCompatibility().CheckReportRoot(mod.FullPath,false);
                    using var content = Directory.Exists(mod.FullPath) ? Directory.EnumerateFileSystemEntries(mod.FullPath).GetEnumerator() : null;
                    content?.MoveNext();
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                {
                    throw new InvalidOperationException("sources",ex).Because(ex.SaveProblem() ?? "mod",mod.Name);
                }
            }
            return true;
        });
        var targets = GetDescriptorPatchTargets(game,sources).Concat(GetPatchTargets(game,false,false,folder))
            .Select(t => physical.Root.Id == null ? t with { OptionalRoot = true } : t).ToArray();
        if (targets.Any(t=>t.RequireAbsent)) throw new IOException();
        using var guards = new PatchCompatibility().Acquire(targets);
        // Cached browse records deliberately omit dependency, replace_path and metadata fields.
        if (!delete)
        {
            var inventory = !game.HasDescriptorFiles ? null : Reader.DescriptorInventory(Path.Combine(game.UserDirectory,registry))
                .ToDictionary(x=>x.FileName,StringComparer.Ordinal);
            var parsed = new Dictionary<string,IMod>(StringComparer.Ordinal);
            var args = new ModParserArgs { BaseSteamDirectory = game.BaseSteamGameDirectory,
                IsProton = !string.IsNullOrWhiteSpace(game.LinuxProtonVersion), SteamAppId = game.SteamAppId };
            for (int i=0;i<sources.Count;i++)
            {
                token.ThrowIfCancellationRequested();
                var sourceMod = sources[i];
                if (!parsed.TryGetValue(sourceMod.DescriptorFile,out var full))
                {
                    if (inventory == null)
                    {
                        // The mod folder is the only source. The caller matches the complete catalog,
                        // including every metadata proof, before and after this read.
                        var metadata = Reader.ReadMetadata(sourceMod.FullPath,Shared.Constants.DescriptorJsonMetadata) ??
                            throw new IOException("Source metadata disappeared.");
                        full = ParseMetadata(game,metadata);
                        full.FileName = sourceMod.FileName;
                    }
                    else
                    {
                        var file = inventory[Path.GetFileName(sourceMod.DescriptorFile)];
                        full = Mapper.Map<IMod>(ModParser.Parse(file.Content,MapDescriptorModType(game.ModDescriptorType),args));
                    }
                    if ((full.Name ?? "") != sourceMod.Name || (full.FileName ?? "") != sourceMod.FileName)
                        throw new IOException("Registration changed.");
                    full.FullPath = sourceMod.FullPath;
                    full.DescriptorFile = sourceMod.DescriptorFile;
                    full.RemoteId = sourceMod.RemoteId;
                    parsed.Add(full.DescriptorFile,full);
                }
                sources[i] = full;
            }
        }
        var seen = new Dictionary<string,string>(StringComparer.OrdinalIgnoreCase);
        var repeated = 0;
        var modTag = IronyFormatter.Format(modPrefix,new { Name = source.Name });
        string Rename(string original) => FormatMergeName(templates[1],modTag,original);
        IMod Output(string stem,string label,string path)
        {
            var mod = DIResolver.Get<IMod>();
            mod.Game = game.Type;
            mod.DescriptorFile = registry + "/" + stem + ext;
            mod.Name = label;
            mod.Source = ModSource.Local;
            mod.FullPath = path;
            mod.FileName = path.Replace('\\','/');
            slots.Add(new() { Fields = (MemberFields)15, Descriptor = mod.DescriptorFile, Name = label, Path = path });
            return mod;
        }
        if (compress)
        {
            foreach (var current in sources)
            {
                token.ThrowIfCancellationRequested();
                var file = (Rename(current.Name.GenerateValidFileName()) + ".zip").GenerateValidFileName();
                var result = Output(Path.GetFileNameWithoutExtension(file),Rename(current.Name),Path.Combine(folder,file));
                if (!seen.TryAdd(file,current.DescriptorFile))
                {
                    if (seen[file] != current.DescriptorFile) throw new IOException("Merge archive name collision.");
                    repeated++;
                    continue;
                }
                result.Version = current.Version;
                result.VersionFallback = current.VersionFallback;
                result.ModVersion = current.ModVersion;
                result.RemoteId = current.RemoteId;
                result.Picture = current.Picture;
                result.ReplacePath = current.ReplacePath;
                result.Tags = current.Tags;
                result.UserDir = current.UserDir;
                result.Dependencies = current.Dependencies?.Select(Rename).ToList();
                var descriptor = Render(game,result);
                products.Add(descriptor);
                inputs.Add(new(current.FullPath,false,file,descriptor.Inner,[]));
                names[current.Name] = result.Name;
                names[current.DescriptorFile] = result.DescriptorFile;
            }
            if (patch != null)
            {
                names[source.PatchDirectoryName] = row.PatchDirectoryName;
                names[patch.Replace('\\','/')] = Path.Combine(physical.Root.Path,row.PatchDirectoryName).Replace('\\','/');
            }
        }
        else if (!delete)
        {
            var result = Output(leaf,row.Name,folder);
            var sorted = DependencyOrder(sources);
            result.Version = installed.OrderByDescending(x=>x.VersionData).FirstOrDefault()?.Version;
            result.UserDir = sorted.Where(x=>x.UserDir != null).SelectMany(x=>x.UserDir).ToList();
            result.ReplacePath = sorted.Where(x=>x.ReplacePath != null).SelectMany(x=>x.ReplacePath).ToList();
            result.AdditionalData = sorted.Where(x=>x.AdditionalData != null).SelectMany(x=>x.AdditionalData)
                .ToLookup(x=>x.Key,x=>x.Value).ToDictionary(x=>x.Key,x=>x.First());
            result.RelationshipData = sorted.Where(x=>x.RelationshipData != null).SelectMany(x=>x.RelationshipData).ToList();
            products.Add(Render(game,result));
            foreach (var mod in sorted) inputs.Add(new(mod.FullPath,false,null,null,mod.ReplacePath?.ToArray() ?? []));
            if (patch != null) inputs.Add(new(patch,true,null,null,[]));
        }
        physical = work.InspectMerge(game,physical,row,leaf,game.HasDescriptorFiles ? products.Select(p=>p.File).ToArray() : [],
            delete,previousPatch != null && !copyPatch,token,inherited?.Files,inherited?.Root);
        var oldFiles = physical.Merge.Old?.Registrations.Select(r=>registry+"/"+r.File).ToHashSet(StringComparer.OrdinalIgnoreCase) ?? [];
        var output = PatchCompatibility.Physical(folder);
        bool Overlap(string path)
        {
            if (string.IsNullOrEmpty(path)) return false;
            static bool Within(string a,string b) => string.Equals(a,b,StringComparison.OrdinalIgnoreCase) ||
                a.StartsWith(Path.TrimEndingDirectorySeparator(b)+Path.DirectorySeparatorChar,StringComparison.OrdinalIgnoreCase);
            return Within(path,output) || Within(output,path);
        }
        // An unreachable registration keeps its configured name.
        string Real(IMod mod) => mod.IsValid ? PatchCompatibility.Physical(mod.FullPath) :
            string.IsNullOrEmpty(mod.FullPath) ? null : Path.GetFullPath(mod.FullPath);
        var keys = new ModKeys();
        bool Replaced(IMod mod) => game.HasDescriptorFiles ? oldFiles.Contains(mod.DescriptorFile) :
            physical.Merge.Old != null && Real(mod) is { } real && (keys.SameFolder(real,output) || legacy && InFolder(mod,output));
        if (inputs.Any(i=>Overlap(PatchCompatibility.Physical(i.Path)))) throw new IOException();
        if (installed.FirstOrDefault(i=>Overlap(Real(i)) && !Replaced(i)) is { } occupant)
            throw new IOException().Because("occupied",occupant.Name);
        phase("reading");
        var evidence = ReadSources(() => ((IMergePayload)Files).Generate(inputs.ToArray(),game.GameFolders.ToArray(),null,token));
        var patchProof = copyPatch ? work.TreeDigest(patch,token) : null;
        var patchBytes = copyPatch ? Directory.EnumerateFiles(patch,"*",SearchOption.AllDirectories).Sum(p=>new FileInfo(p).Length) : 0;
        // The copied patch can lie on another disk than the merged mod.
        var spaces = new[] { (Path: output, Bytes: evidence.Bytes + products.Sum(x=>(long)x.Body.Length+x.Inner.Length)),
            (Path: PatchCompatibility.Physical(physical.Root.Path), Bytes: patchBytes) };
        foreach (var space in delete ? [] : spaces.GroupBy(x=>Path.GetPathRoot(x.Path),StringComparer.OrdinalIgnoreCase))
        {
            // A disk mounted into a folder has no drive letter to ask.
            if (space.Key.StartsWith(@"\\?\",StringComparison.Ordinal)) continue;
            var needed = space.Sum(x=>x.Bytes);
            if (needed == 0) continue;
            var free = new DriveInfo(space.Key).AvailableFreeSpace;
            if (free < needed) throw new MergeSpaceException(space.Key,needed,free);
        }
        row.Members = slots;
        row.MergedFolderName = leaf;
        var review = new FileReview(legacy ? "purgeLegacy" : mode,source.Name,game.Type,game.Type,row.Name,members.Length,sources.Count,
            delete ? 0 : members.Length-sources.Count,0,repeated,row.PatchModEnabled,patch!=null,patchBytes,products.Count,
            evidence.Bytes,old!=null,previousPatch!=null,true,delete?0:members.Length-sources.Count,leaf,
            game.HasDescriptorFiles ? oldFiles.Count : physical.Merge.Old == null ? 0 : 1,
            delete ? [] : members.Where(x=>x.IsVirtual).Take(32).Select(x=>x.Name is {Length:>256} n ? n[..256] : x.Name ?? x.DescriptorFile ?? "—").ToArray(),
            (!game.HasDescriptorFiles ? [leaf] : delete ? oldFiles : products.Select(p=>registry+"/"+p.File)).Take(32).ToArray(),absent);
        return new(review,new MergeOffer(source,row,physical,inputs.ToArray(),products.ToArray(),evidence,patch,patchProof,names,templates,inherited,installed,kept),null,[]);
    }

    public CollectionEditOutcome Merge(IGame game,FileProposal offer,IModCollection[] expected,string profile,
        Func<bool> current,Action beginCommit,Action<string> phase,CancellationToken token,Action provided = null)
    {
        var proof = (MergeOffer)offer.Authority;
        var job = proof.Job;
        var plan = job.Merge;
        var row = proof.Draft;
        lock (serviceLock)
        {
            var work = new CollectionPatchWork(profile);
            var all = StorageProvider.GetModCollections().ToList();
            var catalog = all.Where(x=>x.Game==game.Type).ToArray();
            var old = catalog.SingleOrDefault(x=>x.CollectionId==row.CollectionId);
            bool Valid() => current() && !gameStateSafetyService.IsLocked(game) && Templates().SequenceEqual(proof.Templates);
            if (work.Pending || !Valid() || (old!=null)!=offer.Review.Replace ||
                !catalog.Select(c=>(c.CollectionId,c.Name,c.IsSelected)).ToHashSet().SetEquals(expected.Select(c=>(c.CollectionId,c.Name,c.IsSelected))) ||
                catalog.SingleOrDefault(c=>c.IsSelected)?.CollectionId != proof.Source.CollectionId) return new("stale");
            using var output = work.ProvideOutput(game,job,Valid,provided,out var ready);
            if (!ready) return new("stale");
            using var lease = work.Lock(game);
            job = work.BindOutput(job);
            var files = game.HasDescriptorFiles ? proof.Products.Select(p=>p.File).ToArray() : [];
            bool Reviewed()
            {
                if (!Valid()) return false;
                var inherited = proof.Legacy;
                if (inherited != null)
                {
                    var now = InspectLegacy(game,old,proof.Installed);
                    if (now.Root != inherited.Root || now.Leaf != inherited.Leaf || !now.Files.SequenceEqual(inherited.Files)) return false;
                }
                var physical = work.InspectImport(game,row,job.Key!=null,false,job.ImportToken,token);
                var actual = work.InspectMerge(game,physical,old ?? row,plan.Leaf,files,plan.Delete,plan.DropPatch,token,inherited?.Files,inherited?.Root);
                return JsonSerializer.Serialize(actual) == JsonSerializer.Serialize(job) &&
                    (job.Key==null || ExclusivePatch(game,row.CollectionId,job.Key,Path.Combine(job.Root.Path,job.Key))) &&
                    (proof.Patch==null || SourcePatch(game,proof.Source,out _)==proof.Patch) &&
                    (proof.Kept==null || SourcePatch(game,old,out _)==proof.Kept && ExclusivePatch(game,old.CollectionId,old.PatchDirectoryName,proof.Kept)) &&
                    (proof.PatchProof==null || work.TreeDigest(proof.Patch,token)==proof.PatchProof);
            }
            if (!Reviewed()) return new("stale");
            var committed = false;
            try
            {
                phase(offer.Review.Format=="compress" ? "compress" : "generate");
                work.StageImport(job,null,null,new PortableOrder("merge",row.Name,game.Type,[],Digest:proof.Evidence.Digest),
                    token,null,patch=>
                {
                    if (patch != null) work.CopyMergedPatch(proof.Patch,patch,proof.Names,token);
                    if (plan.Delete) return;
                    work.GenerateMerge((destination,registry)=>
                    {
                        var output = ((IMergePayload)Files).Generate(proof.Inputs,game.GameFolders.ToArray(),destination,token);
                        if (output != proof.Evidence) throw new IOException("Sources changed.");
                        phase("validate");
                        foreach (var product in proof.Products)
                        {
                            token.ThrowIfCancellationRequested();
                            var path = registry == null ? null : Path.Combine(registry,product.File);
                            if (path != null)
                            {
                                PatchOwnership.Create(path,product.Body);
                                if (!File.ReadAllBytes(path).SequenceEqual(product.Body)) throw new IOException();
                            }
                            if (offer.Review.Format == "compress") File.SetAttributes(path,File.GetAttributes(path)|FileAttributes.ReadOnly);
                            else
                            {
                                var inner = Path.Combine(destination,game.HasDescriptorFiles ? Shared.Constants.DescriptorFile : Shared.Constants.DescriptorJsonMetadata);
                                Directory.CreateDirectory(Path.GetDirectoryName(inner));
                                PatchOwnership.Create(inner,product.Inner);
                            }
                        }
                    },files,token);
                });
                phase("reading");
                if (!Valid() || !work.StillReviewed(token) ||
                    plan.Old != null && work.TreeDigest(work.MergedFolder(job),token) != plan.Old.Digest ||
                    proof.PatchProof!=null && work.TreeDigest(proof.Patch,token)!=proof.PatchProof ||
                    ((IMergePayload)Files).Generate(proof.Inputs,game.GameFolders.ToArray(),null,token)!=proof.Evidence)
                    return new("stale");
                if (!Valid()) return new("stale");
                token.ThrowIfCancellationRequested();
                if (proof.Kept != null) work.CheckKeep(old,proof.Kept);
                if (plan.Delete) ForgetSolverState(old.Name);
                // The entry has no effect while the collection exists, so a stop after it changes nothing.
                if (proof.Kept != null) KeepPatch(profile,old,proof.Kept);
                beginCommit();
                phase("install");
                work.PublishImport();
                if (old!=null) all.Remove(old);
                if (!plan.Delete)
                {
                    row.OwnershipRoot = job.Key==null || plan.DropPatch ? null : job.Root.Id;
                    foreach (var item in catalog) item.IsSelected=false;
                    all.Add(row);
                }
                phase("commit");
                StorageProvider.PublishImportedCollections(all);
                committed=true;
            }
            finally { work.FinishImport(committed); }
            // The registration of the patch goes with the collection.
            var registered = plan.Delete && (proof.Kept != null || plan.DropPatch) ? Unregister(game,old.PatchDirectoryName,proof.Kept) : null;
            return new("changed",all.Where(x=>x.Game==game.Type).OrderBy(x=>x.Name,StringComparer.OrdinalIgnoreCase.WithNaturalSort()).ToArray(),
                plan.Delete ? null : row.CollectionId, Reason: registered == null ? null : "registered", Detail: registered);
        }
    }
}
