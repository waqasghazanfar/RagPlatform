using LocalRag.Data.VectorStore;
using LocalRag.Documents.Parsing;
using LocalRag.Shared;

namespace LocalRag.Ingestion.Worker;

/// <summary>
/// Shared helper that chunks text, embeds the chunks, and upserts them into the
/// vector store with their <see cref="ChunkMetadata"/>.
/// </summary>
public sealed class ChunkEmbedder
{
    private readonly TextChunker _chunker;
    private readonly ITextEmbedder _embedder;
    private readonly IVectorStore _vectorStore;
    private readonly int _embeddingBatchSize;

    public ChunkEmbedder(
        TextChunker chunker,
        ITextEmbedder embedder,
        IVectorStore vectorStore,
        int embeddingBatchSize = IngestionOptions.DefaultEmbeddingBatchSize)
    {
        if (embeddingBatchSize is < 1 or > IngestionOptions.MaximumEmbeddingBatchSize)
        {
            throw new ArgumentOutOfRangeException(
                nameof(embeddingBatchSize),
                $"Ingestion:EmbeddingBatchSize must be between 1 and {IngestionOptions.MaximumEmbeddingBatchSize}.");
        }

        _chunker = chunker;
        _embedder = embedder;
        _vectorStore = vectorStore;
        _embeddingBatchSize = embeddingBatchSize;
    }

    public async Task IngestAsync(
        string chunkIdPrefix,
        string sourceKey,
        CitationSourceType sourceType,
        string label,
        string sourceVersion,
        string text,
        CancellationToken cancellationToken = default,
        string? sourceScope = null)
    {
        var chunks = _chunker.Chunk(text);
        if (chunks.Count == 0)
        {
            await _vectorStore.DeleteBySourceAsync(sourceKey, sourceVersion, cancellationToken, sourceScope).ConfigureAwait(false);
            return;
        }

        for (var batchStart = 0; batchStart < chunks.Count; batchStart += _embeddingBatchSize)
        {
            var batch = chunks.Skip(batchStart).Take(_embeddingBatchSize).ToArray();
            var embeddings = await _embedder.EmbedAsync(batch, cancellationToken).ConfigureAwait(false);
            var metadata = batch.Select((chunk, index) => new ChunkMetadata
            {
                ChunkId = $"{chunkIdPrefix}-{batchStart + index}",
                SourceType = sourceType,
                SourceKey = sourceKey,
                SourceScope = sourceScope,
                SourceVersion = sourceVersion,
                Position = batchStart + index,
                Text = chunk,
                Label = label,
            }).ToList();

            await _vectorStore.UpsertAsync(metadata, embeddings, cancellationToken).ConfigureAwait(false);
        }

        await _vectorStore.DeleteBySourceAsync(sourceKey, sourceVersion, cancellationToken, sourceScope).ConfigureAwait(false);
    }

    public Task DeleteBySourceAsync(
        string sourceKey,
        CancellationToken cancellationToken = default,
        string? sourceScope = null) =>
        _vectorStore.DeleteBySourceAsync(sourceKey, cancellationToken: cancellationToken, sourceScope: sourceScope);
}
