namespace LocalRag.Shared;

/// <summary>Identifies the OpenAI-compatible API dialect used by model clients.</summary>
public enum LlmProviderKind
{
    /// <summary>Deprecated configuration alias; uses the OpenAI-compatible /v1 API.</summary>
    Ollama,
    OpenAiCompatible,
    Anthropic
}

/// <summary>Configuration for independently hosted chat and embedding models.
/// Flat provider properties remain as backward-compatible fallbacks.</summary>
public sealed class LlmProviderOptions
{
    public const string SectionName = "Llm";

    public LlmProviderKind ProviderKind { get; init; } = LlmProviderKind.OpenAiCompatible;
    public ChatModelOptions Chat { get; init; } = new();
    public EmbeddingModelOptions Embedding { get; init; } = new();

    // Legacy flat keys remain supported as fallbacks for existing deployments.
    public string Endpoint { get; init; } = "";
    public string ModelId { get; init; } = "";
    public string EmbeddingModelId { get; init; } = "nomic-embed-text";
    public string? ApiKey { get; init; }
    public TimeSpan RequestTimeout { get; init; } = TimeSpan.FromMinutes(5);

    public string ChatEndpoint => string.IsNullOrWhiteSpace(Chat.Endpoint) ? Endpoint : Chat.Endpoint;
    public string ChatModelId => string.IsNullOrWhiteSpace(Chat.ModelId) ? ModelId : Chat.ModelId;
    public string? ChatApiKey => Chat.ApiKey ?? ApiKey;
    public TimeSpan ChatRequestTimeout => Chat.RequestTimeout ?? RequestTimeout;
    public string EmbeddingEndpoint => string.IsNullOrWhiteSpace(Embedding.Endpoint) ? Endpoint : Embedding.Endpoint;
    public string EmbeddingModel => string.IsNullOrWhiteSpace(Embedding.ModelId) ? EmbeddingModelId : Embedding.ModelId;
    public string? EmbeddingApiKey => Embedding.ApiKey ?? ApiKey;
    public TimeSpan EmbeddingRequestTimeout => Embedding.RequestTimeout ?? RequestTimeout;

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

public sealed class ChatModelOptions
{
    public string Endpoint { get; set; } = "";
    public string ModelId { get; set; } = "";
    public string? ApiKey { get; set; }
    public TimeSpan? RequestTimeout { get; set; }
}

public sealed class EmbeddingModelOptions
{
    public string Endpoint { get; set; } = "";
    public string ModelId { get; set; } = "";
    public string? ApiKey { get; set; }
    public TimeSpan? RequestTimeout { get; set; }
}
