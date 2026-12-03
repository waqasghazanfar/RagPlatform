using System.Net;
using System.Security.Cryptography;
using System.Text;
using LocalRag.Data.Sql;
using LocalRag.Data.VectorStore;
using LocalRag.Documents.Parsing;
using LocalRag.Shared;
using LocalRag.SyncState;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Xunit;

namespace LocalRag.Ingestion.Worker.Tests;

public sealed class FileLinkIngestionPipelineTests
{
    private const string FileText = "Judgement in case 44 about a land dispute in Lahore, decided in March 2019.";
    private static readonly IngestionSourceMapping Mapping = new()
    {
        TableName = "CaseFiles",
        KeyColumn = "CaseId",
        SourceColumn = "FilePath",
        ContentKind = IngestionContentKind.FileLink,
        FileSource = "legacy",
        CitationLabelTemplate = "Case #{KeyValue} ({FileName})",
    };

    private const string RecheckVersion = IngestionDetectorRunner.FileRecheckVersionPrefix + "20261127T120000Z";
    private static readonly string Scope = IngestionSourceIdentity.GetScope(Mapping);

    [Fact]
    public async Task Upsert_IndexesTheLinkedFileUnderTheRecordWithItsUrl()
    {
        var fixture = new Fixture(request => TextFile(FileText));
        fixture.Sql.Links["44"] = @"\\fileserver\docs\2019\Case 44.txt";

        var result = await fixture.ProcessAsync("44");

        Assert.True(result.Succeeded);
        var chunk = Assert.Single(fixture.VectorStore.Upserted);
        Assert.Equal("44", chunk.SourceKey);
        Assert.Equal(Scope, chunk.SourceScope);
        Assert.Equal(CitationSourceType.Document, chunk.SourceType);
        Assert.Equal("https://legacy.example/files/2019/Case%2044.txt", chunk.Url);
        Assert.Equal("Case #44 (Case 44.txt)", chunk.Label);
        Assert.Equal(Hash(FileText), chunk.SourceVersion);
        var state = fixture.SyncState.Get("44");
        Assert.Equal(chunk.Url, state.Url);
        Assert.Equal(Hash(FileText), state.ContentHash);
        Assert.Equal(("44", "7"), Assert.Single(fixture.Statuses.Indexed));
    }

    [Fact]
    public async Task Upsert_DoesNotReembedAnUnchangedFile()
    {
        var etagRequests = new List<string?>();
        var fixture = new Fixture(request =>
        {
            etagRequests.Add(request.Headers.IfNoneMatch.SingleOrDefault()?.ToString());
            if (request.Headers.IfNoneMatch.Count > 0)
            {
                return new HttpResponseMessage(HttpStatusCode.NotModified);
            }

            var response = TextFile(FileText);
            response.Headers.ETag = new System.Net.Http.Headers.EntityTagHeaderValue("\"v1\"");
            return response;
        });
        fixture.Sql.Links["44"] = "2019/Case 44.txt";
        await fixture.ProcessAsync("44");
        fixture.Time.Advance(TimeSpan.FromDays(1));

        var result = await fixture.ProcessAsync("44", RecheckVersion);

        Assert.True(result.Succeeded);
        Assert.Single(fixture.VectorStore.Upserted);
        Assert.Equal([null, "\"v1\""], etagRequests);
        Assert.Equal(fixture.Time.GetUtcNow(), fixture.SyncState.Get("44").LastCheckedUtc);
    }

    [Fact]
    public async Task Upsert_ReplacesTheRecordsChunksWhenTheLinkChanges()
    {
        var fixture = new Fixture(request => TextFile(request.RequestUri!.AbsolutePath.EndsWith("new.txt", StringComparison.Ordinal)
            ? "Amended judgement for case 44 issued in 2020."
            : FileText));
        fixture.Sql.Links["44"] = "2019/old.txt";
        await fixture.ProcessAsync("44");
        fixture.Sql.Links["44"] = "2020/new.txt";

        await fixture.ProcessAsync("44");

        var latest = fixture.VectorStore.Upserted[^1];
        Assert.Equal("https://legacy.example/files/2020/new.txt", latest.Url);
        Assert.Contains(("44", (string?)latest.SourceVersion, (string?)Scope), fixture.VectorStore.Deletes);
        Assert.Equal(latest.Url, fixture.SyncState.Get("44").Url);
    }

    [Fact]
    public async Task Upsert_RemovesAFileOnlyAfterItIsMissingOnConsecutiveChecks()
    {
        var missing = false;
        var fixture = new Fixture(_ => missing ? new HttpResponseMessage(HttpStatusCode.NotFound) : TextFile(FileText));
        fixture.Sql.Links["44"] = "2019/Case 44.txt";
        await fixture.ProcessAsync("44");
        missing = true;

        var first = await fixture.ProcessAsync("44", RecheckVersion);

        Assert.False(first.Succeeded);
        Assert.True(first.PermanentFailure);
        Assert.Contains("FileNotFound", first.Error);
        Assert.DoesNotContain(fixture.VectorStore.Deletes, delete => delete.ExceptVersion is null);
        Assert.Equal(1, fixture.SyncState.Get("44").ConsecutiveMissingCount);
        Assert.NotNull(fixture.SyncState.Get("44").ContentHash);

        await fixture.ProcessAsync("44", RecheckVersion);

        Assert.Contains(("44", (string?)null, (string?)Scope), fixture.VectorStore.Deletes);
        Assert.False(fixture.SyncState.Contains("44"));
    }

    [Fact]
    public async Task Upsert_RecoversTheMissingCountWhenTheFileReturns()
    {
        var missing = true;
        var fixture = new Fixture(_ => missing ? new HttpResponseMessage(HttpStatusCode.Gone) : TextFile(FileText));
        fixture.Sql.Links["44"] = "2019/Case 44.txt";
        await fixture.ProcessAsync("44");
        missing = false;

        await fixture.ProcessAsync("44");

        Assert.Equal(0, fixture.SyncState.Get("44").ConsecutiveMissingCount);
        Assert.Single(fixture.VectorStore.Upserted);
    }

    [Fact]
    public async Task Upsert_DeletesTheOldFileAtOnceWhenTheNewLinkIsMissing()
    {
        var fixture = new Fixture(request => request.RequestUri!.AbsolutePath.EndsWith("old.txt", StringComparison.Ordinal)
            ? TextFile(FileText)
            : new HttpResponseMessage(HttpStatusCode.NotFound));
        fixture.Sql.Links["44"] = "2019/old.txt";
        await fixture.ProcessAsync("44");
        fixture.Sql.Links["44"] = "2019/renamed.txt";

        var result = await fixture.ProcessAsync("44");

        Assert.True(result.PermanentFailure);
        Assert.Contains(("44", (string?)null, (string?)Scope), fixture.VectorStore.Deletes);
        Assert.Null(fixture.SyncState.Get("44").ContentHash);
    }

    [Theory]
    [InlineData(HttpStatusCode.Unauthorized, "AccessDenied")]
    [InlineData(HttpStatusCode.OK, "LoginPage")]
    public async Task Upsert_KeepsIndexedContentWhenAccessFails(HttpStatusCode failure, string reason)
    {
        var failing = false;
        var fixture = new Fixture(_ => !failing
            ? TextFile(FileText)
            : failure == HttpStatusCode.OK
                ? new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent("<html><body>Login</body></html>", Encoding.UTF8, "text/html") }
                : new HttpResponseMessage(failure));
        fixture.Sql.Links["44"] = "2019/Case 44.txt";
        await fixture.ProcessAsync("44");
        failing = true;
        fixture.Time.Advance(TimeSpan.FromDays(1));

        var result = await fixture.ProcessAsync("44", RecheckVersion);

        Assert.True(result.PermanentFailure);
        Assert.Contains(reason, result.Error);
        Assert.DoesNotContain(fixture.VectorStore.Deletes, delete => delete.ExceptVersion is null);
        Assert.Equal(fixture.Time.GetUtcNow(), fixture.SyncState.Get("44").LastCheckedUtc);
        Assert.Equal(Hash(FileText), fixture.SyncState.Get("44").ContentHash);
        Assert.Single(fixture.Statuses.Failures);
    }

    [Fact]
    public async Task Upsert_FailsAnInvalidLinkAndRemovesTheRecordsFile()
    {
        var fixture = new Fixture(_ => TextFile(FileText));
        fixture.Sql.Links["44"] = "2019/Case 44.txt";
        await fixture.ProcessAsync("44");
        fixture.Sql.Links["44"] = "../../web.config";

        var result = await fixture.ProcessAsync("44");

        Assert.True(result.PermanentFailure);
        Assert.Contains("InvalidLink", result.Error);
        Assert.Contains(("44", (string?)null, (string?)Scope), fixture.VectorStore.Deletes);
        Assert.False(fixture.SyncState.Contains("44"));
        Assert.Single(fixture.Handler.RequestedUrls);
    }

    [Fact]
    public async Task Upsert_TreatsAnEmptyLinkAsARecordWithoutAFile()
    {
        var fixture = new Fixture(_ => TextFile(FileText));
        fixture.Sql.Links["44"] = "2019/Case 44.txt";
        await fixture.ProcessAsync("44");
        fixture.Sql.Links["44"] = null;

        var result = await fixture.ProcessAsync("44");

        Assert.True(result.Succeeded);
        Assert.Contains(("44", (string?)null, (string?)Scope), fixture.VectorStore.Deletes);
        Assert.False(fixture.SyncState.Contains("44"));
        Assert.Equal(2, fixture.Statuses.Indexed.Count);
    }

    [Fact]
    public async Task Upsert_KeepsAnUnchangedUnreadableFileFailedWithoutParsingItAgain()
    {
        const string rtf = @"{\rtf1\ansi Judgement in case 44.}";
        var content = rtf;
        var fixture = new Fixture(_ => TextFile(content));
        fixture.Sql.Links["44"] = "2019/Case 44.rtf";

        var first = await fixture.ProcessAsync("44");
        fixture.Time.Advance(TimeSpan.FromDays(1));
        var recheck = await fixture.ProcessAsync("44", RecheckVersion);

        Assert.True(first.PermanentFailure);
        Assert.Contains("UnsupportedDocumentFormat", first.Error);
        Assert.True(recheck.Succeeded);
        Assert.Empty(fixture.Statuses.Indexed);
        Assert.Single(fixture.Statuses.Failures);
        Assert.Contains("UnsupportedDocumentFormat", fixture.SyncState.Get("44").ExtractionError);
        Assert.Equal(fixture.Time.GetUtcNow(), fixture.SyncState.Get("44").LastCheckedUtc);

        content = FileText;
        await fixture.ProcessAsync("44", RecheckVersion);

        Assert.Single(fixture.VectorStore.Upserted);
        Assert.Null(fixture.SyncState.Get("44").ExtractionError);
        Assert.Single(fixture.Statuses.Indexed);
    }

    [Fact]
    public async Task DeleteAndMissingRows_RemoveChunksStateAndStatus()
    {
        var fixture = new Fixture(_ => TextFile(FileText));
        fixture.Sql.Links["44"] = "2019/Case 44.txt";
        fixture.Sql.Links["45"] = "2019/Case 45.txt";
        await fixture.ProcessAsync("44");
        await fixture.ProcessAsync("45");
        fixture.Sql.Links.Remove("45");

        await fixture.Pipeline.ProcessQueuedAsync(Mapping, WorkItem("44", "8", IngestionWorkOperation.Delete));
        var missingRow = await fixture.ProcessAsync("45");

        Assert.True(missingRow.Succeeded);
        Assert.Contains(("44", (string?)null, (string?)Scope), fixture.VectorStore.Deletes);
        Assert.Contains(("45", (string?)null, (string?)Scope), fixture.VectorStore.Deletes);
        Assert.False(fixture.SyncState.Contains("44"));
        Assert.False(fixture.SyncState.Contains("45"));
        Assert.Equal(["44", "45"], fixture.Statuses.Deleted);
    }

    [Fact]
    public async Task Upsert_RetriesWhenTheFileServerIsUnavailable()
    {
        var fixture = new Fixture(_ => new HttpResponseMessage(HttpStatusCode.ServiceUnavailable));
        fixture.Sql.Links["44"] = "2019/Case 44.txt";

        var result = await fixture.ProcessAsync("44");

        Assert.False(result.Succeeded);
        Assert.False(result.PermanentFailure);
        Assert.False(fixture.SyncState.Contains("44"));
    }

    [Fact]
    public async Task Upsert_FailsWhenTheMappingsFileSourceIsNotConfigured()
    {
        var fixture = new Fixture(_ => TextFile(FileText));
        fixture.Sql.Links["44"] = "2019/Case 44.txt";
        var mapping = new IngestionSourceMapping
        {
            TableName = Mapping.TableName,
            KeyColumn = Mapping.KeyColumn,
            SourceColumn = Mapping.SourceColumn,
            ContentKind = IngestionContentKind.FileLink,
            FileSource = "unknown",
            CitationLabelTemplate = Mapping.CitationLabelTemplate,
        };

        var result = await fixture.Pipeline.ProcessQueuedAsync(mapping, WorkItem("44", "7", IngestionWorkOperation.Upsert));

        Assert.True(result.PermanentFailure);
        Assert.Contains("'unknown' is not configured", result.Error);
        Assert.Empty(fixture.Handler.RequestedUrls);
    }

    [Theory]
    [InlineData("prices.csv", IngestionContentKind.Csv)]
    [InlineData("notes.txt", IngestionContentKind.Text)]
    public void HintFor_KeepsCsvStructureForCsvFiles(string fileName, IngestionContentKind expected) =>
        Assert.Equal(expected, FileLinkIngestionPipeline.HintFor(new FileDownloadResult(false, Encoding.UTF8.GetBytes("a,b\n1,2\n"), fileName, null, null)));

    private static IngestionWorkItem WorkItem(string key, string version, IngestionWorkOperation operation) => new()
    {
        MappingId = Mapping.TableName,
        SourceKey = key,
        SourceVersion = version,
        Operation = operation,
    };

    private static HttpResponseMessage TextFile(string text) => new(HttpStatusCode.OK)
    {
        Content = new ByteArrayContent(Encoding.UTF8.GetBytes(text)),
    };

    private static string Hash(string text) => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(text)));

    private sealed class Fixture
    {
        public Fixture(Func<HttpRequestMessage, HttpResponseMessage> respond)
        {
            Handler = new FileDownloaderTests.RoutingHandler(respond);
            var options = Options.Create(new IngestionOptions
            {
                FileMissingDeleteAfter = 2,
                FileSources = new(StringComparer.OrdinalIgnoreCase)
                {
                    ["legacy"] = new FileSourceOptions { BaseUrl = "https://legacy.example/files/", StripPrefixes = [@"\\fileserver\docs\"] },
                },
            });
            Pipeline = new FileLinkIngestionPipeline(
                Sql,
                TestDocumentParserResolver.Create(),
                new ChunkEmbedder(new TextChunker(200, 0), new FakeTextEmbedder(), VectorStore),
                SyncState,
                Statuses,
                new FileSourceRegistry(options),
                new FileDownloader(new FileDownloaderTests.SingleClientFactory(Handler), options),
                options,
                NullLogger<FileLinkIngestionPipeline>.Instance,
                Time);
        }

        public FakeSqlRepository Sql { get; } = new();
        public FakeSyncStateStore SyncState { get; } = new(Mapping);
        public RecordingStatusStore Statuses { get; } = new();
        public RecordingVectorStore VectorStore { get; } = new();
        public ManualTimeProvider Time { get; } = new();
        public FileDownloaderTests.RoutingHandler Handler { get; }
        public FileLinkIngestionPipeline Pipeline { get; }

        public Task<IngestionProcessingResult> ProcessAsync(string key, string version = "7") =>
            Pipeline.ProcessQueuedAsync(Mapping, WorkItem(key, version, IngestionWorkOperation.Upsert));
    }

    internal sealed class ManualTimeProvider : TimeProvider
    {
        private DateTimeOffset _now = new(2026, 11, 26, 12, 0, 0, TimeSpan.Zero);

        public override DateTimeOffset GetUtcNow() => _now;

        public void Advance(TimeSpan by) => _now += by;
    }

    internal sealed class FakeTextEmbedder : ITextEmbedder
    {
        public Task<IReadOnlyList<float[]>> EmbedAsync(IReadOnlyList<string> texts, CancellationToken cancellationToken = default) =>
            Task.FromResult<IReadOnlyList<float[]>>(texts.Select(_ => new[] { 0.1f, 0.2f }).ToArray());
    }

    internal sealed class RecordingVectorStore : IVectorStore
    {
        public List<ChunkMetadata> Upserted { get; } = [];
        public List<(string SourceKey, string? ExceptVersion, string? Scope)> Deletes { get; } = [];

        public Task<bool> CheckHealthAsync(CancellationToken cancellationToken = default) => Task.FromResult(true);

        public Task EnsureCollectionAsync(CancellationToken cancellationToken = default) => Task.CompletedTask;

        public Task UpsertAsync(IReadOnlyList<ChunkMetadata> chunks, IReadOnlyList<float[]> vectors, CancellationToken cancellationToken = default)
        {
            Upserted.AddRange(chunks);
            return Task.CompletedTask;
        }

        public Task DeleteBySourceAsync(string sourceKey, string? exceptVersion = null, CancellationToken cancellationToken = default, string? sourceScope = null, string? partKey = null, string? exceptReplacementToken = null)
        {
            Deletes.Add((sourceKey, exceptVersion, sourceScope));
            return Task.CompletedTask;
        }

        public Task<IReadOnlyList<VectorSearchResult>> SearchAsync(float[] queryVector, int topK, VectorSearchFilter? filter = null, CancellationToken cancellationToken = default) =>
            Task.FromResult<IReadOnlyList<VectorSearchResult>>([]);

        public Task DeleteCollectionAsync(CancellationToken cancellationToken = default) => Task.CompletedTask;
    }

    internal sealed class RecordingStatusStore : IDocumentIngestionStatusStore
    {
        public List<(string Key, string Version)> Indexed { get; } = [];
        public List<(string Key, string Error)> Failures { get; } = [];
        public List<string> Deleted { get; } = [];

        public Task<DocumentIngestionStatusCounts> GetCountsAsync(CancellationToken cancellationToken = default) => throw new NotSupportedException();

        public Task<IReadOnlyList<TableIngestionStatusCounts>> GetCountsByTableAsync(CancellationToken cancellationToken = default) =>
            throw new NotSupportedException();

        public Task<IReadOnlyList<DocumentIngestionStatus>> GetFailuresAsync(int maxCount = 100, CancellationToken cancellationToken = default) =>
            throw new NotSupportedException();

        public Task<IReadOnlyList<DocumentIngestionStatus>> GetRetryableFailuresAsync(string tableName, int maximumAttempts, int maxCount, CancellationToken cancellationToken = default) =>
            throw new NotSupportedException();

        public Task<DocumentIngestionStatus> RecordFailureAsync(string tableName, string documentKey, string sourceVersion, string error, int maximumAttempts, CancellationToken cancellationToken = default)
        {
            Failures.Add((documentKey, error));
            return Task.FromResult(new DocumentIngestionStatus
            {
                TableName = tableName,
                DocumentKey = documentKey,
                SourceVersion = sourceVersion,
                Status = DocumentIngestionStatusCode.Failed,
                Attempts = 1,
                LastError = error,
            });
        }

        public Task MarkIndexedAsync(string tableName, string documentKey, string sourceVersion, CancellationToken cancellationToken = default)
        {
            Indexed.Add((documentKey, sourceVersion));
            return Task.CompletedTask;
        }

        public Task DeleteAsync(string tableName, string documentKey, CancellationToken cancellationToken = default)
        {
            Deleted.Add(documentKey);
            return Task.CompletedTask;
        }

        public Task<bool> RetryAsync(string tableName, string documentKey, CancellationToken cancellationToken = default) => throw new NotSupportedException();
    }

    internal sealed class FakeSyncStateStore(IngestionSourceMapping mapping) : ISyncStateStore
    {
        private readonly Dictionary<(string Scope, string Table, string Key), UrlRowSyncState> _rows = [];

        private readonly string _scope = IngestionSourceIdentity.GetScope(mapping);

        public UrlRowSyncState Get(string key) => _rows[(_scope, mapping.TableName, key)];

        public bool Contains(string key) => _rows.ContainsKey((_scope, mapping.TableName, key));

        public Task<long?> GetLastChangeVersionAsync(string tableName, CancellationToken cancellationToken = default) => Task.FromResult<long?>(null);

        public Task SetLastChangeVersionAsync(string tableName, long version, CancellationToken cancellationToken = default) => Task.CompletedTask;

        public Task<UrlSyncState?> GetUrlStateAsync(string url, CancellationToken cancellationToken = default) => Task.FromResult<UrlSyncState?>(null);

        public Task SetUrlStateAsync(UrlSyncState state, CancellationToken cancellationToken = default) => Task.CompletedTask;

        public Task<UrlRowSyncState?> GetUrlRowStateAsync(string mappingScope, string tableName, string rowKey, CancellationToken cancellationToken = default) =>
            Task.FromResult(_rows.TryGetValue((mappingScope, tableName, rowKey), out var state) ? state : null);

        public Task SetUrlRowStateAsync(UrlRowSyncState state, CancellationToken cancellationToken = default)
        {
            _rows[(state.MappingScope, state.TableName, state.RowKey)] = state;
            return Task.CompletedTask;
        }

        public Task<IReadOnlyList<string>> GetUrlRowKeysCheckedBeforeAsync(string mappingScope, string tableName, DateTimeOffset checkedBeforeUtc, int maxCount, CancellationToken cancellationToken = default) =>
            throw new NotSupportedException();

        public Task DeleteUrlRowStateAsync(string mappingScope, string tableName, string rowKey, CancellationToken cancellationToken = default)
        {
            _rows.Remove((mappingScope, tableName, rowKey));
            return Task.CompletedTask;
        }

        public Task<bool> IsUrlUsedByOtherRowAsync(string mappingScope, string url, string excludingTableName, string excludingRowKey, CancellationToken cancellationToken = default) =>
            throw new NotSupportedException();

        public Task ClearAllAsync(CancellationToken cancellationToken = default) => throw new NotSupportedException();
    }

    internal sealed class FakeSqlRepository : ISqlRepository
    {
        public Dictionary<string, string?> Links { get; } = new(StringComparer.Ordinal);

        public Task<UrlRow?> GetUrlRowAsync(string tableName, string keyColumn, string sourceColumn, string key, CancellationToken cancellationToken = default) =>
            Task.FromResult(Links.TryGetValue(key, out var link) ? new UrlRow(key, link!) : null);

        public Task<OrderRecord?> GetOrderByIdAsync(int orderId, CancellationToken cancellationToken = default) => throw new NotSupportedException();

        public Task<IReadOnlyList<OrderRecord>> SearchOrdersByCustomerAsync(string customerName, CancellationToken cancellationToken = default) => throw new NotSupportedException();

        public Task<long> GetCurrentChangeVersionAsync(CancellationToken cancellationToken = default) => throw new NotSupportedException();

        public Task<long?> GetMinimumValidChangeVersionAsync(string tableName, CancellationToken cancellationToken = default) => throw new NotSupportedException();

        public Task<IReadOnlyList<string>> GetSnapshotKeysAsync(string tableName, string keyColumn, int pageSize, string? afterKey, CancellationToken cancellationToken = default) =>
            throw new NotSupportedException();

        public Task<IReadOnlyList<ChangedRow>> GetChangedRowsAsync(string tableName, string keyColumn, long lastVersion, long currentVersion, int pageSize, ChangedRow? after, CancellationToken cancellationToken = default) =>
            throw new NotSupportedException();

        public Task<IReadOnlyList<BlobRow>> GetBlobRowsAsync(string tableName, string keyColumn, string sourceColumn, IReadOnlyList<string> keys, CancellationToken cancellationToken = default) =>
            throw new NotSupportedException();

        public Task<IReadOnlyList<TextRow>> GetTextRowsAsync(string tableName, string keyColumn, string sourceColumn, IReadOnlyList<string> keys, CancellationToken cancellationToken = default) =>
            throw new NotSupportedException();

        public Task<IReadOnlyList<UrlRow>> GetUrlRowsAsync(string tableName, string keyColumn, string sourceColumn, CancellationToken cancellationToken = default) =>
            throw new NotSupportedException();

        public Task<IReadOnlyList<UrlRow>> GetUrlRowsPageAsync(string tableName, string keyColumn, string sourceColumn, int pageSize, string? afterKey, CancellationToken cancellationToken = default) =>
            throw new NotSupportedException();

        public Task<bool> TableExistsAsync(string tableName, CancellationToken cancellationToken = default) => throw new NotSupportedException();

        public Task<bool> ColumnExistsAsync(string tableName, string columnName, CancellationToken cancellationToken = default) => throw new NotSupportedException();
    }
}
