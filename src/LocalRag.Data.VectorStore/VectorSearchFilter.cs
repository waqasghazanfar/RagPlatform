using LocalRag.Shared;

namespace LocalRag.Data.VectorStore;

/// <summary>
/// Optional metadata filters applied to a vector search. All populated
/// properties are combined with AND semantics. Used by the RAG plugin (Phase 3)
/// and ingestion re-check (Phase 6) to scope searches to a source type or key.
/// </summary>
public sealed record VectorSearchFilter
{
    /// <summary>Restrict results to a single source kind (row, document, or URL).</summary>
    public CitationSourceType? SourceType { get; init; }

    /// <summary>Restrict results to a specific source key (row id, doc id, or URL).</summary>
    public string? SourceKey { get; init; }
}
