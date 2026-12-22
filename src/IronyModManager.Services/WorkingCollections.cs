using System;
using System.Linq;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using IronyModManager.Models.Common;
using IronyModManager.Services.Common;
using IronyModManager.Storage.Common;

namespace IronyModManager.Services;

public partial class ModCollectionService
{
    public virtual IWorkingCollections WorkingCollections(string profile, bool recover)
    {
        var checkpoint = StorageProvider.OpenCheckpoint(profile);
        if (recover) checkpoint.Recover();
        return new Writer(checkpoint, StorageProvider, () => IronyModManager.DI.DIResolver.Get<IModAlias>());
    }

    private sealed class Writer(ICollectionCheckpoint checkpoint, IStorageProvider store, Func<IModAlias> create) : IWorkingCollections
    {
        private readonly object gate = new();
        private IModCollection latest;
        private IModAlias[] aliases;
        private bool aliasesDirty;
        private IModAlias[] Aliases => aliases ??= store.GetModAliases().ToArray();

        private bool Matches(IModAlias entry, IMod mod) =>
            string.Equals(entry.Game, mod.Game, StringComparison.OrdinalIgnoreCase) &&
            string.Equals(entry.DescriptorFile, mod.DescriptorFile, StringComparison.OrdinalIgnoreCase);

        public bool CanAlias(IMod mod)
        {
            lock (gate) return !string.IsNullOrWhiteSpace(mod.Game) && !string.IsNullOrWhiteSpace(mod.DescriptorFile) &&
                Aliases.Count(a => Matches(a, mod)) <= 1;
        }

        public void ApplyAliases(IEnumerable<IMod> mods)
        {
            lock (gate)
            {
                if (aliases == null) return;
                var byGame = aliases.ToLookup(a => a.Game, StringComparer.OrdinalIgnoreCase);
                foreach (var group in mods.GroupBy(m => m.Game, StringComparer.OrdinalIgnoreCase))
                {
                    var entries = byGame[group.Key].ToLookup(a => a.DescriptorFile, StringComparer.OrdinalIgnoreCase);
                    var installed = new ModAliases(byGame[group.Key], group.Where(m => !m.IsVirtual).Select(m => m.DescriptorFile));
                    // A missing member shows only its own alias.
                    foreach (var mod in group)
                        mod.NameOverride = (mod.IsVirtual ? entries[mod.DescriptorFile].FirstOrDefault() : installed.Find(mod.DescriptorFile))?.NameOverride;
                }
            }
        }

        public string Alias(IMod mod, IEnumerable<IMod> installed, string input, Action beginCommit)
        {
            lock (gate)
            {
                if (!CanAlias(mod)) return "blocked";
                var old = Aliases.SingleOrDefault(a => Matches(a, mod));
                var value = string.IsNullOrWhiteSpace(input) ? null : input.Trim();
                // An alias inherited from a vanished copy is edited by giving this mod its own entry.
                var descriptors = installed.Select(m => m.DescriptorFile).ToArray();
                IModAlias Shown() => mod.IsVirtual ? Aliases.FirstOrDefault(a => Matches(a, mod)) :
                    new ModAliases(Aliases.Where(a => string.Equals(a.Game, mod.Game, StringComparison.OrdinalIgnoreCase)), descriptors).Find(mod.DescriptorFile);
                var shown = Shown();
                if (shown?.NameOverride != mod.NameOverride) return "stale";
                if (shown == null && value == null || value != null && value == shown?.NameOverride) return "unchanged";
                var next = Aliases.ToList();
                if (value == null) next.Remove(shown);
                else
                {
                    var entry = create();
                    entry.Game = old?.Game ?? mod.Game;
                    entry.DescriptorFile = old?.DescriptorFile ?? mod.DescriptorFile;
                    entry.NameOverride = value;
                    if (old == null) next.Add(entry);
                    else next[next.IndexOf(old)] = entry;
                }
                var replacement = next.ToArray();
                beginCommit();
                aliases = replacement;
                aliasesDirty = true;
                Schedule();
                // Clearing its own alias can uncover an inherited one.
                mod.NameOverride = Shown()?.NameOverride;
                return "changed";
            }
        }
        private long working, staged, saving, persisted, since, last;
        private bool draining, running, failed, publishing;

        public SaveProgress Status
        {
            get
            {
                lock (gate) return new(working, staged, saving, persisted, failed ? "failed" :
                    saving != 0 ? "saving" : working == persisted ? "saved" : "dirty");
            }
        }

        public void Accept(IModCollection row)
        {
            lock (gate)
            {
                latest = row;
                Schedule();
            }
        }

        private void Schedule()
        {
            last = Environment.TickCount64;
            if (working == persisted || working == saving) since = last;
            working++;
            Start();
        }

        private void Start()
        {
            if (!running)
            {
                failed = false;
                running = true;
                _ = Task.Run(Run);
            }
            Monitor.PulseAll(gate);
        }

        // Admission is closed by the caller's selection lock during a barrier.
        public bool Flush()
        {
            lock (gate)
            {
                if (working == persisted) return true;
                draining = true;
                Start();
                while (running) Monitor.Wait(gate);
                draining = false;
                return working == persisted;
            }
        }

        private void Run()
        {
            try
            {
                while (true)
                {
                    IModCollection row;
                    IModAlias[] preferences;
                    long revision;
                    bool stage;
                    lock (gate)
                    {
                        if (working == persisted)
                        {
                            running = false;
                            latest = null;
                            aliasesDirty = false;
                            Monitor.PulseAll(gate);
                            return;
                        }
                        var now = Environment.TickCount64;
                        var remaining = Math.Min(last + 750, since + 5000) - now;
                        stage = !publishing && staged != working && (staged == persisted || remaining > 0 || draining);
                        if (!stage && !publishing && !draining && remaining > 0)
                        {
                            Monitor.Wait(gate, TimeSpan.FromMilliseconds(remaining));
                            continue;
                        }
                        row = latest;
                        preferences = aliasesDirty ? aliases : null;
                        revision = stage ? working : staged;
                        if (!stage)
                        {
                            saving = revision;
                            publishing = true;
                        }
                    }
                    if (stage) checkpoint.Stage(row, revision, preferences);
                    else checkpoint.Publish();
                    lock (gate)
                    {
                        if (stage) staged = revision;
                        else
                        {
                            persisted = revision;
                            publishing = false;
                            saving = 0;
                            if (working != persisted) since = last;
                        }
                    }
                }
            }
            catch (Exception)
            {
                lock (gate)
                {
                    failed = true;
                    saving = 0;
                    running = false;
                    Monitor.PulseAll(gate);
                }
            }
        }
    }
}
