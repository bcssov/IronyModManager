using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Threading;
using IronyModManager.IO.Common;
using IronyModManager.IO.Common.Mods;
using IronyModManager.Models.Common;
using IronyModManager.Services.Common;
using IronyModManager.Shared;
using NaturalSort.Extension;

namespace IronyModManager.Services;

public partial class ModCollectionService : ICollectionFileService
{
    private ICollectionFiles Files => (ICollectionFiles)modCollectionExporter;
    private sealed record Proposal(string File, string Database, PortableOrder Input, IModCollection Draft,
        CollectionPatchWork.ImportPlan Physical, Dictionary<string,string> Rename);

    public FileReview Export(IGame game, IModCollection model, IMod[] members, string format, Stream target, CancellationToken token)
    {
        if (format is not ("order" or "native" or "whole" or "launcher" or "launcherOld") ||
            members.Length != model.Members.Count || members.Length > 50000) throw new InvalidDataException();
        var external = format is "launcher" or "launcherOld";
        var whole = format == "whole";
        var sources = new Dictionary<string,PortableAsset>(OperatingSystem.IsWindows() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal);
        var payloads = new OutgoingPayloadNames();
        var output = new List<PortableMember>();
        var skipped = new List<string>();
        for (var i = 0; i < members.Length; i++)
        {
            token.ThrowIfCancellationRequested();
            var slot = model.Members[i];
            var mod = members[i];
            if (external)
            {
                if (mod.RemoteId is not > 0 || mod.Source == ModSource.Local) continue;
                output.Add(new(null, mod.Name, null, mod.Source == ModSource.Steam ? mod.RemoteId : null,
                    mod.Source == ModSource.Paradox ? mod.RemoteId : null));
                continue;
            }
            string bundle = null;
            // As in v1, a mod whose path does not exist stays in the list without its files. One that exists but
            // cannot be read still stops the export, and so does a listed mod whose disk drops out meanwhile.
            if (whole && (mod.IsVirtual || !mod.IsValid && !File.Exists(mod.FullPath) && !Directory.Exists(mod.FullPath)))
                skipped.Add(new[] { mod.Name, mod.DescriptorFile, "—" }.First(n => !string.IsNullOrWhiteSpace(n)));
            else if (whole)
            {
                if (!mod.IsValid || string.IsNullOrEmpty(mod.FullPath)) throw new IOException();
                if (!sources.TryGetValue(mod.FullPath, out var item))
                {
                    var extension = File.Exists(mod.FullPath) ? Path.GetExtension(mod.FullPath) : "";
                    var key = payloads.Reserve("mod_" + sources.Count.ToString("D6"), extension);
                    sources.Add(mod.FullPath, item = new(key, mod.FullPath));
                }
                bundle = item.Key;
            }
            output.Add(new(slot.Descriptor, slot.Name, null, slot.Source?.SteamId,
                slot.Source?.ParadoxId, (int)slot.Fields, slot.Source != null, bundle));
        }
        var order = new PortableOrder(format, model.Name, external ? game.ParadoxGameId : game.Type, output.ToArray(), model.PatchModEnabled);
        var patch = format is "native" or "whole";
        IReadOnlyCollection<PatchTarget> targets = patch ? GetPatchTargets(game, true, false, GetPatchModDirectory(game, model)) : [];
        var guards = targets.Select(t => t with { Leaf = null }).ToList();
        if (whole) guards.AddRange(GetDescriptorPatchTargets(game, members.Where(m => !m.IsVirtual)));
        using var held = guards.Count == 0 ? null : new PatchCompatibility().Acquire([.. guards]);
        string absent = null;
        var folder = patch ? ResolveExportSource(game, model, targets, out absent) : null;
        Files.Write(target, order, folder, sources.Values, token);
        if (patch && folder != ResolveExportSource(game, model, targets, out _)) throw new IOException();
        return new(format, model.Name, game.Type, game.Type, model.Name, output.Count, whole ? output.Count - skipped.Count : members.Count(m => !m.IsVirtual),
            whole ? skipped.Count : members.Count(m => m.IsVirtual), 0, 0, model.PatchModEnabled, folder != null, 0, sources.Count, 0,
            false, false, true, members.Length - output.Count,
            Skipped: whole ? skipped.Take(32).Select(n => n.Length > 256 ? n[..256] : n).ToArray() : null, PatchMissing: absent);
    }

    // As in v1, a format is offered only where the game or its launcher can use it.
    public string[] ListFormats(IGame game)
    {
        var formats = new List<string> { "native", "whole", "file", "active" };
        if (game.AdvancedFeatures == GameAdvancedFeatures.Full) formats.Add("order");
        if (game.ModDescriptorType != ModDescriptorType.JsonMetadataV2) formats.AddRange(["launcher", "database", "beta"]);
        if (game.ModDescriptorType == ModDescriptorType.DescriptorMod) formats.AddRange(["launcherOld", "paradoxos"]);
        return [.. formats];
    }

    // Only problems of the chosen file are reported as problems of the file.
    private PortableOrder InspectFile(string path, string database, CancellationToken token)
    {
        try { return Files.Inspect(path, database, token); }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            ex.Because(ex is InvalidDataException or System.Text.Json.JsonException or System.Xml.XmlException ? "format" :
                ex is FileNotFoundException or DirectoryNotFoundException ? "missing" : ex.Cause().Reason ?? "file");
            throw;
        }
    }

    private T InspectPatch<T>(Func<T> inspect)
    {
        try { return inspect(); }
        catch (Exception ex) when (ex is not (OperationCanceledException or PatchMismatchException))
        {
            ex.Because(ex.Cause().Reason switch { "pending" => "pending", "denied" => "patchDenied", "inUse" => "patchInUse", _ => "patch" });
            throw;
        }
    }

    public FileProposal Preview(IGame game, string path, string format, string name, IModCollection[] rows,
        IMod[] installed, string profile, CancellationToken token)
    {
        string database = format is "database" or "beta" ? format : null;
        if (database != null) path = Path.Combine(game.UserDirectory, database == "beta" ? "launcher-v2_openbeta.sqlite" : "launcher-v2.sqlite");
        // The list that the launcher wrote for the game.
        var active = format == "active";
        if (active) path = Path.Combine(game.UserDirectory, game.ModDescriptorType switch
        {
            ModDescriptorType.DescriptorMod => "dlc_load.json",
            ModDescriptorType.JsonMetadata => "content_load.json",
            _ => "playsets.json"
        });
        PortableOrder input;
        try { input = InspectFile(path, database, token); }
        catch (Exception ex) when (active && ex.Cause().Reason == "missing") { throw new IOException().Because("inactive"); }
        if (active && input.Members.Length == 0) throw new IOException().Because("inactive");
        if (database != null && input.Format != database || input.Members.Length > 50000) throw new InvalidDataException();
        var native = input.Format is "native" or "legacy";
        var compatible = input.Game == null ? !native :
            StringComparer.OrdinalIgnoreCase.Equals(input.Game, native ? game.Type :
                input.Format.StartsWith("paradoxos", StringComparison.Ordinal) ? game.SteamAppId.ToString() : game.ParadoxGameId);
        name = (name ?? input.Name)?.Trim();
        if (string.IsNullOrWhiteSpace(name) || name.Length > 256 || name.Any(char.IsControl) ||
            input.Name?.Length > 256 || input.Game?.Length > 128) throw new InvalidDataException();
        if (!compatible)
        {
            var target = GameService.Get().FirstOrDefault(g => native ? StringComparer.OrdinalIgnoreCase.Equals(g.Type, input.Game) :
                input.Game != null && StringComparer.OrdinalIgnoreCase.Equals(input.Game, input.Format.StartsWith("paradoxos", StringComparison.Ordinal) ?
                    g.SteamAppId.ToString() : g.ParadoxGameId));
            // The mods of the other game are not read yet, so nothing can be matched.
            return new(new(input.Format, input.Name, input.Game, target?.Type ?? game.Type, name, input.Members.Length, 0, 0, 0, 0,
                input.Enabled, input.Patch, input.PatchBytes, input.Bundles?.Length ?? 0, input.ModBytes, false, false, false),
                null, null, [], target?.Abrv);
        }
        var existing = rows.SingleOrDefault(r => StringComparer.OrdinalIgnoreCase.Equals(r.Name.Trim(), name));
        var draft = Create() ?? throw new InvalidDataException();
        draft.Name = existing?.Name ?? name;
        draft.PatchModEnabled = native ? input.Enabled : existing?.PatchModEnabled ?? true;
        draft.IsSelected = true;
        draft.CollectionId = existing?.CollectionId ?? Convert.ToHexString(RandomNumberGenerator.GetBytes(32));
        draft.PatchDirectoryName = existing?.PatchDirectoryName ?? CollectionPatch.Prefix + Guid.NewGuid().ToString("N");
        draft.OwnershipId = existing?.OwnershipId ?? Guid.NewGuid();
        draft.OwnershipRoot = existing?.OwnershipRoot;
        draft.MergedFolderName = existing?.MergedFolderName;
        var bundles = input.Bundles ?? [];
        var transaction = Guid.NewGuid();
        var physical = compatible && (input.Patch || bundles.Length > 0) ?
            InspectPatch(() => new CollectionPatchWork(profile).InspectImport(game, draft, input.Patch, bundles.Length > 0, transaction,token)) : null;
        if (physical?.Key != null && !IsExclusivePatch(game, draft.CollectionId, physical.Key, Path.Combine(physical.Root.Path, physical.Key), out var shared))
            throw shared == null ? new IOException() : new IOException().Because("shared", shared);
        var rename = bundles.Select((key,i) => (key, value: "imm_" + transaction.ToString("N") + "_" + i +
            (Path.GetExtension(key).ToLowerInvariant() is ".zip" or ".bin" ? Path.GetExtension(key) : ""))).ToDictionary(t => t.key,t => t.value);
        var descriptors = installed.ToLookup(m => m.DescriptorFile, StringComparer.OrdinalIgnoreCase);
        var keys = new ModKeys();
        var copies = new ModLookup(installed);
        var paths = installed.ToLookup(m => m.FullPath?.Replace('\\','/'), StringComparer.OrdinalIgnoreCase);
        var nativePaths = installed.Where(m => !string.IsNullOrWhiteSpace(m.FullPath)).ToLookup(m => m.FullPath,StringComparer.OrdinalIgnoreCase);
        var completePaths = input.Members.All(m => (m.Fields & (int)MemberFields.Path) != 0);
        // Same order as stored members. A foreign file's path never overrides its provider id.
        IMod[] Copies(PortableMember member) => !keys.IsSourceKey(member.Descriptor) ? [] :
            copies.Find(member.Descriptor, native ? completePaths ? member.Path : null :
                member.SteamId == null && member.ParadoxId == null ? member.Path : null).ToArray();
        var ids = installed.ToLookup(m => (m.Source,m.RemoteId));
        var repeated = 0;
        var resolved = 0;
        var ambiguous = 0;
        var used = new HashSet<string>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var slots = new List<StoredMember>();
        var bound = new HashSet<int>();
        var bundledSlots = 0;
        var legacyBindings = new Dictionary<string,PortableMember>();
        var legacyKeys = new Dictionary<string,string>();
        if (input.Format == "legacy" && bundles.Length > 0)
        {
            foreach (var key in bundles)
            {
                if (!input.ArchiveDescriptors.TryGetValue(key, out var lines))
                {
                    legacyKeys.Add(Path.GetFileNameWithoutExtension(key),key);
                    continue;
                }
                var parsed = ModParser.Parse(lines, MapDescriptorModType(game.ModDescriptorType),
                    new IronyModManager.Parser.Common.Mod.ModParserArgs { SteamAppId = game.SteamAppId, BaseSteamDirectory = game.BaseSteamGameDirectory });
                if (string.IsNullOrWhiteSpace(parsed.Name)) throw new InvalidDataException();
                legacyKeys.Add("archive:" + parsed.Name,key);
            }
        }
        foreach (var member in input.Members)
        {
            token.ThrowIfCancellationRequested();
            var descriptor = member.Descriptor;
            var historical = member.Name;
            var location = member.Path;
            if (descriptor?.Length > 1024 || historical?.Length > 4096 || location?.Length > 32768 ||
                descriptor?.Any(char.IsControl) == true || historical?.Contains('\0') == true || location?.Contains('\0') == true)
                throw new InvalidDataException();
            var bundle = member.Bundle;
            if (legacyKeys.Count != 0)
            {
                var raw = historical ?? "";
                if (raw.StartsWith("(" + input.Name + ") ", StringComparison.Ordinal)) raw = raw[(input.Name.Length + 3)..];
                var lookup = input.Name.GenerateShortFileNameHashId(4).GenerateValidFileName() + "_" +
                    raw.GenerateValidFileName().GenerateShortFileNameHashId(8);
                legacyKeys.TryGetValue(lookup, out bundle);
                if (legacyKeys.TryGetValue("archive:" + raw, out var archive))
                {
                    if (bundle != null) throw new InvalidDataException();
                    bundle = archive;
                }
            }
            var fields = (MemberFields)member.Fields;
            var source = member.HasSource || !native && (member.SteamId != null || member.ParadoxId != null)
                ? GetModelInstance<IModCollectionSourceInfo>() : null;
            if (source != null) { source.SteamId = member.SteamId; source.ParadoxId = member.ParadoxId; }
            string Local(string stem) => keys.Create(game.ModDescriptorType, stem);
            if (bundle != null)
            {
                if (input.Format == "legacy")
                {
                    if (legacyBindings.TryGetValue(bundle, out var previous) &&
                        (!StringComparer.OrdinalIgnoreCase.Equals(previous.Descriptor,member.Descriptor) ||
                         previous.SteamId != member.SteamId || previous.ParadoxId != member.ParadoxId ||
                         !StringComparer.OrdinalIgnoreCase.Equals(previous.Path,member.Path)))
                        throw new InvalidDataException("Ambiguous legacy mod payload.");
                    legacyBindings[bundle] = member;
                }
                bundledSlots++;
                used.Add(bundle);
                descriptor = Local(Path.GetFileNameWithoutExtension(rename[bundle]));
                if (descriptors.Contains(descriptor)) throw new IOException();
                location = null;
            }
            else
            {
                var candidates = Copies(member) is { Length: > 0 } found ? found :
                    !string.IsNullOrEmpty(descriptor) && descriptors.Contains(descriptor) ? descriptors[descriptor] :
                    native ? completePaths && !string.IsNullOrWhiteSpace(location) ? nativePaths[location] : Enumerable.Empty<IMod>() :
                    member.SteamId != null ? ids[(ModSource.Steam, member.SteamId)] :
                    member.ParadoxId != null ? ids[(ModSource.Paradox, member.ParadoxId)] :
                    string.IsNullOrWhiteSpace(location) ? [] : paths[location.Replace('\\','/')];
                var matches = candidates.Take(2).ToArray();
                if (!native && matches.Length == 1 && (member.SteamId != null || member.ParadoxId != null) &&
                    !(matches[0].Source == ModSource.Steam && matches[0].RemoteId == member.SteamId ||
                      matches[0].Source == ModSource.Paradox && matches[0].RemoteId == member.ParadoxId))
                    throw new InvalidDataException("Conflicting provider identity.");
                if (matches.Length > 1) ambiguous++;
                if (matches.Length == 1)
                {
                    resolved++;
                    bound.Add(slots.Count);
                    if (!native)
                    {
                        descriptor = matches[0].DescriptorFile;
                        historical ??= matches[0].Name;
                        location ??= matches[0].FullPath;
                    }
                }
                if (!native && descriptor == null)
                {
                    if (member.SteamId != null) descriptor = Local("ugc_" + member.SteamId);
                    else if (member.ParadoxId != null) descriptor = Local("pdx_" + member.ParadoxId);
                    else historical ??= Path.GetFileName(location?.Replace('\\','/'));
                }
            }
            if (descriptor == null ? string.IsNullOrWhiteSpace(historical) || source != null :
                string.IsNullOrWhiteSpace(descriptor) || descriptor.Contains(':') || descriptor.StartsWith('/') ||
                descriptor.Replace('\\','/').Split('/').Any(s => s is "" or "." or "..")) throw new InvalidDataException();
            if (!seen.Add(descriptor ?? "\0" + historical)) repeated++;
            slots.Add(new() { Fields = fields, Descriptor = descriptor, Name = historical, Path = location, Source = source });
        }
        if (used.Count != bundles.Length) throw new InvalidDataException("Unmapped packaged mod.");
        draft.Members = slots;
        // The imported list shows these as missing.
        resolved -= copies.Displaced(draft.Mods?.ToArray() ?? [], draft.ModPaths?.ToArray() ?? []).Count(bound.Contains);
        var review = new FileReview(input.Format,input.Name,input.Game,game.Type,draft.Name,slots.Count,resolved,
            slots.Count - resolved - ambiguous - bundledSlots,ambiguous,repeated,draft.PatchModEnabled,
            input.Patch,input.PatchBytes,bundles.Length,input.ModBytes,existing != null,physical?.Previous != null,compatible);
        return new(review,new Proposal(path,database,input,draft,physical,rename),
            physical?.Bundle == null ? null : Path.Combine(physical.Root.Path,physical.Bundle),rename.Values.ToArray());
    }

    public CollectionEditOutcome Import(IGame game, FileProposal offer, IModCollection[] expected, string profile,
        Func<bool> current, Action beginCommit, CancellationToken token, Action provided = null)
    {
        var proof = (Proposal)offer.Authority;
        var row = proof.Draft;
        lock (serviceLock)
        {
            var work = new CollectionPatchWork(profile);
            var all = StorageProvider.GetModCollections().ToList();
            var catalog = all.Where(c => c.Game == game.Type).ToArray();
            if (!offer.Review.Compatible || work.Pending || !current() || gameStateSafetyService.IsLocked(game) ||
                !catalog.Select(c => (c.CollectionId,c.Name,c.IsSelected)).ToHashSet().SetEquals(expected.Select(c => (c.CollectionId,c.Name,c.IsSelected))) ||
                Files.Inspect(proof.File, proof.Database, token).Digest != proof.Input.Digest) return new("stale");
            var old = catalog.SingleOrDefault(c => c.CollectionId == row.CollectionId);
            if ((old != null) != offer.Review.Replace || old != null &&
                (old.OwnershipId != row.OwnershipId || old.PatchDirectoryName != row.PatchDirectoryName || old.OwnershipRoot != row.OwnershipRoot))
                return new("stale");
            var job = proof.Physical;
            using var output = work.ProvideOutput(game, job, () => current() && !gameStateSafetyService.IsLocked(game), provided, out var ready);
            if (!ready) return new("stale");
            using var lease = job == null ? null : work.Lock(game);
            job = work.BindOutput(job);
            bool committed = false;
            try
            {
                if (job != null)
                {
                    if (work.InspectImport(game,row,job.Key != null,job.Bundle != null,job.ImportToken,token) != job ||
                        job.Key != null && !ExclusivePatch(game,row.CollectionId,job.Key,Path.Combine(job.Root.Path,job.Key))) return new("stale");
                    work.StageImport(job,Files,proof.File,proof.Input,token,proof.Rename);
                    if (job.Key != null) row.OwnershipRoot = job.Root.Id;
                    if (job.Bundle != null) row.MergedFolderName = job.Bundle;
                }
                if (!current() || gameStateSafetyService.IsLocked(game) || !work.StillReviewed(token)) return new("stale");
                token.ThrowIfCancellationRequested();
                beginCommit();
                work.PublishImport();
                if (old != null) all.Remove(old);
                foreach (var item in catalog) item.IsSelected = false;
                all.Add(row);
                StorageProvider.PublishImportedCollections(all);
                committed = true;
            }
            finally { work.FinishImport(committed); }
            return committed ? new("changed", all.Where(c => c.Game == game.Type)
                .OrderBy(c => c.Name, StringComparer.OrdinalIgnoreCase.WithNaturalSort()).ToArray(), row.CollectionId) : new("failed");
        }
    }
}
