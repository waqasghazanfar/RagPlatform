using System.Net;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text;
using LocalRag.Data.Sql;
using LocalRag.Data.VectorStore;
using LocalRag.Documents.Parsing;
using LocalRag.Shared;
using LocalRag.SyncState;
using Microsoft.Extensions.Options;
using Xunit;

namespace LocalRag.Ingestion.Worker.Tests;

public sealed class UrlIngestionPipelineTests
{
    [Fact]
    public async Task RunAsync_SendsConditionalHeadersAnd304DoesNotReingest()
    {
        var url = "https://example.test/document";
        var oldCheckedUtc = DateTimeOffset.UtcNow.AddHours(-2);
        var lastModifiedUtc = DateTimeOffset.UtcNow.AddDays(-2);
        var lastSyncedUtc = DateTimeOffset.UtcNow.AddDays(-1);
        var syncState = new FakeSyncStateStore();
        syncState.UrlStates[url] = new UrlSyncState
        {
            Url = url,
            ETag = "\"version-1\"",
            LastModifiedUtc = lastModifiedUtc,
            ContentHash = "hash-1",
            LastCheckedUtc = oldCheckedUtc,
            LastSyncedUtc = lastSyncedUtc,
        };
        var handler = new CallbackHandler((request, _) =>
        {
            Assert.Equal("\"version-1\"", Assert.Single(request.Headers.IfNoneMatch).Tag);
            Assert.Equal(lastModifiedUtc, request.Headers.IfModifiedSince);
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.NotModified));
        });
        using var http = new HttpClient(handler);
        var vectorStore = new RecordingVectorStore();
        var pipeline = CreatePipeline(
            [new UrlRow("doc-1", url)],
            syncState,
            http,
            vectorStore,
            new IngestionOptions { UrlRecheckInterval = TimeSpan.FromHours(1) });

        await pipeline.RunAsync(CreateMapping());

        Assert.Empty(vectorStore.UpsertedChunks);
        Assert.Equal(lastSyncedUtc, syncState.UrlStates[url].LastSyncedUtc);
        Assert.True(syncState.UrlStates[url].LastCheckedUtc > oldCheckedUtc);
    }

    [Fact]
    public async Task ProcessQueuedAsync_UsesCurrentUrlAndUpdatesValidatorsAndIndexedContent()
    {
        var url = "https://example.test/queued";
        const string html = "<html><body>queued document content</body></html>";
        var response = new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = new StringContent(html, Encoding.UTF8, "text/html"),
        };
        response.Headers.ETag = new EntityTagHeaderValue("\"queued-version\"");
        var handler = new CallbackHandler((_, _) => Task.FromResult(response));
        using var http = new HttpClient(handler);
        var syncState = new FakeSyncStateStore();
        var vectorStore = new RecordingVectorStore();
        var pipeline = CreatePipeline([new UrlRow("doc-1", url)], syncState, http, vectorStore);
        var version = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(url)));
        var workItem = new IngestionWorkItem
        {
            MappingId = "Documents",
            SourceKey = "doc-1",
            SourceVersion = version,
            Operation = IngestionWorkOperation.Upsert,
        };

        var result = await pipeline.ProcessQueuedAsync(CreateMapping(), workItem);

        Assert.True(result.Succeeded);
        Assert.Equal("\"queued-version\"", syncState.UrlStates[url].ETag);
        Assert.NotEmpty(vectorStore.UpsertedChunks);
        Assert.All(vectorStore.UpsertedChunks, chunk => Assert.Equal(url, chunk.SourceKey));
    }

    [Fact]
    public async Task ProcessQueuedAsync_DeleteIsDeadLetteredUntilPriorUrlCanBeIdentified()
    {
        var vectorStore = new RecordingVectorStore();
        var pipeline = CreatePipeline(
            Array.Empty<UrlRow>(),
            new FakeSyncStateStore(),
            new HttpClient(new CallbackHandler((_, _) => throw new InvalidOperationException("Delete must not issue an HTTP request."))),
            vectorStore);

        var result = await pipeline.ProcessQueuedAsync(CreateMapping(), new IngestionWorkItem
        {
            MappingId = "Documents",
            SourceKey = "doc-1",
            SourceVersion = "",
            Operation = IngestionWorkOperation.Delete,
        });

        Assert.False(result.Succeeded);
        Assert.True(result.PermanentFailure);
        Assert.Contains("cannot yet be reconciled", result.Error, StringComparison.Ordinal);
        Assert.Empty(vectorStore.DeletedSourceKeys);
    }

    [Fact]
    public async Task ProcessQueuedAsync_SkipsStaleUrlVersion()
    {
        var handler = new CallbackHandler((_, _) => throw new InvalidOperationException("Stale work must not issue an HTTP request."));
        using var http = new HttpClient(handler);
        var pipeline = CreatePipeline(
            [new UrlRow("doc-1", "https://example.test/current")],
            new FakeSyncStateStore(),
            http,
            new RecordingVectorStore());
        var result = await pipeline.ProcessQueuedAsync(CreateMapping(), new IngestionWorkItem
        {
            MappingId = "Documents",
            SourceKey = "doc-1",
            SourceVersion = "stale-version",
            Operation = IngestionWorkOperation.Upsert,
        });

        Assert.True(result.Succeeded);
    }

    [Fact]
    public async Task RunAsync_SkipsNotDueUrlsAndCapsChecksPerCycle()
    {
        var urls = new[]
        {
            "https://example.test/recent",
            "https://example.test/due-1",
            "https://example.test/due-2",
            "https://example.test/due-3",
        };
        var rows = urls.Select((url, index) => new UrlRow($"doc-{index}", url)).ToArray();
        var syncState = new FakeSyncStateStore();
        var staleCheckedUtc = DateTimeOffset.UtcNow.AddDays(-2);
        for (var index = 0; index < urls.Length; index++)
        {
            syncState.UrlStates[urls[index]] = new UrlSyncState
            {
                Url = urls[index],
                ContentHash = $"hash-{index}",
                LastCheckedUtc = index == 0 ? DateTimeOffset.UtcNow : staleCheckedUtc,
                LastSyncedUtc = DateTimeOffset.UtcNow.AddDays(-2),
            };
        }

        var requestedUrls = new List<string>();
        var handler = new CallbackHandler((request, _) =>
        {
            requestedUrls.Add(request.RequestUri!.ToString());
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.NotModified));
        });
        using var http = new HttpClient(handler);
        var options = new IngestionOptions
        {
            UrlRecheckInterval = TimeSpan.FromHours(1),
            UrlMaxChecksPerCycle = 2,
        };
        var pipeline = CreatePipeline(rows, syncState, http, new RecordingVectorStore(), options);

        await pipeline.RunAsync(CreateMapping());

        Assert.Equal(urls.Skip(1).Take(2), requestedUrls);
        Assert.True(syncState.UrlStates[urls[1]].LastCheckedUtc > staleCheckedUtc);
        Assert.True(syncState.UrlStates[urls[2]].LastCheckedUtc > staleCheckedUtc);
        Assert.Equal(staleCheckedUtc, syncState.UrlStates[urls[3]].LastCheckedUtc);
    }

    [Fact]
    public async Task RunAsync_RejectsOversizedStreamingResponseWithoutContentLength()
    {
        var url = "https://example.test/large";
        var response = new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = new StreamContent(new MemoryStream(Enumerable.Repeat((byte)'x', 32).ToArray())),
        };
        response.Content.Headers.ContentLength = null;
        Assert.Null(response.Content.Headers.ContentLength);

        var handler = new CallbackHandler((_, _) => Task.FromResult(response));
        using var http = new HttpClient(handler);
        var syncState = new FakeSyncStateStore();
        var vectorStore = new RecordingVectorStore();
        var pipeline = CreatePipeline(
            [new UrlRow("doc-1", url)],
            syncState,
            http,
            vectorStore,
            new IngestionOptions { MaxUrlResponseBytes = 8 });

        await Assert.ThrowsAsync<InvalidDataException>(() => pipeline.RunAsync(CreateMapping()));

        Assert.Empty(syncState.UrlStates);
        Assert.Empty(vectorStore.UpsertedChunks);
    }

    [Fact]
    public async Task RunAsync_StoresValidatorsAndVersionAfterChangedContentIsIndexed()
    {
        var url = "https://example.test/document";
        const string html = "<html><body>new document content</body></html>";
        var lastModified = DateTimeOffset.UtcNow.AddDays(-1);
        var response = new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = new StringContent(html, Encoding.UTF8, "text/html"),
        };
        response.Headers.ETag = new EntityTagHeaderValue("\"version-2\"");
        response.Content.Headers.LastModified = lastModified;
        var handler = new CallbackHandler((_, _) => Task.FromResult(response));
        using var http = new HttpClient(handler);
        var syncState = new FakeSyncStateStore();
        var vectorStore = new RecordingVectorStore();
        var pipeline = CreatePipeline([new UrlRow("doc-1", url)], syncState, http, vectorStore);
        var expectedHash = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(html)));

        await pipeline.RunAsync(CreateMapping());

        Assert.Equal(expectedHash, syncState.UrlStates[url].ContentHash);
        Assert.Equal("\"version-2\"", syncState.UrlStates[url].ETag);
        Assert.Equal(lastModified, syncState.UrlStates[url].LastModifiedUtc);
        Assert.All(vectorStore.UpsertedChunks, chunk => Assert.Equal(expectedHash, chunk.SourceVersion));
    }

    private static UrlIngestionPipeline CreatePipeline(
        IReadOnlyList<UrlRow> rows,
        FakeSyncStateStore syncState,
        HttpClient http,
        RecordingVectorStore vectorStore,
        IngestionOptions? options = null) => new(
            new FakeSqlRepository(rows),
            new DocumentParserResolver(new PdfDocumentParser(), new WordDocumentParser(), new HtmlDocumentParser()),
            new ChunkEmbedder(new TextChunker(10, 0), new FakeTextEmbedder(), vectorStore),
            syncState,
            http,
            Options.Create(options ?? new IngestionOptions()));

    private static IngestionSourceMapping CreateMapping() => new()
    {
        TableName = "Documents",
        KeyColumn = "Id",
        SourceColumn = "Url",
        ContentKind = IngestionContentKind.Url,
        CitationLabelTemplate = "Document #{KeyValue}",
    };

    private sealed class CallbackHandler(
        Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>> callback) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            callback(request, cancellationToken);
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
        public List<ChunkMetadata> UpsertedChunks { get; } = [];
        public List<string> DeletedSourceKeys { get; } = [];

        public Task<bool> CheckHealthAsync(CancellationToken cancellationToken = default) => Task.FromResult(true);

        public Task EnsureCollectionAsync(CancellationToken cancellationToken = default) => Task.CompletedTask;

        public Task UpsertAsync(
            IReadOnlyList<ChunkMetadata> chunks,
            IReadOnlyList<float[]> vectors,
            CancellationToken cancellationToken = default)
        {
            UpsertedChunks.AddRange(chunks);
            return Task.CompletedTask;
        }

        public Task DeleteBySourceAsync(
            string sourceKey,
            string? exceptVersion = null,
            CancellationToken cancellationToken = default)
        {
            DeletedSourceKeys.Add(sourceKey);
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

    private sealed class FakeSyncStateStore : ISyncStateStore
    {
        public Dictionary<string, UrlSyncState> UrlStates { get; } = new(StringComparer.Ordinal);

        public Task<long?> GetLastChangeVersionAsync(string tableName, CancellationToken cancellationToken = default) =>
            Task.FromResult<long?>(null);

        public Task SetLastChangeVersionAsync(string tableName, long version, CancellationToken cancellationToken = default) =>
            Task.CompletedTask;

        public Task<UrlSyncState?> GetUrlStateAsync(string url, CancellationToken cancellationToken = default) =>
            Task.FromResult(UrlStates.TryGetValue(url, out var state) ? state : null);

        public Task SetUrlStateAsync(UrlSyncState state, CancellationToken cancellationToken = default)
        {
            UrlStates[state.Url] = state;
            return Task.CompletedTask;
        }

        public Task ClearAllAsync(CancellationToken cancellationToken = default) => Task.CompletedTask;
    }

    private sealed class FakeSqlRepository(IReadOnlyList<UrlRow> rows) : ISqlRepository
    {
        public Task<OrderRecord?> GetOrderByIdAsync(int orderId, CancellationToken cancellationToken = default) =>
            Task.FromResult<OrderRecord?>(null);

        public Task<IReadOnlyList<OrderRecord>> SearchOrdersByCustomerAsync(
            string customerName,
            CancellationToken cancellationToken = default) =>
            Task.FromResult<IReadOnlyList<OrderRecord>>(Array.Empty<OrderRecord>());

        public Task<long> GetCurrentChangeVersionAsync(CancellationToken cancellationToken = default) =>
            Task.FromResult(0L);

        public Task<long?> GetMinimumValidChangeVersionAsync(string tableName, CancellationToken cancellationToken = default) =>
            Task.FromResult<long?>(0);

        public Task<IReadOnlyList<string>> GetSnapshotKeysAsync(
            string tableName,
            string keyColumn,
            int pageSize,
            string? afterKey,
            CancellationToken cancellationToken = default) =>
            Task.FromResult<IReadOnlyList<string>>(Array.Empty<string>());

        public Task<IReadOnlyList<ChangedRow>> GetChangedRowsAsync(
            string tableName,
            string keyColumn,
            long lastVersion,
            long currentVersion,
            int pageSize,
            ChangedRow? after,
            CancellationToken cancellationToken = default) =>
            Task.FromResult<IReadOnlyList<ChangedRow>>(Array.Empty<ChangedRow>());

        public Task<IReadOnlyList<BlobRow>> GetBlobRowsAsync(
            string tableName,
            string keyColumn,
            string sourceColumn,
            IReadOnlyList<string> keys,
            CancellationToken cancellationToken = default) =>
            Task.FromResult<IReadOnlyList<BlobRow>>(Array.Empty<BlobRow>());

        public Task<IReadOnlyList<UrlRow>> GetUrlRowsAsync(
            string tableName,
            string keyColumn,
            string sourceColumn,
            CancellationToken cancellationToken = default) => Task.FromResult(rows);

        public Task<IReadOnlyList<UrlRow>> GetUrlRowsPageAsync(
            string tableName,
            string keyColumn,
            string sourceColumn,
            int pageSize,
            string? afterKey,
            CancellationToken cancellationToken = default) =>
            Task.FromResult<IReadOnlyList<UrlRow>>(rows
                .Where(row => afterKey is null || string.CompareOrdinal(row.Key, afterKey) > 0)
                .OrderBy(row => row.Key, StringComparer.Ordinal)
                .Take(pageSize)
                .ToArray());

        public Task<UrlRow?> GetUrlRowAsync(
            string tableName,
            string keyColumn,
            string sourceColumn,
            string key,
            CancellationToken cancellationToken = default) =>
            Task.FromResult(rows.SingleOrDefault(row => string.Equals(row.Key, key, StringComparison.Ordinal)));

        public Task<bool> TableExistsAsync(string tableName, CancellationToken cancellationToken = default) =>
            Task.FromResult(false);

        public Task<bool> ColumnExistsAsync(string tableName, string columnName, CancellationToken cancellationToken = default) =>
            Task.FromResult(false);
    }
}
