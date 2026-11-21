using Microsoft.EntityFrameworkCore;

namespace LocalRag.SyncState;

public sealed class EfIngestionDetectionStore(IDbContextFactory<SyncStateDbContext> contextFactory)
    : IIngestionDetectionStore
{
    private const int MaximumBatchSize = 500;

    public async Task EnqueueBatchAsync(
        IReadOnlyList<DetectedIngestionWorkItem> items,
        CancellationToken cancellationToken = default)
    {
        ValidateBatch(items);
        await using var db = await contextFactory.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);
        await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken).ConfigureAwait(false);
        await EnqueueItemsAsync(db, items, cancellationToken).ConfigureAwait(false);
        await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
    }

    public async Task EnqueueBatchAndSetWatermarkAsync(
        IReadOnlyList<DetectedIngestionWorkItem> items,
        string tableName,
        long watermark,
        CancellationToken cancellationToken = default)
    {
        ValidateBatch(items);
        ValidateIdentifier(tableName, nameof(tableName), 256);
        if (watermark < 0)
        {
            throw new ArgumentOutOfRangeException(nameof(watermark));
        }

        await using var db = await contextFactory.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);
        await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken).ConfigureAwait(false);
        await EnqueueItemsAsync(db, items, cancellationToken).ConfigureAwait(false);
        await db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO "TableSyncStates" ("TableName", "LastChangeVersion")
            VALUES ({tableName}, {watermark})
            ON CONFLICT ("TableName") DO UPDATE SET
                "LastChangeVersion" = GREATEST("TableSyncStates"."LastChangeVersion", EXCLUDED."LastChangeVersion")
            """, cancellationToken).ConfigureAwait(false);
        await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
    }

    private static async Task EnqueueItemsAsync(
        SyncStateDbContext db,
        IReadOnlyList<DetectedIngestionWorkItem> items,
        CancellationToken cancellationToken)
    {
        var now = DateTimeOffset.UtcNow;
        foreach (var item in items)
        {
            ValidateIdentifier(item.MappingId, nameof(item.MappingId), 256);
            ValidateIdentifier(item.SourceKey, nameof(item.SourceKey), 1024);
            ValidateIdentifier(item.SourceVersion, nameof(item.SourceVersion), 128);
            if (!Enum.IsDefined(item.Operation))
            {
                throw new ArgumentOutOfRangeException(nameof(items), "A work item has an invalid operation.");
            }

            await db.Database.ExecuteSqlInterpolatedAsync($"""
                INSERT INTO "IngestionWorkItems"
                    ("MappingId", "SourceKey", "SourceVersion", "Operation", "Status", "Attempts", "NotBeforeUtc", "ClaimedUntilUtc", "ClaimToken", "LastError", "CreatedUtc", "UpdatedUtc")
                VALUES
                    ({item.MappingId}, {item.SourceKey}, {item.SourceVersion}, {item.Operation.ToString()}, 'Pending', 0, {now}, NULL, NULL, NULL, {now}, {now})
                ON CONFLICT ("MappingId", "SourceKey") WHERE "Status" = 'Pending'
                DO UPDATE SET
                    "SourceVersion" = EXCLUDED."SourceVersion",
                    "Operation" = EXCLUDED."Operation",
                    "NotBeforeUtc" = EXCLUDED."NotBeforeUtc",
                    "LastError" = NULL,
                    "UpdatedUtc" = EXCLUDED."UpdatedUtc"
                """, cancellationToken).ConfigureAwait(false);
        }
    }

    private static void ValidateBatch(IReadOnlyList<DetectedIngestionWorkItem> items)
    {
        ArgumentNullException.ThrowIfNull(items);
        if (items.Count > MaximumBatchSize)
        {
            throw new ArgumentOutOfRangeException(nameof(items), $"A detection batch cannot exceed {MaximumBatchSize} items.");
        }
    }

    private static void ValidateIdentifier(string value, string parameterName, int maximumLength)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(value, parameterName);
        if (value.Length > maximumLength)
        {
            throw new ArgumentOutOfRangeException(parameterName, $"Value cannot exceed {maximumLength} characters.");
        }
    }
}
