using System;
using System.Threading;
using System.Threading.Tasks;
using IronyModManager.Models.Common;
using IronyModManager.Services.Common;

namespace IronyModManager.Application;

public sealed record InventoryUpdate(Guid WorkspaceId, long Scan, long Sequence, CensusProgress Progress, bool Refresh, bool Interrupted = false);

public sealed partial class GameWorkspace
{
    private CancellationTokenSource census;
    private Task observing = Task.CompletedTask;
    private volatile bool reconciling;
    private bool requireAdmission;
    private long sequence;
    public bool Reconciling => reconciling;
    public event Action InventoryChanged;
    public InventoryUpdate Inventory { get; private set; }

    public void EnableReconciliation(string profile)
    {
        lock (selectionLock)
        {
            catalogProfile = profile;
            requireAdmission = reconciling = true;
        }
    }

    private WorkspaceSnapshot replacement;

    public WorkspaceSnapshot Reconciled(long scan)
    {
        lock (selectionLock)
            return replacement?.Revision == scan ? replacement :
                throw new DiscoveryException("expired", "Recovery superseded.");
    }

    private void RetireSources()
    {
        reconciling = requireAdmission;
        census?.Cancel();
        census = null;
        Inventory = null;
        replacement = null;
        installed = null;
        projection = null;
    }

    public void StopSources()
    {
        Task last;
        lock (selectionLock)
        {
            RetireSources();
            last = observing;
        }
        last.GetAwaiter().GetResult();
    }

    private void StartSources(InstalledDataset dataset, ISourceCensus plan, string game, bool recovered)
    {
        if (plan == null) return;
        var owner = census ??= new CancellationTokenSource();
        var token = owner.Token;
        var prior = observing;
        observing = Task.Run(async () =>
        {
            bool refresh = false;
            void Observe(SourceObservation value)
            {
                lock (selectionLock)
                {
                    if (installed != dataset || dataset.Plan != plan || token.IsCancellationRequested) return;
                    dataset.Apply(value);
                    if (value.State is "absent" or "unavailable" or "root")
                    {
                        refresh = reconciling = true;
                        projection = null;
                    }
                }
            }

            void Publish(CensusProgress value)
            {
                lock (selectionLock)
                {
                    if (installed != dataset || dataset.Plan != plan || token.IsCancellationRequested) return;
                    if (value.Finished || value.CoverageReady) dataset.Finish(value.Failed != 0);
                    if (refresh && recovered) replacement = null;
                    Inventory = new(workspaceId, dataset.Revision, ++sequence, value, recovered, refresh && recovered);
                    InventoryChanged?.Invoke();
                }
            }

            try
            {
                await prior;
                token.ThrowIfCancellationRequested();
                await plan.RunAsync(Observe, Publish, token);
                if (refresh && !recovered)
                {
                    token.ThrowIfCancellationRequested();
                    // One bounded rebind, independent of any renderer or subscriber.
                    await InspectAsync(game, true, dataset.Root, CancellationToken.None, replacing: dataset.Revision);
                }
            }
            catch (OperationCanceledException) when (token.IsCancellationRequested) { }
            catch (Exception ex) when (ex is not OutOfMemoryException)
            {
                Publish(new(0, 0, 1, true, true, 0, 0, 0, 0, 0, 0));
            }
            finally
            {
                lock (selectionLock)
                {
                    if (census != owner || dataset.Plan == plan)
                    {
                        if (census == owner) census = null;
                        owner.Dispose();
                    }
                }
            }
        });
    }
}
