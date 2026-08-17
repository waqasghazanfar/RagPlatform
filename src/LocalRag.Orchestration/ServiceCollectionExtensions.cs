using LocalRag.Plugins.Rag;
using LocalRag.Plugins.Sql;
using LocalRag.Shared;
using LocalRag.SyncState;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.SemanticKernel;

namespace LocalRag.Orchestration;

/// <summary>
/// DI registration for the orchestration layer. Binds <see cref="LlmProviderOptions"/>
/// and <see cref="SystemInstructionSettings"/> from configuration, registers the
/// Ollama embedding service (for the RAG plugin), the kernel, the system-instruction
/// provider, and the chat orchestrator.
/// </summary>
public static class ServiceCollectionExtensions
{
    public static IServiceCollection AddOrchestration(
        this IServiceCollection services,
        IConfiguration configuration)
    {
        var llmSection = configuration.GetSection(LlmProviderOptions.SectionName);

        services.Configure<LlmProviderOptions>(llmSection);
        services.Configure<SystemInstructionSettings>(
            configuration.GetSection(SystemInstructionSettings.SectionName));

        var endpoint = llmSection["Endpoint"];
        var embeddingModelId = llmSection["EmbeddingModelId"] ?? "nomic-embed-text";

        if (string.IsNullOrWhiteSpace(endpoint))
        {
            throw new InvalidOperationException($"'{LlmProviderOptions.SectionName}:Endpoint' is required.");
        }

        // Register the embedding service in the application DI container so the RAG
        // plugin can inject it. (KernelFactory also registers its own instance inside
        // the kernel; both target the same Ollama endpoint.)
        services.AddOllamaEmbeddingGenerator(embeddingModelId, new Uri(endpoint));

        // Optional admin-settings store: defaults to a no-op when the caller has
        // not registered the real (SQLite) store via AddSyncState.
        services.TryAddSingleton<IAdminSettingsStore, NullAdminSettingsStore>();

        services.AddSingleton<ISystemInstructionProvider, SyncStateSystemInstructionProvider>();
        services.AddSingleton<IKernelFactory, KernelFactory>();
        services.AddRagPlugin();
        services.AddSqlPlugin(configuration);

        // Build the Kernel once, register the RAG and SQL plugins into its plugin
        // collection, and share it across the application lifetime.
        services.AddSingleton(sp =>
        {
            var kernel = sp.GetRequiredService<IKernelFactory>().Build();
            kernel.Plugins.AddFromObject(sp.GetRequiredService<RagPlugin>(), "Rag");
            kernel.Plugins.AddFromObject(sp.GetRequiredService<SqlPlugin>(), SqlPlugin.PluginName);
            return kernel;
        });

        services.AddSingleton<IChatOrchestrator, ChatOrchestrator>();

        return services;
    }
}
