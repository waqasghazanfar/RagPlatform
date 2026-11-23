using System.ClientModel;
using System.ClientModel.Primitives;
using LocalRag.Data.Sql;
using LocalRag.Plugins.Rag;
using LocalRag.Plugins.Sql;
using LocalRag.Shared;
using LocalRag.SyncState;
using Microsoft.Extensions.AI;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Http.Resilience;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Microsoft.SemanticKernel;
using Microsoft.SemanticKernel.Connectors.OpenAI;
using OpenAI;

namespace LocalRag.Orchestration;

/// <summary>DI registration for orchestration, the kernel, and its shared services.</summary>
public static class ServiceCollectionExtensions
{
    public static IServiceCollection AddOrchestration(
        this IServiceCollection services,
        IConfiguration configuration)
    {
        services.AddOptions<ChatAdmissionOptions>()
            .Bind(configuration.GetSection(ChatAdmissionOptions.SectionName))
            .Validate(options => options.TurnsPerMinute is > 0 and <= 1000,
                "ChatAdmission:TurnsPerMinute must be between 1 and 1000.")
            .Validate(options => options.MaxConcurrentTurns is > 0 and <= 1024,
                "ChatAdmission:MaxConcurrentTurns must be between 1 and 1024.")
            .Validate(options => options.QueueLimit is >= 0 and <= 10000,
                "ChatAdmission:QueueLimit must be between 0 and 10000.")
            .ValidateOnStart();
        var llmSection = configuration.GetSection(LlmProviderOptions.SectionName);

        services.AddOptions<LlmProviderOptions>()
            .Bind(llmSection)
            .Validate(options => Enum.IsDefined(options.ProviderKind), "Llm:ProviderKind is not supported.")
            .Validate(options => Uri.TryCreate(options.Endpoint, UriKind.Absolute, out var endpoint) &&
                (endpoint.Scheme == Uri.UriSchemeHttp || endpoint.Scheme == Uri.UriSchemeHttps),
                "Llm:Endpoint must be an absolute HTTP or HTTPS URI.")
            .Validate(options => !string.IsNullOrWhiteSpace(options.ModelId), "Llm:ModelId is required.")
            .Validate(options => options.RequestTimeout > TimeSpan.Zero, "Llm:RequestTimeout must be positive.")
            .Validate(options => string.IsNullOrEmpty(options.ReasoningEffort) ||
                new[] { "none", "low", "medium", "high" }.Contains(options.ReasoningEffort, StringComparer.OrdinalIgnoreCase),
                "Llm:ReasoningEffort must be none, low, medium, high, or empty.")
            .Validate(options => options.Temperature is null or >= 0 and <= 2, "Llm:Temperature must be between 0 and 2.")
            .Validate(options => options.MaxOutputTokens is null or > 0, "Llm:MaxOutputTokens must be positive.")
            .ValidateOnStart();
        services.AddSingleton<IPostConfigureOptions<LlmProviderOptions>>(sp =>
            new EmbeddingModelConsistencyPostConfigure(
                configuration,
                sp.GetRequiredService<ILogger<EmbeddingModelConsistencyPostConfigure>>()));
        services.Configure<SystemInstructionSettings>(
            configuration.GetSection(SystemInstructionSettings.SectionName));
        var requestTimeout = configuration.GetValue<TimeSpan>(
            $"{LlmProviderOptions.SectionName}:{nameof(LlmProviderOptions.RequestTimeout)}",
            TimeSpan.FromMinutes(5));
        services.AddHttpClient("Llm")
            .AddStandardResilienceHandler(options =>
            {
                options.TotalRequestTimeout.Timeout = requestTimeout;
                options.AttemptTimeout.Timeout = requestTimeout;
                options.CircuitBreaker.SamplingDuration = requestTimeout + requestTimeout;
                options.Retry.DisableForUnsafeHttpMethods();
            });
        services.AddHttpClient("Embedding")
            .AddStandardResilienceHandler(options =>
            {
                options.TotalRequestTimeout.Timeout = requestTimeout;
                options.AttemptTimeout.Timeout = requestTimeout;
                options.CircuitBreaker.SamplingDuration = requestTimeout + requestTimeout;
                options.Retry.DisableForUnsafeHttpMethods();
            });

        // Optional admin-settings store: defaults to a no-op when AddSyncState was not called.
        services.TryAddSingleton<IAdminSettingsStore, NullAdminSettingsStore>();

        services.AddSingleton<ISystemInstructionProvider, SyncStateSystemInstructionProvider>();
        services.AddSingleton<SqlCitationCollector>();
        services.AddSingleton<IKernelFactory, KernelFactory>();
        services.AddSingleton<IEmbeddingGenerator<string, Embedding<float>>>(sp =>
        {
            var options = sp.GetRequiredService<IOptions<LlmProviderOptions>>().Value;
            var endpoint = LlmProviderOptions.NormalizeEndpoint(options.ProviderKind, options.Endpoint);
            var client = sp.GetRequiredService<IHttpClientFactory>().CreateClient("Embedding");
            client.Timeout = options.RequestTimeout;
            var apiKey = string.IsNullOrWhiteSpace(options.ApiKey) ? "ollama" : options.ApiKey;
            var openAiClient = new OpenAIClient(
                new ApiKeyCredential(apiKey),
                new OpenAIClientOptions
                {
                    Endpoint = new Uri(endpoint),
                    Transport = new HttpClientPipelineTransport(client),
                });
            var embeddingBuilder = Kernel.CreateBuilder();
            // SK marks this OpenAIClient overload experimental; it is required for the custom Ollama /v1 endpoint.
#pragma warning disable SKEXP0010
            embeddingBuilder.AddOpenAIEmbeddingGenerator(
                options.EmbeddingModelId,
                openAiClient,
                dimensions: null);
#pragma warning restore SKEXP0010
            return embeddingBuilder.Build()
                .GetRequiredService<IEmbeddingGenerator<string, Embedding<float>>>();
        });
        services.AddSingleton<IQueryEmbeddingProvider, CachedQueryEmbeddingProvider>();
        services.AddRagPlugin(configuration);
        if (!string.IsNullOrWhiteSpace(configuration[$"{SqlRepositoryOptions.SectionName}:{nameof(SqlRepositoryOptions.ConnectionString)}"]))
        {
            services.AddSqlPlugin(configuration);
        }

        services.AddSingleton(sp =>
        {
            var kernel = sp.GetRequiredService<IKernelFactory>().Build();
            kernel.Plugins.AddFromObject(sp.GetRequiredService<RagPlugin>(), "Rag");
            if (sp.GetService<SqlPlugin>() is { } sqlPlugin)
            {
                kernel.Plugins.AddFromObject(sqlPlugin, SqlPlugin.PluginName);
            }

            return kernel;
        });
        services.AddSingleton<IChatAdmission, ChatAdmission>();
        services.AddSingleton<IChatOrchestrator, ChatOrchestrator>();

        return services;
    }
}

internal sealed class EmbeddingModelConsistencyPostConfigure : IPostConfigureOptions<LlmProviderOptions>
{
    private readonly IConfiguration _configuration;
    private readonly ILogger<EmbeddingModelConsistencyPostConfigure> _logger;

    public EmbeddingModelConsistencyPostConfigure(
        IConfiguration configuration,
        ILogger<EmbeddingModelConsistencyPostConfigure> logger)
    {
        _configuration = configuration;
        _logger = logger;
    }

    public void PostConfigure(string? name, LlmProviderOptions options)
    {
        var ingestionModel = _configuration["Ingestion:EmbeddingModel"];
        if (!string.IsNullOrWhiteSpace(ingestionModel) &&
            !string.Equals(options.EmbeddingModelId, ingestionModel, StringComparison.Ordinal))
        {
            _logger.LogWarning(
                "Llm:EmbeddingModelId '{ChatEmbeddingModel}' differs from Ingestion:EmbeddingModel '{IngestionEmbeddingModel}'. Retrieval quality may be degraded.",
                options.EmbeddingModelId, ingestionModel);
        }
    }
}
