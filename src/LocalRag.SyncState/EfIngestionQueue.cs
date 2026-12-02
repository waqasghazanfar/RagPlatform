using Microsoft.EntityFrameworkCore;
using LocalRag.Shared;

namespace LocalRag.SyncState;

public sealed class EfIngestionQueue(
    IDbContextFactory<SyncStateDbContext> contextFactory,
    IIndexGenerationStore generations,
    IndexGenerationContext generationContext)
    : IIngestionQueue
{
    private const int MaximumErrorLength = 2048;
    private const int MaximumClaimCount = 1000;

    public async Task EnqueueAsync(
        string mappingId,
        string sourceKey,
        string sourceVersion,
        IngestionWorkOperation operation,
        CancellationToken cancellationToken = default)
    {
        ValidateIdentifier(mappingId, nameof(mappingId), 256);
        ValidateIdentifier(sourceKey, nameof(sourceKey), 1024);
        ValidateIdentifier(sourceVersion, nameof(sourceVersion), 128);
        if (!Enum.IsDefined(operation))
        {
            throw new ArgumentOutOfRangeException(nameof(operation));
        }

        var indexGeneration = await GetGenerationAsync(cancellationToken).ConfigureAwait(false);
        var now = DateTimeOffset.UtcNow;
        await using var db = await contextFactory.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);
        await db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO "IngestionWorkItems"
                ("IndexGeneration", "MappingId", "SourceKey", "SourceVersion", "Operation", "Status", "Attempts", "NotBeforeUtc", "ClaimedUntilUtc", "ClaimToken", "LastError", "CreatedUtc", "UpdatedUtc")
            VALUES
                ({indexGeneration}, {mappingId}, {sourceKey}, {sourceVersion}, {operation.ToString()}, 'Pending', 0, {now}, NULL, NULL, NULL, {now}, {now})
            ON CONFLICT ("IndexGeneration", "MappingId", "SourceKey") WHERE "Status" = 'Pending'
            DO UPDATE SET
                "SourceVersion" = EXCLUDED."SourceVersion",
                "Operation" = EXCLUDED."Operation",
                "NotBeforeUtc" = EXCLUDED."NotBeforeUtc",
                "LastError" = NULL,
                "UpdatedUtc" = EXCLUDED."UpdatedUtc"
            """, cancellationToken).ConfigureAwait(false);
    }

    public async Task<IReadOnlyList<IngestionWorkItem>> ClaimAsync(
        int maxCount,
        TimeSpan claimDuration,
        CancellationToken cancellationToken = default)
    {
        if (maxCount is < 1 or > MaximumClaimCount)
        {
            throw new ArgumentOutOfRangeException(nameof(maxCount), $"Claim count must be between 1 and {MaximumClaimCount}.");
        }

        if (claimDuration <= TimeSpan.Zero || claimDuration > TimeSpan.FromHours(1))
        {
            throw new ArgumentOutOfRangeException(nameof(claimDuration), "Claim duration must be positive and no longer than one hour.");
        }

        var indexGeneration = await GetGenerationAsync(cancellationToken).ConfigureAwait(false);
        var now = DateTimeOffset.UtcNow;
        var claimedUntil = now.Add(claimDuration);
        var claimToken = Guid.NewGuid();
        await using var db = await contextFactory.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);

        return await db.IngestionWorkItems
            .FromSqlInterpolated($"""
                WITH candidates AS (
                    SELECT item."Id"
                    FROM "IngestionWorkItems" AS item
                    WHERE item."IndexGeneration" = {indexGeneration} AND (
                        (item."Status" = 'Pending'
                            AND item."NotBeforeUtc" <= {now}
                            AND NOT EXISTS (
                                SELECT 1
                                FROM "IngestionWorkItems" AS active
                                WHERE active."IndexGeneration" = item."IndexGeneration"
                                    AND active."MappingId" = item."MappingId"
                                    AND active."SourceKey" = item."SourceKey"
                                    AND active."Status" = 'Claimed'))
                        OR (item."Status" = 'Claimed' AND item."ClaimedUntilUtc" <= {now}))
                    ORDER BY item."Id"
                    LIMIT {maxCount}
                    FOR UPDATE SKIP LOCKED
                )
                UPDATE "IngestionWorkItems" AS item
                SET "Status" = 'Claimed',
                    "ClaimToken" = {claimToken},
                    "ClaimedUntilUtc" = {claimedUntil},
                    "Attempts" = item."Attempts" + 1,
                    "UpdatedUtc" = {now}
                FROM candidates
                WHERE item."Id" = candidates."Id"
                RETURNING item.*
                """)
            .AsNoTracking()
            .ToListAsync(cancellationToken)
            .ConfigureAwait(false);
    }

    public async Task<bool> IsClaimCurrentAsync(
        long id,
        Guid claimToken,
        CancellationToken cancellationToken = default)
    {
        var now = DateTimeOffset.UtcNow;
        await using var db = await contextFactory.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);
        return await db.IngestionWorkItems
            .AsNoTracking()
            .AnyAsync(item => item.Id == id &&
                              item.Status == IngestionWorkItemStatus.Claimed &&
                              item.ClaimToken == claimToken &&
                              item.ClaimedUntilUtc > now,
                cancellationToken)
            .ConfigureAwait(false);
    }

    public async Task<bool> CompleteAsync(
        long id,
        Guid claimToken,
        CancellationToken cancellationToken = default)
    {
        var now = DateTimeOffset.UtcNow;
        await using var db = await contextFactory.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);
        var updated = await db.IngestionWorkItems
            .Where(item => item.Id == id &&
                           item.Status == IngestionWorkItemStatus.Claimed &&
                           item.ClaimToken == claimToken)
            .ExecuteUpdateAsync(updates => updates
                .SetProperty(item => item.Status, IngestionWorkItemStatus.Completed)
                .SetProperty(item => item.ClaimToken, (Guid?)null)
                .SetProperty(item => item.ClaimedUntilUtc, (DateTimeOffset?)null)
                .SetProperty(item => item.UpdatedUtc, now), cancellationToken)
            .ConfigureAwait(false);
        return updated == 1;
    }

    public async Task<bool> RetryAsync(
        long id,
        Guid claimToken,
        string error,
        DateTimeOffset notBeforeUtc,
        int maxAttempts,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(error);
        if (maxAttempts is < 1 or > 100)
        {
            throw new ArgumentOutOfRangeException(nameof(maxAttempts), "Maximum attempts must be between 1 and 100.");
        }

        var now = DateTimeOffset.UtcNow;
        var boundedError = BoundError(error);
        await using var db = await contextFactory.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);
        var updated = await db.IngestionWorkItems
            .Where(item => item.Id == id &&
                           item.Status == IngestionWorkItemStatus.Claimed &&
                           item.ClaimToken == claimToken)
            .ExecuteUpdateAsync(updates => updates
                .SetProperty(item => item.Status, item => item.Attempts >= maxAttempts
                    ? IngestionWorkItemStatus.DeadLettered
                    : IngestionWorkItemStatus.Pending)
                .SetProperty(item => item.NotBeforeUtc, notBeforeUtc)
                .SetProperty(item => item.ClaimToken, (Guid?)null)
                .SetProperty(item => item.ClaimedUntilUtc, (DateTimeOffset?)null)
                .SetProperty(item => item.LastError, boundedError)
                .SetProperty(item => item.UpdatedUtc, now), cancellationToken)
            .ConfigureAwait(false);
        return updated == 1;
    }

    public async Task<IngestionQueueMetrics> GetMetricsAsync(
        CancellationToken cancellationToken = default)
    {
        var indexGeneration = await GetGenerationAsync(cancellationToken).ConfigureAwait(false);
        await using var db = await contextFactory.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);
        var now = DateTimeOffset.UtcNow;
        var pendingCount = await db.IngestionWorkItems.CountAsync(
            item => item.IndexGeneration == indexGeneration && item.Status == IngestionWorkItemStatus.Pending, cancellationToken).ConfigureAwait(false);
        var claimedCount = await db.IngestionWorkItems.CountAsync(
            item => item.IndexGeneration == indexGeneration && item.Status == IngestionWorkItemStatus.Claimed, cancellationToken).ConfigureAwait(false);
        var deadLetteredCount = await db.IngestionWorkItems.CountAsync(
            item => item.IndexGeneration == indexGeneration && item.Status == IngestionWorkItemStatus.DeadLettered, cancellationToken).ConfigureAwait(false);
        var oldest = await db.IngestionWorkItems
            .AsNoTracking()
            .Where(item => item.IndexGeneration == indexGeneration && item.Status == IngestionWorkItemStatus.Pending)
            .OrderBy(item => item.CreatedUtc)
            .Select(item => (DateTimeOffset?)item.CreatedUtc)
            .FirstOrDefaultAsync(cancellationToken)
            .ConfigureAwait(false);

        return new IngestionQueueMetrics
        {
            PendingCount = pendingCount,
            ClaimedCount = claimedCount,
            DeadLetteredCount = deadLetteredCount,
            OldestPendingAge = oldest is { } created ? now - created : null,
        };
    }

    public async Task<IReadOnlyList<MappingIngestionQueueMetrics>> GetMetricsByMappingAsync(
        CancellationToken cancellationToken = default)
    {
        var indexGeneration = await GetGenerationAsync(cancellationToken).ConfigureAwait(false);
        await using var db = await contextFactory.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);
        return await db.IngestionWorkItems
            .AsNoTracking()
            .Where(item => item.IndexGeneration == indexGeneration &&
                           (item.Status == IngestionWorkItemStatus.Pending ||
                            item.Status == IngestionWorkItemStatus.Claimed ||
                            item.Status == IngestionWorkItemStatus.DeadLettered))
            .GroupBy(item => item.MappingId)
            .Select(group => new MappingIngestionQueueMetrics
            {
                MappingId = group.Key,
                PendingCount = group.Count(item => item.Status == IngestionWorkItemStatus.Pending),
                ClaimedCount = group.Count(item => item.Status == IngestionWorkItemStatus.Claimed),
                DeadLetteredCount = group.Count(item => item.Status == IngestionWorkItemStatus.DeadLettered),
            })
            .OrderBy(metrics => metrics.MappingId)
            .ToListAsync(cancellationToken)
            .ConfigureAwait(false);
    }

    public async Task<IReadOnlyList<IngestionWorkItem>> GetDeadLettersAsync(
        int maxCount = 100,
        CancellationToken cancellationToken = default)
    {
        if (maxCount is < 1 or > MaximumClaimCount)
        {
            throw new ArgumentOutOfRangeException(nameof(maxCount), $"Result count must be between 1 and {MaximumClaimCount}.");
        }

        var indexGeneration = await GetGenerationAsync(cancellationToken).ConfigureAwait(false);
        await using var db = await contextFactory.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);
        return await db.IngestionWorkItems
            .AsNoTracking()
            .Where(item => item.IndexGeneration == indexGeneration && item.Status == IngestionWorkItemStatus.DeadLettered)
            .OrderByDescending(item => item.UpdatedUtc)
            .ThenByDescending(item => item.Id)
            .Take(maxCount)
            .ToListAsync(cancellationToken)
            .ConfigureAwait(false);
    }

    public async Task<bool> DeadLetterAsync(
        long id,
        Guid claimToken,
        string error,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(error);
        var now = DateTimeOffset.UtcNow;
        var boundedError = BoundError(error);
        await using var db = await contextFactory.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);
        var updated = await db.IngestionWorkItems
            .Where(item => item.Id == id &&
                           item.Status == IngestionWorkItemStatus.Claimed &&
                           item.ClaimToken == claimToken)
            .ExecuteUpdateAsync(updates => updates
                .SetProperty(item => item.Status, IngestionWorkItemStatus.DeadLettered)
                .SetProperty(item => item.ClaimToken, (Guid?)null)
                .SetProperty(item => item.ClaimedUntilUtc, (DateTimeOffset?)null)
                .SetProperty(item => item.LastError, boundedError)
                .SetProperty(item => item.UpdatedUtc, now), cancellationToken)
            .ConfigureAwait(false);
        return updated == 1;
    }

    public async Task<DeadLetterRequeueResult> RequeueDeadLetterAsync(
        long id,
        CancellationToken cancellationToken = default)
    {
        var indexGeneration = await GetGenerationAsync(cancellationToken).ConfigureAwait(false);
        await using var db = await contextFactory.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);
        var item = await db.IngestionWorkItems
            .AsNoTracking()
            .SingleOrDefaultAsync(
                candidate => candidate.Id == id && candidate.IndexGeneration == indexGeneration &&
                             candidate.Status == IngestionWorkItemStatus.DeadLettered,
                cancellationToken)
            .ConfigureAwait(false);
        if (item is null)
        {
            return DeadLetterRequeueResult.NotFound;
        }

        var superseded = await db.IngestionWorkItems
            .AsNoTracking()
            .AnyAsync(other => other.Id != item.Id &&
                               other.IndexGeneration == indexGeneration &&
                               other.MappingId == item.MappingId &&
                               other.SourceKey == item.SourceKey &&
                               (other.Status == IngestionWorkItemStatus.Pending ||
                                (other.Id > item.Id &&
                                 (other.Status == IngestionWorkItemStatus.Claimed ||
                                  other.Status == IngestionWorkItemStatus.Completed))),
                cancellationToken)
            .ConfigureAwait(false);
        if (superseded)
        {
            return await CloseDeadLetterAsync(db, id, cancellationToken).ConfigureAwait(false)
                ? DeadLetterRequeueResult.Superseded
                : DeadLetterRequeueResult.NotFound;
        }

        var now = DateTimeOffset.UtcNow;
        try
        {
            var updated = await db.IngestionWorkItems
                .Where(candidate => candidate.Id == id && candidate.Status == IngestionWorkItemStatus.DeadLettered)
                .ExecuteUpdateAsync(updates => updates
                    .SetProperty(candidate => candidate.Status, IngestionWorkItemStatus.Pending)
                    .SetProperty(candidate => candidate.Attempts, 0)
                    .SetProperty(candidate => candidate.NotBeforeUtc, now)
                    .SetProperty(candidate => candidate.ClaimToken, (Guid?)null)
                    .SetProperty(candidate => candidate.ClaimedUntilUtc, (DateTimeOffset?)null)
                    .SetProperty(candidate => candidate.UpdatedUtc, now), cancellationToken)
                .ConfigureAwait(false);
            return updated == 1 ? DeadLetterRequeueResult.Requeued : DeadLetterRequeueResult.NotFound;
        }
        catch (Exception exception) when (IsUniqueViolation(exception))
        {
            // A Pending item for the same mapping/source was enqueued concurrently.
            return await CloseDeadLetterAsync(db, id, cancellationToken).ConfigureAwait(false)
                ? DeadLetterRequeueResult.Superseded
                : DeadLetterRequeueResult.NotFound;
        }
    }

    public async Task<bool> DiscardDeadLetterAsync(long id, CancellationToken cancellationToken = default)
    {
        await using var db = await contextFactory.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);
        return await CloseDeadLetterAsync(db, id, cancellationToken).ConfigureAwait(false);
    }

    private static async Task<bool> CloseDeadLetterAsync(
        SyncStateDbContext db,
        long id,
        CancellationToken cancellationToken)
    {
        var now = DateTimeOffset.UtcNow;
        var updated = await db.IngestionWorkItems
            .Where(item => item.Id == id && item.Status == IngestionWorkItemStatus.DeadLettered)
            .ExecuteUpdateAsync(updates => updates
                .SetProperty(item => item.Status, IngestionWorkItemStatus.Completed)
                .SetProperty(item => item.UpdatedUtc, now), cancellationToken)
            .ConfigureAwait(false);
        return updated == 1;
    }

    private static bool IsUniqueViolation(Exception exception)
    {
        for (var current = exception; current is not null; current = current.InnerException)
        {
            if (current is Npgsql.PostgresException { SqlState: Npgsql.PostgresErrorCodes.UniqueViolation })
            {
                return true;
            }
        }

        return false;
    }

    private static void ValidateIdentifier(string value, string parameterName, int maximumLength)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(value, parameterName);
        if (value.Length > maximumLength)
        {
            throw new ArgumentOutOfRangeException(parameterName, $"Value cannot exceed {maximumLength} characters.");
        }
    }

    private static string BoundError(string error) => error.Length <= MaximumErrorLength
        ? error
        : error[..MaximumErrorLength];

    private async Task<long> GetGenerationAsync(CancellationToken cancellationToken) =>
        generationContext.Current ??
        await generations.GetCurrentAsync(cancellationToken).ConfigureAwait(false);
}
