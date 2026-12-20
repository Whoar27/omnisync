using OmniSync.Core.Sync;
using OmniSync.Infrastructure.Data;
using OmniSync.Infrastructure.Local;

namespace OmniSync.Infrastructure.Execution;

/// <param name="Plan">El último plan: dice si quedó en pausa o hay borrados por confirmar.</param>
public sealed record CycleResult(SyncPlan Plan, int Done, IReadOnlyList<SyncIssue> Skipped);

/// <summary>Un ciclo completo de un par: consultar, comparar y ejecutar hasta que no quede nada.</summary>
public sealed class SyncRunner(
    SyncStore store,
    ICloudDrive cloud,
    IRecycleBin recycleBin,
    SyncPairContext pair,
    string deviceName,
    Action<SyncOperation, bool>? progress = null,
    Action<SyncOperation, int>? percent = null,
    Action<SyncPlan>? planned = null)
{
    private const int MaxRounds = 30;

    private readonly PlanExecutor _executor = new(store, cloud, recycleBin, pair, progress, percent);

    public async Task<CycleResult> RunAsync(
        IReadOnlySet<string>? approvedDeletions = null, CancellationToken cancellationToken = default)
    {
        _executor.Recover();
        var done = 0;
        for (var round = 1; ; round++)
        {
            var plan = await PlanAsync(approvedDeletions, cancellationToken);
            if (plan.Status == PlanStatus.Ready)
            {
                await _executor.CancelAbandonedUploadsAsync(plan, cancellationToken);
            }

            if (plan.Status != PlanStatus.Ready || plan.Operations.Count == 0)
            {
                if (plan.Status == PlanStatus.Ready && plan.HeldDeletions.Count == 0)
                {
                    store.EndCycle(pair.Id);
                }

                return new CycleResult(plan, done, []);
            }

            planned?.Invoke(plan);
            var result = await _executor.ExecuteAsync(plan, cancellationToken);
            done += result.Done;

            // Si algo no se pudo hacer, se reintenta en el próximo ciclo y no en un bucle.
            if (result.Skipped.Count > 0 || round == MaxRounds)
            {
                return new CycleResult(plan, done, result.Skipped);
            }
        }
    }

    private async Task<SyncPlan> PlanAsync(IReadOnlySet<string>? approved, CancellationToken cancellationToken)
    {
        var changes = await cloud.GetChangesAsync(pair.RemoteRootId, store.GetCursor(pair.Id), cancellationToken);
        if (changes.Reset)
        {
            store.ResetPair(pair.Id);
        }

        store.ApplyRemoteChanges(pair.Id, changes.Changed, changes.RemovedIds, changes.Cursor);

        var scan = FolderScanner.Scan(pair.LocalRoot, store.GetHashCache(pair.Id), cancellationToken);
        if (scan.Complete)
        {
            store.SaveHashCache(pair.Id, scan.Cache);
        }

        var (complete, remote) = store.GetRemoteItems(pair.Id, pair.RemoteRootId);
        var (deleted, baseCount) = store.GetCycle(pair.Id);
        return SyncPlanner.Plan(new SyncSnapshot
        {
            Base = store.GetBase(pair.Id),
            Local = scan.Items,
            Remote = remote,
            ExcludedPaths = scan.Excluded,
            LocalComplete = scan.Complete,
            RemoteComplete = complete,
            BaseTrusted = !store.Recovered,
            DeletedThisCycle = deleted,
            BaseCountAtCycleStart = baseCount,
            ApprovedDeletions = approved ?? new HashSet<string>(),
            DeviceName = deviceName,
        });
    }
}
