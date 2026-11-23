using LocalRag.Shared;
using Microsoft.Extensions.AI;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Microsoft.SemanticKernel;
using Microsoft.SemanticKernel.Connectors.OpenAI;

namespace LocalRag.Orchestration;

/// <summary>Builds a kernel using the OpenAI-compatible chat and embedding APIs.</summary>
public sealed class KernelFactory : IKernelFactory
{
    private readonly IOptions<LlmProviderOptions> _options;
    private readonly IHttpClientFactory _httpClientFactory;
    private readonly IEmbeddingGenerator<string, Embedding<float>> _embeddingGenerator;
    private readonly ILogger<KernelFactory> _logger;

    public KernelFactory(
        IOptions<LlmProviderOptions> options,
        IHttpClientFactory httpClientFactory,
        IEmbeddingGenerator<string, Embedding<float>> embeddingGenerator,
        ILogger<KernelFactory> logger)
    {
        _options = options;
        _httpClientFactory = httpClientFactory;
        _embeddingGenerator = embeddingGenerator;
        _logger = logger;
    }

    public Kernel Build()
    {
        var options = _options.Value;
        if (string.IsNullOrWhiteSpace(options.ChatEndpoint))
        {
            throw new InvalidOperationException($"'{LlmProviderOptions.SectionName}:Chat:Endpoint' is required.");
        }

        if (string.IsNullOrWhiteSpace(options.ChatModelId))
        {
            throw new InvalidOperationException($"'{LlmProviderOptions.SectionName}:Chat:ModelId' is required.");
        }

        if (options.ProviderKind == LlmProviderKind.Anthropic)
        {
            throw new NotSupportedException("The Anthropic provider is reserved for the optional Phase 9 provider work.");
        }

        var endpoint = LlmProviderOptions.NormalizeEndpoint(options.ProviderKind, options.ChatEndpoint);
        if (options.ProviderKind == LlmProviderKind.Ollama)
        {
            _logger.LogWarning(
                "Llm:ProviderKind 'Ollama' is deprecated. Use 'OpenAiCompatible' and configure the /v1 endpoint.");
        }

        var client = _httpClientFactory.CreateClient("Llm");
        client.Timeout = options.ChatRequestTimeout;
        var apiKey = string.IsNullOrWhiteSpace(options.ChatApiKey) ? "ollama" : options.ChatApiKey;
        var builder = Kernel.CreateBuilder();

        // The custom endpoint overload is required for OpenAI-compatible servers such as Ollama.
#pragma warning disable SKEXP0010
        builder.AddOpenAIChatCompletion(
            options.ChatModelId,
            new Uri(endpoint),
            apiKey,
            httpClient: client);
#pragma warning restore SKEXP0010
        builder.Services.AddSingleton(_embeddingGenerator);
        builder.Services.AddLogging();
        builder.Services.AddSingleton<IAutoFunctionInvocationFilter, SqlAutoFunctionInvocationFilter>();

        _logger.LogInformation(
            "Built Semantic Kernel with chat model '{ChatModel}' at {ChatEndpoint} and embedding model '{EmbeddingModel}' at {EmbeddingEndpoint}.",
            options.ChatModelId,
            endpoint,
            options.EmbeddingModel,
            LlmProviderOptions.NormalizeEndpoint(options.ProviderKind, options.EmbeddingEndpoint));

        return builder.Build();
    }
}
