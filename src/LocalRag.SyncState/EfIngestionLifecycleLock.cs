using Microsoft.EntityFrameworkCore;

namespace LocalRag.SyncState;

public sealed class EfIngestionLifecycleLock(IDbContextFactory<SyncStateDbContext> contextFactory)
    : IIngestionLifecycleLock
{
    private const int LockNamespace = 1279345234;
    private const int LockId = 1380271956;

    public Task<IAsyncDisposable?> TryAcquireWorkAsync(CancellationToken cancellationToken = default) =>
        TryAcquireAsync(shared: true, cancellationToken);

    public Task<IAsyncDisposable?> TryAcquireResetAsync(CancellationToken cancellationToken = default) =>
        TryAcquireAsync(shared: false, cancellationToken);

    private async Task<IAsyncDisposable?> TryAcquireAsync(bool shared, CancellationToken cancellationToken)
    {
        var db = await contextFactory.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            await db.Database.OpenConnectionAsync(cancellationToken).ConfigureAwait(false);
            await using var command = db.Database.GetDbConnection().CreateCommand();
            command.CommandText = shared
                ? $"SELECT pg_try_advisory_lock_shared({LockNamespace}, {LockId})"
                : $"SELECT pg_try_advisory_lock({LockNamespace}, {LockId})";
            var acquired = (bool)(await command.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false)
                ?? throw new InvalidOperationException("PostgreSQL returned no lifecycle-lock result."));
            if (acquired)
            {
                return new Lease(db, shared);
            }

            await db.DisposeAsync().ConfigureAwait(false);
            return null;
        }
        catch
        {
            await db.DisposeAsync().ConfigureAwait(false);
            throw;
        }
    }

    private sealed class Lease(SyncStateDbContext db, bool shared) : IAsyncDisposable
    {
        public async ValueTask DisposeAsync()
        {
            try
            {
                await using var command = db.Database.GetDbConnection().CreateCommand();
                command.CommandText = shared
                    ? $"SELECT pg_advisory_unlock_shared({LockNamespace}, {LockId})"
                    : $"SELECT pg_advisory_unlock({LockNamespace}, {LockId})";
                var released = (bool)(await command.ExecuteScalarAsync().ConfigureAwait(false)
                    ?? throw new InvalidOperationException("PostgreSQL returned no lifecycle-unlock result."));
                if (!released)
                {
                    throw new InvalidOperationException("The PostgreSQL ingestion lifecycle lock was lost.");
                }
            }
            finally
            {
                await db.DisposeAsync().ConfigureAwait(false);
            }
        }
    }
}
