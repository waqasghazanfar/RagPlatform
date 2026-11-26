using LocalRag.Data.VectorStore;
using LocalRag.Shared;
using Microsoft.Extensions.AI;
using Microsoft.Extensions.Options;
using Xunit;

namespace LocalRag.Plugins.Rag.Tests;

/// <summary>
/// Unit tests for <see cref="RagPlugin"/> using a fake <see cref="IVectorStore"/>
/// and fake embedding service — no network or vector-store access required.
/// </summary>
public class RagPluginTests
{
    [Fact]
    public async Task SearchAsync_BuildsDeduplicatedCitations()
    {
        var store = new FakeVectorStore(
            Hit("c1", CitationSourceType.Document, "doc1.pdf", "doc1.pdf, page 1", "text1", 0.9f),
            Hit("c2", CitationSourceType.Document, "doc1.pdf", "doc1.pdf, page 2", "text2", 0.8f),
            Hit("c3", CitationSourceType.Url, "https://example.com", "https://example.com", "text3", 0.7f));

        var plugin = CreatePlugin(store);

        var result = await plugin.SearchAsync("query");

        // Two distinct sources (doc1.pdf + url); the two doc1.pdf chunks collapse into one citation.
        Assert.Equal(2, result.Citations.Count);
        Assert.Contains(result.Citations, c => c.SourceType == CitationSourceType.Document && c.Reference == "doc1.pdf");
        Assert.Contains(result.Citations, c => c.SourceType == CitationSourceType.Url && c.Reference == "https://example.com");
    }

    [Fact]
    public void BuildCitations_SkipsEmptyReference()
    {
        var hits = new[] { Hit("c1", CitationSourceType.Document, "", "label1", "text1", 0.9f) };

        var citations = RagPlugin.BuildCitations(hits);

        Assert.Empty(citations);
    }

    [Fact]
    public void BuildCitation_MapsChunkMetadataToCitation()
    {
        var chunk = new ChunkMetadata
        {
            ChunkId = "c1",
            SourceType = CitationSourceType.Document,
            SourceKey = "doc1.pdf",
            Position = 2,
            Text = "text",
            Label = "doc1.pdf, page 2",
        };

        var citation = RagPlugin.BuildCitation(chunk);

        Assert.Equal(CitationSourceType.Document, citation.SourceType);
        Assert.Equal("doc1.pdf", citation.Reference);
        Assert.Equal("doc1.pdf, page 2", citation.Label);
    }

    [Fact]
    public async Task SearchAsync_ReturnsEmptyResult_ForBlankQuery()
    {
        var plugin = CreatePlugin(new FakeVectorStore());

        var result = await plugin.SearchAsync("   ");

        Assert.Equal(string.Empty, result.Context);
        Assert.Empty(result.Citations);
    }

    [Fact]
    public async Task SearchAsync_UsesQueryEmbeddingProviderWhenRegistered()
    {
        var store = new FakeVectorStore();
        var queryEmbeddings = new FakeQueryEmbeddingProvider();
        var plugin = new RagPlugin(store, new FakeEmbeddingGenerator(), Options.Create(new RagPluginOptions()), queryEmbeddings);

        await plugin.SearchAsync("question");

        Assert.Equal("question", queryEmbeddings.Query);
        Assert.Equal(new[] { 7f, 8f }, store.LastQueryVector);
    }

    private sealed class FakeQueryEmbeddingProvider : IQueryEmbeddingProvider
    {
        public string? Query { get; private set; }

        public Task<float[]> EmbedAsync(string query, CancellationToken cancellationToken = default)
        {
            Query = query;
            return Task.FromResult(new[] { 7f, 8f });
        }
    }

    private static RagPlugin CreatePlugin(FakeVectorStore store) =>
        new(store, new FakeEmbeddingGenerator(), Options.Create(new RagPluginOptions { TopK = 5 }));

    private static VectorSearchResult Hit(
        string id, CitationSourceType sourceType, string sourceKey, string label, string text, float score) =>
        new(new ChunkMetadata
        {
            ChunkId = id,
            SourceType = sourceType,
            SourceKey = sourceKey,
            Text = text,
            Label = label,
        }, score);

    private sealed class FakeVectorStore : IVectorStore
    {
        private readonly IReadOnlyList<VectorSearchResult> _results;

        public FakeVectorStore(params VectorSearchResult[] results) => _results = results;

        public float[]? LastQueryVector { get; private set; }

        public Task<bool> CheckHealthAsync(CancellationToken cancellationToken = default) => Task.FromResult(true);

        public Task EnsureCollectionAsync(CancellationToken cancellationToken = default) => Task.CompletedTask;

        public Task UpsertAsync(
            IReadOnlyList<ChunkMetadata> chunks,
            IReadOnlyList<float[]> vectors,
            CancellationToken cancellationToken = default) => Task.CompletedTask;

        public Task DeleteBySourceAsync(
            string sourceKey,
            string? exceptVersion = null,
            CancellationToken cancellationToken = default,
            string? sourceScope = null) => Task.CompletedTask;

        public Task<IReadOnlyList<VectorSearchResult>> SearchAsync(
            float[] queryVector,
            int topK,
            VectorSearchFilter? filter = null,
            CancellationToken cancellationToken = default)
        {
            LastQueryVector = queryVector;
            return Task.FromResult(_results);
        }

        public Task DeleteCollectionAsync(CancellationToken cancellationToken = default) => Task.CompletedTask;
    }

    private sealed class FakeEmbeddingGenerator : IEmbeddingGenerator<string, Embedding<float>>
    {
        public Task<GeneratedEmbeddings<Embedding<float>>> GenerateAsync(
            IEnumerable<string> values,
            EmbeddingGenerationOptions? options = null,
            CancellationToken cancellationToken = default)
        {
            var embedding = new Embedding<float>(new float[] { 0.1f, 0.2f, 0.3f, 0.4f });
            var result = new GeneratedEmbeddings<Embedding<float>>(values.Select(_ => embedding));
            return Task.FromResult(result);
        }

        public object? GetService(Type serviceType, object? key = null) => null;

        public void Dispose() { }
    }
}
