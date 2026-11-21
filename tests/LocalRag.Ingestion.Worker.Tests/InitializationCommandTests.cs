using LocalRag.Data.VectorStore;
using LocalRag.Shared;
using LocalRag.SyncState;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace LocalRag.Ingestion.Worker.Tests;

public sealed class InitializationCommandTests
{
    [Fact]
    public async Task RunAsync_EnsuresVectorCollectionOnce()
    {
        var stateDatabaseInitializer = new RecordingStateDatabaseInitializer();
        var vectorStore = new RecordingVectorStore();
        var command = new InitializationCommand(
            stateDatabaseInitializer,
            vectorStore,
            NullLogger<InitializationCommand>.Instance);

        await command.RunAsync();

        Assert.Equal(1, stateDatabaseInitializer.InitializeCount);
        Assert.Equal(1, vectorStore.EnsureCollectionCount);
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
            CancellationToken cancellationToken = default) => Task.CompletedTask;

        public Task<IReadOnlyList<VectorSearchResult>> SearchAsync(
            float[] queryVector,
            int topK,
            VectorSearchFilter? filter = null,
            CancellationToken cancellationToken = default) =>
            Task.FromResult<IReadOnlyList<VectorSearchResult>>(Array.Empty<VectorSearchResult>());

        public Task DeleteCollectionAsync(CancellationToken cancellationToken = default) => Task.CompletedTask;
    }
}
