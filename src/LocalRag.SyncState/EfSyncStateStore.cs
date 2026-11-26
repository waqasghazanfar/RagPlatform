using Microsoft.EntityFrameworkCore;
using LocalRag.Shared;

namespace LocalRag.SyncState;

public sealed class EfSyncStateStore : ISyncStateStore
{
    private readonly IDbContextFactory<SyncStateDbContext> _factory;
    private readonly IIndexGenerationStore _generations;
    private readonly IndexGenerationContext _generationContext;

    public EfSyncStateStore(
        IDbContextFactory<SyncStateDbContext> factory,
        IIndexGenerationStore generations,
        IndexGenerationContext generationContext)
    {
        _factory = factory;
        _generations = generations;
        _generationContext = generationContext;
    }

    public async Task<long?> GetLastChangeVersionAsync(
        string tableName,
        CancellationToken cancellationToken = default)
    {
        var generation = await GetGenerationAsync(cancellationToken).ConfigureAwait(false);
        await using var db = await _factory.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);
        var state = await db.TableSyncStates.FindAsync([generation, tableName], cancellationToken).ConfigureAwait(false);
        return state?.LastChangeVersion;
    }

    public async Task SetLastChangeVersionAsync(
        string tableName,
        long version,
        CancellationToken cancellationToken = default)
    {
        var generation = await GetGenerationAsync(cancellationToken).ConfigureAwait(false);
        await using var db = await _factory.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);
        var state = await db.TableSyncStates.FindAsync([generation, tableName], cancellationToken).ConfigureAwait(false);
        if (state is null)
        {
            state = new TableSyncState { IndexGeneration = generation, TableName = tableName };
            db.TableSyncStates.Add(state);
        }

        state.LastChangeVersion = version;
        await db.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
    }

    public async Task<UrlSyncState?> GetUrlStateAsync(
        string url,
        CancellationToken cancellationToken = default)
    {
        var generation = await GetGenerationAsync(cancellationToken).ConfigureAwait(false);
        await using var db = await _factory.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);
        return await db.UrlSyncStates.FindAsync([generation, url], cancellationToken).ConfigureAwait(false);
    }

    public async Task SetUrlStateAsync(UrlSyncState state, CancellationToken cancellationToken = default)
    {
        var generation = await GetGenerationAsync(cancellationToken).ConfigureAwait(false);
        await using var db = await _factory.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);
        var existing = await db.UrlSyncStates.FindAsync([generation, state.Url], cancellationToken).ConfigureAwait(false);
        if (existing is null)
        {
            state.IndexGeneration = generation;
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
        var generation = await GetGenerationAsync(cancellationToken).ConfigureAwait(false);
        await using var db = await _factory.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);
        return await db.UrlRowSyncStates
            .FindAsync([generation, mappingScope, tableName, rowKey], cancellationToken)
            .ConfigureAwait(false);
    }

    public async Task SetUrlRowStateAsync(UrlRowSyncState state, CancellationToken cancellationToken = default)
    {
        var generation = await GetGenerationAsync(cancellationToken).ConfigureAwait(false);
        await using var db = await _factory.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);
        var existing = await db.UrlRowSyncStates
            .FindAsync([generation, state.MappingScope, state.TableName, state.RowKey], cancellationToken)
            .ConfigureAwait(false);
        if (existing is null)
        {
            state.IndexGeneration = generation;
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
            existing.ConsecutiveMissingCount = state.ConsecutiveMissingCount;
            existing.ExtractionError = state.ExtractionError;
        }

        await db.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
    }

    public async Task<IReadOnlyList<string>> GetUrlRowKeysCheckedBeforeAsync(
        string mappingScope,
        string tableName,
        DateTimeOffset checkedBeforeUtc,
        int maxCount,
        CancellationToken cancellationToken = default)
    {
        var generation = await GetGenerationAsync(cancellationToken).ConfigureAwait(false);
        await using var db = await _factory.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);
        return await db.UrlRowSyncStates
            .AsNoTracking()
            .Where(e => e.IndexGeneration == generation
                && e.MappingScope == mappingScope
                && e.TableName == tableName
                && (e.LastCheckedUtc == null || e.LastCheckedUtc < checkedBeforeUtc))
            .OrderBy(e => e.LastCheckedUtc)
            .ThenBy(e => e.RowKey)
            .Select(e => e.RowKey)
            .Take(maxCount)
            .ToListAsync(cancellationToken)
            .ConfigureAwait(false);
    }

    public async Task DeleteUrlRowStateAsync(
        string mappingScope,
        string tableName,
        string rowKey,
        CancellationToken cancellationToken = default)
    {
        var generation = await GetGenerationAsync(cancellationToken).ConfigureAwait(false);
        await using var db = await _factory.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);
        await db.UrlRowSyncStates
            .Where(e => e.IndexGeneration == generation
                && e.MappingScope == mappingScope && e.TableName == tableName && e.RowKey == rowKey)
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
        var generation = await GetGenerationAsync(cancellationToken).ConfigureAwait(false);
        await using var db = await _factory.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);
        return await db.UrlRowSyncStates
            .AnyAsync(
                e => e.IndexGeneration == generation
                    && e.MappingScope == mappingScope
                    && e.Url == url
                    && !(e.TableName == excludingTableName && e.RowKey == excludingRowKey),
                cancellationToken)
            .ConfigureAwait(false);
    }

    public async Task ClearAllAsync(CancellationToken cancellationToken = default)
    {
        await using var db = await _factory.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);
        await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken).ConfigureAwait(false);
        await db.IngestionWorkItems.ExecuteDeleteAsync(cancellationToken).ConfigureAwait(false);
        await db.SqlKeylessRecords.ExecuteDeleteAsync(cancellationToken).ConfigureAwait(false);
        await db.SqlRecordFileStates.ExecuteDeleteAsync(cancellationToken).ConfigureAwait(false);
        db.TableSyncStates.RemoveRange(db.TableSyncStates);
        db.UrlSyncStates.RemoveRange(db.UrlSyncStates);
        db.UrlRowSyncStates.RemoveRange(db.UrlRowSyncStates);
        db.DocumentIngestionStatuses.RemoveRange(db.DocumentIngestionStatuses);
        await db.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
        await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
    }

    private async Task<long> GetGenerationAsync(CancellationToken cancellationToken) =>
        _generationContext.Current ??
        await _generations.GetCurrentAsync(cancellationToken).ConfigureAwait(false);
}
