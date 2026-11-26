using LocalRag.Shared;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace LocalRag.Data.Sql;

/// <summary>
/// DI registration for the SQL data access layer. Binds <see cref="SqlRepositoryOptions"/>
/// and registers the <see cref="SqlServerRepository"/>. The connection string comes from
/// <see cref="ISqlConnectionStringProvider"/>; hosts with admin settings replace the
/// config-only default with the admin-backed provider.
/// </summary>
public static class ServiceCollectionExtensions
{
    public static IServiceCollection AddSqlRepository(
        this IServiceCollection services,
        IConfiguration configuration)
    {
        services.Configure<SqlRepositoryOptions>(
            configuration.GetSection(SqlRepositoryOptions.SectionName));

        services.TryAddSingleton<ISqlConnectionStringProvider, ConfiguredSqlConnectionStringProvider>();
        services.AddSingleton<ISqlRepository, SqlServerRepository>();
        services.AddSingleton<SqlSchemaCatalog>();
        services.AddSingleton<ISqlDatabaseIdentityProvider>(sp => sp.GetRequiredService<SqlSchemaCatalog>());
        services.AddSingleton<ISqlRecordReader, SqlRecordReader>();
        services.AddSingleton<ISqlCompositeKeyRepository, SqlCompositeKeyRepository>();

        return services;
    }
}
