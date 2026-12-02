using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.DataProtection.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using LocalRag.Shared;

namespace LocalRag.SyncState;

/// <summary>
/// DI registration for the PostgreSQL shared-state database and admin-configuration
/// stores. Registers the EF context factory, database-backed Data Protection keys,
/// and the sync-state/admin-settings/pending-command stores.
/// </summary>
public static class ServiceCollectionExtensions
{
    public static IServiceCollection AddSyncState(
        this IServiceCollection services,
        string connectionString,
        string? passwordFile = null)
    {
        if (string.IsNullOrWhiteSpace(connectionString))
        {
            throw new InvalidOperationException("State:ConnectionString must be configured for PostgreSQL shared state.");
        }

        if (!string.IsNullOrWhiteSpace(passwordFile))
        {
            if (!File.Exists(passwordFile))
            {
                throw new FileNotFoundException("The configured PostgreSQL password file does not exist.", passwordFile);
            }

            var connectionStringBuilder = new Npgsql.NpgsqlConnectionStringBuilder(connectionString)
            {
                Password = File.ReadAllText(passwordFile).TrimEnd('\r', '\n'),
            };
            connectionString = connectionStringBuilder.ConnectionString;
        }

        services.AddDbContextFactory<SyncStateDbContext>(
            options => options.UseNpgsql(connectionString));

        services.AddDataProtection()
            .PersistKeysToDbContext<SyncStateDbContext>();
        services.AddHybridCache();

        services.AddSingleton<ISyncStateStore, EfSyncStateStore>();
        services.AddSingleton<IIndexGenerationStore, EfIndexGenerationStore>();
        services.AddSingleton<IndexGenerationContext>();
        services.AddSingleton<IIngestionQueue, EfIngestionQueue>();
        services.AddSingleton<IIngestionDetectorLock, EfIngestionDetectorLock>();
        services.AddSingleton<IIngestionProcessorLock, EfIngestionProcessorLock>();
        services.AddSingleton<IUploadedDocumentStore, EfUploadedDocumentStore>();
        services.AddSingleton<IIngestionLifecycleLock, EfIngestionLifecycleLock>();
        services.AddSingleton<IDocumentIngestionStatusStore, EfDocumentIngestionStatusStore>();
        services.AddSingleton<ISqlRecordScanStore, EfSqlRecordScanStore>();
        services.AddSingleton<ISqlKeylessRecordStore, EfSqlKeylessRecordStore>();
        services.AddSingleton<ISqlRecordFileStateStore, EfSqlRecordFileStateStore>();
        services.AddSingleton<IStateDatabaseInitializer, EfStateDatabaseInitializer>();
        services.AddSingleton<ISqliteStateImporter, SqliteStateImporter>();
        services.AddSingleton<IConversationStore, EfConversationStore>();
        services.AddSingleton<IIngestionWorkerStatusStore, EfIngestionWorkerStatusStore>();
        services.AddSingleton<ISecretProtector, DataProtectionSecretProtector>();
        services.AddSingleton<EfAdminSettingsStore>();
        services.AddSingleton<IAdminSettingsStore>(serviceProvider => new CachedAdminSettingsStore(
            serviceProvider.GetRequiredService<EfAdminSettingsStore>(),
            serviceProvider.GetRequiredService<Microsoft.Extensions.Caching.Hybrid.HybridCache>(),
            serviceProvider.GetRequiredService<ISecretProtector>()));
        services.AddSingleton<IPendingCommandStore, EfPendingCommandStore>();

        return services;
    }
}
