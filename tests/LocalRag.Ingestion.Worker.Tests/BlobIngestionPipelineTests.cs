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

public sealed class BlobIngestionPipelineTests
{
    [Fact]
    public async Task SqlRecordPipeline_IndexesMultipleColumnsAsOneRecord()
    {
        var source = new FakeRecordReader(new Dictionary<string, string?>
        {
            ["Title"] = "<b>Steel frame</b>",
            ["Details"] = "Lightweight bicycle",
            ["Empty"] = null,
        });
        var vectors = new FakeVectorStore();
        var statuses = new FakeDocumentIngestionStatusStore();
        var pipeline = new SqlRecordIngestionPipeline(
            source, new HtmlDocumentParser(),
            new ChunkEmbedder(new TextChunker(), new FakeTextEmbedder(), vectors), statuses);
        var mapping = CreateRecordMapping();

        var result = await pipeline.ProcessQueuedAsync(mapping, new IngestionWorkItem
        {
            MappingId = mapping.TableName,
            SourceKey = "7",
            SourceVersion = "1",
            Operation = IngestionWorkOperation.Upsert,
        });

        Assert.True(result.Succeeded);
        var chunk = Assert.Single(vectors.UpsertedChunks);
        Assert.Contains("Title: Steel frame", chunk.Text);
        Assert.Contains("Details: Lightweight bicycle", chunk.Text);
        Assert.DoesNotContain("<b>", chunk.Text);
        Assert.Equal("record", chunk.PartKey);
        Assert.Equal("7", source.LastKey);
        Assert.Equal(DocumentIngestionStatusCode.Indexed, Assert.Single(statuses.Statuses).Status);
    }

    [Fact]
    public async Task SqlRecordPipeline_EmbedsRenderedHeaderAndStoresSelectedMetadata()
    {
        var source = new FakeRecordReader(new Dictionary<string, string?>
        {
            ["Title"] = "Land dispute",
            ["CaseNumber"] = "2019/44",
            ["Body"] = "The court dismissed the claim.",
        });
        var vectors = new FakeVectorStore();
        var textEmbedder = new RecordingTextEmbedder();
        var pipeline = new SqlRecordIngestionPipeline(
            source, new HtmlDocumentParser(),
            new ChunkEmbedder(new TextChunker(), textEmbedder, vectors),
            new FakeDocumentIngestionStatusStore());
        var mapping = new IngestionSourceMapping
        {
            TableName = "dbo.Cases",
            SchemaName = "dbo",
            ObjectName = "Cases",
            KeyColumn = "Id",
            SourceColumn = "record",
            RecordColumns = ["Body"],
            RecordMetadataColumns = ["CaseNumber", "Title"],
            RecordHeaderTemplate = "Case {CaseNumber} - {Title}",
            ContentKind = IngestionContentKind.SqlRecord,
            CitationLabelTemplate = "{Title} #{KeyValue}",
        };

        var result = await pipeline.ProcessQueuedAsync(mapping, new IngestionWorkItem
        {
            MappingId = mapping.TableName,
            SourceKey = "44",
            SourceVersion = "1",
            Operation = IngestionWorkOperation.Upsert,
        });

        Assert.True(result.Succeeded);
        var chunk = Assert.Single(vectors.UpsertedChunks);
        Assert.Equal("Body: The court dismissed the claim.", chunk.Text);
        Assert.Equal("Land dispute #44", chunk.Label);
        Assert.Equal(new Dictionary<string, string>
        {
            ["CaseNumber"] = "2019/44",
            ["Title"] = "Land dispute",
        }, chunk.Record);
        Assert.Equal(["Case 2019/44 - Land dispute\nBody: The court dismissed the claim."], textEmbedder.Texts);
        Assert.Equal(["Body", "CaseNumber", "Title"], source.LastColumns);
    }

    [Fact]
    public async Task SqlRecordPipeline_RejectsOversizedRecordMetadataBeforeEmbedding()
    {
        var source = new FakeRecordReader(new Dictionary<string, string?>
        {
            ["Title"] = "Body text",
            ["Metadata"] = new string('x', ChunkMetadata.MaximumRecordMetadataBytes),
        });
        var vectors = new FakeVectorStore();
        var textEmbedder = new RecordingTextEmbedder();
        var pipeline = new SqlRecordIngestionPipeline(
            source, new HtmlDocumentParser(),
            new ChunkEmbedder(new TextChunker(), textEmbedder, vectors),
            new FakeDocumentIngestionStatusStore());
        var mapping = new IngestionSourceMapping
        {
            TableName = "dbo.Cases",
            SchemaName = "dbo",
            ObjectName = "Cases",
            KeyColumn = "Id",
            SourceColumn = "record",
            RecordColumns = ["Title"],
            RecordMetadataColumns = ["Metadata"],
            ContentKind = IngestionContentKind.SqlRecord,
            CitationLabelTemplate = "{KeyValue}",
        };

        var exception = await Assert.ThrowsAsync<InvalidDataException>(() => pipeline.ProcessQueuedAsync(mapping, new IngestionWorkItem
        {
            MappingId = mapping.TableName,
            SourceKey = "44",
            SourceVersion = "1",
            Operation = IngestionWorkOperation.Upsert,
        }));

        Assert.Contains("record metadata", exception.Message, StringComparison.OrdinalIgnoreCase);
        Assert.Empty(vectors.UpsertedChunks);
        Assert.Empty(textEmbedder.Texts);
    }

    [Fact]
    public async Task SqlRecordPipeline_RemovesVectorsWhenRowDisappears()
    {
        var vectors = new FakeVectorStore();
        var pipeline = new SqlRecordIngestionPipeline(
            new FakeRecordReader(null), new HtmlDocumentParser(),
            new ChunkEmbedder(new TextChunker(), new FakeTextEmbedder(), vectors),
            new FakeDocumentIngestionStatusStore());
        var mapping = CreateRecordMapping();

        var result = await pipeline.ProcessQueuedAsync(mapping, new IngestionWorkItem
        {
            MappingId = mapping.TableName,
            SourceKey = "7",
            SourceVersion = "2",
            Operation = IngestionWorkOperation.Upsert,
        });

        Assert.True(result.Succeeded);
        Assert.Equal(("7", (string?)null), Assert.Single(vectors.Deletions));
        Assert.Equal(IngestionSourceIdentity.GetScope(mapping), Assert.Single(vectors.DeletionScopes));
    }

    private sealed class RecordingTextEmbedder : ITextEmbedder
    {
        public List<string> Texts { get; } = [];

        public Task<IReadOnlyList<float[]>> EmbedAsync(IReadOnlyList<string> texts, CancellationToken cancellationToken = default)
        {
            Texts.AddRange(texts);
            return Task.FromResult<IReadOnlyList<float[]>>(texts.Select(_ => new[] { 0.1f, 0.2f }).ToArray());
        }
    }

    [Fact]
    public async Task SqlRecordPipeline_ReadsEachComponentOfCompositeKey()
    {
        var reader = new FakeRecordReader(new Dictionary<string, string?>
        {
            ["Title"] = "Example", ["Details"] = null, ["Empty"] = null,
        });
        var pipeline = new SqlRecordIngestionPipeline(
            reader, new HtmlDocumentParser(),
            new ChunkEmbedder(new TextChunker(), new FakeTextEmbedder(), new FakeVectorStore()),
            new FakeDocumentIngestionStatusStore());
        var mapping = new IngestionSourceMapping
        {
            TableName = "dbo.Example", SchemaName = "dbo", ObjectName = "Example",
            KeyColumn = "Id", RecordKeyColumns = ["Id", "Tenant"], SourceColumn = "record",
            RecordColumns = ["Title", "Details", "Empty"], ContentKind = IngestionContentKind.SqlRecord,
            CitationLabelTemplate = "{KeyValue}",
        };
        var key = SqlCompositeKey.Encode(["7", "tenant]two"]);

        await pipeline.ProcessQueuedAsync(mapping, new IngestionWorkItem
        {
            MappingId = mapping.TableName, SourceKey = key, SourceVersion = "1",
            Operation = IngestionWorkOperation.Upsert,
        });

        Assert.Equal("7", reader.LastKeyValues!["Id"]);
        Assert.Equal("tenant]two", reader.LastKeyValues["Tenant"]);
    }

    [Fact]
    public async Task SqlRecordPipeline_FullScanSkipsUnchangedRowsAndIndexesChangedRows()
    {
        var values = new Dictionary<string, string?>
        {
            ["Title"] = "One",
            ["Details"] = "Original",
            ["Empty"] = null,
            ["Metadata"] = "Original metadata",
        };
        var vectors = new FakeVectorStore();
        var statuses = new FakeDocumentIngestionStatusStore();
        var pipeline = new SqlRecordIngestionPipeline(
            new FakeRecordReader(values), new HtmlDocumentParser(),
            new ChunkEmbedder(new TextChunker(), new FakeTextEmbedder(), vectors),
            statuses, new FakeRecordScanStore(statuses));
        var mapping = new IngestionSourceMapping
        {
            TableName = "dbo.Example",
            SchemaName = "dbo",
            ObjectName = "Example",
            KeyColumn = "Id",
            SourceColumn = "record",
            RecordColumns = ["Title", "Details", "Empty"],
            RecordMetadataColumns = ["Metadata"],
            ContentKind = IngestionContentKind.SqlRecord,
            CitationLabelTemplate = "{TableName} #{KeyValue}",
        };
        var work = new IngestionWorkItem
        {
            MappingId = mapping.TableName, SourceKey = "7",
            SourceVersion = IngestionDetectorRunner.FullScanVersion, Operation = IngestionWorkOperation.Upsert,
        };

        await pipeline.ProcessQueuedAsync(mapping, work);
        await pipeline.ProcessQueuedAsync(mapping, work);
        Assert.Single(vectors.UpsertedChunks);
        values["Details"] = "Updated";
        await pipeline.ProcessQueuedAsync(mapping, work);
        Assert.Equal(2, vectors.UpsertedChunks.Count);
        Assert.Contains("Updated", vectors.UpsertedChunks[^1].Text);
        values["Metadata"] = "Updated metadata";
        await pipeline.ProcessQueuedAsync(mapping, work);
        Assert.Equal(3, vectors.UpsertedChunks.Count);
        Assert.Equal("Updated metadata", vectors.UpsertedChunks[^1].Record!["Metadata"]);
    }

    private sealed class FakeRecordScanStore(FakeDocumentIngestionStatusStore statuses) : ISqlRecordScanStore
    {
        public Task<string?> GetIndexedVersionAsync(string table, string key, CancellationToken cancellationToken = default) =>
            Task.FromResult(statuses.Statuses.SingleOrDefault(status => status.TableName == table && status.DocumentKey == key)?.SourceVersion);

        public Task<IReadOnlyList<string>> GetKnownKeysAsync(
            string table, string? afterKey, int pageSize, CancellationToken cancellationToken = default) =>
            throw new NotSupportedException();
    }

    private static IngestionSourceMapping CreateRecordMapping() => new()
    {
        TableName = "dbo.Example",
        SchemaName = "dbo",
        ObjectName = "Example",
        KeyColumn = "Id",
        SourceColumn = "record",
        RecordColumns = ["Title", "Details", "Empty"],
        ContentKind = IngestionContentKind.SqlRecord,
        CitationLabelTemplate = "{TableName} #{KeyValue}",
    };

    private sealed class FakeRecordReader(IReadOnlyDictionary<string, string?>? value) : ISqlRecordReader
    {
        public Task ValidateFileColumnsAsync(string schema, string table, IReadOnlyList<string> columns, CancellationToken cancellationToken = default) =>
            Task.CompletedTask;

        public string? LastKey { get; private set; }
        public IReadOnlyDictionary<string, string>? LastKeyValues { get; private set; }
        public IReadOnlyList<string>? LastColumns { get; private set; }

        public IAsyncEnumerable<IReadOnlyDictionary<string, string?>> ScanKeylessAsync(
            string schema, string table, IReadOnlyList<string> columns, CancellationToken cancellationToken = default) =>
            throw new NotSupportedException();

        public Task<IReadOnlyDictionary<string, string?>?> ReadAsync(
            string schema, string table, IReadOnlyDictionary<string, string> keyValues,
            IReadOnlyList<string> columns, CancellationToken cancellationToken = default)
        {
            LastKey = keyValues["Id"];
            LastKeyValues = keyValues;
            LastColumns = columns;
            return Task.FromResult(value);
        }
    }

    [Fact]
    public void SourceScope_IsStableAndSeparatesMappingsThatShareRowKeys()
    {
        var mapping = CreateMapping();
        var sameMapping = CreateMapping();
        var anotherColumnMapping = new IngestionSourceMapping
        {
            TableName = mapping.TableName,
            KeyColumn = mapping.KeyColumn,
            SourceColumn = "AlternateContent",
            ContentKind = mapping.ContentKind,
            CitationLabelTemplate = mapping.CitationLabelTemplate,
        };

        Assert.Equal(IngestionSourceIdentity.GetScope(mapping), IngestionSourceIdentity.GetScope(sameMapping));
        Assert.NotEqual(IngestionSourceIdentity.GetScope(mapping), IngestionSourceIdentity.GetScope(anotherColumnMapping));
    }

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
    public async Task ProcessQueuedAsync_UpsertProcessesOneBlobAndMarksItIndexed()
    {
        var sql = new FakeSqlRepository(
            Array.Empty<ChangedRow>(),
            currentVersion: 1,
            blobRows: [new BlobRow("doc-1", CreateMinimalPdf("Queued document"))]);
        var vectorStore = new FakeVectorStore();
        var statuses = new FakeDocumentIngestionStatusStore();
        var pipeline = CreatePipeline(sql, new FakeSyncStateStore(), new IngestionOptions(), vectorStore, statuses);

        var result = await pipeline.ProcessQueuedAsync(CreateMapping(), new IngestionWorkItem
        {
            MappingId = "Documents",
            SourceKey = "doc-1",
            SourceVersion = "1",
            Operation = IngestionWorkOperation.Upsert,
        });

        Assert.True(result.Succeeded);
        Assert.False(result.PermanentFailure);
        Assert.Equal(new[] { 1 }, sql.BlobBatchSizes);
        Assert.Equal(new[] { "doc-1" }, vectorStore.UpsertedSourceKeys);
        Assert.Equal(IngestionSourceIdentity.GetScope(CreateMapping()), Assert.Single(vectorStore.UpsertedSourceScopes));
        Assert.Equal(DocumentIngestionStatusCode.Indexed, Assert.Single(statuses.Statuses).Status);
    }

    [Fact]
    public async Task ProcessQueuedAsync_DeleteRemovesVectorAndDocumentStatus()
    {
        var vectorStore = new FakeVectorStore();
        var statuses = new FakeDocumentIngestionStatusStore();
        var pipeline = CreatePipeline(
            new FakeSqlRepository(Array.Empty<ChangedRow>(), currentVersion: 1),
            new FakeSyncStateStore(),
            new IngestionOptions(),
            vectorStore,
            statuses);

        var result = await pipeline.ProcessQueuedAsync(CreateMapping(), new IngestionWorkItem
        {
            MappingId = "Documents",
            SourceKey = "doc-1",
            SourceVersion = "2",
            Operation = IngestionWorkOperation.Delete,
        });

        Assert.True(result.Succeeded);
        Assert.Equal(new[] { ("doc-1", (string?)null) }, vectorStore.Deletions);
        Assert.Equal(IngestionSourceIdentity.GetScope(CreateMapping()), Assert.Single(vectorStore.DeletionScopes));
        Assert.Empty(statuses.Statuses);
    }

    [Fact]
    public async Task RunAsync_PoisonDocumentIsRecordedAndDoesNotBlockHealthyDocumentOrWatermark()
    {
        var sql = new FakeSqlRepository(
            [new ChangedRow("bad-key", 1, "I"), new ChangedRow("good-key", 1, "I")],
            currentVersion: 1,
            blobRows:
            [
                new BlobRow("bad-key", Encoding.ASCII.GetBytes("%PDF-1.7 corrupt body")),
                new BlobRow("good-key", CreateMinimalPdf("Healthy document")),
            ]);
        var syncState = new FakeSyncStateStore();
        var statuses = new FakeDocumentIngestionStatusStore();
        var vectorStore = new FakeVectorStore();
        var pipeline = CreatePipeline(sql, syncState, new IngestionOptions(), vectorStore, statuses);

        await pipeline.RunAsync(CreateMapping());

        Assert.Equal(1L, syncState.StoredVersion);
        Assert.Equal(new[] { "good-key" }, vectorStore.UpsertedSourceKeys);
        var failure = Assert.Single(statuses.Statuses, status => status.DocumentKey == "bad-key");
        Assert.Equal(DocumentIngestionStatusCode.DeadLettered, failure.Status);
        Assert.Equal(1, failure.Attempts);
        Assert.Contains("Corrupt", failure.LastError, StringComparison.Ordinal);
        Assert.Contains("Pdf", failure.LastError, StringComparison.OrdinalIgnoreCase);
        Assert.Equal(DocumentIngestionStatusCode.Indexed, statuses.Statuses.Single(status => status.DocumentKey == "good-key").Status);
    }

    [Fact]
    public async Task RunAsync_DocumentWithoutText_IsDeadLetteredWithReasonAndStaleChunksRemoved()
    {
        var sql = new FakeSqlRepository(
            [new ChangedRow("empty-key", 1, "I")],
            currentVersion: 1,
            blobRows: [new BlobRow("empty-key", CreateMinimalPdf(""))]);
        var syncState = new FakeSyncStateStore();
        var statuses = new FakeDocumentIngestionStatusStore();
        var vectorStore = new FakeVectorStore();
        var pipeline = CreatePipeline(sql, syncState, new IngestionOptions(), vectorStore, statuses);

        await pipeline.RunAsync(CreateMapping());

        var failure = Assert.Single(statuses.Statuses);
        Assert.Equal(DocumentIngestionStatusCode.DeadLettered, failure.Status);
        Assert.Contains(nameof(ExtractionFailureReason.NoExtractableText), failure.LastError, StringComparison.Ordinal);
        Assert.Empty(vectorStore.UpsertedSourceKeys);
        Assert.Contains(vectorStore.Deletions, deletion => deletion.SourceKey == "empty-key" && deletion.ExceptVersion is null);
        Assert.Equal(1L, syncState.StoredVersion);
    }

    [Fact]
    public async Task RunAsync_IndexesTextColumnRowsAsSqlRowsAndSkipsEmptyValues()
    {
        var sql = new FakeSqlRepository(
            [new ChangedRow("1", 1, "I"), new ChangedRow("2", 1, "U"), new ChangedRow("3", 1, "U")],
            currentVersion: 1,
            textRows:
            [
                new TextRow("1", "<p>Chromoly steel frame.</p>"),
                new TextRow("2", null),
                new TextRow("3", "<p> </p>"),
            ]);
        var syncState = new FakeSyncStateStore();
        var statuses = new FakeDocumentIngestionStatusStore();
        var vectorStore = new FakeVectorStore();
        var mapping = new IngestionSourceMapping
        {
            TableName = "Production.ProductDescription",
            KeyColumn = "ProductDescriptionID",
            SourceColumn = "Description",
            ContentKind = IngestionContentKind.Text,
            CitationLabelTemplate = "Product description #{KeyValue}",
        };
        var pipeline = CreatePipeline(sql, syncState, new IngestionOptions(), vectorStore, statuses);

        await pipeline.RunAsync(mapping);

        var chunk = Assert.Single(vectorStore.UpsertedChunks);
        Assert.Equal(("1", CitationSourceType.SqlRow, "Product description #1", "Chromoly steel frame."), (chunk.SourceKey, chunk.SourceType, chunk.Label, chunk.Text));
        Assert.Empty(sql.BlobBatchSizes);
        Assert.Contains(vectorStore.Deletions, deletion => deletion.SourceKey == "2" && deletion.ExceptVersion is null);
        Assert.Contains(vectorStore.Deletions, deletion => deletion.SourceKey == "3" && deletion.ExceptVersion is null);
        Assert.All(statuses.Statuses, status => Assert.Equal(DocumentIngestionStatusCode.Indexed, status.Status));
        Assert.Equal(3, statuses.Statuses.Count);
        Assert.Equal(1L, syncState.StoredVersion);
    }

    [SkippableFact]
    [Trait("Category", IntegrationGuard.Category)]
    public async Task RunAsync_IndexesAdventureWorksTextAndXmlColumnsFromSqlServer()
    {
        var sql = await AdventureWorksDatabase.RequireRepositoryAsync();
        var reviewStore = new FakeVectorStore();
        var reviewStatuses = new FakeDocumentIngestionStatusStore();
        var catalogStore = new FakeVectorStore();
        var catalogStatuses = new FakeDocumentIngestionStatusStore();
        var reviewSync = new FakeSyncStateStore(storedVersion: null);

        await CreatePipeline(sql, reviewSync, new IngestionOptions(), reviewStore, reviewStatuses).RunAsync(new IngestionSourceMapping
        {
            TableName = "Production.ProductReview",
            KeyColumn = "ProductReviewID",
            SourceColumn = "Comments",
            ContentKind = IngestionContentKind.Text,
            CitationLabelTemplate = "Product review #{KeyValue}",
        });
        await CreatePipeline(sql, new FakeSyncStateStore(storedVersion: null), new IngestionOptions(), catalogStore, catalogStatuses).RunAsync(new IngestionSourceMapping
        {
            TableName = "Production.ProductModel",
            KeyColumn = "ProductModelID",
            SourceColumn = "CatalogDescription",
            ContentKind = IngestionContentKind.Text,
            CitationLabelTemplate = "Product model catalog #{KeyValue}",
        });

        Assert.Equal(new[] { "1", "2", "3", "4" }, reviewStore.UpsertedChunks.Select(chunk => chunk.SourceKey).Distinct().Order());
        Assert.All(reviewStore.UpsertedChunks, chunk => Assert.Equal(CitationSourceType.SqlRow, chunk.SourceType));
        Assert.Contains(reviewStore.UpsertedChunks, chunk => chunk.Label == "Product review #1" && chunk.Text.Contains("socks", StringComparison.Ordinal));
        Assert.NotNull(reviewSync.StoredVersion);

        // Six product models have catalog XML; the NULL rows are indexed as empty, not failed.
        Assert.Equal(6, catalogStore.UpsertedChunks.Select(chunk => chunk.SourceKey).Distinct().Count());
        Assert.Contains(catalogStore.UpsertedChunks, chunk => chunk.Text.Contains("Mountain", StringComparison.Ordinal));
        Assert.DoesNotContain(catalogStore.UpsertedChunks, chunk => chunk.Text.Contains("schemas.microsoft.com", StringComparison.Ordinal));
        Assert.All(reviewStatuses.Statuses.Concat(catalogStatuses.Statuses), status => Assert.Equal(DocumentIngestionStatusCode.Indexed, status.Status));
        Assert.True(catalogStatuses.Statuses.Count > 6);
    }

    [Fact]
    public async Task RunAsync_RetriesFailedDocumentUntilConfiguredMaximumThenStops()
    {
        // A row whose content SQL Server does not return is a transient failure.
        var sql = new FakeSqlRepository(
            [new ChangedRow("bad-key", 1, "I")],
            currentVersion: 1,
            blobRows: []);
        var syncState = new FakeSyncStateStore();
        var statuses = new FakeDocumentIngestionStatusStore();
        var pipeline = CreatePipeline(sql, syncState, new IngestionOptions(), statusStore: statuses);

        for (var cycle = 0; cycle < 4; cycle++)
        {
            await pipeline.RunAsync(CreateMapping());
        }

        var failure = Assert.Single(statuses.Statuses);
        Assert.Equal(DocumentIngestionStatusCode.DeadLettered, failure.Status);
        Assert.Equal(3, failure.Attempts);
        Assert.Equal(new[] { 1, 1, 1 }, sql.BlobBatchSizes);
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

    [Fact]
    public async Task SqlRepository_RejectsUrlPageAboveMaximumBeforeOpeningConnection()
    {
        var repository = new SqlServerRepository(Options.Create(new SqlRepositoryOptions()));

        await Assert.ThrowsAsync<ArgumentOutOfRangeException>(() =>
            repository.GetUrlRowsPageAsync(
                "Documents",
                "Id",
                "Url",
                SqlRepositoryOptions.MaximumBlobBatchSize + 1,
                null));
    }

    private static BlobIngestionPipeline CreatePipeline(
        ISqlRepository sql,
        ISyncStateStore syncState,
        IngestionOptions options,
        FakeVectorStore? vectorStore = null,
        FakeDocumentIngestionStatusStore? statusStore = null) => new(
            sql,
            TestDocumentParserResolver.Create(),
            new ChunkEmbedder(new TextChunker(), new FakeTextEmbedder(), vectorStore ?? new FakeVectorStore()),
            syncState,
            statusStore ?? new FakeDocumentIngestionStatusStore(),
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
        private readonly BlobRow[] _blobRows;
        private readonly TextRow[] _textRows;

        public FakeSqlRepository(
            ChangedRow[] changes,
            long currentVersion,
            long? minimumValidVersion = 0,
            string[]? snapshotKeys = null,
            BlobRow[]? blobRows = null,
            TextRow[]? textRows = null)
        {
            _changes = changes;
            CurrentVersion = currentVersion;
            MinimumValidVersion = minimumValidVersion;
            _snapshotKeys = snapshotKeys ?? [];
            _blobRows = blobRows ?? [];
            _textRows = textRows ?? [];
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
            var requestedKeys = keys.ToHashSet(StringComparer.Ordinal);
            return Task.FromResult<IReadOnlyList<BlobRow>>(_blobRows.Where(blob => requestedKeys.Contains(blob.Key)).ToArray());
        }

        public Task<IReadOnlyList<TextRow>> GetTextRowsAsync(
            string tableName,
            string keyColumn,
            string sourceColumn,
            IReadOnlyList<string> keys,
            CancellationToken cancellationToken = default)
        {
            var requestedKeys = keys.ToHashSet(StringComparer.Ordinal);
            return Task.FromResult<IReadOnlyList<TextRow>>(_textRows.Where(row => requestedKeys.Contains(row.Key)).ToArray());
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

        public Task<IReadOnlyList<UrlRow>> GetUrlRowsPageAsync(
            string tableName,
            string keyColumn,
            string sourceColumn,
            int pageSize,
            string? afterKey,
            CancellationToken cancellationToken = default) =>
            Task.FromResult<IReadOnlyList<UrlRow>>(Array.Empty<UrlRow>());

        public Task<UrlRow?> GetUrlRowAsync(
            string tableName,
            string keyColumn,
            string sourceColumn,
            string key,
            CancellationToken cancellationToken = default) => Task.FromResult<UrlRow?>(null);

        public Task<bool> TableExistsAsync(string tableName, CancellationToken cancellationToken = default) => Task.FromResult(false);

        public Task<bool> ColumnExistsAsync(string tableName, string columnName, CancellationToken cancellationToken = default) => Task.FromResult(false);
    }

    private sealed class FakeSyncStateStore : ISyncStateStore
    {
        public FakeSyncStateStore(long? storedVersion = 0) => StoredVersion = storedVersion;

        public long? StoredVersion { get; private set; }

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

        public Task<UrlRowSyncState?> GetUrlRowStateAsync(string mappingScope, string tableName, string rowKey, CancellationToken cancellationToken = default) =>
            Task.FromResult<UrlRowSyncState?>(null);

        public Task SetUrlRowStateAsync(UrlRowSyncState state, CancellationToken cancellationToken = default) => Task.CompletedTask;

        public Task<IReadOnlyList<string>> GetUrlRowKeysCheckedBeforeAsync(string mappingScope, string tableName, DateTimeOffset checkedBeforeUtc, int maxCount, CancellationToken cancellationToken = default) =>
            Task.FromResult<IReadOnlyList<string>>([]);

        public Task DeleteUrlRowStateAsync(string mappingScope, string tableName, string rowKey, CancellationToken cancellationToken = default) =>
            Task.CompletedTask;

        public Task<bool> IsUrlUsedByOtherRowAsync(string mappingScope, string url, string excludingTableName, string excludingRowKey, CancellationToken cancellationToken = default) =>
            Task.FromResult(false);

        public Task ClearAllAsync(CancellationToken cancellationToken = default) => Task.CompletedTask;
    }

    private static byte[] CreateMinimalPdf(string text)
    {
        var content = $"BT /F1 12 Tf 72 720 Td ({text}) Tj ET";
        var objects = new List<string>
        {
            "<< /Type /Catalog /Pages 2 0 R >>",
            "<< /Type /Pages /Kids [3 0 R] /Count 1 >>",
            "<< /Type /Page /Parent 2 0 R /MediaBox [0 0 612 792] /Contents 4 0 R /Resources << /Font << /F1 5 0 R >> >> >>",
            $"<< /Length {content.Length} >>\nstream\n{content}\nendstream",
            "<< /Type /Font /Subtype /Type1 /BaseFont /Helvetica >>",
        };

        var pdf = new StringBuilder("%PDF-1.4\n");
        var offsets = new List<int>();
        for (var index = 0; index < objects.Count; index++)
        {
            offsets.Add(pdf.Length);
            pdf.Append(index + 1).Append(" 0 obj\n").Append(objects[index]).Append("\nendobj\n");
        }

        var xrefOffset = pdf.Length;
        pdf.Append("xref\n0 ").Append(objects.Count + 1).Append('\n');
        pdf.Append("0000000000 65535 f \n");
        foreach (var offset in offsets)
        {
            pdf.Append(offset.ToString("D10")).Append(" 00000 n \n");
        }

        pdf.Append("trailer\n<< /Size ").Append(objects.Count + 1).Append(" /Root 1 0 R >>\n");
        pdf.Append("startxref\n").Append(xrefOffset).Append("\n%%EOF\n");
        return Encoding.ASCII.GetBytes(pdf.ToString());
    }

    private sealed class FakeDocumentIngestionStatusStore : IDocumentIngestionStatusStore
    {
        public List<DocumentIngestionStatus> Statuses { get; } = [];

        public Task<DocumentIngestionStatusCounts> GetCountsAsync(CancellationToken cancellationToken = default) =>
            throw new NotSupportedException();

        public Task<IReadOnlyList<TableIngestionStatusCounts>> GetCountsByTableAsync(
            CancellationToken cancellationToken = default) =>
            throw new NotSupportedException();

        public Task<IReadOnlyList<DocumentIngestionStatus>> GetFailuresAsync(
            int maxCount = 100,
            CancellationToken cancellationToken = default) =>
            Task.FromResult<IReadOnlyList<DocumentIngestionStatus>>(Statuses
                .Where(status => status.Status is DocumentIngestionStatusCode.Failed or DocumentIngestionStatusCode.DeadLettered)
                .Take(maxCount)
                .ToArray());

        public Task<IReadOnlyList<DocumentIngestionStatus>> GetRetryableFailuresAsync(
            string tableName,
            int maximumAttempts,
            int maxCount,
            CancellationToken cancellationToken = default) =>
            Task.FromResult<IReadOnlyList<DocumentIngestionStatus>>(Statuses
                .Where(status => status.TableName == tableName && status.Status == DocumentIngestionStatusCode.Failed && status.Attempts < maximumAttempts)
                .Take(maxCount)
                .ToArray());

        public Task<DocumentIngestionStatus> RecordFailureAsync(
            string tableName,
            string documentKey,
            string sourceVersion,
            string error,
            int maximumAttempts,
            CancellationToken cancellationToken = default)
        {
            var status = Statuses.SingleOrDefault(item => item.TableName == tableName && item.DocumentKey == documentKey);
            if (status is null || status.SourceVersion != sourceVersion)
            {
                status = new DocumentIngestionStatus
                {
                    TableName = tableName,
                    DocumentKey = documentKey,
                    SourceVersion = sourceVersion,
                };
                Statuses.RemoveAll(item => item.TableName == tableName && item.DocumentKey == documentKey);
                Statuses.Add(status);
            }

            status.Attempts++;
            status.Status = status.Attempts >= maximumAttempts
                ? DocumentIngestionStatusCode.DeadLettered
                : DocumentIngestionStatusCode.Failed;
            status.LastError = error;
            return Task.FromResult(status);
        }

        public Task MarkIndexedAsync(
            string tableName,
            string documentKey,
            string sourceVersion,
            CancellationToken cancellationToken = default)
        {
            var status = Statuses.SingleOrDefault(item => item.TableName == tableName && item.DocumentKey == documentKey);
            if (status is null)
            {
                status = new DocumentIngestionStatus { TableName = tableName, DocumentKey = documentKey };
                Statuses.Add(status);
            }

            status.SourceVersion = sourceVersion;
            status.Status = DocumentIngestionStatusCode.Indexed;
            return Task.CompletedTask;
        }

        public Task DeleteAsync(string tableName, string documentKey, CancellationToken cancellationToken = default)
        {
            Statuses.RemoveAll(item => item.TableName == tableName && item.DocumentKey == documentKey);
            return Task.CompletedTask;
        }

        public Task<bool> RetryAsync(string tableName, string documentKey, CancellationToken cancellationToken = default)
        {
            var status = Statuses.SingleOrDefault(item => item.TableName == tableName && item.DocumentKey == documentKey);
            if (status is null || status.Status == DocumentIngestionStatusCode.Indexed)
            {
                return Task.FromResult(false);
            }

            status.Status = DocumentIngestionStatusCode.Failed;
            status.Attempts = 0;
            status.LastError = null;
            return Task.FromResult(true);
        }
    }

    private sealed class FakeTextEmbedder : ITextEmbedder
    {
        public Task<IReadOnlyList<float[]>> EmbedAsync(IReadOnlyList<string> texts, CancellationToken cancellationToken = default) =>
            Task.FromResult<IReadOnlyList<float[]>>(Array.Empty<float[]>());
    }

    private sealed class FakeVectorStore : IVectorStore
    {
        public List<(string SourceKey, string? ExceptVersion)> Deletions { get; } = [];
        public List<string?> DeletionScopes { get; } = [];
        public List<string> UpsertedSourceKeys { get; } = [];
        public List<string?> UpsertedSourceScopes { get; } = [];
        public List<ChunkMetadata> UpsertedChunks { get; } = [];

        public Task<bool> CheckHealthAsync(CancellationToken cancellationToken = default) => Task.FromResult(true);

        public Task EnsureCollectionAsync(CancellationToken cancellationToken = default) => Task.CompletedTask;

        public Task UpsertAsync(
            IReadOnlyList<ChunkMetadata> chunks,
            IReadOnlyList<float[]> vectors,
            CancellationToken cancellationToken = default)
        {
            UpsertedSourceKeys.AddRange(chunks.Select(chunk => chunk.SourceKey));
            UpsertedSourceScopes.AddRange(chunks.Select(chunk => chunk.SourceScope));
            UpsertedChunks.AddRange(chunks);
            return Task.CompletedTask;
        }

        public Task DeleteBySourceAsync(
            string sourceKey,
            string? exceptVersion = null,
            CancellationToken cancellationToken = default,
            string? sourceScope = null,
            string? partKey = null,
            string? exceptReplacementToken = null)
        {
            Deletions.Add((sourceKey, exceptVersion));
            DeletionScopes.Add(sourceScope);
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
