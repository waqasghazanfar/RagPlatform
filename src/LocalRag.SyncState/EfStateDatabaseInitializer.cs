using Microsoft.EntityFrameworkCore;

namespace LocalRag.SyncState;

public sealed class EfStateDatabaseInitializer(IDbContextFactory<SyncStateDbContext> contextFactory)
    : IStateDatabaseInitializer
{
    public async Task InitializeAsync(CancellationToken cancellationToken = default)
    {
        await using var db = await contextFactory.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);
        await db.Database.MigrateAsync(cancellationToken).ConfigureAwait(false);
    }
}
