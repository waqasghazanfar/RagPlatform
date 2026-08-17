using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace LocalRag.Data.Sql;

/// <summary>
/// DI registration for the SQL data access layer. Binds <see cref="SqlRepositoryOptions"/>
/// (connection string) and registers the <see cref="SqlServerRepository"/>.
/// </summary>
public static class ServiceCollectionExtensions
{
    public static IServiceCollection AddSqlRepository(
        this IServiceCollection services,
        IConfiguration configuration)
    {
        services.Configure<SqlRepositoryOptions>(
            configuration.GetSection(SqlRepositoryOptions.SectionName));

        services.AddSingleton<ISqlRepository, SqlServerRepository>();

        return services;
    }
}
