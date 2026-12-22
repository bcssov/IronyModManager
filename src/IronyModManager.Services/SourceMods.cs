using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using IronyModManager.DI;
using IronyModManager.IO.Common.Readers;
using IronyModManager.Models.Common;
using IronyModManager.Parser.Common.Mod;
using IronyModManager.Shared;

namespace IronyModManager.Services;

public abstract partial class ModBaseService
{
    // Games without descriptor files list the mod folders themselves.
    private IMod[] ReadSourceMods(IGame game, bool ignorePatchMods, DescriptorCatalog catalog)
    {
        var token = catalog?.Token ?? CancellationToken.None;
        var sources = new ModSources(Reader, game, token);
        var entries = sources.Read();
        var parsed = new (IMod Mod, string Digest)[entries.Count];
        // Every access failure already threw while reading.
        entries.Select((entry, index) => (entry, index)).AsParallel().WithDegreeOfParallelism(MaxModsToProcess)
            .WithCancellation(token).ForAll(item => parsed[item.index] = ParseSource(game, item.entry, catalog));

        var found = entries.Select((entry, index) => (Source: entry, parsed[index].Mod, parsed[index].Digest)).ToArray();
        sources.Assign(found.Select(x => (x.Source, x.Mod)));
        var aliases = new ModAliases(StorageProvider.GetModAliases()?.Where(a => a.Game.Equals(game.Type, StringComparison.OrdinalIgnoreCase)) ?? [],
            found.Select(x => x.Mod.DescriptorFile));

        var result = new List<IMod>();
        foreach (var (source, mod, digest) in found)
        {
            if (ignorePatchMods && (IsPatchModInternal(mod) || IsPatchModInternal(Path.GetFileName(source.Folder.Path)))) continue;
            if (catalog != null) catalog.Bind(Reader, mod);
            else mod.IsValid = true;
            mod.NameOverride = aliases.Find(mod.DescriptorFile)?.NameOverride;
            catalog?.Observe(source.Folder.File, digest, mod);
            result.Add(mod);
        }

        catalog?.Confirm(sources.Read().Select(e => e.Folder.File), entries.Select(e => e.Folder.File));
        return [.. result];
    }

    private (IMod Mod, string Digest) ParseSource(IGame game, ModSources.Entry entry, DescriptorCatalog catalog)
    {
        string digest = null;
        IMod mod;
        try
        {
            IMod Parse() => ParseMetadata(game, entry.Folder.File);
            mod = catalog == null ? Parse() : catalog.Parse(entry.Folder.File, Parse, out digest);
        }
        catch (Exception ex) when (ex is not (OperationCanceledException or OutOfMemoryException))
        {
            // The parser already lists malformed metadata as a nameless mod. Never shorten the list instead.
            mod = DIResolver.Get<IMod>();
        }

        var folder = entry.Folder.Path;
        var leaf = Path.GetFileName(folder);
        mod.Game = game.Type;
        mod.Name = string.IsNullOrWhiteSpace(mod.Name) ? string.Empty : mod.Name;
        mod.Version = string.IsNullOrWhiteSpace(mod.Version) ? string.Empty : mod.Version;
        mod.FileName = folder.Replace('\\', '/');
        mod.FullPath = folder;
        // The read-only bit of a source file is not a descriptor lock.
        mod.IsLocked = false;
        mod.Source = leaf.Contains(Constants.Paradox_mod_id, StringComparison.OrdinalIgnoreCase) ? ModSource.Paradox : entry.Root.Source;
        var id = mod.Source switch { ModSource.Steam => GetSteamModId(folder), ModSource.Paradox => GetPdxModId(folder), _ => 0 };
        var stem = leaf;
        if (id > 0)
        {
            mod.RemoteId = id;
            stem = (mod.Source == ModSource.Steam ? Constants.Steam_mod_id : Constants.Paradox_mod_id) + id;
        }
        else mod.Source = ModSource.Local;
        mod.DescriptorFile = new ModKeys().Create(game.ModDescriptorType, stem);
        return (mod, digest);
    }

    private protected IMod ParseMetadata(IGame game, IFileInfo file) =>
        Mapper.Map<IMod>(ModParser.Parse(file.Content, MapDescriptorModType(game.ModDescriptorType), new ModParserArgs
        {
            BaseSteamDirectory = game.BaseSteamGameDirectory,
            IsProton = !string.IsNullOrWhiteSpace(game.LinuxProtonVersion),
            SteamAppId = game.SteamAppId
        }));
}
