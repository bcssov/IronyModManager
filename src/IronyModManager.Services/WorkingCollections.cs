using System;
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
        return new Writer(checkpoint);
    }

    private sealed class Writer(ICollectionCheckpoint checkpoint) : IWorkingCollections
    {
        private readonly object gate = new();
        private IModCollection latest;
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
                last = Environment.TickCount64;
                if (working == persisted || working == saving) since = last;
                working++;
                Start();
            }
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
                    long revision;
                    bool stage;
                    lock (gate)
                    {
                        if (working == persisted)
                        {
                            running = false;
                            latest = null;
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
                        revision = stage ? working : staged;
                        if (!stage)
                        {
                            saving = revision;
                            publishing = true;
                        }
                    }
                    if (stage) checkpoint.Stage(row, revision);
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
