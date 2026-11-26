using System.Data.Common;

namespace LocalRag.SyncState;

internal sealed class EfIngestionDetectionStore(DbConnection connection, long indexGeneration)
{
    private const int MaximumBatchSize = IIngestionDetectionStore.MaximumBatchSize;
    private readonly SemaphoreSlim _gate = new(1, 1);
    private bool _disposed;

    public Task EnqueueBatchAsync(IReadOnlyList<DetectedIngestionWorkItem> items, CancellationToken cancellationToken) =>
        WriteAsync(items, null, 0, cancellationToken);

    public Task EnqueueBatchAndSetWatermarkAsync(
        IReadOnlyList<DetectedIngestionWorkItem> items,
        string tableName,
        long watermark,
        CancellationToken cancellationToken)
    {
        ValidateIdentifier(tableName, nameof(tableName), 256);
        ArgumentOutOfRangeException.ThrowIfNegative(watermark);
        return WriteAsync(items, tableName, watermark, cancellationToken);
    }

    public async ValueTask StopAsync()
    {
        await _gate.WaitAsync().ConfigureAwait(false);
        try
        {
            _disposed = true;
        }
        finally
        {
            _gate.Release();
        }
    }

    private async Task WriteAsync(
        IReadOnlyList<DetectedIngestionWorkItem> items,
        string? tableName,
        long watermark,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(items);
        if (items.Count > MaximumBatchSize)
        {
            throw new ArgumentOutOfRangeException(nameof(items), $"A detection batch cannot exceed {MaximumBatchSize} items.");
        }

        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            // Never reopen this connection: its PostgreSQL session owns detector leadership.
            await using var transaction = await connection.BeginTransactionAsync(cancellationToken).ConfigureAwait(false);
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

                await using var command = connection.CreateCommand();
                command.Transaction = transaction;
                command.CommandText = """
                    INSERT INTO "IngestionWorkItems"
                        ("IndexGeneration", "MappingId", "SourceKey", "SourceVersion", "Operation", "Status", "Attempts", "NotBeforeUtc", "ClaimedUntilUtc", "ClaimToken", "LastError", "CreatedUtc", "UpdatedUtc")
                    VALUES
                        (@generation, @mapping, @key, @version, @operation, 'Pending', 0, @now, NULL, NULL, NULL, @now, @now)
                    ON CONFLICT ("IndexGeneration", "MappingId", "SourceKey") WHERE "Status" = 'Pending'
                    DO UPDATE SET
                        "SourceVersion" = EXCLUDED."SourceVersion",
                        "Operation" = EXCLUDED."Operation",
                        "NotBeforeUtc" = EXCLUDED."NotBeforeUtc",
                        "LastError" = NULL,
                        "UpdatedUtc" = EXCLUDED."UpdatedUtc"
                    """;
                AddParameter(command, "mapping", item.MappingId);
                AddParameter(command, "generation", indexGeneration);
                AddParameter(command, "key", item.SourceKey);
                AddParameter(command, "version", item.SourceVersion);
                AddParameter(command, "operation", item.Operation.ToString());
                AddParameter(command, "now", now);
                await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
            }

            if (tableName is not null)
            {
                await using var command = connection.CreateCommand();
                command.Transaction = transaction;
                command.CommandText = """
                    INSERT INTO "TableSyncStates" ("IndexGeneration", "TableName", "LastChangeVersion")
                    VALUES (@generation, @table, @watermark)
                    ON CONFLICT ("IndexGeneration", "TableName") DO UPDATE SET
                        "LastChangeVersion" = GREATEST("TableSyncStates"."LastChangeVersion", EXCLUDED."LastChangeVersion")
                    """;
                AddParameter(command, "generation", indexGeneration);
                AddParameter(command, "table", tableName);
                AddParameter(command, "watermark", watermark);
                await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
            }

            await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            _gate.Release();
        }
    }

    private static void AddParameter(DbCommand command, string name, object value)
    {
        var parameter = command.CreateParameter();
        parameter.ParameterName = name;
        parameter.Value = value;
        command.Parameters.Add(parameter);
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
