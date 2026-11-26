using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Runtime.CompilerServices;
using LocalRag.Data.Sql;
using LocalRag.Shared;
using LocalRag.SyncState;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Xunit;

namespace LocalRag.Ingestion.Worker.Tests;

public sealed class IngestionDetectorRunnerTests
{
    [Fact]
    public async Task RunOnceAsync_DefersDetectionUntilPendingCommandIsProcessed()
    {
        var commands = new IngestionQueueProcessorTests.TestPendingCommands { Pending = true };
        var sql = new FakeSqlRepository(currentVersion: 0, minimumValidVersion: 0, snapshotKeys: ["1"]);
        var queue = new FakeDetectionStore();
        var runner = CreateRunner(sql, queue, new FakeSyncStateStore(null),
            new IngestionOptions { ChangePageSize = 2, SnapshotRowsPerMinute = IngestionOptions.MaximumSnapshotRowsPerMinute },
            commands: commands);

        await runner.RunOnceAsync();
        Assert.Equal(0, sql.CurrentVersionCalls);

        commands.Pending = false;
        await runner.RunOnceAsync();
        Assert.True(sql.CurrentVersionCalls > 0);
    }

    [Fact]
    public async Task KeylessScan_SkipsIndexedValuesAndDeletesMissingAfterSuccessfulScan()
    {
        var current = new Dictionary<string, string?> { ["Text"] = "unchanged" };
        var changed = new Dictionary<string, string?> { ["Text"] = "new" };
        var oldScan = Guid.NewGuid();
        var store = new FakeKeylessStore();
        await store.SaveAsync("dbo.T", "old", "old", oldScan);
        var currentKey = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(JsonSerializer.Serialize(current))));
        var reader = new FakeKeylessReader([current, changed]);
        var indexed = new IndexedRecordScanStore(new Dictionary<string, string> { [currentKey] = "scan:" + currentKey });
        var queue = new FakeDetectionStore();
        var mapping = new IngestionSourceMapping
        {
            TableName = "dbo.T", SchemaName = "dbo", ObjectName = "T", KeyColumn = "__content_hash__",
            IsKeylessRecord = true, SourceColumn = "record", RecordColumns = ["Text"],
            ContentKind = IngestionContentKind.SqlRecord, CitationLabelTemplate = "{KeyValue}",
        };
        var runner = CreateRunner(new FakeSqlRepository(0, null), queue, new FakeSyncStateStore(null),
            new IngestionOptions { ChangePageSize = 2, SnapshotRowsPerMinute = IngestionOptions.MaximumSnapshotRowsPerMinute },
            mapping: mapping, scanStore: indexed, recordReader: reader, keylessStore: store);

        await runner.RunOnceAsync();

        var items = queue.Batches.SelectMany(batch => batch).ToArray();
        Assert.Single(items, item => item.Operation == IngestionWorkOperation.Upsert);
        Assert.Equal("old", Assert.Single(items, item => item.Operation == IngestionWorkOperation.Delete).SourceKey);
        Assert.Null(await store.GetAsync("dbo.T", "old"));
    }

    [Fact]
    public async Task KeylessScan_DoesNotReconcileDeletesAfterReadFailure()
    {
        var store = new FakeKeylessStore();
        await store.SaveAsync("dbo.T", "old", "old", Guid.NewGuid());
        var mapping = new IngestionSourceMapping
        {
            TableName = "dbo.T", SchemaName = "dbo", ObjectName = "T", KeyColumn = "__content_hash__",
            IsKeylessRecord = true, SourceColumn = "record", RecordColumns = ["Text"],
            ContentKind = IngestionContentKind.SqlRecord, CitationLabelTemplate = "{KeyValue}",
        };
        var queue = new FakeDetectionStore();
        var runner = CreateRunner(new FakeSqlRepository(0, null), queue, new FakeSyncStateStore(null),
            new IngestionOptions { ChangePageSize = 2, SnapshotRowsPerMinute = IngestionOptions.MaximumSnapshotRowsPerMinute },
            mapping: mapping, scanStore: new IndexedRecordScanStore([]),
            recordReader: new FakeKeylessReader([], fail: true), keylessStore: store);

        await Assert.ThrowsAsync<InvalidDataException>(() => runner.RunOnceAsync());
        Assert.Equal("old", await store.GetAsync("dbo.T", "old"));
        Assert.DoesNotContain(queue.Batches.SelectMany(batch => batch), item => item.Operation == IngestionWorkOperation.Delete);
    }

    [Fact]
    public async Task RunOnceAsync_FullScanQueuesRowsAndReconcilesDeletedKeys()
    {
        var sql = new FakeSqlRepository(currentVersion: 0, minimumValidVersion: null, snapshotKeys: ["1", "3"]);
        var queue = new FakeDetectionStore();
        var mapping = new IngestionSourceMapping
        {
            TableName = "Documents", SchemaName = "dbo", ObjectName = "Documents", KeyColumn = "Id", SourceColumn = "record",
            RecordColumns = ["Text"],
            ContentKind = IngestionContentKind.SqlRecord, CitationLabelTemplate = "{KeyValue}",
        };
        var runner = CreateRunner(sql, queue, new FakeSyncStateStore(null),
            new IngestionOptions { ChangePageSize = 2, SnapshotRowsPerMinute = IngestionOptions.MaximumSnapshotRowsPerMinute },
            mapping: mapping, scanStore: new FakeRecordScanStore(["1", "2"]),
            recordReader: new FakeKeylessReader([]));

        await runner.RunOnceAsync();

        var items = queue.Batches.SelectMany(batch => batch).ToArray();
        Assert.Equal(["1", "3"], items.Where(item => item.Operation == IngestionWorkOperation.Upsert).Select(item => item.SourceKey));
        Assert.Equal("2", Assert.Single(items, item => item.Operation == IngestionWorkOperation.Delete).SourceKey);
        Assert.All(items, item => Assert.Equal(IngestionDetectorRunner.FullScanVersion, item.SourceVersion));
        Assert.Equal(0, sql.CurrentVersionCalls);
    }

    [Fact]
    public async Task FullScan_DoesNotRequeueAnUnchangedIndexedRecord()
    {
        var record = new Dictionary<string, string?> { ["Text"] = "unchanged" };
        var version = "scan:" + Convert.ToHexString(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(record)));
        var queue = new FakeDetectionStore();
        var mapping = new IngestionSourceMapping
        {
            TableName = "dbo.T", SchemaName = "dbo", ObjectName = "T", KeyColumn = "Id",
            SourceColumn = "record", RecordColumns = ["Text"], ContentKind = IngestionContentKind.SqlRecord,
            CitationLabelTemplate = "{KeyValue}",
        };
        var runner = CreateRunner(new FakeSqlRepository(0, null, snapshotKeys: ["1"]), queue,
            new FakeSyncStateStore(null),
            new IngestionOptions { ChangePageSize = 2, SnapshotRowsPerMinute = IngestionOptions.MaximumSnapshotRowsPerMinute },
            mapping: mapping, scanStore: new IndexedRecordScanStore(new Dictionary<string, string> { ["1"] = version }),
            recordReader: new FakeKeylessReader([record]));

        await runner.RunOnceAsync();

        Assert.Empty(queue.Batches);
    }

    [Fact]
    public async Task FullScan_QueuesOversizedRecordsForExplicitPerRecordFailure()
    {
        var queue = new FakeDetectionStore();
        var mapping = new IngestionSourceMapping
        {
            TableName = "dbo.T", SchemaName = "dbo", ObjectName = "T", KeyColumn = "Id",
            SourceColumn = "record", RecordColumns = ["Text"], ContentKind = IngestionContentKind.SqlRecord,
            CitationLabelTemplate = "{KeyValue}",
        };
        var runner = CreateRunner(new FakeSqlRepository(0, null, snapshotKeys: ["1"]), queue,
            new FakeSyncStateStore(null),
            new IngestionOptions { ChangePageSize = 2, SnapshotRowsPerMinute = IngestionOptions.MaximumSnapshotRowsPerMinute },
            mapping: mapping, scanStore: new IndexedRecordScanStore([]), recordReader: new OversizedRecordReader());

        await runner.RunOnceAsync();

        Assert.Equal("1", Assert.Single(Assert.Single(queue.Batches)).SourceKey);
    }

    [Fact]
    public async Task RunOnceAsync_EnqueuesSnapshotAndCommitsFinalBatchWithWatermark()
    {
        var sql = new FakeSqlRepository(currentVersion: 12, minimumValidVersion: 5, snapshotKeys: ["1", "2", "3"]);
        var queue = new FakeDetectionStore();
        var runner = CreateRunner(sql, queue, new FakeSyncStateStore(null), new IngestionOptions
        {
            ChangePageSize = 2,
            SnapshotRowsPerMinute = IngestionOptions.MaximumSnapshotRowsPerMinute,
        });

        await runner.RunOnceAsync();

        Assert.Single(queue.Batches);
        Assert.Equal(new[] { "1", "2" }, queue.Batches[0].Select(item => item.SourceKey));
        Assert.Equal(new[] { "3" }, queue.FinalBatch.Select(item => item.SourceKey));
        Assert.All(queue.Batches.SelectMany(batch => batch).Concat(queue.FinalBatch), item =>
        {
            Assert.Equal("Documents", item.MappingId);
            Assert.Equal("12", item.SourceVersion);
            Assert.Equal(IngestionWorkOperation.Upsert, item.Operation);
        });
        Assert.Equal("Documents", queue.WatermarkTable);
        Assert.Equal(12, queue.Watermark);
        Assert.Equal(new[] { (2, (string?)null), (2, "2"), (2, "3") }, sql.SnapshotQueries);
    }

    [Fact]
    public async Task RunOnceAsync_EnqueuesChangeOperationsAndCommitsCapturedVersion()
    {
        var sql = new FakeSqlRepository(
            currentVersion: 20,
            minimumValidVersion: 1,
            changes: [new ChangedRow("gone", 16, "D"), new ChangedRow("new", 18, "I"), new ChangedRow("updated", 20, "U")]);
        var queue = new FakeDetectionStore();
        var runner = CreateRunner(sql, queue, new FakeSyncStateStore(15), new IngestionOptions { ChangePageSize = 2 });

        await runner.RunOnceAsync();

        Assert.Single(queue.Batches);
        Assert.Equal(new[] { "gone", "new" }, queue.Batches[0].Select(item => item.SourceKey));
        Assert.Equal(new[] { "updated" }, queue.FinalBatch.Select(item => item.SourceKey));
        Assert.Equal(IngestionWorkOperation.Delete, queue.Batches[0][0].Operation);
        Assert.Equal(IngestionWorkOperation.Upsert, queue.Batches[0][1].Operation);
        Assert.Equal("20", Assert.Single(queue.FinalBatch).SourceVersion);
        Assert.Equal(20, queue.Watermark);
    }

    [Fact]
    public async Task RunOnceAsync_QueuesOnlyDueUrlRowsWithinCycleLimit()
    {
        var recentUrl = "https://example.test/recent";
        var secondRecentUrl = "https://example.test/second-recent";
        var dueUrl = "https://example.test/due";
        var sql = new FakeSqlRepository(
            currentVersion: 0,
            minimumValidVersion: 0,
            urlRows: [
                new UrlRow("a-key", recentUrl),
                new UrlRow("b-key", secondRecentUrl),
                new UrlRow("c-key", dueUrl),
                new UrlRow("d-key", "https://example.test/later"),
            ]);
        var mapping = CreateUrlMapping();
        var states = new[]
        {
            CreateRowState(mapping, "a-key", recentUrl, DateTimeOffset.UtcNow),
            CreateRowState(mapping, "b-key", secondRecentUrl, DateTimeOffset.UtcNow),
        };
        var queue = new FakeDetectionStore();
        var runner = CreateRunner(
            sql,
            queue,
            new FakeSyncStateStore(null, states),
            new IngestionOptions { ChangePageSize = 2, UrlMaxChecksPerCycle = 1 },
            mapping: mapping);

        await runner.RunOnceAsync();

        var item = Assert.Single(Assert.Single(queue.Batches));
        Assert.Equal("Documents", item.MappingId);
        Assert.Equal("c-key", item.SourceKey);
        Assert.Equal(Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(dueUrl))), item.SourceVersion);
        Assert.Equal(IngestionWorkOperation.Upsert, item.Operation);
        Assert.Null(queue.WatermarkTable);
        Assert.Equal(new[] { (2, (string?)null), (2, "b-key") }, sql.UrlPageQueries);
    }

    [Fact]
    public async Task RunOnceAsync_QueuesRecentlyCheckedRowWhenItsUrlChanged()
    {
        var newUrl = "https://example.test/new";
        var sql = new FakeSqlRepository(
            currentVersion: 0,
            minimumValidVersion: 0,
            urlRows: [new UrlRow("a-key", newUrl)]);
        var mapping = CreateUrlMapping();
        var states = new[] { CreateRowState(mapping, "a-key", "https://example.test/old", DateTimeOffset.UtcNow) };
        var queue = new FakeDetectionStore();
        var runner = CreateRunner(
            sql,
            queue,
            new FakeSyncStateStore(null, states),
            new IngestionOptions { UrlRecheckInterval = TimeSpan.FromHours(1) },
            mapping: mapping);

        await runner.RunOnceAsync();

        var item = Assert.Single(Assert.Single(queue.Batches));
        Assert.Equal("a-key", item.SourceKey);
        Assert.Equal(Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(newUrl))), item.SourceVersion);
    }

    [Fact]
    public async Task RunOnceAsync_QueuesRechecksForLinkedFilesNotCheckedWithinTheInterval()
    {
        var mapping = new IngestionSourceMapping
        {
            TableName = "CaseFiles",
            KeyColumn = "CaseId",
            SourceColumn = "FilePath",
            ContentKind = IngestionContentKind.FileLink,
            FileSource = "legacy",
            CitationLabelTemplate = "Case #{KeyValue}",
        };
        var states = new[]
        {
            CreateRowState(mapping, "stale", "https://legacy.example/files/a.pdf", DateTimeOffset.UtcNow.AddDays(-2)),
            CreateRowState(mapping, "fresh", "https://legacy.example/files/b.pdf", DateTimeOffset.UtcNow),
        };
        var sql = new FakeSqlRepository(currentVersion: 12, minimumValidVersion: 5);
        var queue = new FakeDetectionStore();
        var runner = CreateRunner(sql, queue, new FakeSyncStateStore(12, states), new IngestionOptions(), mapping: mapping);

        await runner.RunOnceAsync();

        var item = Assert.Single(Assert.Single(queue.Batches));
        Assert.Equal("stale", item.SourceKey);
        Assert.StartsWith(IngestionDetectorRunner.FileRecheckVersionPrefix, item.SourceVersion);
        Assert.Equal(IngestionWorkOperation.Upsert, item.Operation);
        Assert.Equal(1, sql.CurrentVersionCalls);
    }

    [Fact]
    public async Task RunOnceAsync_QueuesDueRecordFilesWithoutAChangeTrackedRowUpdate()
    {
        var mapping = new IngestionSourceMapping
        {
            TableName = "CaseFiles", KeyColumn = "CaseId", SourceColumn = "record",
            ContentKind = IngestionContentKind.SqlRecord, CitationLabelTemplate = "{KeyValue}",
            RecordColumns = ["Title"], RecordFileColumns = [new() { Column = "File", FileSource = "legacy" }],
        };
        var states = new SqlRecordFilePartsTests.PartStates();
        await states.SaveAsync(new SqlRecordFileState
        {
            MappingScope = IngestionSourceIdentity.GetScope(mapping), TableName = mapping.TableName,
            RowKey = "stale", PartKey = "file:File", Url = "https://example.test/a",
            LastCheckedUtc = DateTimeOffset.UtcNow.AddDays(-2),
        });
        await states.SaveAsync(new SqlRecordFileState
        {
            MappingScope = IngestionSourceIdentity.GetScope(mapping), TableName = mapping.TableName,
            RowKey = "fresh", PartKey = "file:File", Url = "https://example.test/b",
            LastCheckedUtc = DateTimeOffset.UtcNow,
        });
        var queue = new FakeDetectionStore();
        var runner = CreateRunner(new FakeSqlRepository(currentVersion: 12, minimumValidVersion: 5),
            queue, new FakeSyncStateStore(12), new IngestionOptions(), mapping: mapping, recordFileStates: states);

        await runner.RunOnceAsync();

        var item = Assert.Single(Assert.Single(queue.Batches));
        Assert.Equal("stale", item.SourceKey);
        Assert.StartsWith(IngestionDetectorRunner.FileRecheckVersionPrefix, item.SourceVersion);
    }

    [Fact]
    public async Task RunOnceAsync_SplitsLargeRecheckSetsIntoQueueSizedBatches()
    {
        var mapping = new IngestionSourceMapping
        {
            TableName = "CaseFiles",
            KeyColumn = "CaseId",
            SourceColumn = "FilePath",
            ContentKind = IngestionContentKind.FileLink,
            FileSource = "legacy",
            CitationLabelTemplate = "Case #{KeyValue}",
        };
        var states = Enumerable.Range(1, 1200)
            .Select(key => CreateRowState(mapping, key.ToString("D4"), $"https://legacy.example/files/{key}.pdf", DateTimeOffset.UtcNow.AddDays(-2)))
            .ToArray();
        var queue = new FakeDetectionStore();
        var runner = CreateRunner(
            new FakeSqlRepository(currentVersion: 12, minimumValidVersion: 5),
            queue,
            new FakeSyncStateStore(12, states),
            new IngestionOptions { UrlMaxChecksPerCycle = IngestionOptions.MaximumUrlChecksPerCycle },
            mapping: mapping);

        await runner.RunOnceAsync();

        Assert.Equal([500, 500], queue.Batches.Select(batch => batch.Count));
    }

    [Fact]
    public async Task RunOnceAsync_DoesNotQuerySqlWhenAnotherDetectorOwnsLease()
    {
        var sql = new FakeSqlRepository(currentVersion: 0, minimumValidVersion: 0);
        var runner = CreateRunner(sql, new FakeDetectionStore(), new FakeSyncStateStore(null), new IngestionOptions(), lockAcquired: false);

        await runner.RunOnceAsync();

        Assert.Empty(sql.SnapshotQueries);
        Assert.Empty(sql.ChangeQueries);
        Assert.Equal(0, sql.CurrentVersionCalls);
    }

    private static IngestionSourceMapping CreateUrlMapping() => new()
    {
        TableName = "Documents",
        KeyColumn = "Id",
        SourceColumn = "Url",
        ContentKind = IngestionContentKind.Url,
        CitationLabelTemplate = "Document #{KeyValue}",
    };

    private static UrlRowSyncState CreateRowState(
        IngestionSourceMapping mapping,
        string rowKey,
        string url,
        DateTimeOffset lastCheckedUtc) => new()
        {
            MappingScope = IngestionSourceIdentity.GetScope(mapping),
            TableName = mapping.TableName,
            RowKey = rowKey,
            Url = url,
            LastCheckedUtc = lastCheckedUtc,
        };

    private static IngestionDetectorRunner CreateRunner(
        FakeSqlRepository sql,
        FakeDetectionStore detectionStore,
        FakeSyncStateStore syncState,
        IngestionOptions options,
        bool lockAcquired = true,
        IngestionSourceMapping? mapping = null,
        ISqlRecordScanStore? scanStore = null,
        ISqlRecordReader? recordReader = null,
        ISqlKeylessRecordStore? keylessStore = null,
        IPendingCommandStore? commands = null,
        ISqlRecordFileStateStore? recordFileStates = null) => new(
            new FakeSourceProvider(mapping),
            sql,
            syncState,
            new FakeDetectorLock(lockAcquired, detectionStore),
            Options.Create(options),
            NullLogger<IngestionDetectorRunner>.Instance,
            scanStore,
            recordReader: recordReader,
            keylessStore: keylessStore,
            commands: commands,
            recordFileStates: recordFileStates);

    private sealed class IndexedRecordScanStore(Dictionary<string, string> versions) : ISqlRecordScanStore
    {
        public Task<string?> GetIndexedVersionAsync(string table, string key, CancellationToken cancellationToken = default) =>
            Task.FromResult(versions.GetValueOrDefault(key));

        public Task<IReadOnlyList<string>> GetKnownKeysAsync(
            string table, string? afterKey, int pageSize, CancellationToken cancellationToken = default) =>
            Task.FromResult<IReadOnlyList<string>>([]);
    }

    private sealed class OversizedRecordReader : ISqlRecordReader
    {
        public Task ValidateFileColumnsAsync(string schema, string table, IReadOnlyList<string> columns, CancellationToken cancellationToken = default) =>
            Task.CompletedTask;

        public Task<IReadOnlyDictionary<string, string?>?> ReadAsync(
            string schema, string table, IReadOnlyDictionary<string, string> keyValues,
            IReadOnlyList<string> columns, CancellationToken cancellationToken = default) =>
            throw new InvalidDataException("Too large.");

        public IAsyncEnumerable<IReadOnlyDictionary<string, string?>> ScanKeylessAsync(
            string schema, string table, IReadOnlyList<string> columns, CancellationToken cancellationToken = default) =>
            throw new NotSupportedException();
    }

    private sealed class FakeKeylessReader(IReadOnlyList<Dictionary<string, string?>> records, bool fail = false) : ISqlRecordReader
    {
        public Task ValidateFileColumnsAsync(string schema, string table, IReadOnlyList<string> columns, CancellationToken cancellationToken = default) =>
            Task.CompletedTask;

        public Task<IReadOnlyDictionary<string, string?>?> ReadAsync(
            string schema, string table, IReadOnlyDictionary<string, string> keyValues,
            IReadOnlyList<string> columns, CancellationToken cancellationToken = default) =>
            Task.FromResult<IReadOnlyDictionary<string, string?>?>(records.FirstOrDefault());

        public async IAsyncEnumerable<IReadOnlyDictionary<string, string?>> ScanKeylessAsync(
            string schema, string table, IReadOnlyList<string> columns,
            [EnumeratorCancellation] CancellationToken cancellationToken = default)
        {
            await Task.Yield();
            foreach (var record in records)
            {
                cancellationToken.ThrowIfCancellationRequested();
                yield return record;
            }

            if (fail)
            {
                throw new InvalidDataException("Test scan failure.");
            }
        }
    }

    private sealed class FakeKeylessStore : ISqlKeylessRecordStore
    {
        private readonly Dictionary<string, (string Payload, Guid ScanId)> _records = [];

        public Task SaveAsync(string table, string key, string payload, Guid scanId, CancellationToken cancellationToken = default)
        {
            _records[key] = (payload, scanId);
            return Task.CompletedTask;
        }

        public Task<string?> GetAsync(string table, string key, CancellationToken cancellationToken = default) =>
            Task.FromResult(_records.TryGetValue(key, out var value) ? value.Payload : null);

        public Task<IReadOnlyList<string>> GetMissingKeysAsync(
            string table, Guid scanId, string? after, int pageSize, CancellationToken cancellationToken = default) =>
            Task.FromResult<IReadOnlyList<string>>(_records.Where(item => item.Value.ScanId != scanId &&
                    (after is null || string.CompareOrdinal(item.Key, after) > 0))
                .OrderBy(item => item.Key, StringComparer.Ordinal).Take(pageSize).Select(item => item.Key).ToArray());

        public Task RemoveMissingAsync(string table, Guid scanId, IReadOnlyList<string> keys, CancellationToken cancellationToken = default)
        {
            foreach (var key in keys)
            {
                if (_records.TryGetValue(key, out var value) && value.ScanId != scanId)
                {
                    _records.Remove(key);
                }
            }

            return Task.CompletedTask;
        }
    }

    private sealed class FakeRecordScanStore(string[] keys) : ISqlRecordScanStore
    {
        public Task<string?> GetIndexedVersionAsync(string table, string key, CancellationToken cancellationToken = default) =>
            Task.FromResult<string?>(null);

        public Task<IReadOnlyList<string>> GetKnownKeysAsync(
            string table, string? afterKey, int pageSize, CancellationToken cancellationToken = default) =>
            Task.FromResult<IReadOnlyList<string>>(keys
                .Where(key => afterKey is null || string.CompareOrdinal(key, afterKey) > 0)
                .OrderBy(key => key, StringComparer.Ordinal).Take(pageSize).ToArray());
    }

    private sealed class FakeSourceProvider(IngestionSourceMapping? mapping) : IIngestionSourceProvider
    {
        public Task<IReadOnlyList<IngestionSourceMapping>> GetSourcesAsync(CancellationToken cancellationToken = default) =>
            Task.FromResult<IReadOnlyList<IngestionSourceMapping>>(
            [mapping ?? new IngestionSourceMapping
            {
                TableName = "Documents",
                KeyColumn = "Id",
                SourceColumn = "Content",
                ContentKind = IngestionContentKind.PdfBlob,
                CitationLabelTemplate = "Document #{KeyValue}",
            }]);
    }

    private sealed class FakeDetectorLock(bool acquired, FakeDetectionStore store) : IIngestionDetectorLock
    {
        public Task<IIngestionDetectionStore?> TryAcquireAsync(CancellationToken cancellationToken = default) =>
            Task.FromResult<IIngestionDetectionStore?>(acquired ? store : null);
    }

    private sealed class FakeDetectionStore : IIngestionDetectionStore
    {
        public ValueTask DisposeAsync() => ValueTask.CompletedTask;

        public List<IReadOnlyList<DetectedIngestionWorkItem>> Batches { get; } = [];
        public IReadOnlyList<DetectedIngestionWorkItem> FinalBatch { get; private set; } = [];
        public string? WatermarkTable { get; private set; }
        public long? Watermark { get; private set; }

        public Task EnqueueBatchAsync(
            IReadOnlyList<DetectedIngestionWorkItem> items,
            CancellationToken cancellationToken = default)
        {
            Batches.Add(items.ToArray());
            return Task.CompletedTask;
        }

        public Task EnqueueBatchAndSetWatermarkAsync(
            IReadOnlyList<DetectedIngestionWorkItem> items,
            string tableName,
            long watermark,
            CancellationToken cancellationToken = default)
        {
            FinalBatch = items.ToArray();
            WatermarkTable = tableName;
            Watermark = watermark;
            return Task.CompletedTask;
        }
    }

    private sealed class FakeSyncStateStore(
        long? storedVersion,
        IReadOnlyList<UrlRowSyncState>? rowStates = null) : ISyncStateStore
    {
        private readonly IReadOnlyList<UrlRowSyncState> _rowStates = rowStates ?? [];

        public Task<long?> GetLastChangeVersionAsync(string tableName, CancellationToken cancellationToken = default) =>
            Task.FromResult(storedVersion);

        public Task SetLastChangeVersionAsync(string tableName, long version, CancellationToken cancellationToken = default) =>
            Task.CompletedTask;

        public Task<UrlSyncState?> GetUrlStateAsync(string url, CancellationToken cancellationToken = default) =>
            Task.FromResult<UrlSyncState?>(null);

        public Task SetUrlStateAsync(UrlSyncState state, CancellationToken cancellationToken = default) =>
            Task.CompletedTask;

        public Task<UrlRowSyncState?> GetUrlRowStateAsync(
            string mappingScope,
            string tableName,
            string rowKey,
            CancellationToken cancellationToken = default) =>
            Task.FromResult(_rowStates.FirstOrDefault(state =>
                state.MappingScope == mappingScope && state.TableName == tableName && state.RowKey == rowKey));

        public Task SetUrlRowStateAsync(UrlRowSyncState state, CancellationToken cancellationToken = default) =>
            Task.CompletedTask;

        public Task<IReadOnlyList<string>> GetUrlRowKeysCheckedBeforeAsync(
            string mappingScope,
            string tableName,
            DateTimeOffset checkedBeforeUtc,
            int maxCount,
            CancellationToken cancellationToken = default) =>
            Task.FromResult<IReadOnlyList<string>>(_rowStates
                .Where(state => state.MappingScope == mappingScope && state.TableName == tableName &&
                    (state.LastCheckedUtc is null || state.LastCheckedUtc < checkedBeforeUtc))
                .OrderBy(state => state.LastCheckedUtc)
                .Select(state => state.RowKey)
                .Take(maxCount)
                .ToList());

        public Task DeleteUrlRowStateAsync(
            string mappingScope,
            string tableName,
            string rowKey,
            CancellationToken cancellationToken = default) =>
            Task.CompletedTask;

        public Task<bool> IsUrlUsedByOtherRowAsync(
            string mappingScope,
            string url,
            string excludingTableName,
            string excludingRowKey,
            CancellationToken cancellationToken = default) =>
            Task.FromResult(false);

        public Task ClearAllAsync(CancellationToken cancellationToken = default) => Task.CompletedTask;
    }

    private sealed class FakeSqlRepository(
        long currentVersion,
        long? minimumValidVersion,
        ChangedRow[]? changes = null,
        string[]? snapshotKeys = null,
        UrlRow[]? urlRows = null) : ISqlRepository
    {
        private readonly ChangedRow[] _changes = changes ?? [];
        private readonly string[] _snapshotKeys = snapshotKeys ?? [];
        private readonly UrlRow[] _urlRows = urlRows ?? [];

        public int CurrentVersionCalls { get; private set; }
        public List<(int PageSize, string? AfterKey)> SnapshotQueries { get; } = [];
        public List<(int PageSize, ChangedRow? After)> ChangeQueries { get; } = [];
        public List<(int PageSize, string? AfterKey)> UrlPageQueries { get; } = [];

        public Task<long> GetCurrentChangeVersionAsync(CancellationToken cancellationToken = default)
        {
            CurrentVersionCalls++;
            return Task.FromResult(currentVersion);
        }

        public Task<long?> GetMinimumValidChangeVersionAsync(string tableName, CancellationToken cancellationToken = default) =>
            Task.FromResult(minimumValidVersion);

        public Task<IReadOnlyList<string>> GetSnapshotKeysAsync(
            string tableName,
            string keyColumn,
            int pageSize,
            string? afterKey,
            CancellationToken cancellationToken = default)
        {
            SnapshotQueries.Add((pageSize, afterKey));
            return Task.FromResult<IReadOnlyList<string>>(_snapshotKeys
                .Where(key => afterKey is null || string.CompareOrdinal(key, afterKey) > 0)
                .OrderBy(key => key, StringComparer.Ordinal)
                .Take(pageSize)
                .ToArray());
        }

        public Task<IReadOnlyList<ChangedRow>> GetChangedRowsAsync(
            string tableName,
            string keyColumn,
            long lastVersion,
            long upperVersion,
            int pageSize,
            ChangedRow? after,
            CancellationToken cancellationToken = default)
        {
            ChangeQueries.Add((pageSize, after));
            return Task.FromResult<IReadOnlyList<ChangedRow>>(_changes
                .Where(change => change.Version > lastVersion && change.Version <= upperVersion)
                .Where(change => after is null || change.Version > after.Version ||
                    (change.Version == after.Version && string.CompareOrdinal(change.Key, after.Key) > 0))
                .OrderBy(change => change.Version)
                .ThenBy(change => change.Key, StringComparer.Ordinal)
                .Take(pageSize)
                .ToArray());
        }

        public Task<IReadOnlyList<BlobRow>> GetBlobRowsAsync(
            string tableName,
            string keyColumn,
            string sourceColumn,
            IReadOnlyList<string> keys,
            CancellationToken cancellationToken = default) =>
            Task.FromResult<IReadOnlyList<BlobRow>>(Array.Empty<BlobRow>());
        public Task<IReadOnlyList<TextRow>> GetTextRowsAsync(
            string tableName, string keyColumn, string sourceColumn, IReadOnlyList<string> keys, CancellationToken cancellationToken = default) =>
            Task.FromResult<IReadOnlyList<TextRow>>(sourceColumn == keyColumn
                ? keys.Where(key => _snapshotKeys.Contains(key)).Select(key => new TextRow(key, key)).ToArray()
                : []);


        public Task<IReadOnlyList<UrlRow>> GetUrlRowsAsync(
            string tableName,
            string keyColumn,
            string sourceColumn,
            CancellationToken cancellationToken = default) =>
            Task.FromResult<IReadOnlyList<UrlRow>>(_urlRows);

        public Task<IReadOnlyList<UrlRow>> GetUrlRowsPageAsync(
            string tableName,
            string keyColumn,
            string sourceColumn,
            int pageSize,
            string? afterKey,
            CancellationToken cancellationToken = default)
        {
            UrlPageQueries.Add((pageSize, afterKey));
            return Task.FromResult<IReadOnlyList<UrlRow>>(_urlRows
                .Where(row => afterKey is null || string.CompareOrdinal(row.Key, afterKey) > 0)
                .OrderBy(row => row.Key, StringComparer.Ordinal)
                .Take(pageSize)
                .ToArray());
        }

        public Task<UrlRow?> GetUrlRowAsync(
            string tableName,
            string keyColumn,
            string sourceColumn,
            string key,
            CancellationToken cancellationToken = default) =>
            Task.FromResult(_urlRows.SingleOrDefault(row => string.Equals(row.Key, key, StringComparison.Ordinal)));

        public Task<OrderRecord?> GetOrderByIdAsync(int orderId, CancellationToken cancellationToken = default) =>
            Task.FromResult<OrderRecord?>(null);

        public Task<IReadOnlyList<OrderRecord>> SearchOrdersByCustomerAsync(
            string customerName,
            CancellationToken cancellationToken = default) =>
            Task.FromResult<IReadOnlyList<OrderRecord>>(Array.Empty<OrderRecord>());

        public Task<bool> TableExistsAsync(string tableName, CancellationToken cancellationToken = default) =>
            Task.FromResult(false);

        public Task<bool> ColumnExistsAsync(string tableName, string columnName, CancellationToken cancellationToken = default) =>
            Task.FromResult(false);
    }
}
