using LocalRag.Data.VectorStore;
using LocalRag.Shared;
using LocalRag.SyncState;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace LocalRag.Ingestion.Worker.Tests;

public class PendingCommandProcessorTests
{
    [Fact]
    public async Task ResetVectorStore_DeletesAndRecreatesCollection_AndClearsSyncState()
    {
        var commands = new FakePendingCommandStore();
        commands.Enqueue(PendingCommandType.ResetVectorStore);
        var vectorStore = new FakeVectorStore();
        var syncState = new FakeSyncStateStore();

        var processor = new PendingCommandProcessor(commands, vectorStore, syncState, NullLogger<PendingCommandProcessor>.Instance);
        await processor.ProcessAsync();

        Assert.Equal(1, vectorStore.DeleteCount);
        Assert.Equal(1, vectorStore.EnsureCount);
        Assert.Equal(1, syncState.ClearCount);
        Assert.True(commands.AllProcessed);
    }

    [Fact]
    public async Task ReingestFromScratch_ClearsSyncState_WithoutTouchingVectorStore()
    {
        var commands = new FakePendingCommandStore();
        commands.Enqueue(PendingCommandType.ReingestFromScratch);
        var vectorStore = new FakeVectorStore();
        var syncState = new FakeSyncStateStore();

        var processor = new PendingCommandProcessor(commands, vectorStore, syncState, NullLogger<PendingCommandProcessor>.Instance);
        await processor.ProcessAsync();

        Assert.Equal(1, syncState.ClearCount);
        Assert.Equal(0, vectorStore.DeleteCount);
        Assert.Equal(0, vectorStore.EnsureCount);
        Assert.True(commands.AllProcessed);
    }

    [Fact]
    public async Task ReingestFromScratch_WithSelectedPayload_RemainsPending()
    {
        var commands = new FakePendingCommandStore();
        commands.Enqueue(PendingCommandType.ReingestFromScratch, "[\"Documents\"]");
        var syncState = new FakeSyncStateStore();

        var processor = new PendingCommandProcessor(commands, new FakeVectorStore(), syncState, NullLogger<PendingCommandProcessor>.Instance);
        await processor.ProcessAsync();

        Assert.Empty(syncState.ClearedTables);
        Assert.Empty(syncState.ClearedUrlMappings);
        Assert.Equal(0, syncState.ClearCount);
        Assert.False(commands.AllProcessed);
    }

    [Fact]
    public async Task ReingestFromScratch_WithInvalidPayload_IsRetriedAndNotProcessed()
    {
        var commands = new FakePendingCommandStore();
        commands.Enqueue(PendingCommandType.ReingestFromScratch, "not-json");

        var processor = new PendingCommandProcessor(commands, new FakeVectorStore(), new FakeSyncStateStore(), NullLogger<PendingCommandProcessor>.Instance);
        await processor.ProcessAsync();

        Assert.False(commands.AllProcessed);
    }

    [Fact]
    public async Task NoCommands_DoesNothing()
    {
        var commands = new FakePendingCommandStore();
        var vectorStore = new FakeVectorStore();
        var syncState = new FakeSyncStateStore();

        var processor = new PendingCommandProcessor(commands, vectorStore, syncState, NullLogger<PendingCommandProcessor>.Instance);
        await processor.ProcessAsync();

        Assert.Equal(0, vectorStore.DeleteCount);
        Assert.Equal(0, syncState.ClearCount);
    }

    private sealed class FakeVectorStore : IVectorStore
    {
        public int DeleteCount { get; private set; }
        public int EnsureCount { get; private set; }

        public Task<bool> CheckHealthAsync(CancellationToken cancellationToken = default) => Task.FromResult(true);

        public Task EnsureCollectionAsync(CancellationToken cancellationToken = default)
        {
            EnsureCount++;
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
            string? sourceScope = null) => Task.CompletedTask;

        public Task<IReadOnlyList<VectorSearchResult>> SearchAsync(
            float[] queryVector,
            int topK,
            VectorSearchFilter? filter = null,
            CancellationToken cancellationToken = default) =>
            Task.FromResult<IReadOnlyList<VectorSearchResult>>(Array.Empty<VectorSearchResult>());

        public Task DeleteCollectionAsync(CancellationToken cancellationToken = default)
        {
            DeleteCount++;
            return Task.CompletedTask;
        }
    }

    private sealed class FakeSyncStateStore : ISyncStateStore
    {
        public int ClearCount { get; private set; }
        public List<string> ClearedTables { get; } = [];
        public List<string> ClearedUrlMappings { get; } = [];

        public Task<long?> GetLastChangeVersionAsync(string tableName, CancellationToken cancellationToken = default) =>
            Task.FromResult<long?>(0L);

        public Task SetLastChangeVersionAsync(string tableName, long version, CancellationToken cancellationToken = default) =>
            Task.CompletedTask;

        public Task<UrlSyncState?> GetUrlStateAsync(string url, CancellationToken cancellationToken = default) =>
            Task.FromResult<UrlSyncState?>(null);

        public Task SetUrlStateAsync(UrlSyncState state, CancellationToken cancellationToken = default) =>
            Task.CompletedTask;

        public Task<UrlRowSyncState?> GetUrlRowStateAsync(string mappingScope, string tableName, string rowKey, CancellationToken cancellationToken = default) =>
            Task.FromResult<UrlRowSyncState?>(null);

        public Task SetUrlRowStateAsync(UrlRowSyncState state, CancellationToken cancellationToken = default) =>
            Task.CompletedTask;

        public Task DeleteUrlRowStateAsync(string mappingScope, string tableName, string rowKey, CancellationToken cancellationToken = default) =>
            Task.CompletedTask;

        public Task<bool> IsUrlUsedByOtherRowAsync(string mappingScope, string url, string excludingTableName, string excludingRowKey, CancellationToken cancellationToken = default) =>
            Task.FromResult(false);

        public Task ClearTableAsync(string tableName, CancellationToken cancellationToken = default)
        {
            ClearedTables.Add(tableName);
            return Task.CompletedTask;
        }

        public Task ClearUrlMappingIdentitiesAsync(string mappingId, CancellationToken cancellationToken = default)
        {
            ClearedUrlMappings.Add(mappingId);
            return Task.CompletedTask;
        }

        public Task ClearAllAsync(CancellationToken cancellationToken = default)
        {
            ClearCount++;
            return Task.CompletedTask;
        }
    }

    private sealed class FakePendingCommandStore : IPendingCommandStore
    {
        private readonly List<PendingCommand> _commands = new();
        private long _nextId = 1;

        public bool AllProcessed => _commands.All(c => c.ProcessedUtc is not null);

        public void Enqueue(PendingCommandType type, string? payload = null) => _commands.Add(new PendingCommand
        {
            Id = _nextId++,
            Type = type,
            Payload = payload,
            CreatedUtc = DateTimeOffset.UtcNow,
        });

        public Task<long> AddAsync(PendingCommandType type, string? payload, CancellationToken cancellationToken = default)
        {
            var command = new PendingCommand { Id = _nextId++, Type = type, Payload = payload, CreatedUtc = DateTimeOffset.UtcNow };
            _commands.Add(command);
            return Task.FromResult(command.Id);
        }

        public Task<IReadOnlyList<PendingCommand>> GetPendingAsync(CancellationToken cancellationToken = default) =>
            Task.FromResult<IReadOnlyList<PendingCommand>>(_commands.Where(c => c.ProcessedUtc is null).ToList());

        public Task MarkProcessedAsync(long id, CancellationToken cancellationToken = default)
        {
            var command = _commands.First(c => c.Id == id);
            command.ProcessedUtc = DateTimeOffset.UtcNow;
            return Task.CompletedTask;
        }
    }
}
