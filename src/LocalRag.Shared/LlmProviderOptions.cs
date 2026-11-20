namespace LocalRag.Shared;

/// <summary>Identifies the OpenAI-compatible backend used by Semantic Kernel.</summary>
public enum LlmProviderKind
{
    /// <summary>Deprecated configuration alias; uses the OpenAI-compatible /v1 API.</summary>
    Ollama,
    OpenAiCompatible,
    Anthropic
}

/// <summary>Configuration for the chat and embedding model provider.</summary>
public sealed class LlmProviderOptions
{
    public const string SectionName = "Llm";

    public LlmProviderKind ProviderKind { get; init; } = LlmProviderKind.OpenAiCompatible;

    public required string Endpoint { get; init; }

    /// <summary>Chat completion model id (e.g. "qwen3:8b").</summary>
    public required string ModelId { get; init; }

    /// <summary>Embedding model id (e.g. "nomic-embed-text").</summary>
    public string EmbeddingModelId { get; init; } = "nomic-embed-text";

    /// <summary>Optional API key; OpenAI-compatible local servers use a placeholder when omitted.</summary>
    public string? ApiKey { get; init; }

    /// <summary>Maximum time allowed for an LLM HTTP request.</summary>
    public TimeSpan RequestTimeout { get; init; } = TimeSpan.FromMinutes(5);

    /// <summary>Optional reasoning effort: none, low, medium, or high.</summary>
    public string? ReasoningEffort { get; init; }

    /// <summary>Optional sampling temperature.</summary>
    public double? Temperature { get; init; } = 0.2;

    /// <summary>Optional maximum number of generated tokens.</summary>
    public int? MaxOutputTokens { get; init; } = 1024;

    /// <summary>Enables automatic calls to the bounded SQL plugin.</summary>
    public bool EnableFunctionCalling { get; init; }

    public static string NormalizeEndpoint(LlmProviderKind providerKind, string endpoint)
    {
        var uri = new Uri(endpoint, UriKind.Absolute);
        if (providerKind != LlmProviderKind.Ollama ||
            uri.AbsolutePath.TrimEnd('/').EndsWith("/v1", StringComparison.OrdinalIgnoreCase))
        {
            return endpoint.TrimEnd('/');
        }

        var builder = new UriBuilder(uri)
        {
            Path = $"{uri.AbsolutePath.TrimEnd('/')}/v1",
        };
        return builder.Uri.ToString().TrimEnd('/');
    }
}
