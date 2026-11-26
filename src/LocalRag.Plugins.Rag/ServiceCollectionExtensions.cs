using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace LocalRag.Plugins.Rag;

/// <summary>
/// DI registration for the RAG plugin. Registers <see cref="RagPluginOptions"/>
/// (with defaults) and the <see cref="RagPlugin"/> itself.
/// </summary>
public static class ServiceCollectionExtensions
{
    public static IServiceCollection AddRagPlugin(this IServiceCollection services, IConfiguration configuration)
    {
        services.AddOptions<RagPluginOptions>()
            .Bind(configuration.GetSection(RagPluginOptions.SectionName))
            .Validate(options => options.TopK is > 0 and <= 20, "Rag:TopK must be between 1 and 20.")
            .Validate(
                options => options.ScoreThreshold is null || float.IsFinite(options.ScoreThreshold.Value),
                "Rag:ScoreThreshold must be a finite number, or empty to disable it.")
            .ValidateOnStart();
        services.AddSingleton<RagPlugin>();

        return services;
    }
}
