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

    public ChunkEmbedder(TextChunker chunker, ITextEmbedder embedder, IVectorStore vectorStore)
    {
        _chunker = chunker;
        _embedder = embedder;
        _vectorStore = vectorStore;
    }

    public async Task IngestAsync(
        string chunkIdPrefix,
        string sourceKey,
        CitationSourceType sourceType,
        string label,
        string text,
        CancellationToken cancellationToken = default)
    {
        var chunks = _chunker.Chunk(text);
        if (chunks.Count == 0)
        {
            return;
        }

        var embeddings = await _embedder.EmbedAsync(chunks, cancellationToken).ConfigureAwait(false);

        var metadata = chunks.Select((chunk, index) => new ChunkMetadata
        {
            ChunkId = $"{chunkIdPrefix}-{index}",
            SourceType = sourceType,
            SourceKey = sourceKey,
            Position = index,
            Text = chunk,
            Label = label,
        }).ToList();

        await _vectorStore.UpsertAsync(metadata, embeddings, cancellationToken).ConfigureAwait(false);
    }
}
