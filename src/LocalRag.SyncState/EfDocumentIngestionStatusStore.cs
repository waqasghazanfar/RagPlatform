using Microsoft.EntityFrameworkCore;

namespace LocalRag.SyncState;

public sealed class EfDocumentIngestionStatusStore(IDbContextFactory<SyncStateDbContext> contextFactory)
    : IDocumentIngestionStatusStore
{
    private const int MaximumErrorLength = 2048;
    private const int MaximumQueryCount = 1000;

    public async Task<DocumentIngestionStatusCounts> GetCountsAsync(CancellationToken cancellationToken = default)
    {
        await using var db = await contextFactory.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);
        return await db.DocumentIngestionStatuses
            .GroupBy(_ => 1)
            .Select(group => new DocumentIngestionStatusCounts
            {
                IndexedCount = group.LongCount(status => status.Status == DocumentIngestionStatusCode.Indexed),
                FailedCount = group.LongCount(status => status.Status == DocumentIngestionStatusCode.Failed),
                DeadLetteredCount = group.LongCount(status => status.Status == DocumentIngestionStatusCode.DeadLettered),
            })
            .SingleOrDefaultAsync(cancellationToken)
            .ConfigureAwait(false) ?? new DocumentIngestionStatusCounts();
    }

    public async Task<IReadOnlyList<DocumentIngestionStatus>> GetFailuresAsync(
        int maxCount = 100,
        CancellationToken cancellationToken = default)
    {
        ValidateMaxCount(maxCount);
        await using var db = await contextFactory.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);
        return await db.DocumentIngestionStatuses
            .AsNoTracking()
            .Where(status => status.Status == DocumentIngestionStatusCode.Failed ||
                             status.Status == DocumentIngestionStatusCode.DeadLettered)
            .OrderByDescending(status => status.UpdatedUtc)
            .ThenBy(status => status.TableName)
            .ThenBy(status => status.DocumentKey)
            .Take(maxCount)
            .ToListAsync(cancellationToken)
            .ConfigureAwait(false);
    }

    public async Task<IReadOnlyList<DocumentIngestionStatus>> GetRetryableFailuresAsync(
        string tableName,
        int maximumAttempts,
        int maxCount,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(tableName);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(maximumAttempts);
        ValidateMaxCount(maxCount);
        await using var db = await contextFactory.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);
        return await db.DocumentIngestionStatuses
            .AsNoTracking()
            .Where(status => status.TableName == tableName &&
                             status.Status == DocumentIngestionStatusCode.Failed &&
                             status.Attempts < maximumAttempts)
            .OrderBy(status => status.DocumentKey)
            .Take(maxCount)
            .ToListAsync(cancellationToken)
            .ConfigureAwait(false);
    }

    public async Task<DocumentIngestionStatus> RecordFailureAsync(
        string tableName,
        string documentKey,
        string sourceVersion,
        string error,
        int maximumAttempts,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(tableName);
        ArgumentException.ThrowIfNullOrWhiteSpace(documentKey);
        ArgumentException.ThrowIfNullOrWhiteSpace(sourceVersion);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(maximumAttempts);
        ArgumentNullException.ThrowIfNull(error);

        await using var db = await contextFactory.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);
        var status = await db.DocumentIngestionStatuses
            .FindAsync([tableName, documentKey], cancellationToken)
            .ConfigureAwait(false);
        var now = DateTimeOffset.UtcNow;
        if (status is null)
        {
            status = new DocumentIngestionStatus
            {
                TableName = tableName,
                DocumentKey = documentKey,
                SourceVersion = sourceVersion,
                CreatedUtc = now,
            };
            db.DocumentIngestionStatuses.Add(status);
        }
        else if (!string.Equals(status.SourceVersion, sourceVersion, StringComparison.Ordinal))
        {
            status.SourceVersion = sourceVersion;
            status.Attempts = 0;
            status.CreatedUtc = now;
        }

        status.Attempts++;
        status.Status = status.Attempts >= maximumAttempts
            ? DocumentIngestionStatusCode.DeadLettered
            : DocumentIngestionStatusCode.Failed;
        status.LastError = error.Length <= MaximumErrorLength ? error : error[..MaximumErrorLength];
        status.UpdatedUtc = now;
        status.LastAttemptUtc = now;
        await db.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
        return status;
    }

    public async Task MarkIndexedAsync(
        string tableName,
        string documentKey,
        string sourceVersion,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(tableName);
        ArgumentException.ThrowIfNullOrWhiteSpace(documentKey);
        ArgumentException.ThrowIfNullOrWhiteSpace(sourceVersion);

        await using var db = await contextFactory.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);
        var status = await db.DocumentIngestionStatuses
            .FindAsync([tableName, documentKey], cancellationToken)
            .ConfigureAwait(false);
        var now = DateTimeOffset.UtcNow;
        if (status is null)
        {
            status = new DocumentIngestionStatus
            {
                TableName = tableName,
                DocumentKey = documentKey,
                SourceVersion = sourceVersion,
                Attempts = 1,
                CreatedUtc = now,
            };
            db.DocumentIngestionStatuses.Add(status);
        }
        else
        {
            if (!string.Equals(status.SourceVersion, sourceVersion, StringComparison.Ordinal))
            {
                status.SourceVersion = sourceVersion;
                status.Attempts = 0;
                status.CreatedUtc = now;
            }

            status.Attempts++;
        }

        status.Status = DocumentIngestionStatusCode.Indexed;
        status.LastError = null;
        status.UpdatedUtc = now;
        status.LastAttemptUtc = now;
        await db.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
    }

    public async Task DeleteAsync(string tableName, string documentKey, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(tableName);
        ArgumentException.ThrowIfNullOrWhiteSpace(documentKey);
        await using var db = await contextFactory.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);
        var status = await db.DocumentIngestionStatuses
            .FindAsync([tableName, documentKey], cancellationToken)
            .ConfigureAwait(false);
        if (status is not null)
        {
            db.DocumentIngestionStatuses.Remove(status);
            await db.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
        }
    }

    public async Task<bool> RetryAsync(string tableName, string documentKey, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(tableName);
        ArgumentException.ThrowIfNullOrWhiteSpace(documentKey);
        await using var db = await contextFactory.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);
        var status = await db.DocumentIngestionStatuses
            .FindAsync([tableName, documentKey], cancellationToken)
            .ConfigureAwait(false);
        if (status is null || status.Status == DocumentIngestionStatusCode.Indexed)
        {
            return false;
        }

        status.Status = DocumentIngestionStatusCode.Failed;
        status.Attempts = 0;
        status.LastError = null;
        status.LastAttemptUtc = null;
        status.UpdatedUtc = DateTimeOffset.UtcNow;
        await db.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
        return true;
    }

    private static void ValidateMaxCount(int maxCount)
    {
        if (maxCount is < 1 or > MaximumQueryCount)
        {
            throw new ArgumentOutOfRangeException(nameof(maxCount), $"The query limit must be between 1 and {MaximumQueryCount}.");
        }
    }
}
