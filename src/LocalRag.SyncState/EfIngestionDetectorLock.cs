using System.Data;
using LocalRag.Shared;
using Microsoft.EntityFrameworkCore;

namespace LocalRag.SyncState;

public sealed class EfIngestionDetectorLock(
    IDbContextFactory<SyncStateDbContext> contextFactory,
    IIndexGenerationStore generations,
    IndexGenerationContext generationContext)
    : IIngestionDetectorLock
{
    private const long LockId = 0x4C6F63616C526167;

    public async Task<IIngestionDetectionStore?> TryAcquireAsync(CancellationToken cancellationToken = default)
    {
        var db = await contextFactory.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            await db.Database.OpenConnectionAsync(cancellationToken).ConfigureAwait(false);
            var connection = db.Database.GetDbConnection();
            await using var command = connection.CreateCommand();
            command.CommandText = "SELECT pg_try_advisory_lock(@lockId)";
            var parameter = command.CreateParameter();
            parameter.ParameterName = "lockId";
            parameter.DbType = DbType.Int64;
            parameter.Value = LockId;
            command.Parameters.Add(parameter);

            var acquired = (bool)(await command.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false)
                ?? throw new InvalidOperationException("PostgreSQL returned no advisory-lock result."));
            if (acquired)
            {
                var generation = generationContext.Current ??
                    await generations.GetCurrentAsync(cancellationToken).ConfigureAwait(false);
                return new AdvisoryLockLease(db, LockId, generation);
            }

            await db.DisposeAsync().ConfigureAwait(false);
            return null;
        }
        catch
        {
            await db.DisposeAsync().ConfigureAwait(false);
            throw;
        }
    }

    private sealed class AdvisoryLockLease(SyncStateDbContext db, long lockId, long indexGeneration) : IIngestionDetectionStore
    {
        private readonly EfIngestionDetectionStore _store = new(db.Database.GetDbConnection(), indexGeneration);

        public Task EnqueueBatchAsync(IReadOnlyList<DetectedIngestionWorkItem> items, CancellationToken cancellationToken = default) =>
            _store.EnqueueBatchAsync(items, cancellationToken);

        public Task EnqueueBatchAndSetWatermarkAsync(IReadOnlyList<DetectedIngestionWorkItem> items, string tableName, long watermark, CancellationToken cancellationToken = default) =>
            _store.EnqueueBatchAndSetWatermarkAsync(items, tableName, watermark, cancellationToken);

        public async ValueTask DisposeAsync()
        {
            await _store.StopAsync().ConfigureAwait(false);
            try
            {
                await using var command = db.Database.GetDbConnection().CreateCommand();
                command.CommandText = "SELECT pg_advisory_unlock(@lockId)";
                var parameter = command.CreateParameter();
                parameter.ParameterName = "lockId";
                parameter.DbType = DbType.Int64;
                parameter.Value = lockId;
                command.Parameters.Add(parameter);
                var released = (bool)(await command.ExecuteScalarAsync().ConfigureAwait(false)
                    ?? throw new InvalidOperationException("PostgreSQL returned no advisory-unlock result."));
                if (!released)
                {
                    throw new InvalidOperationException("The PostgreSQL detector advisory lock was not held by this session.");
                }
            }
            finally
            {
                await db.DisposeAsync().ConfigureAwait(false);
            }
        }
    }
}
