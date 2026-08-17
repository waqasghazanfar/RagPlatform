using Microsoft.EntityFrameworkCore;

namespace LocalRag.SyncState;

/// <summary>EF Core (SQLite) implementation of <see cref="ISyncStateStore"/>.</summary>
public sealed class SqliteSyncStateStore : ISyncStateStore
{
    private readonly IDbContextFactory<SyncStateDbContext> _factory;

    public SqliteSyncStateStore(IDbContextFactory<SyncStateDbContext> factory) => _factory = factory;

    public async Task EnsureCreatedAsync(CancellationToken cancellationToken = default)
    {
        await using var db = await _factory.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);
        await db.Database.EnsureCreatedAsync(cancellationToken).ConfigureAwait(false);
    }

    public async Task<long> GetLastChangeVersionAsync(string tableName, CancellationToken cancellationToken = default)
    {
        await using var db = await _factory.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);
        var state = await db.TableSyncStates.FindAsync(new object[] { tableName }, cancellationToken).ConfigureAwait(false);
        return state?.LastChangeVersion ?? 0L;
    }

    public async Task SetLastChangeVersionAsync(string tableName, long version, CancellationToken cancellationToken = default)
    {
        await using var db = await _factory.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);
        var state = await db.TableSyncStates.FindAsync(new object[] { tableName }, cancellationToken).ConfigureAwait(false);

        if (state is null)
        {
            state = new TableSyncState { TableName = tableName };
            db.TableSyncStates.Add(state);
        }

        state.LastChangeVersion = version;
        await db.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
    }

    public async Task<UrlSyncState?> GetUrlStateAsync(string url, CancellationToken cancellationToken = default)
    {
        await using var db = await _factory.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);
        return await db.UrlSyncStates.FindAsync(new object[] { url }, cancellationToken).ConfigureAwait(false);
    }

    public async Task SetUrlStateAsync(UrlSyncState state, CancellationToken cancellationToken = default)
    {
        await using var db = await _factory.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);
        var existing = await db.UrlSyncStates.FindAsync(new object[] { state.Url }, cancellationToken).ConfigureAwait(false);

        if (existing is null)
        {
            db.UrlSyncStates.Add(state);
        }
        else
        {
            existing.ETag = state.ETag;
            existing.ContentHash = state.ContentHash;
            existing.LastSyncedUtc = state.LastSyncedUtc;
        }

        await db.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
    }

    public async Task ClearAllAsync(CancellationToken cancellationToken = default)
    {
        await using var db = await _factory.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);
        db.TableSyncStates.RemoveRange(db.TableSyncStates);
        db.UrlSyncStates.RemoveRange(db.UrlSyncStates);
        await db.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
    }
}
