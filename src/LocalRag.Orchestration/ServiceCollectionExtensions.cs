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
            .Validate(options => Uri.TryCreate(options.ChatEndpoint, UriKind.Absolute, out var chatEndpoint) &&
                (chatEndpoint.Scheme == Uri.UriSchemeHttp || chatEndpoint.Scheme == Uri.UriSchemeHttps),
                "Llm:Chat:Endpoint must be an absolute HTTP or HTTPS URI.")
            .Validate(options => !string.IsNullOrWhiteSpace(options.ChatModelId), "Llm:Chat:ModelId is required.")
            .Validate(options => Uri.TryCreate(options.EmbeddingEndpoint, UriKind.Absolute, out var embeddingEndpoint) &&
                (embeddingEndpoint.Scheme == Uri.UriSchemeHttp || embeddingEndpoint.Scheme == Uri.UriSchemeHttps),
                "Llm:Embedding:Endpoint must be an absolute HTTP or HTTPS URI.")
            .Validate(options => !string.IsNullOrWhiteSpace(options.EmbeddingModel), "Llm:Embedding:ModelId is required.")
            .Validate(options => options.ChatRequestTimeout > TimeSpan.Zero, "Llm:Chat:RequestTimeout must be positive.")
            .Validate(options => options.EmbeddingRequestTimeout > TimeSpan.Zero, "Llm:Embedding:RequestTimeout must be positive.")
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
        var legacyTimeout = configuration.GetValue<TimeSpan>("Llm:RequestTimeout", TimeSpan.FromMinutes(5));
        var chatTimeout = configuration.GetValue<TimeSpan>("Llm:Chat:RequestTimeout", legacyTimeout);
        var embeddingTimeout = configuration.GetValue<TimeSpan>("Llm:Embedding:RequestTimeout", legacyTimeout);
        services.AddHttpClient("Llm")
            .AddStandardResilienceHandler(options =>
            {
                options.TotalRequestTimeout.Timeout = chatTimeout;
                options.AttemptTimeout.Timeout = chatTimeout;
                options.CircuitBreaker.SamplingDuration = chatTimeout + chatTimeout;
                options.Retry.DisableForUnsafeHttpMethods();
            });
        services.AddHttpClient("Embedding")
            .AddStandardResilienceHandler(options =>
            {
                options.TotalRequestTimeout.Timeout = embeddingTimeout;
                options.AttemptTimeout.Timeout = embeddingTimeout;
                options.CircuitBreaker.SamplingDuration = embeddingTimeout + embeddingTimeout;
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
            var endpoint = LlmProviderOptions.NormalizeEndpoint(options.ProviderKind, options.EmbeddingEndpoint);
            var client = sp.GetRequiredService<IHttpClientFactory>().CreateClient("Embedding");
            client.Timeout = options.EmbeddingRequestTimeout;
            var apiKey = string.IsNullOrWhiteSpace(options.EmbeddingApiKey) ? "ollama" : options.EmbeddingApiKey;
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
                options.EmbeddingModel,
                openAiClient,
                dimensions: null);
#pragma warning restore SKEXP0010
            return embeddingBuilder.Build()
                .GetRequiredService<IEmbeddingGenerator<string, Embedding<float>>>();
        });
        services.AddSingleton<IQueryEmbeddingProvider, CachedQueryEmbeddingProvider>();
        services.AddRagPlugin(configuration);
        // SQL tools are offered per turn only while a connection string is available (configured,
        // or saved on the Admin page when nothing is configured), so saving one needs no restart.
        services.AddSqlPlugin(configuration);
        services.Replace(ServiceDescriptor.Singleton<ISqlConnectionStringProvider>(sp => new DbSqlConnectionStringProvider(
            sp.GetRequiredService<IAdminSettingsStore>(),
            new ConfiguredSqlConnectionStringProvider(sp.GetRequiredService<IOptions<SqlRepositoryOptions>>()).ConnectionString)));

        services.AddSingleton(sp =>
        {
            var kernel = sp.GetRequiredService<IKernelFactory>().Build();
            kernel.Plugins.AddFromObject(sp.GetRequiredService<RagPlugin>(), "Rag");
            kernel.Plugins.AddFromObject(sp.GetRequiredService<SqlPlugin>(), SqlPlugin.PluginName);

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
        var legacyIngestionModel = _configuration["Ingestion:EmbeddingModel"];
        if (!string.IsNullOrWhiteSpace(legacyIngestionModel) &&
            !string.Equals(options.EmbeddingModel, legacyIngestionModel, StringComparison.Ordinal))
        {
            _logger.LogWarning(
                "Llm:Embedding:ModelId '{RetrievalEmbeddingModel}' differs from legacy Ingestion:EmbeddingModel '{IngestionEmbeddingModel}'. Retrieval quality may be degraded.",
                options.EmbeddingModel,
                legacyIngestionModel);
        }
    }
}
