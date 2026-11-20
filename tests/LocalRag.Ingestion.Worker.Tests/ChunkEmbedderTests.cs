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
            "one two three");

        Assert.Equal(new[] { "one two", "three" }, vectorStore.UpsertedChunks!.Select(chunk => chunk.Text));
        Assert.All(vectorStore.UpsertedChunks, chunk => Assert.Equal("version-2", chunk.SourceVersion));
        Assert.Equal(new[] { ("document-1", "version-2") }, vectorStore.Deletions);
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

        Assert.Null(vectorStore.UpsertedChunks);
        Assert.Equal(new[] { ("document-1", "version-2") }, vectorStore.Deletions);
    }

    private sealed class FakeTextEmbedder : ITextEmbedder
    {
        public Task<IReadOnlyList<float[]>> EmbedAsync(
            IReadOnlyList<string> texts,
            CancellationToken cancellationToken = default) =>
            Task.FromResult<IReadOnlyList<float[]>>(texts.Select(_ => new[] { 0.1f, 0.2f }).ToArray());
    }

    private sealed class RecordingVectorStore : IVectorStore
    {
        public IReadOnlyList<ChunkMetadata>? UpsertedChunks { get; private set; }
        public List<(string SourceKey, string? ExceptVersion)> Deletions { get; } = [];

        public Task EnsureCollectionAsync(CancellationToken cancellationToken = default) => Task.CompletedTask;

        public Task UpsertAsync(
            IReadOnlyList<ChunkMetadata> chunks,
            IReadOnlyList<float[]> vectors,
            CancellationToken cancellationToken = default)
        {
            UpsertedChunks = chunks;
            return Task.CompletedTask;
        }

        public Task DeleteBySourceAsync(
            string sourceKey,
            string? exceptVersion = null,
            CancellationToken cancellationToken = default)
        {
            Deletions.Add((sourceKey, exceptVersion));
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
