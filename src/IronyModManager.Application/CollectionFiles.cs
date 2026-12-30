using System;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using IronyModManager.Services.Common;
using IronyModManager.Shared;

namespace IronyModManager.Application;

public sealed record FileOperation(string Status, FileReview Review = null, long Size = 0,
    string[] ProtectedRoots = null, int Installed = 0, Guid? Ticket = null,
    [property: System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)] string Reason = null,
    [property: System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)] string Detail = null,
    [property: System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingDefault)] long Needed = 0,
    [property: System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingDefault)] long Free = 0,
    [property: System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)] string Target = null);

public sealed partial class GameWorkspace
{
    private FileProposal reviewedFile;

    public void ForgetFile() => reviewedFile = null;

    public FileOperation ReviewFile(ReportScope scope, DiscoveryRoot root, string profile, string format,
        string path, string name, Stream output, CancellationToken token, Action<string> phase = null, Func<string,string> label = null)
    {
        lock (selectionLock)
        {
            // These read or move the patch of the open collection.
            var returned = (output == null ? format is "merge" or "compress" or "purgeMerge" or "purgeMergeKeep" : format is "native" or "whole") &&
                ReportCurrent(scope, root, out var current) ? LinkPatch(current, profile, root, library.Active?.Model) : null;
            try { return ReviewLinked(scope, root, profile, format, path, name, output, token, phase, label); }
            catch (PatchCompatibilityException) when (returned != null)
            {
                return new("mismatch", Reason: returned.Reason, Detail: returned.Detail);
            }
        }
    }

    private FileOperation ReviewLinked(ReportScope scope, DiscoveryRoot root, string profile, string format,
        string path, string name, Stream output, CancellationToken token, Action<string> phase, Func<string,string> label)
    {
        lock (selectionLock)
        {
            reviewedFile = null;
            if (!ReportCurrent(scope, root, out var game) || installed.Plan?.MatchesCatalog(game, installed.Mods, token) != true)
                return new("stale");
            var service = (ICollectionFileService)collections;
            var purge = format is "purgeMerge" or "purgeMergeKeep";
            if (output == null && format is "merge" or "compress" || output == null && purge)
            {
                if (scope.Inspection == null || projection == null || !purge &&
                    projection.Rows.Any(r=>r.Availability=="ambiguous")) return new("stale");
                reviewedFile = service.ReviewMerge(game,format,label("MergedCollectionPrefix"),label("MergeCompressModPrefix"),
                    library.Active.Model,projection.Rows.Select(r=>r.Mod).ToArray(),library.Entries.Select(e=>e.Model).ToArray(),
                    installed.Mods.ToArray(),profile,phase,token);
                // The user agreed to delete the folder that the question named. The apply checks the reviewed one again.
                if (purge && path != null && path != collections.FindMergedFolder(game,library.Active.Model))
                {
                    reviewedFile = null;
                    return new("stale");
                }
                if (!ReportCurrent(scope,root,out _) || !installed.Plan.MatchesCatalog(game,installed.Mods,token)) return new("stale");
                return new("preview",reviewedFile.Review);
            }
            if (output == null)
            {
                var proposal = service.Preview(game,path,format,name,library.Entries.Select(e => e.Model).ToArray(),
                    installed.Mods.ToArray(),profile,token);
                if (!proposal.Review.Compatible) return new("incompatible", proposal.Review, Target: proposal.Target);
                reviewedFile = proposal;
                return new("preview",proposal.Review);
            }
            if (scope.Inspection == null || projection == null || projection.Rows.Any(r => r.Availability == "ambiguous") && format != "order")
                return new("stale");
            var review = service.Export(game,library.Active.Model,projection.Rows.Select(r => r.Mod).ToArray(),format,output,token);
            if (!ReportCurrent(scope,root,out _) || !installed.Plan.MatchesCatalog(game,installed.Mods,token)) return new("stale");
            var paths = new[] { profile,game.UserDirectory,game.CustomModDirectory,Path.GetDirectoryName(game.ExecutableLocation) }
                // The mod folder can be a link that leads out of the data folder.
                .Append(string.IsNullOrWhiteSpace(game.UserDirectory) ? null : Path.Combine(game.UserDirectory,"mod"))
                .Concat(game.WorkshopDirectory ?? [])
                .Where(p => !string.IsNullOrWhiteSpace(p)).Distinct().ToArray();
            var roots = paths;
            paths = roots.Concat(installed.Mods.Select(m => m.FullPath).Where(p =>
                !string.IsNullOrWhiteSpace(p) && !roots.Any(r => p.StartsWith(Path.TrimEndingDirectorySeparator(r) +
                    Path.DirectorySeparatorChar,OperatingSystem.IsWindows()?StringComparison.OrdinalIgnoreCase:StringComparison.Ordinal))))
                .Concat(installed.Plan.LinkedMods(roots.Where(p => p != profile))).Where(p => !string.IsNullOrWhiteSpace(p)).Distinct().ToArray();
            if (paths.Sum(p => (long)p.Length) > 120000) return new("failed");
            return new("ready",review,output.Length,paths);
        }
    }

    public async Task<FileOperation> ApplyFile(ReportScope scope, DiscoveryRoot root, string profile,
        Action beginCommit, Action<string> phase, CancellationToken token)
    {
        // A created mod folder outlives an operation that stops before its commit. The scan still says it is absent.
        var created = false;
        try
        {
            return await ApplyReviewedFile(scope,root,profile,() => { beginCommit(); created = false; },phase,() => created = true,token);
        }
        finally
        {
            if (created)
            {
                try { await InspectAsync(scope.GameId,true,root,CancellationToken.None,replacing:scope.Scan); }
                catch (Exception ex) when (ex is not OutOfMemoryException) { }
            }
        }
    }

    private async Task<FileOperation> ApplyReviewedFile(ReportScope scope, DiscoveryRoot root, string profile,
        Action beginCommit, Action<string> phase, Action created, CancellationToken token)
    {
        var proposal = reviewedFile;
        reviewedFile = null;
        var merging = proposal?.Review.Format is "merge" or "compress" or "purgeMerge" or "purgeLegacy";
        var installedCount = 0;
        (string Descriptor, string Path)[] generated = null;
        string[] unpacked = null;
        var descriptorFiles = true;
        string registered = null;
        var status = "changed";
        lock (selectionLock)
        {
            if (proposal == null || !ReportCurrent(scope,root,out var game) || !Drain()) return new("stale");
            var census = installed.Plan;
            bool Current() => ReportCurrent(scope,root,out _) && census?.MatchesCatalog(game,installed.Mods,token) == true;
            void Provided()
            {
                census = census.WithLocalRoot(game);
                created();
            }
            if (!Current()) return new("stale");
            descriptorFiles = game.HasDescriptorFiles;
            var committed = false;
            CollectionEditOutcome result;
            try
            {
                result = merging ? ((ICollectionFileService)collections).Merge(game,proposal,library.Entries.Select(e=>e.Model).ToArray(),
                    profile,Current,()=>{ beginCommit(); committed=true; },phase,token,Provided) : ((ICollectionFileService)collections).Import(game, proposal,library.Entries.Select(e => e.Model).ToArray(),
                    profile,Current,() => { beginCommit(); committed = true; phase("commit"); },token,Provided);
            }
            catch (Exception ex) when (ex is not (OutOfMemoryException or OperationCanceledException) && proposal.Review.Format == "purgeLegacy" &&
                !File.Exists(Path.Combine(profile,"collection-work.json")))
            {
                // Everything is back in its place. The user hears why and can still delete the collection alone.
                var (reason, detail) = ex.Cause();
                return new("destination",Reason: reason,Detail: detail);
            }
            catch (Exception ex) when (ex is not OutOfMemoryException)
            {
                if (!committed && !File.Exists(Path.Combine(profile,"collection-work.json")))
                {
                    if (merging && ex.Cause() is { Reason: "history" } history) return new("destination",Reason: history.Reason,Detail: history.Detail);
                    if (merging && ex is not OperationCanceledException) return new("stale");
                    throw;
                }
                recoveryRequired = true;
                return new("recovery");
            }
            if (result.Rows == null) return new(result.Status);
            registered = result.Reason == "registered" ? result.Detail : null;
            if (proposal.Review.Format is "merge" or "compress")
                generated = result.Rows.Single(row => row.IsSelected).Members
                    .Select(member => (member.Descriptor, Path.GetFullPath(member.Path))).ToArray();
            projection = null;
            history.Clear();
            library = BuildLibrary(result.Rows,library.Stamp,root,CancellationToken.None);
            OfferKept(game,profile,root,proposal.Review.Format is "purgeMerge" or "purgeLegacy" ? null : library.Active?.Info.Id);
            if (proposal.Bundle != null)
            {
                phase("install");
                status = "partial";
                var paths = proposal.Assets.Select(p => Path.Combine(proposal.Bundle,p)).ToArray();
                // Without descriptor files the refresh below registers the unpacked folders.
                if (!descriptorFiles) unpacked = paths;
                var dataset = installed;
                ReloadEffects Run(string evidence) => mods.ReloadDescriptors(game,dataset.Plan,dataset.Mods.ToArray(),[],
                    evidence,() => installed == dataset,phase,CancellationToken.None,paths);
                try
                {
                    var plan = descriptorFiles ? Run(null) : new ReloadEffects("discovery");
                    if (plan.Status == "planned" && plan.Create == paths.Length && plan.Update == 0)
                    {
                        var applied = Run(plan.Evidence);
                        installedCount = applied.Created;
                        if (applied.Status == "complete" && applied.Created == paths.Length) status = "changed";
                    }
                }
                catch (Exception ex) when (ex is not OutOfMemoryException) { status = "partial"; }
            }
        }
        if (!merging && proposal.Bundle == null && !proposal.Review.Patch) return new(status,proposal.Review);
        phase("reconciling");
        try
        {
            var snapshot = await InspectAsync(scope.GameId,true,root,CancellationToken.None,replacing:scope.Scan);
            if (snapshot.Discovery?.Authoritative == true)
            {
                if (unpacked != null)
                {
                    lock (selectionLock)
                    {
                        var comparer = OperatingSystem.IsWindows() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal;
                        var found = installed.Mods.Where(mod => mod.IsValid && !string.IsNullOrEmpty(mod.FullPath))
                            .Select(mod => mods.ResolveLocation(mod.FullPath)).ToHashSet(comparer);
                        installedCount = unpacked.Count(path => found.Contains(mods.ResolveLocation(path)));
                        if (installedCount == unpacked.Length) status = "changed";
                    }
                }
                if (generated != null)
                {
                    lock (selectionLock)
                    {
                        // A copy with the same folder name may own the plain key; the path identifies the result.
                        if (!descriptorFiles) generated = generated.Select(g => ("", g.Path)).ToArray();
                        // The list may name the folder by another configured name of the same root.
                        generated = generated.Select(g => (g.Descriptor, mods.ResolveLocation(g.Path))).ToArray();
                        var bindings = installed.Mods.Where(mod => mod.IsValid && !string.IsNullOrEmpty(mod.FullPath))
                            .Select(mod => (descriptorFiles ? mod.DescriptorFile : "", mods.ResolveLocation(mod.FullPath))).ToHashSet();
                        if (!generated.All(bindings.Contains)) return new("recovery", proposal.Review);
                    }
                }
                // The scan has tried it again for a kept patch.
                if (registered != null && File.Exists(registered))
                    return new(status,proposal.Review,Installed:installedCount,Reason:"registered",Detail:registered);
                return new(status,proposal.Review,Installed:installedCount);
            }
        }
        catch (Exception ex) when (ex is not OutOfMemoryException) { }
        return new("recovery",proposal.Review,Installed:installedCount);
    }
}
