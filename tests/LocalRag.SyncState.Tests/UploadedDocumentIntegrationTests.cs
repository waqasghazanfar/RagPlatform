using System.Text;
using ClosedXML.Excel;
using DotNet.Testcontainers.Builders;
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

public sealed class UploadedDocumentIntegrationTests(PostgreSqlFixture fixture) : IClassFixture<PostgreSqlFixture>
{
    [Fact]
    [Trait("Category", "Integration")]
    public async Task Uploads_AreIndexedCitedRebuiltAndRemovedIndependently()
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
        var documents = provider.GetRequiredService<IUploadedDocumentStore>();
        var generations = provider.GetRequiredService<IIndexGenerationStore>();
        var generationContext = provider.GetRequiredService<IndexGenerationContext>();
        var vectors = new QdrantVectorStore(Options.Create(new VectorStoreOptions
        {
            Host = qdrant.Hostname,
            Port = qdrant.GetMappedPublicPort(6334),
            CollectionName = $"uploads_{Guid.NewGuid():N}",
            VectorSize = 4,
        }), NullLogger<QdrantVectorStore>.Instance, generations, generationContext);
        await vectors.EnsureCollectionAsync();

        var first = await documents.AddAsync("policy.txt", Encoding.UTF8.GetBytes("Staff must complete security training."));
        var second = await documents.AddAsync("rules.xlsx", WorkbookBytes());
        var third = await documents.AddAsync("regulations.pdf", PdfBytes());
        var bad = await documents.AddAsync("invalid.pdf", [0x00, 0x01, 0x02]);
        var runner = new UploadedDocumentRunner(documents,
            provider.GetRequiredService<IIngestionLifecycleLock>(),
            provider.GetRequiredService<IIngestionProcessorLock>(),
            provider.GetRequiredService<IPendingCommandStore>(), generations, generationContext,
            TestDocumentParserResolver.Create(),
            new ChunkEmbedder(new TextChunker(), new FixedEmbedder(), vectors),
            NullLogger<UploadedDocumentRunner>.Instance);

        await Task.WhenAll(runner.RunOnceAsync(), runner.RunOnceAsync());
        Assert.Equal(UploadedDocumentStatus.Indexed, (await documents.GetAsync(first))!.Status);
        Assert.Equal(UploadedDocumentStatus.Indexed, (await documents.GetAsync(second))!.Status);
        Assert.Equal(UploadedDocumentStatus.Indexed, (await documents.GetAsync(third))!.Status);
        var failed = await documents.GetAsync(bad);
        Assert.Equal(UploadedDocumentStatus.Failed, failed!.Status);
        Assert.Contains("UnsupportedDocumentFormatException", failed.LastError);
        var initial = await vectors.SearchAsync([1f, 0f, 0f, 0f], 10);
        Assert.Contains(initial, hit => hit.Chunk.SourceKey == first.ToString("N") &&
            hit.Chunk.Label == "Important document: policy.txt" &&
            hit.Chunk.Url == $"documents/{first:N}" &&
            hit.Chunk.Text.Contains("security training"));
        Assert.Contains(initial, hit => hit.Chunk.SourceKey == second.ToString("N") &&
            hit.Chunk.Label == "Important document: rules.xlsx, sheet 'Rules'");
        Assert.Contains(initial, hit => hit.Chunk.SourceKey == third.ToString("N") &&
            hit.Chunk.Label == "Important document: regulations.pdf, page 1");
        Assert.All(initial, hit => Assert.Equal("important", hit.Chunk.Record!["documentClass"]));
        Assert.DoesNotContain(initial, hit => hit.Chunk.SourceKey == bad.ToString("N"));

        await documents.QueueReindexAsync();
        Assert.Equal(UploadedDocumentStatus.Pending, (await documents.GetAsync(first))!.Status);
        Assert.Equal(UploadedDocumentStatus.Failed, (await documents.GetAsync(bad))!.Status);
        await runner.RunOnceAsync();
        Assert.Equal(3, (await vectors.SearchAsync([1f, 0f, 0f, 0f], 10)).Count);

        await documents.RetryAsync(bad);
        Assert.Equal(UploadedDocumentStatus.Pending, (await documents.GetAsync(bad))!.Status);
        await runner.RunOnceAsync();
        Assert.Equal(UploadedDocumentStatus.Failed, (await documents.GetAsync(bad))!.Status);

        var generation = await generations.GetCurrentAsync();
        await generations.AdvanceAsync(generation);
        await provider.GetRequiredService<ISyncStateStore>().ClearAllAsync();
        await vectors.EnsureCollectionAsync();
        Assert.Empty(await vectors.SearchAsync([1f, 0f, 0f, 0f], 10));
        await runner.RunOnceAsync();
        Assert.Equal(generation + 1, (await documents.GetAsync(first))!.IndexedGeneration);
        Assert.Equal(3, (await vectors.SearchAsync([1f, 0f, 0f, 0f], 10)).Count);

        await documents.RequestDeletionAsync(first);
        await runner.RunOnceAsync();
        Assert.Null(await documents.GetAsync(first));
        var remaining = await vectors.SearchAsync([1f, 0f, 0f, 0f], 10);
        Assert.Equal(2, remaining.Count);
        Assert.Contains(remaining, hit => hit.Chunk.SourceKey == second.ToString("N"));
        Assert.Contains(remaining, hit => hit.Chunk.SourceKey == third.ToString("N"));

        var partial = await documents.AddAsync("partial.txt", Encoding.UTF8.GetBytes("one two three"));
        var failingRunner = new UploadedDocumentRunner(documents,
            provider.GetRequiredService<IIngestionLifecycleLock>(),
            provider.GetRequiredService<IIngestionProcessorLock>(),
            provider.GetRequiredService<IPendingCommandStore>(), generations, generationContext,
            TestDocumentParserResolver.Create(),
            new ChunkEmbedder(new TextChunker(1, 0), new FailSecondEmbedder(), vectors, embeddingBatchSize: 1),
            NullLogger<UploadedDocumentRunner>.Instance);
        await failingRunner.RunOnceAsync();
        Assert.Equal(UploadedDocumentStatus.Failed, (await documents.GetAsync(partial))!.Status);
        Assert.DoesNotContain(await vectors.SearchAsync([1f, 0f, 0f, 0f], 10),
            hit => hit.Chunk.SourceKey == partial.ToString("N"));
        await documents.RetryAsync(partial);
        await runner.RunOnceAsync();
        Assert.Equal(UploadedDocumentStatus.Indexed, (await documents.GetAsync(partial))!.Status);
    }

    [Fact]
    [Trait("Category", "Integration")]
    public async Task Uploads_ValidateInputsAndPaginateWithoutAnOverallDocumentLimit()
    {
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddSyncState(fixture.ConnectionString);
        await using var provider = services.BuildServiceProvider();
        await provider.GetRequiredService<IStateDatabaseInitializer>().InitializeAsync();
        var documents = provider.GetRequiredService<IUploadedDocumentStore>();
        await Assert.ThrowsAsync<ArgumentException>(() => documents.AddAsync("../policy.txt", [1]));
        await Assert.ThrowsAsync<ArgumentException>(() => documents.AddAsync("policy.exe", [1]));
        await Assert.ThrowsAsync<ArgumentException>(() => documents.AddAsync("policy.txt", []));
        await Assert.ThrowsAsync<ArgumentException>(() => documents.AddAsync("policy.txt", new byte[IUploadedDocumentStore.MaxFileBytes + 1]));

        var ids = new List<Guid>();
        try
        {
            for (var i = 0; i < IUploadedDocumentStore.PageSize + 1; i++)
            {
                ids.Add(await documents.AddAsync($"policy-{i}.txt", [1]));
            }
            Assert.Equal(IUploadedDocumentStore.PageSize + 1, (await documents.ListAsync(0)).Count);
            Assert.NotEmpty(await documents.ListAsync(IUploadedDocumentStore.PageSize));
        }
        finally
        {
            await using var db = await provider.GetRequiredService<IDbContextFactory<SyncStateDbContext>>().CreateDbContextAsync();
            await db.UploadedDocuments.Where(document => ids.Contains(document.Id)).ExecuteDeleteAsync();
        }
    }

    private static byte[] WorkbookBytes()
    {
        using var workbook = new XLWorkbook();
        workbook.Worksheets.Add("Rules").Cell(1, 1).Value = "Protect information";
        using var stream = new MemoryStream();
        workbook.SaveAs(stream);
        return stream.ToArray();
    }

    private static byte[] PdfBytes()
    {
        const string text = "BT /F1 12 Tf 72 720 Td (Follow the regulations) Tj ET";
        string[] objects =
        [
            "<< /Type /Catalog /Pages 2 0 R >>",
            "<< /Type /Pages /Kids [4 0 R] /Count 1 >>",
            "<< /Type /Font /Subtype /Type1 /BaseFont /Helvetica >>",
            "<< /Type /Page /Parent 2 0 R /MediaBox [0 0 612 792] /Contents 5 0 R /Resources << /Font << /F1 3 0 R >> >> >>",
            $"<< /Length {text.Length} >>\nstream\n{text}\nendstream",
        ];
        var builder = new StringBuilder("%PDF-1.4\n");
        var offsets = new List<int>();
        for (var i = 0; i < objects.Length; i++)
        {
            offsets.Add(builder.Length);
            builder.Append(i + 1).Append(" 0 obj\n").Append(objects[i]).Append("\nendobj\n");
        }
        var xref = builder.Length;
        builder.Append("xref\n0 ").Append(objects.Length + 1).Append("\n0000000000 65535 f \n");
        foreach (var offset in offsets)
        {
            builder.Append(offset.ToString("D10")).Append(" 00000 n \n");
        }
        builder.Append("trailer\n<< /Size ").Append(objects.Length + 1)
            .Append(" /Root 1 0 R >>\nstartxref\n").Append(xref).Append("\n%%EOF\n");
        return Encoding.ASCII.GetBytes(builder.ToString());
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
                throw new InvalidOperationException("Synthetic embedding failure.");
            }
            return Task.FromResult<IReadOnlyList<float[]>>(texts.Select(_ => new[] { 1f, 0f, 0f, 0f }).ToArray());
        }
    }
}
