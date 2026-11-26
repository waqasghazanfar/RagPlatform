using LocalRag.Data.VectorStore;
using LocalRag.Documents.Parsing;
using LocalRag.Shared;
using Xunit;

namespace LocalRag.Ingestion.Worker.Tests;

public sealed class ChunkEmbedderTests
{
    [Fact]
    public async Task IngestAsync_UpsertsVersionedChunksThenRemovesOlderSourcePoints()
    {
        var vectorStore = new RecordingVectorStore();
        var embedder = new ChunkEmbedder(new TextChunker(2, 0), new FakeTextEmbedder(), vectorStore);

        await embedder.IngestAsync(
            "document-1",
            "document-1",
            CitationSourceType.Document,
            "Document 1",
            "version-2",
            "one two three",
            sourceScope: "mapping-1");

        Assert.Equal(new[] { "one two", "three" }, vectorStore.UpsertedChunks.Select(chunk => chunk.Text));
        Assert.All(vectorStore.UpsertedChunks, chunk => Assert.Equal("version-2", chunk.SourceVersion));
        Assert.All(vectorStore.UpsertedChunks, chunk => Assert.Equal("mapping-1", chunk.SourceScope));
        var deletion = Assert.Single(vectorStore.Deletions);
        Assert.Equal("document-1", deletion.SourceKey);
        Assert.Equal("version-2", deletion.ExceptVersion);
        Assert.Equal("mapping-1", Assert.Single(vectorStore.DeletionScopes));
    }

    [Fact]
    public async Task IngestAsync_EmbedsAndUpsertsChunksInConfiguredBatches()
    {
        var textEmbedder = new FakeTextEmbedder();
        var vectorStore = new RecordingVectorStore();
        var embedder = new ChunkEmbedder(new TextChunker(1, 0), textEmbedder, vectorStore, embeddingBatchSize: 2);

        await embedder.IngestAsync(
            "document-1",
            "document-1",
            CitationSourceType.Document,
            "Document 1",
            "version-2",
            "one two three four five");

        Assert.Equal(new[] { 2, 2, 1 }, textEmbedder.BatchSizes);
        Assert.Equal(new[] { 2, 2, 1 }, vectorStore.UpsertBatches.Select(batch => batch.Count));
        Assert.Equal(Enumerable.Range(0, 5).Select(index => (int?)index), vectorStore.UpsertedChunks.Select(chunk => chunk.Position));
        Assert.Equal(new[] { "upsert", "upsert", "upsert", "delete" }, vectorStore.Operations);
    }

    [Fact]
    public async Task IngestAsync_RetryAfterPartialUpsertUsesSameChunkIdsAndDeletesOnlyAfterSuccess()
    {
        var vectorStore = new RecordingVectorStore { FailSecondUpsertOnce = true };
        var embedder = new ChunkEmbedder(new TextChunker(1, 0), new FakeTextEmbedder(), vectorStore, embeddingBatchSize: 2);

        await Assert.ThrowsAsync<InvalidOperationException>(() => embedder.IngestAsync(
            "table-row", "row", CitationSourceType.Document, "row", "version-1", "one two three"));
        Assert.Equal(new[] { "table-row-0", "table-row-1" }, vectorStore.UpsertedChunks.Select(chunk => chunk.ChunkId));
        Assert.Empty(vectorStore.Deletions);

        await embedder.IngestAsync("table-row", "row", CitationSourceType.Document, "row", "version-1", "one two three");

        Assert.Equal(new[] { "table-row-0", "table-row-1", "table-row-0", "table-row-1", "table-row-2" },
            vectorStore.UpsertedChunks.Select(chunk => chunk.ChunkId));
        Assert.All(vectorStore.UpsertedChunks, chunk => Assert.Equal("version-1", chunk.SourceVersion));
        Assert.Equal(("row", "version-1"), Assert.Single(vectorStore.Deletions));
    }

    [Fact]
    public async Task IngestAsync_WhenContentHasNoChunks_RemovesOlderPointsWithoutUpserting()
    {
        var vectorStore = new RecordingVectorStore();
        var embedder = new ChunkEmbedder(new TextChunker(2, 0), new FakeTextEmbedder(), vectorStore);

        await embedder.IngestAsync(
            "document-1",
            "document-1",
            CitationSourceType.Document,
            "Document 1",
            "version-2",
            "   ");

        Assert.Empty(vectorStore.UpsertedChunks);
        var deletion = Assert.Single(vectorStore.Deletions);
        Assert.Equal("document-1", deletion.SourceKey);
        Assert.Equal("version-2", deletion.ExceptVersion);
    }

    [Fact]
    public void Constructor_RejectsEmbeddingBatchSizeOutsideConfiguredBounds()
    {
        var exception = Assert.Throws<ArgumentOutOfRangeException>(() =>
            new ChunkEmbedder(new TextChunker(), new FakeTextEmbedder(), new RecordingVectorStore(), embeddingBatchSize: 0));

        Assert.Contains("Ingestion:EmbeddingBatchSize", exception.Message, StringComparison.Ordinal);
        Assert.Throws<ArgumentOutOfRangeException>(() =>
            new ChunkEmbedder(
                new TextChunker(),
                new FakeTextEmbedder(),
                new RecordingVectorStore(),
                embeddingBatchSize: IngestionOptions.MaximumEmbeddingBatchSize + 1));
    }

    private sealed class FakeTextEmbedder : ITextEmbedder
    {
        public List<int> BatchSizes { get; } = [];

        public Task<IReadOnlyList<float[]>> EmbedAsync(
            IReadOnlyList<string> texts,
            CancellationToken cancellationToken = default)
        {
            BatchSizes.Add(texts.Count);
            return Task.FromResult<IReadOnlyList<float[]>>(texts.Select(_ => new[] { 0.1f, 0.2f }).ToArray());
        }
    }

    private sealed class RecordingVectorStore : IVectorStore
    {
        private int _upsertAttempts;
        public bool FailSecondUpsertOnce { get; init; }
        public List<IReadOnlyList<ChunkMetadata>> UpsertBatches { get; } = [];
        public IReadOnlyList<ChunkMetadata> UpsertedChunks => UpsertBatches.SelectMany(batch => batch).ToArray();
        public List<string> Operations { get; } = [];
        public List<(string SourceKey, string? ExceptVersion)> Deletions { get; } = [];
        public List<string?> DeletionScopes { get; } = [];

        public Task<bool> CheckHealthAsync(CancellationToken cancellationToken = default) => Task.FromResult(true);

        public Task EnsureCollectionAsync(CancellationToken cancellationToken = default) => Task.CompletedTask;

        public Task UpsertAsync(
            IReadOnlyList<ChunkMetadata> chunks,
            IReadOnlyList<float[]> vectors,
            CancellationToken cancellationToken = default)
        {
            _upsertAttempts++;
            if (FailSecondUpsertOnce && _upsertAttempts == 2)
            {
                throw new InvalidOperationException("Simulated upsert failure.");
            }
            UpsertBatches.Add(chunks);
            Operations.Add("upsert");
            return Task.CompletedTask;
        }

        public Task DeleteBySourceAsync(
            string sourceKey,
            string? exceptVersion = null,
            CancellationToken cancellationToken = default,
            string? sourceScope = null)
        {
            Operations.Add("delete");
            Deletions.Add((sourceKey, exceptVersion));
            DeletionScopes.Add(sourceScope);
            return Task.CompletedTask;
        }

        public Task<IReadOnlyList<VectorSearchResult>> SearchAsync(
            float[] queryVector,
            int topK,
            VectorSearchFilter? filter = null,
            CancellationToken cancellationToken = default) =>
            Task.FromResult<IReadOnlyList<VectorSearchResult>>(Array.Empty<VectorSearchResult>());

        public Task DeleteCollectionAsync(CancellationToken cancellationToken = default) => Task.CompletedTask;
    }
}
