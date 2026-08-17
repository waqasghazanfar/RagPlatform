namespace LocalRag.Shared;

/// <summary>
/// Identifies which backend Semantic Kernel should use for chat completion.
/// Ollama is the default, on-premises, cost-free option (see solution-design.md);
/// other kinds are reserved for the optional Phase 9 pluggable-provider work.
/// </summary>
public enum LlmProviderKind
{
    Ollama,
    OpenAiCompatible,
    Anthropic
}

/// <summary>
/// Configuration for the chat/embedding model provider. Ollama-only usage is
/// expected through Phase 8; <see cref="ProviderKind"/> exists so Phase 9 can
/// add hosted providers without changing this contract.
/// </summary>
public sealed class LlmProviderOptions
{
    public LlmProviderKind ProviderKind { get; init; } = LlmProviderKind.Ollama;

    public required string Endpoint { get; init; }

    public required string ModelId { get; init; }

    /// <summary>Required only for hosted providers (Phase 9); left null for Ollama.</summary>
    public string? ApiKey { get; init; }
}
