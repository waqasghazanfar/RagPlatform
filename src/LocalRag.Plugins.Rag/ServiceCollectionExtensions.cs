using Microsoft.Extensions.DependencyInjection;

namespace LocalRag.Plugins.Rag;

/// <summary>
/// DI registration for the RAG plugin. Registers <see cref="RagPluginOptions"/>
/// (with defaults) and the <see cref="RagPlugin"/> itself.
/// </summary>
public static class ServiceCollectionExtensions
{
    public static IServiceCollection AddRagPlugin(this IServiceCollection services)
    {
        services.AddOptions<RagPluginOptions>();
        services.AddSingleton<RagPlugin>();

        return services;
    }
}
