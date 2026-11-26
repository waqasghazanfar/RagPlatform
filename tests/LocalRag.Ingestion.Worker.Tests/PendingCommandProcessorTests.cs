using LocalRag.Data.VectorStore;
using LocalRag.Data.Sql;
using LocalRag.Shared;
using LocalRag.SyncState;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using System.Text.Json;
using Xunit;

namespace LocalRag.Ingestion.Worker.Tests;

public class PendingCommandProcessorTests
{
    [SkippableFact]
    [Trait("Category", IntegrationGuard.Category)]
    public async Task ApplySqlConnection_ValidatesAndPublishesAfterReset()
    {
        await AdventureWorksDatabase.RequireRepositoryAsync();
        var options = Options.Create(new SqlRepositoryOptions
        {
            ConnectionString = Environment.GetEnvironmentVariable(AdventureWorksDatabase.ConnectionVariable),
            PasswordFile = Environment.GetEnvironmentVariable(AdventureWorksDatabase.PasswordFileVariable),
        });
        var connection = new ConfiguredSqlConnectionStringProvider(options).ConnectionString!;
        var commands = new FakePendingCommandStore();
        commands.Enqueue(PendingCommandType.ApplySqlConnection, "connection-1");
        var store = new FakeSettingsStore();
        store.Values[AdminSettingKeys.PendingUserSqlConnectionString] =
            JsonSerializer.Serialize(new PendingSqlConnection("connection-1", connection));
        var generationContext = new IndexGenerationContext();
        var vectors = new FakeVectorStore(generationContext);
        var state = new FakeSyncStateStore();
        var generations = new FakeIndexGenerationStore();
        var processor = new PendingCommandProcessor(
            commands, vectors, state, NullLogger<PendingCommandProcessor>.Instance, store,
            indexGenerations: generations, generationContext: generationContext);

        await processor.ProcessAsync();

        Assert.Equal(1, vectors.DeleteCount);
        Assert.Equal(1, vectors.EnsureCount);
        Assert.Equal(1, state.ClearCount);
        Assert.Equal(1, generations.Current);
        Assert.Equal(1, vectors.LastEnsuredGeneration);
        Assert.Equal(0, vectors.LastDeletedGeneration);
        var matches = string.Equals(connection, store.Values[AdminSettingKeys.ActiveUserSqlConnectionString], StringComparison.Ordinal);
        Assert.True(matches);
        Assert.Equal("[]", store.Values[AdminSettingKeys.IngestionSources]);
        Assert.Equal("connection-1", store.Values[AdminSettingKeys.AppliedSqlConnectionRequest]);
        Assert.True(commands.AllProcessed);
    }

    [Fact]
    public async Task ApplySourceSelection_ResetsIndexAndPublishesStagedMappings()
    {
        var commands = new FakePendingCommandStore();
        commands.Enqueue(PendingCommandType.ApplySourceSelection, "request-1");
        var store = new FakeSettingsStore();
        var mapping = new IngestionSourceMapping
        {
            TableName = "dbo.Items", KeyColumn = "Id", SourceColumn = "record",
            SchemaName = "dbo", ObjectName = "Items", RecordColumns = ["Title", "Description"],
            ContentKind = IngestionContentKind.SqlRecord, CitationLabelTemplate = "{TableName} {KeyValue}",
        };
        store.Values[AdminSettingKeys.PendingSourceSelection] = JsonSerializer.Serialize(
            new PendingSourceSelection("request-1", [mapping], "server", "database"));
        var generationContext = new IndexGenerationContext();
        var vectors = new FakeVectorStore(generationContext);
        var state = new FakeSyncStateStore();
        var generations = new FakeIndexGenerationStore();
        var processor = new PendingCommandProcessor(
            commands, vectors, state, NullLogger<PendingCommandProcessor>.Instance, store, new FakeDatabaseIdentity(),
            indexGenerations: generations, generationContext: generationContext);

        await processor.ProcessAsync();

        Assert.Equal(1, vectors.DeleteCount);
        Assert.Equal(1, vectors.EnsureCount);
        Assert.Equal(1, state.ClearCount);
        Assert.Equal(1, generations.Current);
        Assert.Equal(1, vectors.LastEnsuredGeneration);
        Assert.Equal(0, vectors.LastDeletedGeneration);
        var saved = JsonSerializer.Deserialize<List<IngestionSourceMapping>>(store.Values[AdminSettingKeys.IngestionSources]!);
        Assert.Equal(new[] { "Title", "Description" }, Assert.Single(saved!).RecordColumns);
        Assert.True(commands.AllProcessed);
    }

    [Fact]
    public async Task ApplySourceSelection_RejectsUnknownFileSourceBeforeReset()
    {
        var commands = new FakePendingCommandStore();
        commands.Enqueue(PendingCommandType.ApplySourceSelection, "request-1");
        var settings = new FakeSettingsStore();
        var mapping = new IngestionSourceMapping
        {
            TableName = "dbo.Items", SchemaName = "dbo", ObjectName = "Items",
            KeyColumn = "Id", SourceColumn = "record", ContentKind = IngestionContentKind.SqlRecord,
            CitationLabelTemplate = "{KeyValue}",
            RecordFileColumns = [new() { Column = "Path", FileSource = "missing" }],
        };
        settings.Values[AdminSettingKeys.PendingSourceSelection] = JsonSerializer.Serialize(
            new PendingSourceSelection("request-1", [mapping], "server", "database"));
        var vectors = new FakeVectorStore();
        var state = new FakeSyncStateStore();
        var processor = new PendingCommandProcessor(commands, vectors, state, NullLogger<PendingCommandProcessor>.Instance,
            settings, new FakeDatabaseIdentity());

        var error = await Assert.ThrowsAsync<InvalidOperationException>(() => processor.ProcessAsync());

        Assert.Contains("not configured", error.Message);
        Assert.Equal(0, vectors.DeleteCount);
        Assert.Equal(0, state.ClearCount);
        Assert.False(commands.AllProcessed);
    }

    [Fact]
    public async Task ApplySourceSelection_SupersededRequestDoesNotResetIndex()
    {
        var commands = new FakePendingCommandStore();
        commands.Enqueue(PendingCommandType.ApplySourceSelection, "older");
        var store = new FakeSettingsStore();
        store.Values[AdminSettingKeys.PendingSourceSelection] = JsonSerializer.Serialize(
            new PendingSourceSelection("newer", [], "server", "database"));
        var vectors = new FakeVectorStore();
        var state = new FakeSyncStateStore();
        var processor = new PendingCommandProcessor(commands, vectors, state, NullLogger<PendingCommandProcessor>.Instance, store);

        await processor.ProcessAsync();

        Assert.Equal(0, vectors.DeleteCount);
        Assert.Equal(0, state.ClearCount);
        Assert.True(commands.AllProcessed);
    }

    private sealed class FakeDatabaseIdentity : ISqlDatabaseIdentityProvider
    {
        public Task<SqlDatabaseIdentity> GetIdentityAsync(CancellationToken cancellationToken = default) =>
            Task.FromResult(new SqlDatabaseIdentity("server", "database"));
    }

    private sealed class FakeSettingsStore : IAdminSettingsStore
    {
        public Dictionary<string, string?> Values { get; } = new();

        public Task<string?> GetAsync(string key, CancellationToken cancellationToken = default) =>
            Task.FromResult(Values.GetValueOrDefault(key));

        public Task SetAsync(string key, string value, CancellationToken cancellationToken = default)
        {
            Values[key] = value;
            return Task.CompletedTask;
        }

        public Task<string?> GetSecretAsync(string key, CancellationToken cancellationToken = default) => GetAsync(key, cancellationToken);

        public Task SetSecretAsync(string key, string value, CancellationToken cancellationToken = default) =>
            SetAsync(key, value, cancellationToken);
    }

    [Fact]
    public async Task ResetVectorStore_DeletesAndRecreatesCollection_AndClearsSyncState()
    {
        var commands = new FakePendingCommandStore();
        commands.Enqueue(PendingCommandType.ResetVectorStore);
        var generationContext = new IndexGenerationContext();
        var vectorStore = new FakeVectorStore(generationContext);
        var syncState = new FakeSyncStateStore();
        var generations = new FakeIndexGenerationStore();

        var processor = new PendingCommandProcessor(
            commands, vectorStore, syncState, NullLogger<PendingCommandProcessor>.Instance,
            indexGenerations: generations, generationContext: generationContext);
        await processor.ProcessAsync();

        Assert.Equal(1, vectorStore.DeleteCount);
        Assert.Equal(1, vectorStore.EnsureCount);
        Assert.Equal(1, syncState.ClearCount);
        Assert.Equal(1, generations.Current);
        Assert.Equal(1, vectorStore.LastEnsuredGeneration);
        Assert.Equal(0, vectorStore.LastDeletedGeneration);
        Assert.True(commands.AllProcessed);
    }

    [Fact]
    public async Task ReingestFromScratch_ClearsSyncState_WithoutTouchingVectorStore()
    {
        var commands = new FakePendingCommandStore();
        commands.Enqueue(PendingCommandType.ReingestFromScratch);
        var vectorStore = new FakeVectorStore();
        var syncState = new FakeSyncStateStore();
        var uploads = new FakeUploadedDocumentStore();

        var processor = new PendingCommandProcessor(commands, vectorStore, syncState, NullLogger<PendingCommandProcessor>.Instance,
            uploadedDocuments: uploads);
        await processor.ProcessAsync();

        Assert.Equal(1, syncState.ClearCount);
        Assert.Equal(1, uploads.ReindexCount);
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

    private sealed class FakeUploadedDocumentStore : IUploadedDocumentStore
    {
        public int ReindexCount { get; private set; }

        public Task QueueReindexAsync(CancellationToken cancellationToken = default)
        {
            ReindexCount++;
            return Task.CompletedTask;
        }

        public Task<Guid> AddAsync(string fileName, byte[] content, CancellationToken cancellationToken = default) => throw new NotSupportedException();
        public Task<IReadOnlyList<UploadedDocumentSummary>> ListAsync(int offset, CancellationToken cancellationToken = default) => throw new NotSupportedException();
        public Task<IReadOnlyList<Guid>> GetWorkIdsAsync(long generation, CancellationToken cancellationToken = default) => throw new NotSupportedException();
        public Task<UploadedDocument?> GetAsync(Guid id, CancellationToken cancellationToken = default) => throw new NotSupportedException();
        public Task MarkIndexedAsync(Guid id, long generation, CancellationToken cancellationToken = default) => throw new NotSupportedException();
        public Task MarkFailedAsync(Guid id, string error, CancellationToken cancellationToken = default) => throw new NotSupportedException();
        public Task RetryAsync(Guid id, CancellationToken cancellationToken = default) => throw new NotSupportedException();
        public Task RequestDeletionAsync(Guid id, CancellationToken cancellationToken = default) => throw new NotSupportedException();
        public Task CompleteDeletionAsync(Guid id, CancellationToken cancellationToken = default) => throw new NotSupportedException();
    }

    private sealed class FakeVectorStore(IndexGenerationContext? generationContext = null) : IVectorStore
    {
        public int DeleteCount { get; private set; }
        public int EnsureCount { get; private set; }
        public long? LastEnsuredGeneration { get; private set; }
        public long? LastDeletedGeneration { get; private set; }

        public Task<bool> CheckHealthAsync(CancellationToken cancellationToken = default) => Task.FromResult(true);

        public Task EnsureCollectionAsync(CancellationToken cancellationToken = default)
        {
            EnsureCount++;
            LastEnsuredGeneration = generationContext?.Current;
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

        public Task DeleteCollectionAsync(CancellationToken cancellationToken = default)
        {
            DeleteCount++;
            LastDeletedGeneration = generationContext?.Current;
            return Task.CompletedTask;
        }
    }

    private sealed class FakeIndexGenerationStore : IIndexGenerationStore
    {
        public long Current { get; private set; }

        public Task<long> GetCurrentAsync(CancellationToken cancellationToken = default) =>
            Task.FromResult(Current);

        public Task<long> AdvanceAsync(long expectedCurrent, CancellationToken cancellationToken = default)
        {
            if (Current != expectedCurrent)
            {
                throw new InvalidOperationException("The vector index generation changed.");
            }

            Current++;
            return Task.FromResult(Current);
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

        public Task<IReadOnlyList<string>> GetUrlRowKeysCheckedBeforeAsync(string mappingScope, string tableName, DateTimeOffset checkedBeforeUtc, int maxCount, CancellationToken cancellationToken = default) =>
            Task.FromResult<IReadOnlyList<string>>([]);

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
