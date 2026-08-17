using Microsoft.AspNetCore.DataProtection;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace LocalRag.SyncState;

/// <summary>
/// DI registration for the sync-state store (SQLite) and admin-configuration
/// stores. Registers a <see cref="IDbContextFactory{TContext}"/>, Data Protection
/// (for encrypting secrets at rest), and the sync-state/admin-settings/pending-
/// command stores.
/// </summary>
public static class ServiceCollectionExtensions
{
    public static IServiceCollection AddSyncState(
        this IServiceCollection services,
        string connectionString,
        string? dataProtectionKeysPath = null)
    {
        services.AddDbContextFactory<SyncStateDbContext>(
            options => options.UseSqlite(connectionString));

        var dataProtection = services.AddDataProtection();
        if (!string.IsNullOrWhiteSpace(dataProtectionKeysPath))
        {
            dataProtection.PersistKeysToFileSystem(new DirectoryInfo(dataProtectionKeysPath));
        }

        services.AddSingleton<ISyncStateStore, SqliteSyncStateStore>();
        services.AddSingleton<ISecretProtector, DataProtectionSecretProtector>();
        services.AddSingleton<IAdminSettingsStore, SqliteAdminSettingsStore>();
        services.AddSingleton<IPendingCommandStore, SqlitePendingCommandStore>();

        return services;
    }
}
