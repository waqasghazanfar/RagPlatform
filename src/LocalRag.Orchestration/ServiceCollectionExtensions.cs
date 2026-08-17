using LocalRag.Shared;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.SemanticKernel;

namespace LocalRag.Orchestration;

/// <summary>
/// DI registration for the orchestration layer. Binds <see cref="LlmProviderOptions"/>
/// and <see cref="SystemInstructionSettings"/> from configuration and registers the
/// kernel, system-instruction provider, and chat orchestrator.
/// </summary>
public static class ServiceCollectionExtensions
{
    public static IServiceCollection AddOrchestration(
        this IServiceCollection services,
        IConfiguration configuration)
    {
        services.Configure<LlmProviderOptions>(
            configuration.GetSection(LlmProviderOptions.SectionName));

        services.Configure<SystemInstructionSettings>(
            configuration.GetSection(SystemInstructionSettings.SectionName));

        services.AddSingleton<ISystemInstructionProvider, ConfigurationSystemInstructionProvider>();
        services.AddSingleton<IKernelFactory, KernelFactory>();

        // Build the Kernel once and share it across the application lifetime.
        services.AddSingleton(sp => sp.GetRequiredService<IKernelFactory>().Build());

        services.AddSingleton<IChatOrchestrator, ChatOrchestrator>();

        return services;
    }
}
