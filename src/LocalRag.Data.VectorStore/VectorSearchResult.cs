using LocalRag.Shared;

namespace LocalRag.Data.VectorStore;

/// <summary>
/// A single similarity-search hit: the matched <see cref="ChunkMetadata"/> plus
/// its relevance <see cref="Score"/> (higher is more similar; range depends on
/// the configured distance metric).
/// </summary>
public sealed record VectorSearchResult(ChunkMetadata Chunk, float Score);
