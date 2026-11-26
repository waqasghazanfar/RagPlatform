using System.Security.Cryptography;
using System.Text.Json;
using LocalRag.Shared;
using Microsoft.EntityFrameworkCore;

namespace LocalRag.SyncState;

public sealed class EfSqlRecordFileStateStore(
    IDbContextFactory<SyncStateDbContext> factory,
    IIndexGenerationStore generations,
    IndexGenerationContext generationContext) : ISqlRecordFileStateStore
{
    public async Task<SqlRecordFileState?> GetAsync(
        string mappingScope, string tableName, string rowKey, string partKey,
        CancellationToken cancellationToken = default)
    {
        ValidateIdentity(mappingScope, tableName, rowKey, partKey);
        var generation = await GetGenerationAsync(cancellationToken).ConfigureAwait(false);
        var stateId = Hash(mappingScope, tableName, rowKey, partKey);
        await using var db = await factory.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);
        var state = await db.SqlRecordFileStates.FindAsync([generation, stateId], cancellationToken).ConfigureAwait(false);
        if (state is not null)
        {
            EnsureIdentity(state, mappingScope, tableName, rowKey, partKey);
        }

        return state;
    }

    public async Task SaveAsync(SqlRecordFileState state, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(state);
        ValidateIdentity(state.MappingScope, state.TableName, state.RowKey, state.PartKey);
        ArgumentException.ThrowIfNullOrWhiteSpace(state.Url);
        if (state.ConsecutiveMissingCount < 0)
        {
            throw new ArgumentOutOfRangeException(nameof(state), "The missing-file count cannot be negative.");
        }

        var generation = await GetGenerationAsync(cancellationToken).ConfigureAwait(false);
        var stateId = Hash(state.MappingScope, state.TableName, state.RowKey, state.PartKey);
        var recordId = Hash(state.MappingScope, state.TableName, state.RowKey);
        await using var db = await factory.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);
        var existing = await db.SqlRecordFileStates.FindAsync([generation, stateId], cancellationToken).ConfigureAwait(false);
        if (existing is null)
        {
            state.IndexGeneration = generation;
            state.StateId = stateId;
            state.RecordId = recordId;
            db.SqlRecordFileStates.Add(state);
        }
        else
        {
            EnsureIdentity(existing, state.MappingScope, state.TableName, state.RowKey, state.PartKey);
            existing.Url = state.Url;
            existing.ETag = state.ETag;
            existing.LastModifiedUtc = state.LastModifiedUtc;
            existing.ContentHash = state.ContentHash;
            existing.ContextHash = state.ContextHash;
            existing.LastCheckedUtc = state.LastCheckedUtc;
            existing.LastSyncedUtc = state.LastSyncedUtc;
            existing.ConsecutiveMissingCount = state.ConsecutiveMissingCount;
            existing.ExtractionError = state.ExtractionError;
        }

        await db.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
    }

    public async Task<IReadOnlyList<string>> GetDueRecordKeysAsync(
        string mappingScope, string tableName, DateTimeOffset checkedBeforeUtc, int maxCount,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(mappingScope);
        ArgumentException.ThrowIfNullOrWhiteSpace(tableName);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(maxCount);
        var generation = await GetGenerationAsync(cancellationToken).ConfigureAwait(false);
        await using var db = await factory.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);
        var dueParts = await db.SqlRecordFileStates
            .AsNoTracking()
            .Where(state => state.IndexGeneration == generation
                && state.MappingScope == mappingScope
                && state.TableName == tableName
                && (state.LastCheckedUtc == null || state.LastCheckedUtc < checkedBeforeUtc))
            .OrderByDescending(state => state.LastCheckedUtc == null)
            .ThenBy(state => state.LastCheckedUtc)
            .ThenBy(state => state.StateId)
            .Select(state => state.RowKey)
            .Take(maxCount)
            .ToListAsync(cancellationToken)
            .ConfigureAwait(false);
        return dueParts.Distinct(StringComparer.Ordinal).ToList();
    }

    public async Task DeletePartAsync(
        string mappingScope, string tableName, string rowKey, string partKey,
        CancellationToken cancellationToken = default)
    {
        ValidateIdentity(mappingScope, tableName, rowKey, partKey);
        var generation = await GetGenerationAsync(cancellationToken).ConfigureAwait(false);
        var stateId = Hash(mappingScope, tableName, rowKey, partKey);
        await using var db = await factory.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);
        await db.SqlRecordFileStates
            .Where(state => state.IndexGeneration == generation
                && state.StateId == stateId
                && state.MappingScope == mappingScope
                && state.TableName == tableName
                && state.RowKey == rowKey
                && state.PartKey == partKey)
            .ExecuteDeleteAsync(cancellationToken)
            .ConfigureAwait(false);
    }

    public async Task DeleteRecordAsync(
        string mappingScope, string tableName, string rowKey,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(mappingScope);
        ArgumentException.ThrowIfNullOrWhiteSpace(tableName);
        ArgumentException.ThrowIfNullOrWhiteSpace(rowKey);
        var generation = await GetGenerationAsync(cancellationToken).ConfigureAwait(false);
        var recordId = Hash(mappingScope, tableName, rowKey);
        await using var db = await factory.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);
        await db.SqlRecordFileStates
            .Where(state => state.IndexGeneration == generation
                && state.RecordId == recordId
                && state.MappingScope == mappingScope
                && state.TableName == tableName
                && state.RowKey == rowKey)
            .ExecuteDeleteAsync(cancellationToken)
            .ConfigureAwait(false);
    }

    private static void ValidateIdentity(string mappingScope, string tableName, string rowKey, string partKey)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(mappingScope);
        ArgumentException.ThrowIfNullOrWhiteSpace(tableName);
        ArgumentException.ThrowIfNullOrWhiteSpace(rowKey);
        ArgumentException.ThrowIfNullOrWhiteSpace(partKey);
    }

    private static void EnsureIdentity(
        SqlRecordFileState state, string mappingScope, string tableName, string rowKey, string partKey)
    {
        if (state.MappingScope != mappingScope || state.TableName != tableName ||
            state.RowKey != rowKey || state.PartKey != partKey)
        {
            throw new InvalidOperationException("A SQL record file-state identity collision was detected.");
        }
    }

    private static string Hash(params string[] values) =>
        Convert.ToHexString(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(values)));

    private async Task<long> GetGenerationAsync(CancellationToken cancellationToken) =>
        generationContext.Current ?? await generations.GetCurrentAsync(cancellationToken).ConfigureAwait(false);
}
