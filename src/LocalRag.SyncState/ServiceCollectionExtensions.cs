using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace LocalRag.SyncState;

/// <summary>
/// DI registration for the sync-state store (SQLite). Registers a
/// <see cref="IDbContextFactory{TContext}"/> (so the singleton store can safely
/// create short-lived contexts per operation) and the store itself.
/// </summary>
public static class ServiceCollectionExtensions
{
    public static IServiceCollection AddSyncState(this IServiceCollection services, string connectionString)
    {
        services.AddDbContextFactory<SyncStateDbContext>(
            options => options.UseSqlite(connectionString));

        services.AddSingleton<ISyncStateStore, SqliteSyncStateStore>();

        return services;
    }
}
