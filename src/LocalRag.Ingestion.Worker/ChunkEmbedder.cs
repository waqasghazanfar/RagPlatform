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

    public Task IngestAsync(
        string chunkIdPrefix,
        string sourceKey,
        CitationSourceType sourceType,
        string label,
        string sourceVersion,
        string text,
        CancellationToken cancellationToken = default,
        string? sourceScope = null,
        string? recordHeader = null,
        string? partKey = null,
        IReadOnlyDictionary<string, string>? record = null) =>
        IngestAsync(chunkIdPrefix, sourceKey, sourceType, label, sourceVersion, [new DocumentSection(text)], cancellationToken, sourceScope, recordHeader: recordHeader, partKey: partKey, record: record);

    /// <summary>
    /// Chunks each section separately, so no chunk spans two pages or sheets, and labels every
    /// chunk with its section's locator. <paramref name="url"/> is stored with each chunk when the
    /// source opens at an address other than its key (a file linked from a record). The optional
    /// record header is included only in the embedding input, not in the stored chunk text.
    /// </summary>
    public async Task IngestAsync(
        string chunkIdPrefix,
        string sourceKey,
        CitationSourceType sourceType,
        string label,
        string sourceVersion,
        IReadOnlyList<DocumentSection> sections,
        CancellationToken cancellationToken = default,
        string? sourceScope = null,
        string? url = null,
        string? recordHeader = null,
        string? partKey = null,
        IReadOnlyDictionary<string, string>? record = null)
    {
        if (partKey is not null && (string.IsNullOrWhiteSpace(partKey) || string.IsNullOrWhiteSpace(sourceScope)))
        {
            throw new ArgumentException("A part key must be non-empty and must have a non-empty source scope.", nameof(partKey));
        }

        var chunks = sections
            .SelectMany(section =>
            {
                var sectionLabel = IngestionLabeling.WithLocator(label, section);
                return _chunker.Chunk(section.Text).Select(text => (Text: text, Label: sectionLabel));
            })
            .ToList();
        if (chunks.Count == 0)
        {
            await _vectorStore.DeleteBySourceAsync(sourceKey, partKey is null ? sourceVersion : null, cancellationToken, sourceScope, partKey).ConfigureAwait(false);
            return;
        }

        var replacementToken = partKey is null ? null : Guid.NewGuid().ToString("N");
        for (var batchStart = 0; batchStart < chunks.Count; batchStart += _embeddingBatchSize)
        {
            var batch = chunks.Skip(batchStart).Take(_embeddingBatchSize).ToArray();
            var embeddings = await _embedder.EmbedAsync(
                batch.Select(chunk => string.IsNullOrWhiteSpace(recordHeader)
                    ? chunk.Text
                    : $"{recordHeader}\n{chunk.Text}").ToArray(),
                cancellationToken).ConfigureAwait(false);
            var metadata = batch.Select((chunk, index) => new ChunkMetadata
            {
                ChunkId = $"{chunkIdPrefix}-{batchStart + index}",
                SourceType = sourceType,
                SourceKey = sourceKey,
                SourceScope = sourceScope,
                PartKey = partKey,
                ReplacementToken = replacementToken,
                Record = record,
                SourceVersion = sourceVersion,
                Position = batchStart + index,
                Text = chunk.Text,
                Label = chunk.Label,
                Url = url,
            }).ToList();

            await _vectorStore.UpsertAsync(metadata, embeddings, cancellationToken).ConfigureAwait(false);
        }

        await _vectorStore.DeleteBySourceAsync(
            sourceKey,
            partKey is null ? sourceVersion : null,
            cancellationToken,
            sourceScope,
            partKey,
            replacementToken).ConfigureAwait(false);
    }

    public Task DeleteBySourceAsync(
        string sourceKey,
        CancellationToken cancellationToken = default,
        string? sourceScope = null,
        string? partKey = null) =>
        _vectorStore.DeleteBySourceAsync(sourceKey, cancellationToken: cancellationToken, sourceScope: sourceScope, partKey: partKey);
}
