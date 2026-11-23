using System.Data;
using Microsoft.EntityFrameworkCore;

namespace LocalRag.SyncState;

public sealed class EfIngestionProcessorLock(IDbContextFactory<SyncStateDbContext> contextFactory)
    : IIngestionProcessorLock
{
    public async Task<IAsyncDisposable> AcquireAsync(
        string mappingId,
        string sourceKey,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(mappingId);
        ArgumentException.ThrowIfNullOrWhiteSpace(sourceKey);

        var lockKey = $"{mappingId.Length}:{mappingId}{sourceKey}";
        var db = await contextFactory.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            await db.Database.OpenConnectionAsync(cancellationToken).ConfigureAwait(false);
            await using var command = db.Database.GetDbConnection().CreateCommand();
            command.CommandText = "SELECT pg_advisory_lock(hashtextextended(@lockKey, 0))";
            var parameter = command.CreateParameter();
            parameter.ParameterName = "lockKey";
            parameter.DbType = DbType.String;
            parameter.Value = lockKey;
            command.Parameters.Add(parameter);
            await command.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false);
            return new ProcessorLockLease(db, lockKey);
        }
        catch
        {
            await db.DisposeAsync().ConfigureAwait(false);
            throw;
        }
    }

    private sealed class ProcessorLockLease(SyncStateDbContext db, string lockKey) : IAsyncDisposable
    {
        public async ValueTask DisposeAsync()
        {
            try
            {
                await using var command = db.Database.GetDbConnection().CreateCommand();
                command.CommandText = "SELECT pg_advisory_unlock(hashtextextended(@lockKey, 0))";
                var parameter = command.CreateParameter();
                parameter.ParameterName = "lockKey";
                parameter.DbType = DbType.String;
                parameter.Value = lockKey;
                command.Parameters.Add(parameter);
                var released = (bool)(await command.ExecuteScalarAsync().ConfigureAwait(false)
                    ?? throw new InvalidOperationException("PostgreSQL returned no processor advisory-unlock result."));
                if (!released)
                {
                    throw new InvalidOperationException("The PostgreSQL processor advisory lock was not held by this session.");
                }
            }
            finally
            {
                await db.DisposeAsync().ConfigureAwait(false);
            }
        }
    }
}
