using Microsoft.EntityFrameworkCore;
using LocalRag.Shared;

namespace LocalRag.SyncState;

public sealed class EfSqlKeylessRecordStore(
    IDbContextFactory<SyncStateDbContext> factory,
    IIndexGenerationStore generations,
    IndexGenerationContext generationContext) : ISqlKeylessRecordStore
{
    public async Task SaveAsync(string table, string key, string payload, Guid scanId, CancellationToken cancellationToken = default)
    {
        var generation = await GetGenerationAsync(cancellationToken).ConfigureAwait(false);
        await using var db = await factory.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);
        var changed = await db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO "SqlKeylessRecords" ("IndexGeneration", "TableName", "RecordKey", "Payload", "ScanId")
            VALUES ({generation}, {table}, {key}, {payload}, {scanId})
            ON CONFLICT ("IndexGeneration", "TableName", "RecordKey") DO UPDATE SET "ScanId" = EXCLUDED."ScanId"
            WHERE "SqlKeylessRecords"."Payload" = EXCLUDED."Payload"
            """, cancellationToken).ConfigureAwait(false);
        if (changed != 1)
        {
            throw new InvalidOperationException("Different keyless records produced the same content identity.");
        }
    }

    public async Task<string?> GetAsync(string table, string key, CancellationToken cancellationToken = default)
    {
        var generation = await GetGenerationAsync(cancellationToken).ConfigureAwait(false);
        await using var db = await factory.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);
        return await db.SqlKeylessRecords.AsNoTracking()
            .Where(item => item.IndexGeneration == generation && item.TableName == table && item.RecordKey == key)
            .Select(item => item.Payload).SingleOrDefaultAsync(cancellationToken).ConfigureAwait(false);
    }

    public async Task<IReadOnlyList<string>> GetMissingKeysAsync(
        string table, Guid scanId, string? after, int pageSize, CancellationToken cancellationToken = default)
    {
        if (pageSize is < 1 or > IIngestionDetectionStore.MaximumBatchSize)
        {
            throw new ArgumentOutOfRangeException(nameof(pageSize));
        }

        var generation = await GetGenerationAsync(cancellationToken).ConfigureAwait(false);
        await using var db = await factory.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);
        var query = db.SqlKeylessRecords.AsNoTracking().Where(item =>
            item.IndexGeneration == generation && item.TableName == table && item.ScanId != scanId);
        if (after is not null)
        {
            query = query.Where(item => string.Compare(EF.Functions.Collate(item.RecordKey, "C"), after) > 0);
        }

        return await query.OrderBy(item => EF.Functions.Collate(item.RecordKey, "C"))
            .Select(item => item.RecordKey).Take(pageSize).ToListAsync(cancellationToken).ConfigureAwait(false);
    }

    public async Task RemoveMissingAsync(
        string table, Guid scanId, IReadOnlyList<string> keys, CancellationToken cancellationToken = default)
    {
        var generation = await GetGenerationAsync(cancellationToken).ConfigureAwait(false);
        await using var db = await factory.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);
        await db.SqlKeylessRecords.Where(item =>
                item.IndexGeneration == generation && item.TableName == table && item.ScanId != scanId && keys.Contains(item.RecordKey))
            .ExecuteDeleteAsync(cancellationToken).ConfigureAwait(false);
    }

    private async Task<long> GetGenerationAsync(CancellationToken cancellationToken) =>
        generationContext.Current ??
        await generations.GetCurrentAsync(cancellationToken).ConfigureAwait(false);
}
