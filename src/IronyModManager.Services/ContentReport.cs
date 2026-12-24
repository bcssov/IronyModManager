using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json;
using System.Threading;
using IronyModManager.IO.Common;
using IronyModManager.Shared;
using IronyModManager.IO.Common.Readers;
using IronyModManager.Models.Common;
using IronyModManager.Services.Common;
using IronyModManager.Services.Resolver;

namespace IronyModManager.Services;

public partial class ModService
{
    public ReportResult ContentReport(IGame game, IModCollection active, CollectionMember[] members, ISourceCensus census,
        string operation, byte[] input, Action<string> phase, CancellationToken token)
    {
        var codec = new ReportCodec();
        var comparison = new ReportComparison();
        List<ReportGroup> expected = null;
        if (operation == "verify")
        {
            phase("parse");
            try { expected = codec.Parse(input, token); }
            catch (Exception ex) when (ex is JsonException or DecoderFallbackException or InvalidOperationException)
            { return new("invalid", [], null, []); }
        }
        var collection = expected?.Any(g => g.ReportType == 0) ?? operation == "collection";
        var installation = expected?.Any(g => g.ReportType == 1) ?? operation == "game";
        var groups = new List<ReportGroup>();
        var unavailableTypes = new HashSet<int>();
        var missing = new HashSet<string>(StringComparer.Ordinal);
        var excluded = 0;
        var unavailable = 0;
        var failed = 0;
        long bytes = 0;
        long characters = 0;
        var files = 0;
        var prefixes = game.GameFolders.Where(p => !string.IsNullOrWhiteSpace(p)).ToArray();
        if (prefixes.Length == 0) return new("failed", [], null, []);
        var roots = new HashSet<string> { game.UserDirectory, game.CustomModDirectory, Path.GetDirectoryName(game.ExecutableLocation) };
        roots.UnionWith(game.WorkshopDirectory ?? []);
        // The mod folder can be a link that leads out of the data folder.
        if (!string.IsNullOrWhiteSpace(game.UserDirectory)) roots.Add(Path.Combine(game.UserDirectory, Shared.Constants.ModDirectory));
        roots.UnionWith(census?.LinkedMods(roots.ToArray()) ?? []);
        var shared = new Dictionary<(string, SourceKind), ReportFile[]>();
        ReportFile[] Read(string path, bool patch = false)
        {
            PhysicalSource Probe() => patch ? Reader.ProbeSource(path) : Reader.ProbeModSource(path);
            var probe = Probe();
            if (!probe.Present) throw new IOException();
            var id = (probe.Identity, probe.Kind);
            if (!shared.TryGetValue(id, out var values))
            {
                var entries = Reader.HashContent(path, prefixes, patch, token);
                bytes += entries.Sum(e => e.Bytes);
                values = entries.Select(e => new ReportFile(e.File, e.Hash)).ToArray();
                if (Probe() != probe) throw new IOException();
                shared.Add(id, values);
            }
            return values;
        }
        void Append(string name, ReportFile[] items, int kind)
        {
            files += items.Length;
            characters += name.Length + items.Sum(f => (long)f.File.Length + 56);
            if (groups.Count >= 10000 || files > 300000 || characters > ReportCodec.Limit ||
                string.IsNullOrWhiteSpace(name) || name.Length > 4096 || name.Any(char.IsControl) ||
                items.Any(f => f.File.Any(char.IsControl))) throw new InvalidDataException();
            groups.Add(new(name, items, kind));
        }
        if (collection)
        {
            if (active == null || census == null || members.Length == 0)
            {
                unavailable++;
                comparison.Note("!", "C8");
                unavailableTypes.Add(0);
            }
            else
            {
                phase("collection");
                foreach (var occurrence in members)
                {
                    token.ThrowIfCancellationRequested();
                    var member = occurrence.Mod;
                    var name = member.Name ?? string.Empty;
                    if (occurrence.Ambiguous)
                    {
                        unavailable++;
                        missing.Add(name);
                        comparison.Note("?", name);
                        continue;
                    }
                    if (member.IsVirtual || !member.IsValid || !census.IsCurrent(member))
                    {
                        if (member.IsVirtual) excluded++;
                        else unavailable++;
                        missing.Add(name);
                        comparison.Note(member.IsVirtual ? "∅" : "!", name);
                        continue;
                    }
                    ReportFile[] items;
                    try
                    {
                        roots.Add(member.FullPath);
                        items = Read(member.FullPath);
                        if (!census.IsCurrent(member)) throw new IOException();
                    }
                    catch (Exception ex) when (ex is not (OperationCanceledException or OutOfMemoryException))
                    {
                        failed++;
                        missing.Add(name);
                        comparison.Note("!", name);
                        continue;
                    }
                    Append(name, items, 0);
                }
                var leaf = CollectionPatch.Leaf(active);
                if (active.PatchModEnabled || expected?.Any(g => g.ReportType == 0 && g.Name == leaf) == true)
                {
                    var path = GetPatchModDirectory(game, active);
                    ReportFile[] items = null;
                    try
                    {
                        var probe = Reader.ProbeSource(path);
                        if (probe.Kind == SourceKind.Absent)
                        {
                            unavailable++;
                            missing.Add(leaf);
                            comparison.Note("!", leaf);
                        }
                        else
                        {
                            if (probe.Kind != SourceKind.Directory) throw new IOException();
                            CheckReportPatch(game, active, path);
                            var read = Read(path, true);
                            CheckReportPatch(game, active, path);
                            items = read;
                        }
                    }
                    catch (Exception ex) when (ex is not (OperationCanceledException or OutOfMemoryException))
                    {
                        failed++;
                        missing.Add(leaf);
                        comparison.Note("!", leaf);
                    }
                    if (items != null) Append(leaf, items, 0);
                }
            }
        }
        if (installation)
        {
            phase("game");
            ReportFile[] items = null;
            try
            {
                var resolver = new GameRootPathResolver();
                var root = resolver.GetPath(game);
                if (!File.Exists(game.ExecutableLocation) || string.IsNullOrWhiteSpace(root) ||
                    root == Path.GetPathRoot(root)) throw new IOException();
                var directory = Path.GetDirectoryName(Path.Combine(root, resolver.ResolveDLCDirectory(game.DLCContainer, GameRootPathResolver.DLCFolder)));
                roots.Add(root);
                items = Read(directory);
                if (items.Length == 0) unavailable++;
            }
            catch (Exception ex) when (ex is not (OperationCanceledException or OutOfMemoryException))
            {
                unavailable++;
                comparison.Note("!", "C9");
                unavailableTypes.Add(1);
            }
            if (items != null)
                foreach (var prefix in prefixes)
                {
                    token.ThrowIfCancellationRequested();
                    Append(prefix, items.Where(item => item.File.StartsWith(prefix)).ToArray(), 1);
                }
        }
        token.ThrowIfCancellationRequested();
        phase(expected == null ? "serialize" : "compare");
        if (expected != null) comparison.Compare(groups, expected, missing, token, unavailableTypes);
        var stats = new ReportStats(groups.Count, files, bytes, excluded, unavailable, failed, comparison.Ambiguous,
            comparison.Changed, comparison.Missing, comparison.Extra, comparison.MissingGroups, comparison.ExtraGroups);
        var incomplete = failed + unavailable > 0 || groups.Count == 0;
        var status = incomplete || expected != null && excluded > 0 ? "incomplete" :
            expected == null ? "ready" : comparison.Ambiguous > 0 ? "ambiguous" : comparison.Different ? "different" : "match";
        var output = status == "ready" ? codec.Encode(groups, token) : comparison.Content;
        return new(status, output, stats, roots.Where(x => !string.IsNullOrEmpty(x) && Path.IsPathFullyQualified(x)).ToArray());
    }

    private void CheckReportPatch(IGame game, IModCollection active, string path)
    {
        var root = Path.GetDirectoryName(path);
        var physical = new PhysicalRoot(game.UserDirectory, PatchCompatibility.RootId(game.UserDirectory),
            root, PatchCompatibility.RootId(root));
        var slot = new OwnershipSlot(physical, CollectionPatch.Leaf(active), active.OwnershipId, PatchCompatibility.DirectoryId(path));
        var ownership = new PatchOwnership();
        if (active.OwnershipRoot != physical.Id) throw new PatchMismatchException();
        ownership.VerifyCommitted(slot);
    }
}
