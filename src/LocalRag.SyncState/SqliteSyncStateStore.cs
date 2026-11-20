using System.Data;
using Microsoft.EntityFrameworkCore;

namespace LocalRag.SyncState;

/// <summary>EF Core (SQLite) implementation of <see cref="ISyncStateStore"/>.</summary>
public sealed class SqliteSyncStateStore : ISyncStateStore
{
    private readonly IDbContextFactory<SyncStateDbContext> _factory;

    public SqliteSyncStateStore(IDbContextFactory<SyncStateDbContext> factory) => _factory = factory;

    public async Task EnsureCreatedAsync(CancellationToken cancellationToken = default)
    {
        await using var db = await _factory.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);
        await db.Database.EnsureCreatedAsync(cancellationToken).ConfigureAwait(false);
        await EnsureUrlSyncStateColumnsAsync(db, cancellationToken).ConfigureAwait(false);
    }

    public async Task<long?> GetLastChangeVersionAsync(string tableName, CancellationToken cancellationToken = default)
    {
        await using var db = await _factory.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);
        var state = await db.TableSyncStates.FindAsync(new object[] { tableName }, cancellationToken).ConfigureAwait(false);
        return state?.LastChangeVersion;
    }

    public async Task SetLastChangeVersionAsync(string tableName, long version, CancellationToken cancellationToken = default)
    {
        await using var db = await _factory.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);
        var state = await db.TableSyncStates.FindAsync(new object[] { tableName }, cancellationToken).ConfigureAwait(false);

        if (state is null)
        {
            state = new TableSyncState { TableName = tableName };
            db.TableSyncStates.Add(state);
        }

        state.LastChangeVersion = version;
        await db.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
    }

    public async Task<UrlSyncState?> GetUrlStateAsync(string url, CancellationToken cancellationToken = default)
    {
        await using var db = await _factory.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);
        return await db.UrlSyncStates.FindAsync(new object[] { url }, cancellationToken).ConfigureAwait(false);
    }

    public async Task SetUrlStateAsync(UrlSyncState state, CancellationToken cancellationToken = default)
    {
        await using var db = await _factory.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);
        var existing = await db.UrlSyncStates.FindAsync(new object[] { state.Url }, cancellationToken).ConfigureAwait(false);

        if (existing is null)
        {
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

    public async Task ClearAllAsync(CancellationToken cancellationToken = default)
    {
        await using var db = await _factory.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);
        db.TableSyncStates.RemoveRange(db.TableSyncStates);
        db.UrlSyncStates.RemoveRange(db.UrlSyncStates);
        await db.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
    }

    private static async Task EnsureUrlSyncStateColumnsAsync(
        SyncStateDbContext db,
        CancellationToken cancellationToken)
    {
        var connection = db.Database.GetDbConnection();
        var shouldCloseConnection = connection.State != ConnectionState.Open;
        if (shouldCloseConnection)
        {
            await connection.OpenAsync(cancellationToken).ConfigureAwait(false);
        }

        try
        {
            var columns = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            await using (var command = connection.CreateCommand())
            {
                command.CommandText = "PRAGMA table_info('UrlSyncStates');";
                await using var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
                while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
                {
                    columns.Add(reader.GetString(1));
                }
            }

            foreach (var column in new[] { "LastModifiedUtc", "LastCheckedUtc" })
            {
                if (columns.Contains(column))
                {
                    continue;
                }

                await using var command = connection.CreateCommand();
                command.CommandText = $"ALTER TABLE \"UrlSyncStates\" ADD COLUMN \"{column}\" TEXT NULL;";
                await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
            }
        }
        finally
        {
            if (shouldCloseConnection)
            {
                await connection.CloseAsync().ConfigureAwait(false);
            }
        }
    }
}
