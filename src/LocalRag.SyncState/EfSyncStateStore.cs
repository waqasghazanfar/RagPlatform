using Microsoft.EntityFrameworkCore;

namespace LocalRag.SyncState;

public sealed class EfSyncStateStore : ISyncStateStore
{
    private readonly IDbContextFactory<SyncStateDbContext> _factory;

    public EfSyncStateStore(IDbContextFactory<SyncStateDbContext> factory) => _factory = factory;

    public async Task<long?> GetLastChangeVersionAsync(
        string tableName,
        CancellationToken cancellationToken = default)
    {
        await using var db = await _factory.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);
        var state = await db.TableSyncStates.FindAsync([tableName], cancellationToken).ConfigureAwait(false);
        return state?.LastChangeVersion;
    }

    public async Task SetLastChangeVersionAsync(
        string tableName,
        long version,
        CancellationToken cancellationToken = default)
    {
        await using var db = await _factory.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);
        var state = await db.TableSyncStates.FindAsync([tableName], cancellationToken).ConfigureAwait(false);
        if (state is null)
        {
            state = new TableSyncState { TableName = tableName };
            db.TableSyncStates.Add(state);
        }

        state.LastChangeVersion = version;
        await db.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
    }

    public async Task<UrlSyncState?> GetUrlStateAsync(
        string url,
        CancellationToken cancellationToken = default)
    {
        await using var db = await _factory.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);
        return await db.UrlSyncStates.FindAsync([url], cancellationToken).ConfigureAwait(false);
    }

    public async Task SetUrlStateAsync(UrlSyncState state, CancellationToken cancellationToken = default)
    {
        await using var db = await _factory.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);
        var existing = await db.UrlSyncStates.FindAsync([state.Url], cancellationToken).ConfigureAwait(false);
        if (existing is null)
        {
            db.UrlSyncStates.Add(state);
        }
        else
        {
            existing.ETag = state.ETag;
            existing.LastModifiedUtc = state.LastModifiedUtc;
            existing.ContentHash = state.ContentHash;
            existing.LastCheckedUtc = state.LastCheckedUtc;
            existing.LastSyncedUtc = state.LastSyncedUtc;
        }

        await db.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
    }

    public async Task<UrlRowSyncState?> GetUrlRowStateAsync(
        string mappingScope,
        string tableName,
        string rowKey,
        CancellationToken cancellationToken = default)
    {
        await using var db = await _factory.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);
        return await db.UrlRowSyncStates
            .FindAsync([mappingScope, tableName, rowKey], cancellationToken)
            .ConfigureAwait(false);
    }

    public async Task SetUrlRowStateAsync(UrlRowSyncState state, CancellationToken cancellationToken = default)
    {
        await using var db = await _factory.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);
        var existing = await db.UrlRowSyncStates
            .FindAsync([state.MappingScope, state.TableName, state.RowKey], cancellationToken)
            .ConfigureAwait(false);
        if (existing is null)
        {
            db.UrlRowSyncStates.Add(state);
        }
        else
        {
            existing.Url = state.Url;
            existing.ETag = state.ETag;
            existing.LastModifiedUtc = state.LastModifiedUtc;
            existing.ContentHash = state.ContentHash;
            existing.LastCheckedUtc = state.LastCheckedUtc;
            existing.LastSyncedUtc = state.LastSyncedUtc;
        }

        await db.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
    }

    public async Task DeleteUrlRowStateAsync(
        string mappingScope,
        string tableName,
        string rowKey,
        CancellationToken cancellationToken = default)
    {
        await using var db = await _factory.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);
        await db.UrlRowSyncStates
            .Where(e => e.MappingScope == mappingScope && e.TableName == tableName && e.RowKey == rowKey)
            .ExecuteDeleteAsync(cancellationToken)
            .ConfigureAwait(false);
    }

    public async Task<bool> IsUrlUsedByOtherRowAsync(
        string mappingScope,
        string url,
        string excludingTableName,
        string excludingRowKey,
        CancellationToken cancellationToken = default)
    {
        await using var db = await _factory.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);
        return await db.UrlRowSyncStates
            .AnyAsync(
                e => e.MappingScope == mappingScope
                    && e.Url == url
                    && !(e.TableName == excludingTableName && e.RowKey == excludingRowKey),
                cancellationToken)
            .ConfigureAwait(false);
    }

    public async Task ClearAllAsync(CancellationToken cancellationToken = default)
    {
        await using var db = await _factory.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);
        db.TableSyncStates.RemoveRange(db.TableSyncStates);
        db.UrlSyncStates.RemoveRange(db.UrlSyncStates);
        db.UrlRowSyncStates.RemoveRange(db.UrlRowSyncStates);
        db.DocumentIngestionStatuses.RemoveRange(db.DocumentIngestionStatuses);
        await db.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
    }
}
