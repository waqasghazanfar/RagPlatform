using Microsoft.EntityFrameworkCore;

namespace LocalRag.SyncState;

public sealed class EfIngestionWorkerStatusStore(IDbContextFactory<SyncStateDbContext> contextFactory)
    : IIngestionWorkerStatusStore
{
    public async Task UpsertAsync(IngestionWorkerHeartbeat heartbeat, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(heartbeat);
        await using var db = await contextFactory.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);
        var existing = await db.IngestionWorkerHeartbeats
            .SingleOrDefaultAsync(row => row.WorkerId == heartbeat.WorkerId, cancellationToken)
            .ConfigureAwait(false);
        if (existing is null)
        {
            db.IngestionWorkerHeartbeats.Add(heartbeat);
        }
        else
        {
            db.Entry(existing).CurrentValues.SetValues(heartbeat);
        }

        await db.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
    }

    public async Task<IReadOnlyList<IngestionWorkerHeartbeat>> ListAsync(CancellationToken cancellationToken = default)
    {
        await using var db = await contextFactory.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);
        var rows = await db.IngestionWorkerHeartbeats
            .AsNoTracking()
            .ToListAsync(cancellationToken)
            .ConfigureAwait(false);
        return rows.OrderByDescending(row => row.LastHeartbeatUtc).ToList();
    }

    public async Task<int> DeleteOlderThanAsync(DateTimeOffset olderThanUtc, CancellationToken cancellationToken = default)
    {
        await using var db = await contextFactory.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);
        return await db.IngestionWorkerHeartbeats
            .Where(row => row.LastHeartbeatUtc < olderThanUtc)
            .ExecuteDeleteAsync(cancellationToken)
            .ConfigureAwait(false);
    }
}
