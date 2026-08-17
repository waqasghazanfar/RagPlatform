using LocalRag.Shared;

namespace LocalRag.Plugins.Rag;

/// <summary>
/// The outcome of a knowledge-base search: the formatted context text to inject
/// into the prompt, plus the deduplicated list of <see cref="Citation"/>s backing it.
/// </summary>
public sealed record KnowledgeSearchResult(string Context, IReadOnlyList<Citation> Citations)
{
    public static KnowledgeSearchResult Empty { get; } = new(string.Empty, Array.Empty<Citation>());
}
