using Microsoft.EntityFrameworkCore;
using LocalRag.Shared;

namespace LocalRag.SyncState;

public sealed class EfSqlRecordScanStore(
    IDbContextFactory<SyncStateDbContext> factory,
    IIndexGenerationStore generations,
    IndexGenerationContext generationContext) : ISqlRecordScanStore
{
    public async Task<string?> GetIndexedVersionAsync(string table, string key, CancellationToken cancellationToken = default)
    {
        var generation = await GetGenerationAsync(cancellationToken).ConfigureAwait(false);
        await using var db = await factory.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);
        return await db.DocumentIngestionStatuses.AsNoTracking()
            .Where(item => item.IndexGeneration == generation
                && item.TableName == table && item.DocumentKey == key && item.Status == DocumentIngestionStatusCode.Indexed)
            .Select(item => item.SourceVersion)
            .SingleOrDefaultAsync(cancellationToken).ConfigureAwait(false);
    }

    public async Task<IReadOnlyList<string>> GetKnownKeysAsync(
        string table, string? afterKey, int pageSize, CancellationToken cancellationToken = default)
    {
        if (pageSize is < 1 or > IIngestionDetectionStore.MaximumBatchSize)
        {
            throw new ArgumentOutOfRangeException(nameof(pageSize));
        }

        var generation = await GetGenerationAsync(cancellationToken).ConfigureAwait(false);
        await using var db = await factory.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);
        var query = db.DocumentIngestionStatuses.AsNoTracking().Where(item =>
            item.IndexGeneration == generation && item.TableName == table);
        if (afterKey is not null)
        {
            query = query.Where(item => string.Compare(EF.Functions.Collate(item.DocumentKey, "C"), afterKey) > 0);
        }

        return await query.OrderBy(item => EF.Functions.Collate(item.DocumentKey, "C"))
            .Select(item => item.DocumentKey)
            .Take(pageSize)
            .ToListAsync(cancellationToken).ConfigureAwait(false);
    }

    private async Task<long> GetGenerationAsync(CancellationToken cancellationToken) =>
        generationContext.Current ??
        await generations.GetCurrentAsync(cancellationToken).ConfigureAwait(false);
}
