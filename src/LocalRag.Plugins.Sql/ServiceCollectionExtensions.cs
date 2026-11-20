using LocalRag.Data.Sql;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace LocalRag.Plugins.Sql;

/// <summary>
/// DI registration for the SQL plugin. Registers the repository (connection
/// string from config), the citation collector, and the plugin itself.
/// </summary>
public static class ServiceCollectionExtensions
{
    public static IServiceCollection AddSqlPlugin(
        this IServiceCollection services,
        IConfiguration configuration)
    {
        services.AddSqlRepository(configuration);
        services.TryAddSingleton<SqlCitationCollector>();
        services.AddSingleton<SqlPlugin>();

        return services;
    }
}
