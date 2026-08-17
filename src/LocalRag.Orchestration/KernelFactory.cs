using LocalRag.Shared;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Microsoft.SemanticKernel;

namespace LocalRag.Orchestration;

/// <summary>
/// Builds a <see cref="Kernel"/> with Ollama chat completion and text embedding
/// generation registered, reading connection details from <see cref="LlmProviderOptions"/>.
/// Only the Ollama provider is supported through Phase 8; other providers are
/// deferred to Phase 9 (pluggable LLM provider).
/// </summary>
public sealed class KernelFactory : IKernelFactory
{
    private readonly IOptions<LlmProviderOptions> _options;
    private readonly ILogger<KernelFactory> _logger;

    public KernelFactory(IOptions<LlmProviderOptions> options, ILogger<KernelFactory> logger)
    {
        _options = options;
        _logger = logger;
    }

    public Kernel Build()
    {
        var options = _options.Value;

        if (options.ProviderKind != LlmProviderKind.Ollama)
        {
            throw new NotSupportedException(
                $"LLM provider '{options.ProviderKind}' is not supported yet. Only Ollama is supported through Phase 8 (see solution-design.md, Phase 9).");
        }

        if (string.IsNullOrWhiteSpace(options.Endpoint))
        {
            throw new InvalidOperationException($"'{LlmProviderOptions.SectionName}:Endpoint' is required.");
        }

        if (string.IsNullOrWhiteSpace(options.ModelId))
        {
            throw new InvalidOperationException($"'{LlmProviderOptions.SectionName}:ModelId' is required.");
        }

        var endpoint = new Uri(options.Endpoint);

        var builder = Kernel.CreateBuilder();
        builder.AddOllamaChatCompletion(options.ModelId, endpoint);
        builder.AddOllamaEmbeddingGenerator(options.EmbeddingModelId, endpoint);

        _logger.LogInformation(
            "Built Semantic Kernel with chat model '{ChatModel}' and embedding model '{EmbeddingModel}' at {Endpoint}.",
            options.ModelId, options.EmbeddingModelId, options.Endpoint);

        return builder.Build();
    }
}
