using LocalRag.Data.Sql;
using LocalRag.Data.VectorStore;
using LocalRag.Documents.Parsing;
using LocalRag.Shared;
using LocalRag.SyncState;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Xunit;

namespace LocalRag.Ingestion.Worker.Tests;

public sealed class BlobIngestionPipelineTests
{
    [Fact]
    public async Task RunAsync_PagesMoreThan2100ChangesAndLimitsBlobRequestsTo500Keys()
    {
        var changes = Enumerable.Range(1, 2101)
            .Select(index => new ChangedRow(index.ToString("D4"), 1, "I"))
            .ToArray();
        var sql = new FakeSqlRepository(changes, currentVersion: 1);
        var syncState = new FakeSyncStateStore();
        using var cancellation = new CancellationTokenSource();
        var pipeline = CreatePipeline(sql, syncState, new IngestionOptions());

        await pipeline.RunAsync(CreateMapping(), cancellation.Token);

        Assert.Equal(new[] { 500, 500, 500, 500, 101 }, sql.BlobBatchSizes);
        Assert.Equal(6, sql.ChangeQueries.Count);
        Assert.Equal(500, sql.ChangeQueries[0].PageSize);
        Assert.Null(sql.ChangeQueries[0].After);
        Assert.Equal(changes[499], sql.ChangeQueries[1].After);
        Assert.Equal(changes[999], sql.ChangeQueries[2].After);
        Assert.Equal(changes[1499], sql.ChangeQueries[3].After);
        Assert.Equal(changes[1999], sql.ChangeQueries[4].After);
        Assert.Equal(changes[2100], sql.ChangeQueries[5].After);
        Assert.All(sql.CancellationTokens, token => Assert.Equal(cancellation.Token, token));
        Assert.Equal(1, syncState.StoredVersion);
    }

    [Fact]
    public async Task RunAsync_FirstRunSnapshotsKeysBeforeSavingCapturedVersion()
    {
        var snapshotKeys = Enumerable.Range(1, 501).Select(index => index.ToString("D4")).ToArray();
        var sql = new FakeSqlRepository(Array.Empty<ChangedRow>(), currentVersion: 12, minimumValidVersion: 5, snapshotKeys: snapshotKeys);
        var syncState = new FakeSyncStateStore(storedVersion: null);
        var pipeline = CreatePipeline(sql, syncState, new IngestionOptions());

        await pipeline.RunAsync(CreateMapping());

        Assert.Equal(new[] { 500, 1 }, sql.BlobBatchSizes);
        Assert.Equal(new[] { (500, (string?)null), (500, "0500"), (500, "0501") }, sql.SnapshotQueries);
        Assert.Empty(sql.ChangeQueries);
        Assert.Equal(12L, syncState.StoredVersion);
        Assert.True(sql.CallOrder.IndexOf("current-version") < sql.CallOrder.IndexOf("snapshot-keys"));
    }

    [Fact]
    public async Task RunAsync_StaleWatermarkTriggersSnapshot()
    {
        var sql = new FakeSqlRepository(Array.Empty<ChangedRow>(), currentVersion: 20, minimumValidVersion: 7);
        var syncState = new FakeSyncStateStore(storedVersion: 5);
        var pipeline = CreatePipeline(sql, syncState, new IngestionOptions());

        await pipeline.RunAsync(CreateMapping());

        Assert.Single(sql.SnapshotQueries);
        Assert.Empty(sql.ChangeQueries);
        Assert.Equal(20L, syncState.StoredVersion);
    }

    [Fact]
    public async Task RunAsync_DeleteChangeDeletesSourceWithoutFetchingContent()
    {
        var sql = new FakeSqlRepository([new ChangedRow("doc-1", 1, "D")], currentVersion: 1);
        var syncState = new FakeSyncStateStore();
        var vectorStore = new FakeVectorStore();
        var pipeline = CreatePipeline(sql, syncState, new IngestionOptions(), vectorStore);

        await pipeline.RunAsync(CreateMapping());

        Assert.Empty(sql.BlobBatchSizes);
        Assert.Equal(new[] { ("doc-1", (string?)null) }, vectorStore.Deletions);
        Assert.Equal(1L, syncState.StoredVersion);
    }

    [Fact]
    public void Constructor_RejectsChangePageSizeAboveBlobBatchLimit()
    {
        var exception = Assert.Throws<ArgumentOutOfRangeException>(() =>
            CreatePipeline(new FakeSqlRepository(Array.Empty<ChangedRow>(), currentVersion: 0), new FakeSyncStateStore(), new IngestionOptions
            {
                ChangePageSize = SqlRepositoryOptions.MaximumBlobBatchSize + 1,
            }));

        Assert.Contains("Ingestion:ChangePageSize", exception.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task SqlRepository_RejectsChangePageAboveMaximumBeforeOpeningConnection()
    {
        var repository = new SqlServerRepository(Options.Create(new SqlRepositoryOptions()));

        await Assert.ThrowsAsync<ArgumentOutOfRangeException>(() =>
            repository.GetChangedRowsAsync("Documents", "Id", 0, 10, SqlRepositoryOptions.MaximumBlobBatchSize + 1, null));
    }

    private static BlobIngestionPipeline CreatePipeline(
        ISqlRepository sql,
        ISyncStateStore syncState,
        IngestionOptions options,
        FakeVectorStore? vectorStore = null) => new(
            sql,
            new DocumentParserResolver(new PdfDocumentParser(), new WordDocumentParser(), new HtmlDocumentParser()),
            new ChunkEmbedder(new TextChunker(), new FakeTextEmbedder(), vectorStore ?? new FakeVectorStore()),
            syncState,
            Options.Create(options),
            NullLogger<BlobIngestionPipeline>.Instance);

    private static IngestionSourceMapping CreateMapping() => new()
    {
        TableName = "Documents",
        KeyColumn = "Id",
        SourceColumn = "Content",
        ContentKind = IngestionContentKind.PdfBlob,
        CitationLabelTemplate = "Document #{KeyValue}",
    };

    private sealed class FakeSqlRepository : ISqlRepository
    {
        private readonly ChangedRow[] _changes;
        private readonly string[] _snapshotKeys;

        public FakeSqlRepository(
            ChangedRow[] changes,
            long currentVersion,
            long? minimumValidVersion = 0,
            string[]? snapshotKeys = null)
        {
            _changes = changes;
            CurrentVersion = currentVersion;
            MinimumValidVersion = minimumValidVersion;
            _snapshotKeys = snapshotKeys ?? [];
        }

        public long CurrentVersion { get; }
        public long? MinimumValidVersion { get; }
        public List<(int PageSize, ChangedRow? After)> ChangeQueries { get; } = [];
        public List<(int PageSize, string? AfterKey)> SnapshotQueries { get; } = [];
        public List<int> BlobBatchSizes { get; } = [];
        public List<CancellationToken> CancellationTokens { get; } = [];
        public List<string> CallOrder { get; } = [];

        public Task<long> GetCurrentChangeVersionAsync(CancellationToken cancellationToken = default)
        {
            CancellationTokens.Add(cancellationToken);
            CallOrder.Add("current-version");
            return Task.FromResult(CurrentVersion);
        }

        public Task<long?> GetMinimumValidChangeVersionAsync(string tableName, CancellationToken cancellationToken = default)
        {
            CancellationTokens.Add(cancellationToken);
            CallOrder.Add("minimum-version");
            return Task.FromResult(MinimumValidVersion);
        }

        public Task<IReadOnlyList<string>> GetSnapshotKeysAsync(
            string tableName,
            string keyColumn,
            int pageSize,
            string? afterKey,
            CancellationToken cancellationToken = default)
        {
            CancellationTokens.Add(cancellationToken);
            CallOrder.Add("snapshot-keys");
            SnapshotQueries.Add((pageSize, afterKey));
            var keys = _snapshotKeys
                .Where(key => afterKey is null || string.CompareOrdinal(key, afterKey) > 0)
                .OrderBy(key => key, StringComparer.Ordinal)
                .Take(pageSize)
                .ToArray();
            return Task.FromResult<IReadOnlyList<string>>(keys);
        }

        public Task<IReadOnlyList<ChangedRow>> GetChangedRowsAsync(
            string tableName,
            string keyColumn,
            long lastVersion,
            long currentVersion,
            int pageSize,
            ChangedRow? after,
            CancellationToken cancellationToken = default)
        {
            CancellationTokens.Add(cancellationToken);
            ChangeQueries.Add((pageSize, after));
            var rows = _changes
                .Where(change => change.Version > lastVersion && change.Version <= currentVersion)
                .Where(change => after is null
                    || change.Version > after.Version
                    || (change.Version == after.Version && string.CompareOrdinal(change.Key, after.Key) > 0))
                .OrderBy(change => change.Version)
                .ThenBy(change => change.Key, StringComparer.Ordinal)
                .Take(pageSize)
                .ToArray();
            return Task.FromResult<IReadOnlyList<ChangedRow>>(rows);
        }

        public Task<IReadOnlyList<BlobRow>> GetBlobRowsAsync(
            string tableName,
            string keyColumn,
            string sourceColumn,
            IReadOnlyList<string> keys,
            CancellationToken cancellationToken = default)
        {
            CancellationTokens.Add(cancellationToken);
            BlobBatchSizes.Add(keys.Count);
            return Task.FromResult<IReadOnlyList<BlobRow>>(Array.Empty<BlobRow>());
        }

        public Task<OrderRecord?> GetOrderByIdAsync(int orderId, CancellationToken cancellationToken = default) =>
            Task.FromResult<OrderRecord?>(null);

        public Task<IReadOnlyList<OrderRecord>> SearchOrdersByCustomerAsync(
            string customerName,
            CancellationToken cancellationToken = default) =>
            Task.FromResult<IReadOnlyList<OrderRecord>>(Array.Empty<OrderRecord>());

        public Task<IReadOnlyList<UrlRow>> GetUrlRowsAsync(
            string tableName,
            string keyColumn,
            string sourceColumn,
            CancellationToken cancellationToken = default) =>
            Task.FromResult<IReadOnlyList<UrlRow>>(Array.Empty<UrlRow>());

        public Task<bool> TableExistsAsync(string tableName, CancellationToken cancellationToken = default) => Task.FromResult(false);

        public Task<bool> ColumnExistsAsync(string tableName, string columnName, CancellationToken cancellationToken = default) => Task.FromResult(false);
    }

    private sealed class FakeSyncStateStore : ISyncStateStore
    {
        public FakeSyncStateStore(long? storedVersion = 0) => StoredVersion = storedVersion;

        public long? StoredVersion { get; private set; }

        public Task EnsureCreatedAsync(CancellationToken cancellationToken = default) => Task.CompletedTask;

        public Task<long?> GetLastChangeVersionAsync(string tableName, CancellationToken cancellationToken = default) =>
            Task.FromResult(StoredVersion);

        public Task SetLastChangeVersionAsync(string tableName, long version, CancellationToken cancellationToken = default)
        {
            StoredVersion = version;
            return Task.CompletedTask;
        }

        public Task<UrlSyncState?> GetUrlStateAsync(string url, CancellationToken cancellationToken = default) =>
            Task.FromResult<UrlSyncState?>(null);

        public Task SetUrlStateAsync(UrlSyncState state, CancellationToken cancellationToken = default) => Task.CompletedTask;

        public Task ClearAllAsync(CancellationToken cancellationToken = default) => Task.CompletedTask;
    }

    private sealed class FakeTextEmbedder : ITextEmbedder
    {
        public Task<IReadOnlyList<float[]>> EmbedAsync(IReadOnlyList<string> texts, CancellationToken cancellationToken = default) =>
            Task.FromResult<IReadOnlyList<float[]>>(Array.Empty<float[]>());
    }

    private sealed class FakeVectorStore : IVectorStore
    {
        public List<(string SourceKey, string? ExceptVersion)> Deletions { get; } = [];

        public Task<bool> CheckHealthAsync(CancellationToken cancellationToken = default) => Task.FromResult(true);

        public Task EnsureCollectionAsync(CancellationToken cancellationToken = default) => Task.CompletedTask;

        public Task UpsertAsync(
            IReadOnlyList<ChunkMetadata> chunks,
            IReadOnlyList<float[]> vectors,
            CancellationToken cancellationToken = default) => Task.CompletedTask;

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
