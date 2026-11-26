using LocalRag.Shared;

namespace LocalRag.Data.VectorStore;

/// <summary>
/// Abstraction over the vector store. Exposes the minimum surface required by
/// the ingestion pipeline (upsert) and the RAG plugin (search), keeping the
/// rest of the solution independent of the concrete Qdrant client.
/// </summary>
public interface IVectorStore
{
    /// <summary>Returns whether the configured collection can be reached.</summary>
    Task<bool> CheckHealthAsync(CancellationToken cancellationToken = default);

    /// <summary>
    /// Creates the underlying collection if it does not already exist. Safe to
    /// call multiple times (idempotent).
    /// </summary>
    Task EnsureCollectionAsync(CancellationToken cancellationToken = default);

    /// <summary>
    /// Upserts a batch of chunks together with their corresponding embedding
    /// vectors. <paramref name="chunks"/> and <paramref name="vectors"/> must be
    /// the same length; the vector at index <c>i</c> belongs to the chunk at
    /// index <c>i</c>. Re-upserting a chunk with the same <see cref="ChunkMetadata.ChunkId"/>
    /// overwrites the previous point (idempotent ingestion).
    /// </summary>
    Task UpsertAsync(
        IReadOnlyList<ChunkMetadata> chunks,
        IReadOnlyList<float[]> vectors,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// Deletes a source's points, optionally restricting the part and retaining a version or replacement token.
    /// Part deletes require a source scope; a replacement token requires a part and is exclusive with a version.
    /// </summary>
    Task DeleteBySourceAsync(
        string sourceKey,
        string? exceptVersion = null,
        CancellationToken cancellationToken = default,
        string? sourceScope = null,
        string? partKey = null,
        string? exceptReplacementToken = null);

    /// <summary>
    /// Returns the <paramref name="topK"/> most similar chunks to
    /// <paramref name="queryVector"/>, optionally restricted by metadata
    /// <paramref name="filter"/>, ordered by descending similarity.
    /// </summary>
    Task<IReadOnlyList<VectorSearchResult>> SearchAsync(
        float[] queryVector,
        int topK,
        VectorSearchFilter? filter = null,
        CancellationToken cancellationToken = default);

    /// <summary>Deletes the underlying collection (used by "reset vector store").</summary>
    Task DeleteCollectionAsync(CancellationToken cancellationToken = default);
}
