using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using IronyModManager.IO.Common;
using IronyModManager.IO.Common.Readers;
using IronyModManager.Models.Common;
using IronyModManager.Services.Common;
using IronyModManager.Storage.Common;

namespace IronyModManager.Services;

internal sealed class SourceCensus : ISourceCensus
{
    private sealed record Source(string Id, string Binding, string Path, PhysicalSource Probe, IMod[] References);
    private readonly Dictionary<IMod, PhysicalSource> bindings;
    private readonly IReader reader;
    // Observes a bound mod the same way the catalog bound it.
    private readonly Func<string, PhysicalSource> observeMod;
    private readonly Dictionary<string, DescriptorProof> registrations;
    internal string[] RegisteredNames { get; }
    internal IReadOnlyDictionary<IMod, DescriptorProof> Proofs { get; }
    private readonly PhysicalSource data;
    internal bool RootsCurrent(IGame game) => data.Present && reader.ProbeModSource(game.UserDirectory).Identity == data.Identity && Healthy();
    private readonly IStorageProvider storage;
    private readonly string profile, scope;
    private readonly string[] roots, identities, prefixes;
    private readonly AchievementCompatibilitySchema rules;

    public SourceCensus(IReader reader, IStorageProvider storage, DescriptorCatalog catalog, IGame game,
        string[] identities, string[] roots)
    {
        this.reader = reader;
        observeMod = path => new DescriptorBinding().Observe(reader, game, path);
        registrations = catalog.RegisteredProofs;
        RegisteredNames = catalog.RegisteredNames;
        Proofs = catalog.Proofs;
        data = reader.ProbeModSource(game.UserDirectory);
        this.storage = storage;
        profile = catalog.Profile;
        scope = catalog.Scope;
        bindings = new(catalog.Sources, ReferenceEqualityComparer.Instance);
        this.roots = roots;
        this.identities = identities;
        prefixes = game.ChecksumFolders?.ToArray();
        rules = new AchievementRules().Describe(prefixes, game.AchievementSchema?.RulesVersion ?? 1);
    }

    public AchievementCompatibilitySchema Rules => rules;
    private readonly Dictionary<string, Guid> verified = [];
    private readonly bool ruleOnly;
    private volatile bool prioritizeCoverage;
    public void PrioritizeCoverage() => prioritizeCoverage = true;

    private SourceCensus(SourceCensus original, string[] folders, AchievementCompatibilitySchema schema, string[] observed = null)
    {
        bindings = original.bindings;
        data = original.data;
        registrations = original.registrations;
        RegisteredNames = original.RegisteredNames;
        Proofs = original.Proofs;
        reader = original.reader;
        observeMod = original.observeMod;
        storage = original.storage;
        profile = original.profile;
        scope = original.scope;
        roots = original.roots;
        identities = observed ?? original.identities;
        verified = original.verified;
        prefixes = folders;
        rules = schema;
        ruleOnly = true;
    }

    public ISourceCensus WithRules(IGame game)
    {
        var folders = game.ChecksumFolders?.ToArray();
        var schema = new AchievementRules().Describe(folders, game.AchievementSchema?.RulesVersion ?? 1);
        return schema == rules ? this : new SourceCensus(this, folders, schema);
    }

    public ISourceCensus WithLocalRoot(IGame game)
    {
        var path = Path.Combine(game.UserDirectory, Shared.Constants.ModDirectory);
        var keys = new ModKeys();
        var index = Array.FindIndex(roots, root => keys.SameFolder(root, path));
        if (game.HasDescriptorFiles || index < 0 || identities[index] != ModSources.Missing ||
            reader.ProbeModSource(path) is not { Kind: SourceKind.Directory } created) return this;
        var next = identities.ToArray();
        next[index] = created.Identity;
        return new SourceCensus(this, prefixes, rules, next);
    }

    private string Key(params object[] values) =>
        Convert.ToHexString(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(values)));

    private bool Healthy() => roots.Select((root, i) =>
    {
        var observed = reader.ProbeModSource(root);
        // Denied and unavailable roots have no identity either. They never match an absent binding.
        return identities[i] != null && (observed.Kind == SourceKind.Absent ? ModSources.Missing : observed.Identity) == identities[i];
    }).All(x => x);

    // A clipboard replacement may omit many members. Recheck even unseen registrations
    // because a newly registered homonym can invalidate a previously unique resolution.
    public bool MatchesCatalog(IGame game, IEnumerable<IMod> mods, CancellationToken token)
    {
        try
        {
            if (!RootsCurrent(game) || registrations == null) return false;
            var files = game.HasDescriptorFiles ? reader.DescriptorInventory(Path.Combine(game.UserDirectory, Shared.Constants.ModDirectory))
                : new ModSources(reader, game, token).Read().Select(e => e.Folder.File).ToArray();
            if (files.Count != registrations.Count) return false;
            foreach (var file in files)
            {
                token.ThrowIfCancellationRequested();
                if (file.DescriptorProof == null || !registrations.TryGetValue(file.FileName, out var before) ||
                    before != file.DescriptorProof) return false;
            }
            var resolver = new DescriptorBinding();
            foreach (var mod in mods)
            {
                token.ThrowIfCancellationRequested();
                var (path, probe) = resolver.Resolve(reader, game, mod, token);
                if (path != mod.FullPath || (probe?.Present == true) != mod.IsValid ||
                    mod.IsValid && (!bindings.TryGetValue(mod, out var basis) || basis != probe)) return false;
            }
            return RootsCurrent(game);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException)
        {
            return false;
        }
    }

    public bool IsCurrent(IMod mod) => bindings.TryGetValue(mod, out var expected) &&
        observeMod(mod.FullPath) == expected && Healthy();

    public IReadOnlyList<string> LinkedMods(IEnumerable<string> roots)
    {
        var comparison = OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;
        var real = roots.Where(root => !string.IsNullOrWhiteSpace(root)).Select(Real).ToArray();
        return bindings.Keys.Select(mod => mod.FullPath).Where(path => Real(path) is var target &&
            !string.Equals(target, path, comparison) && !real.Any(root => target.StartsWith(
                Path.TrimEndingDirectorySeparator(root) + Path.DirectorySeparatorChar, comparison))).ToArray();

        static string Real(string path)
        {
            try { return PatchCompatibility.Physical(path); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return path; }
        }
    }

    private IEnumerable<Source> Sources()
    {
        foreach (var group in bindings.GroupBy(item => (item.Value.Kind, item.Value.Identity)))
        {
            var first = group.OrderBy(item => item.Key.FullPath, StringComparer.Ordinal).First();
            yield return new(Key(scope, group.Key.Kind, group.Key.Identity),
                Key(identities, group.Key.Kind, first.Key.FullPath, first.Value.Identity, 1),
                first.Key.FullPath, first.Value, group.Select(x => x.Key).ToArray());
        }
    }

    public async Task RunAsync(Action<SourceObservation> observe, Action<CensusProgress> publish, CancellationToken token)
    {
        var sources = Sources().ToArray();
        var retained = sources.Select(x => x.Id).ToHashSet(StringComparer.Ordinal);
        var writer = new Lock();
        int completed = 0, failed = 0, added = 0, removed = 0, listings = 0, archives = 0;
        long names = 0, written = 0;
        bool degraded = false, stable = true;
        ISourceInventory store = null;
        CensusProgress Progress(bool done) => new(sources.Length, completed, failed, degraded, done,
            names, added, removed, written, listings, archives);

        publish(Progress(false));
        try
        {
            for (int attempt = 0; attempt < 2; attempt++)
            {
                try { store = storage.OpenInventory(profile, scope, rules); break; }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException)
                {
                    if (attempt == 0) await Task.Delay(50, token);
                    else degraded = true;
                }
            }

            var throttle = System.Diagnostics.Stopwatch.StartNew();
            void Visit(Source source)
            {
                token.ThrowIfCancellationRequested();
                string[] files = null;
                var state = "failed";
                var status = AchievementStatus.AttemptedEvaluation;
                try
                {
                    if (ruleOnly)
                    {
                        if (verified.TryGetValue(source.Id, out var generation) && store?.Generation(source.Id) == generation)
                        {
                            files = store.Read(source.Id, source.Binding);
                            if (files != null)
                            {
                                status = new AchievementRules().Evaluate(prefixes, files);
                                state = "verified";
                            }
                        }
                    }
                    else if (observeMod(source.Path) == source.Probe)
                    {
                        Interlocked.Increment(ref listings);
                        if (source.Probe.Kind == SourceKind.Archive) Interlocked.Increment(ref archives);
                        files = reader.Inventory(source.Path, token);
                        Array.Sort(files, StringComparer.Ordinal);
                        status = new AchievementRules().Evaluate(prefixes, files);
                        state = "verified";
                    }
                }
                catch (Exception ex) when (ex is not (OperationCanceledException or OutOfMemoryException))
                {
                    files = null;
                }
                var after = observeMod(source.Path);
                if (after != source.Probe || source.References.Any(m => m.FullPath != source.Path &&
                    observeMod(m.FullPath) != bindings[m]))
                {
                    files = null;
                    status = AchievementStatus.NotEvaluated;
                    state = after.Kind == SourceKind.Absent ? "absent" : "unavailable";
                }
                token.ThrowIfCancellationRequested();
                lock (writer)
                {
                    token.ThrowIfCancellationRequested();
                    if (files == null)
                    {
                        failed++;
                        if (state != "failed") stable = false;
                    }
                    else
                    {
                        names += files.Length;
                        if (!degraded)
                        {
                            try
                            {
                                if (ruleOnly) store.Classify(source.Id, source.Binding, status);
                                else
                                {
                                    var diff = store.Observe(source.Id, source.Binding, files, status);
                                    verified[source.Id] = store.Generation(source.Id).Value;
                                    added += diff.Added;
                                    removed += diff.Removed;
                                }
                            }
                            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException)
                            {
                                degraded = true;
                            }
                        }
                    }
                    completed++;
                    observe(new(source.References, status, state));
                    if (throttle.ElapsedMilliseconds >= 200)
                    {
                        publish(Progress(false));
                        throttle.Restart();
                    }
                }
            }

            // Large ZIP central directories materialize inside the existing reader.
            // Never run an unknown or large archive alongside another reader.
            bool Heavy(Source source) => source.Probe.Kind == SourceKind.Archive &&
                source.Probe.Length is <= 0 or > 4194304;
            var options = new ParallelOptions { CancellationToken = token, MaxDegreeOfParallelism = 4 };
            Parallel.ForEach(sources.Where(s => !Heavy(s)), options, Visit);
            foreach (var source in sources.Where(Heavy)) Visit(source);
            token.ThrowIfCancellationRequested();
            if (!Healthy())
            {
                observe(new([], AchievementStatus.NotEvaluated, "root"));
                stable = false;
            }
            // Explicit queries need the entire set. Release coverage ahead of cache maintenance.
            if (stable && prioritizeCoverage) publish(Progress(false) with { CoverageReady = true });
            if (stable && !degraded)
            {
                try
                {
                    store.Publish(retained, token);
                    written = store.Statistics.BytesWritten;
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException)
                {
                    degraded = true;
                }
            }
        }
        finally { store?.Dispose(); }
        token.ThrowIfCancellationRequested();
        publish(Progress(true));
    }
}
