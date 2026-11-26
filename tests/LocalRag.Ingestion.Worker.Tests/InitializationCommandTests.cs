using LocalRag.Data.VectorStore;
using LocalRag.Shared;
using LocalRag.SyncState;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Xunit;

namespace LocalRag.Ingestion.Worker.Tests;

public sealed class InitializationCommandTests
{
    [Fact]
    public async Task RunAsync_ValidatesEmbeddingDimensionBeforeInitialization()
    {
        var stateDatabaseInitializer = new RecordingStateDatabaseInitializer();
        var vectorStore = new RecordingVectorStore();
        var embedder = new RecordingTextEmbedder([0.1f, 0.2f, 0.3f, 0.4f]);
        var command = CreateCommand(stateDatabaseInitializer, vectorStore, embedder, vectorSize: 4);

        await command.RunAsync();

        Assert.Equal(1, embedder.CallCount);
        Assert.Equal("LocalRag embedding dimension validation", Assert.Single(embedder.RequestedTexts));
        Assert.Equal(1, stateDatabaseInitializer.InitializeCount);
        Assert.Equal(1, vectorStore.EnsureCollectionCount);
    }

    [Fact]
    public async Task RunAsync_RejectsDimensionMismatchBeforeChangingStateOrCollection()
    {
        var stateDatabaseInitializer = new RecordingStateDatabaseInitializer();
        var vectorStore = new RecordingVectorStore();
        var embedder = new RecordingTextEmbedder([0.1f, 0.2f, 0.3f, 0.4f]);
        var command = CreateCommand(stateDatabaseInitializer, vectorStore, embedder, vectorSize: 768);

        var exception = await Assert.ThrowsAsync<InvalidOperationException>(() => command.RunAsync());

        Assert.Contains("returned 4 dimensions", exception.Message);
        Assert.Equal(0, stateDatabaseInitializer.InitializeCount);
        Assert.Equal(0, vectorStore.EnsureCollectionCount);
    }

    [Fact]
    public async Task RunAsync_RejectsEmptyEmbeddingBeforeChangingStateOrCollection()
    {
        var stateDatabaseInitializer = new RecordingStateDatabaseInitializer();
        var vectorStore = new RecordingVectorStore();
        var command = CreateCommand(stateDatabaseInitializer, vectorStore, new RecordingTextEmbedder([]), vectorSize: 768);

        await Assert.ThrowsAsync<InvalidOperationException>(() => command.RunAsync());

        Assert.Equal(0, stateDatabaseInitializer.InitializeCount);
        Assert.Equal(0, vectorStore.EnsureCollectionCount);
    }

    private static InitializationCommand CreateCommand(
        RecordingStateDatabaseInitializer stateDatabaseInitializer,
        RecordingVectorStore vectorStore,
        ITextEmbedder embedder,
        ulong vectorSize) => new(
            stateDatabaseInitializer,
            vectorStore,
            embedder,
            Options.Create(new LlmProviderOptions
            {
                Embedding = new EmbeddingModelOptions { ModelId = "test-embedding-model" },
            }),
            Options.Create(new VectorStoreOptions { VectorSize = vectorSize }),
            NullLogger<InitializationCommand>.Instance);

    private sealed class RecordingTextEmbedder(params float[] embedding) : ITextEmbedder
    {
        public int CallCount { get; private set; }
        public IReadOnlyList<string> RequestedTexts { get; private set; } = [];

        public Task<IReadOnlyList<float[]>> EmbedAsync(
            IReadOnlyList<string> texts,
            CancellationToken cancellationToken = default)
        {
            CallCount++;
            RequestedTexts = texts.ToArray();
            return Task.FromResult<IReadOnlyList<float[]>>([embedding]);
        }
    }

    private sealed class RecordingStateDatabaseInitializer : IStateDatabaseInitializer
    {
        public int InitializeCount { get; private set; }

        public Task InitializeAsync(CancellationToken cancellationToken = default)
        {
            InitializeCount++;
            return Task.CompletedTask;
        }
    }

    private sealed class RecordingVectorStore : IVectorStore
    {
        public int EnsureCollectionCount { get; private set; }

        public Task<bool> CheckHealthAsync(CancellationToken cancellationToken = default) => Task.FromResult(true);

        public Task EnsureCollectionAsync(CancellationToken cancellationToken = default)
        {
            EnsureCollectionCount++;
            return Task.CompletedTask;
        }

        public Task UpsertAsync(
            IReadOnlyList<ChunkMetadata> chunks,
            IReadOnlyList<float[]> vectors,
            CancellationToken cancellationToken = default) => Task.CompletedTask;

        public Task DeleteBySourceAsync(
            string sourceKey,
            string? exceptVersion = null,
            CancellationToken cancellationToken = default,
            string? sourceScope = null,
            string? partKey = null,
            string? exceptReplacementToken = null) => Task.CompletedTask;

        public Task<IReadOnlyList<VectorSearchResult>> SearchAsync(
            float[] queryVector,
            int topK,
            VectorSearchFilter? filter = null,
            CancellationToken cancellationToken = default) =>
            Task.FromResult<IReadOnlyList<VectorSearchResult>>(Array.Empty<VectorSearchResult>());

        public Task DeleteCollectionAsync(CancellationToken cancellationToken = default) => Task.CompletedTask;
    }
}
