using LocalRag.Data.Sql;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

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
        services.AddSingleton<SqlCitationCollector>();
        services.AddSingleton<SqlPlugin>();

        return services;
    }
}
