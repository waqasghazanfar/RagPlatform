using LocalRag.Shared;

namespace LocalRag.Data.VectorStore;

/// <summary>
/// Optional restrictions applied to a vector search. All populated properties
/// are combined with AND semantics. Used by the RAG plugin to drop unrelated
/// passages and by ingestion tests to scope searches to a source type or key.
/// </summary>
public sealed record VectorSearchFilter
{
    /// <summary>Restrict results to a single source kind (row, document, or URL).</summary>
    public CitationSourceType? SourceType { get; init; }

    /// <summary>Restrict results to a specific source key (row id, doc id, or URL).</summary>
    public string? SourceKey { get; init; }

    /// <summary>
    /// Drop results less similar than this score (Qdrant <c>score_threshold</c>): a minimum
    /// similarity for cosine and dot-product collections, a maximum distance for Euclid and Manhattan.
    /// </summary>
    public float? ScoreThreshold { get; init; }
}
