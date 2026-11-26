using DocumentFormat.OpenXml;
using DocumentFormat.OpenXml.Packaging;
using DocumentFormat.OpenXml.Wordprocessing;
using DotNet.Testcontainers.Builders;
using LocalRag.Data.Sql;
using LocalRag.Data.VectorStore;
using LocalRag.Documents.Parsing;
using LocalRag.Ingestion.Worker;
using LocalRag.Shared;
using LocalRag.SyncState;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Xunit;

namespace LocalRag.SyncState.Tests;

public sealed class QueueVectorReplayTests(PostgreSqlFixture fixture) : IClassFixture<PostgreSqlFixture>
{
    [Fact]
    [Trait("Category", "Integration")]
    public async Task ReplacingPartAtSameSourceVersionRemovesStaleChunksWithoutTouchingOtherParts()
    {
        await using var qdrant = new ContainerBuilder("qdrant/qdrant:v1.20.2")
            .WithPortBinding(6334, true)
            .WithWaitStrategy(Wait.ForUnixContainer().UntilInternalTcpPortIsAvailable(6334))
            .Build();
        await qdrant.StartAsync();
        var vectors = new QdrantVectorStore(Options.Create(new VectorStoreOptions
        {
            Host = qdrant.Hostname,
            Port = qdrant.GetMappedPublicPort(6334),
            CollectionName = $"parts_{Guid.NewGuid():N}",
            VectorSize = 4,
        }), NullLogger<QdrantVectorStore>.Instance, new TestIndexGenerationStore(), new IndexGenerationContext());
        await vectors.EnsureCollectionAsync();

        try
        {
            var embedder = new ChunkEmbedder(new TextChunker(1, 0), new FixedEmbedder(), vectors);
            await embedder.IngestAsync("record", "row", CitationSourceType.SqlRow, "row", "42",
                "first stale", sourceScope: "mapping", partKey: "text:title");
            await embedder.IngestAsync("record", "row", CitationSourceType.Document, "row", "42",
                "attachment", sourceScope: "mapping", partKey: "file:attachment");
            var failingEmbedder = new ChunkEmbedder(new TextChunker(1, 0), new FailSecondEmbedder(), vectors, embeddingBatchSize: 1);
            await Assert.ThrowsAsync<InvalidOperationException>(() => failingEmbedder.IngestAsync(
                "record", "row", CitationSourceType.SqlRow, "row", "42",
                "partial failure", sourceScope: "mapping", partKey: "text:title"));
            var afterFailure = await vectors.SearchAsync([1f, 0f, 0f, 0f], 10);
            Assert.Contains(afterFailure, result => result.Chunk.Text == "stale");
            Assert.Contains(afterFailure, result => result.Chunk.Text == "attachment");

            await embedder.IngestAsync("record", "row", CitationSourceType.SqlRow, "row", "42",
                "new", sourceScope: "mapping", partKey: "text:title");

            var results = await vectors.SearchAsync([1f, 0f, 0f, 0f], 10);
            Assert.Equal(new[] { "attachment", "new" }, results.Select(result => result.Chunk.Text).OrderBy(text => text));
            Assert.All(results, result => Assert.Equal("42", result.Chunk.SourceVersion));
            Assert.Equal(2, results.Select(result => result.Chunk.ReplacementToken).Distinct().Count());
        }
        finally
        {
            await vectors.DeleteCollectionAsync();
        }
    }

    [Fact]
    [Trait("Category", "Integration")]
    public async Task MatchingRowKeysInDifferentMappings_PreserveVectorsOnUpsertReplayAndDelete()
    {
        await using var qdrant = new ContainerBuilder("qdrant/qdrant:v1.20.2")
            .WithPortBinding(6334, true)
            .WithWaitStrategy(Wait.ForUnixContainer().UntilInternalTcpPortIsAvailable(6334))
            .Build();
        await qdrant.StartAsync();
        var vectors = new QdrantVectorStore(Options.Create(new VectorStoreOptions
        {
            Host = qdrant.Hostname,
            Port = qdrant.GetMappedPublicPort(6334),
            CollectionName = $"mapping_{Guid.NewGuid():N}",
            VectorSize = 4,
        }), NullLogger<QdrantVectorStore>.Instance, new TestIndexGenerationStore(), new IndexGenerationContext());
        await vectors.EnsureCollectionAsync();

        var mappingA = new IngestionSourceMapping
        {
            TableName = "Documents", KeyColumn = "Id", SourceColumn = "First", ContentKind = IngestionContentKind.WordBlob,
            CitationLabelTemplate = "{KeyValue}",
        };
        var mappingB = new IngestionSourceMapping
        {
            TableName = "Documents", KeyColumn = "Id", SourceColumn = "Second", ContentKind = IngestionContentKind.WordBlob,
            CitationLabelTemplate = "{KeyValue}",
        };
        var scopeA = IngestionSourceIdentity.GetScope(mappingA);
        var scopeB = IngestionSourceIdentity.GetScope(mappingB);
        Assert.NotEqual(scopeA, scopeB);
        const string key = "shared-row";
        const string prefix = "Documents-shared-row";
        float[] vector = [1f, 0f, 0f, 0f];
        var embedder = new ChunkEmbedder(new TextChunker(1, 0), new FixedEmbedder(), vectors);

        await vectors.UpsertAsync(
            [new ChunkMetadata { ChunkId = $"{prefix}-0", SourceType = CitationSourceType.Document, SourceKey = key, Text = "legacy", Label = "legacy" }],
            [vector]);
        await embedder.IngestAsync(prefix, key, CitationSourceType.Document, "A", "1", "alpha extra", sourceScope: scopeA);
        await embedder.IngestAsync(prefix, key, CitationSourceType.Document, "B", "1", "bravo", sourceScope: scopeB);
        await embedder.IngestAsync(prefix, key, CitationSourceType.Document, "B", "1", "bravo", sourceScope: scopeB);

        var initial = await vectors.SearchAsync(vector, 10, new VectorSearchFilter { SourceKey = key });
        Assert.Equal(4, initial.Count);
        Assert.Equal(new[] { "alpha", "extra" }, initial.Where(hit => hit.Chunk.SourceScope == scopeA)
            .OrderBy(hit => hit.Chunk.Position).Select(hit => hit.Chunk.Text));
        Assert.Equal("bravo", Assert.Single(initial, hit => hit.Chunk.SourceScope == scopeB).Chunk.Text);
        Assert.Equal("legacy", Assert.Single(initial, hit => hit.Chunk.SourceScope is null).Chunk.Text);

        await embedder.IngestAsync(prefix, key, CitationSourceType.Document, "A", "2", "updated", sourceScope: scopeA);
        var updated = await vectors.SearchAsync(vector, 10, new VectorSearchFilter { SourceKey = key });
        Assert.Equal(3, updated.Count);
        var newA = Assert.Single(updated, hit => hit.Chunk.SourceScope == scopeA);
        Assert.Equal("updated", newA.Chunk.Text);
        Assert.Equal("2", newA.Chunk.SourceVersion);
        Assert.Equal("bravo", Assert.Single(updated, hit => hit.Chunk.SourceScope == scopeB).Chunk.Text);
        Assert.Equal("legacy", Assert.Single(updated, hit => hit.Chunk.SourceScope is null).Chunk.Text);

        await embedder.DeleteBySourceAsync(key, sourceScope: scopeA);
        var remaining = await vectors.SearchAsync(vector, 10, new VectorSearchFilter { SourceKey = key });
        Assert.Equal(2, remaining.Count);
        Assert.Equal("bravo", Assert.Single(remaining, hit => hit.Chunk.SourceScope == scopeB).Chunk.Text);
        Assert.Equal("legacy", Assert.Single(remaining, hit => hit.Chunk.SourceScope is null).Chunk.Text);

        await embedder.IngestAsync(prefix, key, CitationSourceType.Document, "A", "3", "restored", sourceScope: scopeA);
        await embedder.DeleteBySourceAsync(key, sourceScope: scopeB);
        var afterDeletingB = await vectors.SearchAsync(vector, 10, new VectorSearchFilter { SourceKey = key });
        Assert.Equal(2, afterDeletingB.Count);
        Assert.Equal("restored", Assert.Single(afterDeletingB, hit => hit.Chunk.SourceScope == scopeA).Chunk.Text);
        Assert.Equal("legacy", Assert.Single(afterDeletingB, hit => hit.Chunk.SourceScope is null).Chunk.Text);
    }

    [Fact]
    public async Task ReclaimedWork_ReplaysBlobWithoutDuplicateVectorsAndCompletes()
    {
        await using var qdrant = new ContainerBuilder("qdrant/qdrant:v1.20.2")
            .WithPortBinding(6334, true)
            .WithWaitStrategy(Wait.ForUnixContainer().UntilInternalTcpPortIsAvailable(6334))
            .Build();
        await qdrant.StartAsync();

        var services = new ServiceCollection();
        services.AddLogging();
        services.AddSyncState(fixture.ConnectionString);
        await using var provider = services.BuildServiceProvider();
        await provider.GetRequiredService<IStateDatabaseInitializer>().InitializeAsync();
        var queue = provider.GetRequiredService<IIngestionQueue>();
        var factory = provider.GetRequiredService<IDbContextFactory<SyncStateDbContext>>();
        await using var db = await factory.CreateDbContextAsync();
        var vectors = new QdrantVectorStore(Options.Create(new VectorStoreOptions
        {
            Host = qdrant.Hostname,
            Port = qdrant.GetMappedPublicPort(6334),
            CollectionName = $"replay_{Guid.NewGuid():N}",
            VectorSize = 4,
        }), NullLogger<QdrantVectorStore>.Instance,
            provider.GetRequiredService<IIndexGenerationStore>(),
            provider.GetRequiredService<IndexGenerationContext>());
        await vectors.EnsureCollectionAsync();
        var table = $"Documents-{Guid.NewGuid():N}";
        const string key = "row-1";
        var mapping = new IngestionSourceMapping
        {
            TableName = table,
            KeyColumn = "Id",
            SourceColumn = "Content",
            ContentKind = IngestionContentKind.WordBlob,
            CitationLabelTemplate = "Document #{KeyValue}",
        };
        var options = Options.Create(new IngestionOptions { QueueClaimBatchSize = 1 });
        var pipeline = new BlobIngestionPipeline(
            new SingleBlobRepository(key, MakeDocument("one two three")),
            TestDocumentParserResolver.Create(),
            new ChunkEmbedder(new TextChunker(1, 0), new FixedEmbedder(), vectors, embeddingBatchSize: 2),
            provider.GetRequiredService<ISyncStateStore>(),
            provider.GetRequiredService<IDocumentIngestionStatusStore>(),
            options,
            NullLogger<BlobIngestionPipeline>.Instance);
        var processor = new IngestionQueueProcessor(
            new SingleSourceProvider(mapping),
            queue,
            provider.GetRequiredService<IIngestionProcessorLock>(),
            pipeline,
            options,
            NullLogger<IngestionQueueProcessor>.Instance);
        try
        {
            await queue.EnqueueAsync(table, key, "42", IngestionWorkOperation.Upsert);
            var first = Assert.Single(await queue.ClaimAsync(1, TimeSpan.FromMinutes(1)));
            Assert.True((await pipeline.ProcessQueuedAsync(mapping, first)).Succeeded);
            var firstPoints = await vectors.SearchAsync([1f, 0f, 0f, 0f], 10, new VectorSearchFilter { SourceKey = key });
            Assert.Equal(3, firstPoints.Count);

            await db.IngestionWorkItems.Where(item => item.Id == first.Id)
                .ExecuteUpdateAsync(setters => setters.SetProperty(item => item.ClaimedUntilUtc, DateTimeOffset.UtcNow.AddSeconds(-1)));
            await processor.RunOnceAsync();

            var completed = await db.IngestionWorkItems.AsNoTracking().SingleAsync(item => item.Id == first.Id);
            Assert.Equal(IngestionWorkItemStatus.Completed, completed.Status);
            Assert.Equal(2, completed.Attempts);
            Assert.Null(completed.ClaimToken);
            Assert.False(await queue.CompleteAsync(first.Id, first.ClaimToken!.Value));
            var points = await vectors.SearchAsync([1f, 0f, 0f, 0f], 10, new VectorSearchFilter { SourceKey = key });
            Assert.Equal(new[] { $"{table}-{key}-0", $"{table}-{key}-1", $"{table}-{key}-2" },
                points.Select(point => point.Chunk.ChunkId).OrderBy(id => id));
            Assert.Equal(new[] { "one", "two", "three" }, points.OrderBy(point => point.Chunk.Position).Select(point => point.Chunk.Text));
            Assert.All(points, point => Assert.Equal("42", point.Chunk.SourceVersion));
            var status = await db.DocumentIngestionStatuses.AsNoTracking().SingleAsync(item => item.TableName == table && item.DocumentKey == key);
            Assert.Equal(DocumentIngestionStatusCode.Indexed, status.Status);
            Assert.Equal("42", status.SourceVersion);
        }
        finally
        {
            await db.IngestionWorkItems.Where(item => item.MappingId == table).ExecuteDeleteAsync();
            await db.DocumentIngestionStatuses.Where(item => item.TableName == table).ExecuteDeleteAsync();
        }
    }

    [Fact]
    [Trait("Category", "Integration")]
    public async Task ExpiredProcessorLock_SerializesStaleAndSuccessorVectorWrites()
    {
        await using var qdrant = new ContainerBuilder("qdrant/qdrant:v1.20.2")
            .WithPortBinding(6334, true)
            .WithWaitStrategy(Wait.ForUnixContainer().UntilInternalTcpPortIsAvailable(6334))
            .Build();
        await qdrant.StartAsync();
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddSyncState(fixture.ConnectionString);
        await using var provider = services.BuildServiceProvider();
        await provider.GetRequiredService<IStateDatabaseInitializer>().InitializeAsync();
        var queue = provider.GetRequiredService<IIngestionQueue>();
        var factory = provider.GetRequiredService<IDbContextFactory<SyncStateDbContext>>();
        await using var db = await factory.CreateDbContextAsync();
        var vectors = new QdrantVectorStore(Options.Create(new VectorStoreOptions
        {
            Host = qdrant.Hostname,
            Port = qdrant.GetMappedPublicPort(6334),
            CollectionName = $"stale_{Guid.NewGuid():N}",
            VectorSize = 4,
        }), NullLogger<QdrantVectorStore>.Instance,
            provider.GetRequiredService<IIndexGenerationStore>(),
            provider.GetRequiredService<IndexGenerationContext>());
        await vectors.EnsureCollectionAsync();
        var table = $"Documents-{Guid.NewGuid():N}";
        const string key = "row-1";
        var mapping = new IngestionSourceMapping
        {
            TableName = table,
            KeyColumn = "Id",
            SourceColumn = "Content",
            ContentKind = IngestionContentKind.WordBlob,
            CitationLabelTemplate = "Document #{KeyValue}",
        };
        var options = Options.Create(new IngestionOptions { QueueClaimBatchSize = 1 });
        var blockedEmbedder = new BlockingEmbedder();
        BlobIngestionPipeline CreatePipeline(string content, ITextEmbedder embedder) => new(
            new SingleBlobRepository(key, MakeDocument(content)),
            TestDocumentParserResolver.Create(),
            new ChunkEmbedder(new TextChunker(10, 0), embedder, vectors),
            provider.GetRequiredService<ISyncStateStore>(),
            provider.GetRequiredService<IDocumentIngestionStatusStore>(),
            options,
            NullLogger<BlobIngestionPipeline>.Instance);
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(30));
        Task? staleRun = null;
        Task? successorRun = null;
        try
        {
            var workProcessor = new VersionedBlobProcessor(
                CreatePipeline("old content", blockedEmbedder),
                CreatePipeline("new content", new FixedEmbedder()));
            var processorLock = new SignalingProcessorLock(provider.GetRequiredService<IIngestionProcessorLock>());
            var queueProcessor = new IngestionQueueProcessor(
                new SingleSourceProvider(mapping),
                queue,
                processorLock,
                workProcessor,
                options,
                NullLogger<IngestionQueueProcessor>.Instance);

            await queue.EnqueueAsync(table, key, "1", IngestionWorkOperation.Upsert, timeout.Token);
            staleRun = queueProcessor.RunOnceAsync(timeout.Token);
            await blockedEmbedder.Started.Task.WaitAsync(timeout.Token);

            await queue.EnqueueAsync(table, key, "2", IngestionWorkOperation.Upsert, timeout.Token);
            await db.IngestionWorkItems.Where(item => item.MappingId == table && item.SourceVersion == "1")
                .ExecuteUpdateAsync(setters => setters.SetProperty(item => item.ClaimedUntilUtc, DateTimeOffset.UtcNow.AddSeconds(-1)), timeout.Token);
            successorRun = queueProcessor.RunOnceAsync(timeout.Token);
            await processorLock.SecondAcquireStarted.Task.WaitAsync(timeout.Token);
            Assert.False(successorRun.IsCompleted);

            blockedEmbedder.Release.TrySetResult();
            await staleRun.WaitAsync(timeout.Token);
            await successorRun.WaitAsync(timeout.Token);
            await queueProcessor.RunOnceAsync(timeout.Token);

            var current = Assert.Single(await vectors.SearchAsync([1f, 0f, 0f, 0f], 10, new VectorSearchFilter { SourceKey = key }, timeout.Token));
            Assert.Equal("2", current.Chunk.SourceVersion);
            Assert.Equal("new content", current.Chunk.Text);
            var status = await db.DocumentIngestionStatuses.AsNoTracking().SingleAsync(item => item.TableName == table && item.DocumentKey == key, timeout.Token);
            Assert.Equal("2", status.SourceVersion);
            var completed = await db.IngestionWorkItems.AsNoTracking().Where(item => item.MappingId == table).OrderBy(item => item.Id).ToListAsync(timeout.Token);
            Assert.Equal(new[] { IngestionWorkItemStatus.Completed, IngestionWorkItemStatus.Completed }, completed.Select(item => item.Status));
            Assert.Equal(3, processorLock.AcquireCount);
        }
        finally
        {
            blockedEmbedder.Release.TrySetResult();
            if (staleRun is not null)
            {
                await Record.ExceptionAsync(() => staleRun);
            }
            if (successorRun is not null)
            {
                await Record.ExceptionAsync(() => successorRun);
            }
            await db.IngestionWorkItems.Where(item => item.MappingId == table).ExecuteDeleteAsync();
            await db.DocumentIngestionStatuses.Where(item => item.TableName == table).ExecuteDeleteAsync();
        }
    }

    private static byte[] MakeDocument(string text)
    {
        using var stream = new MemoryStream();
        using (var document = WordprocessingDocument.Create(stream, WordprocessingDocumentType.Document))
        {
            var main = document.AddMainDocumentPart();
            main.Document = new Document(new Body(new Paragraph(new Run(new Text(text)))));
            main.Document.Save();
        }
        return stream.ToArray();
    }

    private sealed class VersionedBlobProcessor(
        BlobIngestionPipeline versionOne,
        BlobIngestionPipeline versionTwo) : IIngestionWorkItemProcessor
    {
        public Task<IngestionProcessingResult> ProcessQueuedAsync(
            IngestionSourceMapping mapping,
            IngestionWorkItem workItem,
            CancellationToken cancellationToken = default) =>
            workItem.SourceVersion switch
            {
                "1" => versionOne.ProcessQueuedAsync(mapping, workItem, cancellationToken),
                "2" => versionTwo.ProcessQueuedAsync(mapping, workItem, cancellationToken),
                _ => throw new InvalidOperationException($"Unexpected source version '{workItem.SourceVersion}'."),
            };
    }

    private sealed class SignalingProcessorLock(IIngestionProcessorLock inner) : IIngestionProcessorLock
    {
        private int _acquireCount;

        public int AcquireCount => Volatile.Read(ref _acquireCount);

        public TaskCompletionSource SecondAcquireStarted { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public Task<IAsyncDisposable> AcquireAsync(
            string mappingId,
            string sourceKey,
            CancellationToken cancellationToken = default)
        {
            if (Interlocked.Increment(ref _acquireCount) == 2)
            {
                SecondAcquireStarted.TrySetResult();
            }

            return inner.AcquireAsync(mappingId, sourceKey, cancellationToken);
        }
    }

    private sealed class FixedEmbedder : ITextEmbedder
    {
        public Task<IReadOnlyList<float[]>> EmbedAsync(IReadOnlyList<string> texts, CancellationToken cancellationToken = default) =>
            Task.FromResult<IReadOnlyList<float[]>>(texts.Select(_ => new[] { 1f, 0f, 0f, 0f }).ToArray());
    }

    private sealed class FailSecondEmbedder : ITextEmbedder
    {
        private int _calls;

        public Task<IReadOnlyList<float[]>> EmbedAsync(IReadOnlyList<string> texts, CancellationToken cancellationToken = default)
        {
            if (++_calls == 2)
            {
                throw new InvalidOperationException("Simulated embedding failure.");
            }

            return Task.FromResult<IReadOnlyList<float[]>>(texts.Select(_ => new[] { 1f, 0f, 0f, 0f }).ToArray());
        }
    }

    private sealed class BlockingEmbedder : ITextEmbedder
    {
        public TaskCompletionSource Started { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public TaskCompletionSource Release { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public async Task<IReadOnlyList<float[]>> EmbedAsync(IReadOnlyList<string> texts, CancellationToken cancellationToken = default)
        {
            Started.TrySetResult();
            await Release.Task.WaitAsync(cancellationToken);
            return texts.Select(_ => new[] { 1f, 0f, 0f, 0f }).ToArray();
        }
    }

    private sealed class SingleSourceProvider(IngestionSourceMapping mapping) : IIngestionSourceProvider
    {
        public Task<IReadOnlyList<IngestionSourceMapping>> GetSourcesAsync(CancellationToken cancellationToken = default) =>
            Task.FromResult<IReadOnlyList<IngestionSourceMapping>>([mapping]);
    }

    private sealed class SingleBlobRepository(string key, byte[] document) : ISqlRepository
    {
        public Task<IReadOnlyList<BlobRow>> GetBlobRowsAsync(string tableName, string keyColumn, string sourceColumn, IReadOnlyList<string> keys, CancellationToken cancellationToken = default) =>
            Task.FromResult<IReadOnlyList<BlobRow>>(keys.Contains(key) ? [new BlobRow(key, document)] : []);
        public Task<OrderRecord?> GetOrderByIdAsync(int orderId, CancellationToken cancellationToken = default) => throw new NotSupportedException();
        public Task<IReadOnlyList<OrderRecord>> SearchOrdersByCustomerAsync(string customerName, CancellationToken cancellationToken = default) => throw new NotSupportedException();
        public Task<long> GetCurrentChangeVersionAsync(CancellationToken cancellationToken = default) => throw new NotSupportedException();
        public Task<long?> GetMinimumValidChangeVersionAsync(string tableName, CancellationToken cancellationToken = default) => throw new NotSupportedException();
        public Task<IReadOnlyList<string>> GetSnapshotKeysAsync(string tableName, string keyColumn, int pageSize, string? afterKey, CancellationToken cancellationToken = default) => throw new NotSupportedException();
        public Task<IReadOnlyList<ChangedRow>> GetChangedRowsAsync(string tableName, string keyColumn, long lastVersion, long currentVersion, int pageSize, ChangedRow? after, CancellationToken cancellationToken = default) => throw new NotSupportedException();
        public Task<IReadOnlyList<TextRow>> GetTextRowsAsync(
            string tableName, string keyColumn, string sourceColumn, IReadOnlyList<string> keys, CancellationToken cancellationToken = default) =>
            Task.FromResult<IReadOnlyList<TextRow>>(Array.Empty<TextRow>());

        public Task<IReadOnlyList<UrlRow>> GetUrlRowsAsync(string tableName, string keyColumn, string sourceColumn, CancellationToken cancellationToken = default) => throw new NotSupportedException();
        public Task<IReadOnlyList<UrlRow>> GetUrlRowsPageAsync(string tableName, string keyColumn, string sourceColumn, int pageSize, string? afterKey, CancellationToken cancellationToken = default) => throw new NotSupportedException();
        public Task<UrlRow?> GetUrlRowAsync(string tableName, string keyColumn, string sourceColumn, string key, CancellationToken cancellationToken = default) => throw new NotSupportedException();
        public Task<bool> TableExistsAsync(string tableName, CancellationToken cancellationToken = default) => throw new NotSupportedException();
        public Task<bool> ColumnExistsAsync(string tableName, string columnName, CancellationToken cancellationToken = default) => throw new NotSupportedException();
    }

    private sealed class TestIndexGenerationStore : IIndexGenerationStore
    {
        public Task<long> GetCurrentAsync(CancellationToken cancellationToken = default) => Task.FromResult(0L);

        public Task<long> AdvanceAsync(long expectedCurrent, CancellationToken cancellationToken = default) =>
            Task.FromResult(expectedCurrent + 1);
    }
}
