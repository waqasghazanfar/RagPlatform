using DotNet.Testcontainers.Builders;
using LocalRag.Data.Sql;
using LocalRag.Data.VectorStore;
using LocalRag.Documents.Parsing;
using LocalRag.Ingestion.Worker;
using LocalRag.Shared;
using LocalRag.SyncState;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Xunit;

namespace LocalRag.SyncState.Tests;

public sealed class SyntheticSqlRecordIntegrationTests(PostgreSqlFixture fixture) : IClassFixture<PostgreSqlFixture>
{
    [SyntheticSqlFact]
    [Trait("Category", "Integration")]
    public async Task UntrackedCategory_IndexesUpdatesAndDeletesThroughTheQueue()
    {
        var connectionString = Environment.GetEnvironmentVariable("LOCALRAG_SYNTHETIC_SQL_CONNECTION");
        Assert.False(string.IsNullOrWhiteSpace(connectionString), "Set LOCALRAG_SYNTHETIC_SQL_CONNECTION.");
        var database = $"localrag_synthetic_{Guid.NewGuid():N}";
        var master = new SqlConnectionStringBuilder(connectionString) { InitialCatalog = "master", Pooling = false };
        var source = new SqlConnectionStringBuilder(master.ConnectionString) { InitialCatalog = database };
        var created = false;
        try
        {
            await ExecuteSqlAsync(master.ConnectionString, $"CREATE DATABASE [{database}]");
            created = true;
            await ExecuteSqlAsync(source.ConnectionString,
                "CREATE TABLE dbo.Category (Id int NOT NULL PRIMARY KEY, Name nvarchar(max) NULL); " +
                "INSERT INTO dbo.Category (Id, Name) VALUES (1, N'Synthetic alpha'), (2, N'Synthetic beta');");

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
            var generations = provider.GetRequiredService<IIndexGenerationStore>();
            var generationContext = provider.GetRequiredService<IndexGenerationContext>();
            var vectors = new QdrantVectorStore(Options.Create(new VectorStoreOptions
            {
                Host = qdrant.Hostname,
                Port = qdrant.GetMappedPublicPort(6334),
                CollectionName = $"synthetic_{Guid.NewGuid():N}",
                VectorSize = 4,
            }), NullLogger<QdrantVectorStore>.Instance, generations, generationContext);
            await vectors.EnsureCollectionAsync();

            var mapping = new IngestionSourceMapping
            {
                TableName = "dbo.Category", SchemaName = "dbo", ObjectName = "Category",
                KeyColumn = "Id", RecordKeyColumn = "Id", SourceColumn = "record",
                ContentKind = IngestionContentKind.SqlRecord, RecordColumns = ["Name"],
                CitationLabelTemplate = "Category #{KeyValue}",
            };
            var sourceProvider = new SingleSourceProvider(mapping);
            var sqlOptions = Options.Create(new SqlRepositoryOptions { ConnectionString = source.ConnectionString });
            var reader = new SqlRecordReader(new ConfiguredSqlConnectionStringProvider(sqlOptions), sqlOptions);
            var options = Options.Create(new IngestionOptions { ChangePageSize = 10, QueueClaimBatchSize = 10 });
            var scanStore = provider.GetRequiredService<ISqlRecordScanStore>();
            var detector = new IngestionDetectorRunner(sourceProvider, new SqlServerRepository(sqlOptions),
                provider.GetRequiredService<ISyncStateStore>(), provider.GetRequiredService<IIngestionDetectorLock>(),
                options, NullLogger<IngestionDetectorRunner>.Instance, scanStore, recordReader: reader,
                lifecycleLock: provider.GetRequiredService<IIngestionLifecycleLock>(),
                commands: provider.GetRequiredService<IPendingCommandStore>(),
                indexGenerations: generations, generationContext: generationContext);
            var pipeline = new SqlRecordIngestionPipeline(reader, new HtmlDocumentParser(),
                new ChunkEmbedder(new TextChunker(), new FixedEmbedder(), vectors),
                provider.GetRequiredService<IDocumentIngestionStatusStore>(), scanStore);
            var processor = new IngestionQueueProcessor(sourceProvider, provider.GetRequiredService<IIngestionQueue>(),
                provider.GetRequiredService<IIngestionProcessorLock>(), pipeline, options,
                NullLogger<IngestionQueueProcessor>.Instance, provider.GetRequiredService<IIngestionLifecycleLock>(),
                provider.GetRequiredService<IPendingCommandStore>(), generations, generationContext);
            var dbFactory = provider.GetRequiredService<IDbContextFactory<SyncStateDbContext>>();
            await using var db = await dbFactory.CreateDbContextAsync();
            float[] query = [1f, 0f, 0f, 0f];

            await detector.RunOnceAsync();
            await processor.RunOnceAsync();
            var initial = await vectors.SearchAsync(query, 10);
            Assert.Equal(2, initial.Count);
            Assert.Contains(initial, hit => hit.Chunk.SourceKey == "1" && hit.Chunk.Text.Contains("Synthetic alpha"));
            Assert.Contains(initial, hit => hit.Chunk.SourceKey == "2" && hit.Chunk.Text.Contains("Synthetic beta"));
            Assert.All(initial, hit => Assert.Equal(CitationSourceType.SqlRow, hit.Chunk.SourceType));
            Assert.Equal("Category #1", Assert.Single(initial, hit => hit.Chunk.SourceKey == "1").Chunk.Label);
            Assert.Equal(2, await db.DocumentIngestionStatuses.CountAsync(status => status.Status == DocumentIngestionStatusCode.Indexed));

            await detector.RunOnceAsync();
            Assert.Equal(2, await db.IngestionWorkItems.CountAsync());

            await ExecuteSqlAsync(source.ConnectionString,
                "UPDATE dbo.Category SET Name = N'Synthetic revised' WHERE Id = 1; DELETE dbo.Category WHERE Id = 2;");
            await detector.RunOnceAsync();
            await processor.RunOnceAsync();
            var updated = Assert.Single(await vectors.SearchAsync(query, 10));
            Assert.Equal("1", updated.Chunk.SourceKey);
            Assert.Contains("Synthetic revised", updated.Chunk.Text);
            Assert.DoesNotContain("Synthetic alpha", updated.Chunk.Text);
            Assert.Equal(1, await db.DocumentIngestionStatuses.CountAsync(status => status.Status == DocumentIngestionStatusCode.Indexed));
            Assert.False(await db.DocumentIngestionStatuses.AnyAsync(status => status.DocumentKey == "2"));
            Assert.False(await db.IngestionWorkItems.AnyAsync(item => item.Status != IngestionWorkItemStatus.Completed));
        }
        finally
        {
            if (created)
            {
                await ExecuteSqlAsync(master.ConnectionString, $"DROP DATABASE [{database}]");
            }
        }
    }

    private static async Task ExecuteSqlAsync(string connectionString, string sql)
    {
        await using var connection = new SqlConnection(connectionString);
        await connection.OpenAsync();
        await using var command = new SqlCommand(sql, connection);
        await command.ExecuteNonQueryAsync();
    }

    private sealed class FixedEmbedder : ITextEmbedder
    {
        public Task<IReadOnlyList<float[]>> EmbedAsync(IReadOnlyList<string> texts, CancellationToken cancellationToken = default) =>
            Task.FromResult<IReadOnlyList<float[]>>(texts.Select(_ => new[] { 1f, 0f, 0f, 0f }).ToArray());
    }

    private sealed class SingleSourceProvider(IngestionSourceMapping mapping) : IIngestionSourceProvider
    {
        public Task<IReadOnlyList<IngestionSourceMapping>> GetSourcesAsync(CancellationToken cancellationToken = default) =>
            Task.FromResult<IReadOnlyList<IngestionSourceMapping>>([mapping]);
    }
}

public sealed class SyntheticSqlFactAttribute : FactAttribute
{
    public SyntheticSqlFactAttribute()
    {
        if (string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("LOCALRAG_SYNTHETIC_SQL_CONNECTION")) &&
            Environment.GetEnvironmentVariable("LOCALRAG_REQUIRE_INTEGRATION") != "1")
        {
            Skip = "Set LOCALRAG_SYNTHETIC_SQL_CONNECTION to opt in to temporary SQL database creation.";
        }
    }
}
