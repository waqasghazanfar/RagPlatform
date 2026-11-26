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
    public async Task IngestAsync_ChunksEachSectionSeparatelyAndLabelsItsLocator()
    {
        var vectorStore = new RecordingVectorStore();
        var embedder = new ChunkEmbedder(new TextChunker(2, 0), new FakeTextEmbedder(), vectorStore);

        await embedder.IngestAsync(
            "document-1",
            "document-1",
            CitationSourceType.Document,
            "Document 1",
            "version-1",
            [
                new DocumentSection("page one text", PageNumber: 1),
                new DocumentSection("scanned", PageNumber: 2, FromOcr: true),
                new DocumentSection("sheet rows", SheetName: "Q1"),
            ]);

        Assert.Equal(
            new[]
            {
                ("page one", "Document 1, page 1"),
                ("text", "Document 1, page 1"),
                ("scanned", "Document 1, page 2 (OCR)"),
                ("sheet rows", "Document 1, sheet 'Q1'"),
            },
            vectorStore.UpsertedChunks.Select(chunk => (chunk.Text, chunk.Label)));
        Assert.Equal(Enumerable.Range(0, 4).Select(index => (int?)index), vectorStore.UpsertedChunks.Select(chunk => chunk.Position));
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
        Assert.Equal(new[] { "one", "two", "three", "four", "five" }, textEmbedder.Texts);
        Assert.Equal(new[] { 2, 2, 1 }, vectorStore.UpsertBatches.Select(batch => batch.Count));
        Assert.Equal(Enumerable.Range(0, 5).Select(index => (int?)index), vectorStore.UpsertedChunks.Select(chunk => chunk.Position));
        Assert.Equal(new[] { "upsert", "upsert", "upsert", "delete" }, vectorStore.Operations);
    }

    [Fact]
    public async Task IngestAsync_EmbedsRecordHeaderWithEveryChunkWithoutChangingStoredText()
    {
        var textEmbedder = new FakeTextEmbedder();
        var vectorStore = new RecordingVectorStore();
        var embedder = new ChunkEmbedder(new TextChunker(1, 0), textEmbedder, vectorStore, embeddingBatchSize: 1);

        await embedder.IngestAsync(
            "case-1", "1", CitationSourceType.Document, "Case 1", "v1",
            [new DocumentSection("first second", PageNumber: 3)],
            recordHeader: "Case 1 - title",
            record: new Dictionary<string, string> { ["Title"] = "title" });

        Assert.Equal(new[] { "Case 1 - title\nfirst", "Case 1 - title\nsecond" }, textEmbedder.Texts);
        Assert.Equal(new[] { "first", "second" }, vectorStore.UpsertedChunks.Select(chunk => chunk.Text));
        Assert.All(vectorStore.UpsertedChunks, chunk => Assert.Equal("Case 1, page 3", chunk.Label));
        Assert.All(vectorStore.UpsertedChunks, chunk => Assert.Equal("title", chunk.Record!["Title"]));
    }

    [Fact]
    public async Task IngestAsync_RestrictsReplacementToTheSpecifiedPart()
    {
        var vectorStore = new RecordingVectorStore();
        var embedder = new ChunkEmbedder(new TextChunker(1, 0), new FakeTextEmbedder(), vectorStore);

        await embedder.IngestAsync(
            "record", "1", CitationSourceType.SqlRow, "Case 1", "v2", "first second",
            sourceScope: "mapping-1", partKey: "text:Title");

        Assert.All(vectorStore.UpsertedChunks, chunk => Assert.Equal("text:Title", chunk.PartKey));
        Assert.Equal("text:Title", Assert.Single(vectorStore.DeletionParts));
        Assert.Equal("mapping-1", Assert.Single(vectorStore.DeletionScopes));
        var token = Assert.Single(vectorStore.DeletionReplacementTokens);
        Assert.False(string.IsNullOrEmpty(token));
        Assert.All(vectorStore.UpsertedChunks, chunk => Assert.Equal(token, chunk.ReplacementToken));
        Assert.Equal(("1", (string?)null), Assert.Single(vectorStore.Deletions));
    }

    [Fact]
    public async Task IngestAsync_RejectsPartWithoutScopeBeforeWriting()
    {
        var vectorStore = new RecordingVectorStore();
        var embedder = new ChunkEmbedder(new TextChunker(), new FakeTextEmbedder(), vectorStore);

        await Assert.ThrowsAsync<ArgumentException>(() => embedder.IngestAsync(
            "record", "1", CitationSourceType.SqlRow, "Case 1", "v1", "text", partKey: "text:Title"));
        Assert.Empty(vectorStore.Operations);
    }

    [Fact]
    public async Task IngestAsync_EmptyPartDeletesAllItsVersions()
    {
        var vectorStore = new RecordingVectorStore();
        var embedder = new ChunkEmbedder(new TextChunker(), new FakeTextEmbedder(), vectorStore);

        await embedder.IngestAsync(
            "record", "1", CitationSourceType.SqlRow, "Case 1", "v1", " ",
            sourceScope: "mapping-1", partKey: "text:Title");

        Assert.Equal(("1", (string?)null), Assert.Single(vectorStore.Deletions));
        Assert.Equal("text:Title", Assert.Single(vectorStore.DeletionParts));
        Assert.Empty(vectorStore.UpsertedChunks);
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
        public List<string> Texts { get; } = [];

        public Task<IReadOnlyList<float[]>> EmbedAsync(
            IReadOnlyList<string> texts,
            CancellationToken cancellationToken = default)
        {
            BatchSizes.Add(texts.Count);
            Texts.AddRange(texts);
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
        public List<string?> DeletionParts { get; } = [];
        public List<string?> DeletionReplacementTokens { get; } = [];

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
            string? sourceScope = null,
            string? partKey = null,
            string? exceptReplacementToken = null)
        {
            Operations.Add("delete");
            Deletions.Add((sourceKey, exceptVersion));
            DeletionScopes.Add(sourceScope);
            DeletionParts.Add(partKey);
            DeletionReplacementTokens.Add(exceptReplacementToken);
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
