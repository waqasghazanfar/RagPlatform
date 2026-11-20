using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;

namespace LocalRag.SyncState.Tests;

/// <summary>
/// Opens a shared in-memory SQLite database, creates the schema, and exposes a
/// <see cref="IDbContextFactory{TContext}"/> over it for the stores under test.
/// </summary>
internal sealed class TestDb : IDisposable
{
    private readonly SqliteConnection _connection;

    public TestDb(bool createLegacyUrlStateTable = false)
    {
        _connection = new SqliteConnection("Data Source=:memory:");
        _connection.Open();

        var options = new DbContextOptionsBuilder<SyncStateDbContext>()
            .UseSqlite(_connection)
            .Options;

        if (createLegacyUrlStateTable)
        {
            using var command = _connection.CreateCommand();
            command.CommandText = "CREATE TABLE \"UrlSyncStates\" (\"Url\" TEXT NOT NULL PRIMARY KEY, \"ETag\" TEXT NULL, \"ContentHash\" TEXT NULL, \"LastSyncedUtc\" TEXT NOT NULL);";
            command.ExecuteNonQuery();
        }
        else
        {
            using var db = new SyncStateDbContext(options);
            db.Database.EnsureCreated();
        }

        Factory = new SimpleFactory(options);
    }

    public IDbContextFactory<SyncStateDbContext> Factory { get; }

    public void Dispose() => _connection.Dispose();

    private sealed class SimpleFactory : IDbContextFactory<SyncStateDbContext>
    {
        private readonly DbContextOptions<SyncStateDbContext> _options;

        public SimpleFactory(DbContextOptions<SyncStateDbContext> options) => _options = options;

        public SyncStateDbContext CreateDbContext() => new(_options);
    }
}
