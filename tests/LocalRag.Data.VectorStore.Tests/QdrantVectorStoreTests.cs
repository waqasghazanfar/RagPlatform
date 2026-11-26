using System.Net.Sockets;
using System.Text.Json;
using LocalRag.Shared;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Qdrant.Client;
using Qdrant.Client.Grpc;
using Xunit;
using Xunit.Abstractions;

namespace LocalRag.Data.VectorStore.Tests;

/// <summary>
/// Tests for <see cref="QdrantVectorStore"/>. The integration test requires a
/// running Qdrant instance (see <c>docker/docker-compose.yml</c>) and is reported
/// as Skipped when Qdrant is not reachable (or fails when
/// <c>LOCALRAG_REQUIRE_INTEGRATION=1</c>). The unit tests always run.
/// </summary>
public class QdrantVectorStoreTests
{
    private const string Host = "127.0.0.1";
    private static readonly int Port = int.Parse(Environment.GetEnvironmentVariable("LOCALRAG_TEST_QDRANT_PORT") ?? "6334");

    private readonly ITestOutputHelper _output;

    public QdrantVectorStoreTests(ITestOutputHelper output) => _output = output;

    [Fact]
    public async Task UpsertAsync_Throws_WhenChunkAndVectorCountsDiffer()
    {
        var store = CreateStore();

        var chunk = new ChunkMetadata
        {
            ChunkId = "chunk-1",
            SourceType = CitationSourceType.Document,
            SourceKey = "doc.pdf",
            Text = "text",
            Label = "doc.pdf",
        };

        // Validation happens before any network call, so this runs without Qdrant.
        var exception = await Assert.ThrowsAsync<ArgumentException>(() =>
            store.UpsertAsync(new[] { chunk }, Array.Empty<float[]>()));

        Assert.Contains("same length", exception.Message);
    }

    [Fact]
    public async Task SearchAsync_Throws_WhenTopKIsNotPositive()
    {
        var store = CreateStore();

        var exception = await Assert.ThrowsAsync<ArgumentOutOfRangeException>(() =>
            store.SearchAsync(new[] { 0.1f, 0.2f }, topK: 0));

        Assert.Equal("topK", exception.ParamName);
    }

    [Fact]
    public async Task PartDeletion_RequiresMappingScopeBeforeNetworkCall()
    {
        var store = CreateStore();

        await Assert.ThrowsAsync<ArgumentException>(() =>
            store.DeleteBySourceAsync("row", partKey: "text:title"));
        await Assert.ThrowsAsync<ArgumentException>(() =>
            store.DeleteBySourceAsync("row", exceptReplacementToken: "generation"));
        await Assert.ThrowsAsync<ArgumentException>(() =>
            store.DeleteBySourceAsync("row", exceptVersion: "v1", sourceScope: "mapping",
                partKey: "text:title", exceptReplacementToken: "generation"));
    }

    [Fact]
    public async Task UpsertAsync_RejectsOversizedRecordMetadataBeforeNetworkCall()
    {
        var store = CreateStore();
        var emptyRecord = new Dictionary<string, string> { ["title"] = "" };
        var overhead = JsonSerializer.SerializeToUtf8Bytes(emptyRecord).Length;
        var record = new Dictionary<string, string> { ["title"] = new string('x', 2049 - overhead) };
        var chunk = new ChunkMetadata
        {
            ChunkId = "chunk", SourceType = CitationSourceType.SqlRow, SourceKey = "row",
            Text = "text", Label = "row", Record = record,
        };

        Assert.Equal(2049, JsonSerializer.SerializeToUtf8Bytes(record).Length);
        var exception = await Assert.ThrowsAsync<ArgumentException>(() => store.UpsertAsync([chunk], [[1f, 0f, 0f, 0f]]));
        Assert.Contains("2048", exception.Message);
    }

    [SkippableFact]
    [Trait("Category", IntegrationGuard.Category)]
    public async Task UpsertAsync_AcceptsRecordMetadataAtSizeLimit()
    {
        IntegrationGuard.Require(await IsQdrantAvailableAsync(), $"Qdrant is not reachable at {Host}:{Port}.");

        var store = CreateStore($"localrag_test_{Guid.NewGuid():N}");
        float[] vector = [1f, 0f, 0f, 0f];
        var emptyRecord = new Dictionary<string, string> { ["title"] = "" };
        var overhead = JsonSerializer.SerializeToUtf8Bytes(emptyRecord).Length;
        var record = new Dictionary<string, string> { ["title"] = new string('x', 2048 - overhead) };
        Assert.Equal(2048, JsonSerializer.SerializeToUtf8Bytes(record).Length);
        try
        {
            await store.EnsureCollectionAsync();
            await store.UpsertAsync(
                [new ChunkMetadata { ChunkId = "chunk", SourceType = CitationSourceType.SqlRow, SourceKey = "row", Text = "text", Label = "row", Record = record }],
                [vector]);

            var result = Assert.Single(await store.SearchAsync(vector, 1));
            Assert.Equal(record["title"], result.Chunk.Record!["title"]);
        }
        finally
        {
            await store.DeleteCollectionAsync();
        }
    }

    [Fact]
    public async Task EnsureCollectionAsync_RejectsInvalidReplicationSettingsBeforeNetworkCall()
    {
        var store = CreateStore(settings: new VectorStoreOptions
        {
            ReplicationFactor = 1,
            WriteConsistencyFactor = 2,
        });

        var exception = await Assert.ThrowsAsync<InvalidOperationException>(() => store.EnsureCollectionAsync());

        Assert.Contains("WriteConsistencyFactor cannot exceed", exception.Message);
    }

    [SkippableFact]
    [Trait("Category", IntegrationGuard.Category)]
    public async Task EnsureCollectionAsync_IndexesNewAndExistingCollectionsWithoutChangingPoints()
    {
        IntegrationGuard.Require(await IsQdrantAvailableAsync(), $"Qdrant is not reachable at {Host}:{Port}.");

        using var client = new QdrantClient(Host, Port);
        foreach (var existing in new[] { false, true })
        {
            var collection = $"localrag_test_{Guid.NewGuid():N}";
            var store = CreateStore(collection);
            try
            {
                if (existing)
                {
                    await client.CreateCollectionAsync(collection, new VectorParams { Size = 4, Distance = Distance.Cosine });
                    await client.CreatePayloadIndexAsync(collection, "source_key", PayloadSchemaType.Keyword, wait: true);
                }
                else
                {
                    await store.EnsureCollectionAsync();
                }

                var chunk = new ChunkMetadata
                {
                    ChunkId = "existing-chunk",
                    SourceType = CitationSourceType.Document,
                    SourceKey = "source-1",
                    SourceVersion = "hash-version",
                    Text = "existing content",
                    Label = "source-1",
                };
                float[] vector = [1f, 0f, 0f, 0f];
                await store.UpsertAsync([chunk], [vector]);

                await store.EnsureCollectionAsync();
                await store.EnsureCollectionAsync();

                var info = await client.GetCollectionInfoAsync(collection);
                foreach (var field in new[] { "source_key", "source_scope", "part_key", "source_type", "source_version", "acl" })
                {
                    Assert.True(info.PayloadSchema.TryGetValue(field, out var index), $"Missing index {field}.");
                    Assert.Equal(PayloadSchemaType.Keyword, index.DataType);
                }

                var results = await store.SearchAsync(vector, 1, new VectorSearchFilter { SourceKey = "source-1" });
                Assert.Equal("hash-version", Assert.Single(results).Chunk.SourceVersion);
            }
            finally
            {
                await store.DeleteCollectionAsync();
            }
        }
    }

    [SkippableFact]
    [Trait("Category", IntegrationGuard.Category)]
    public async Task EnsureCollectionAsync_FailsFast_WhenExistingCollectionHasDifferentVectorSize()
    {
        IntegrationGuard.Require(await IsQdrantAvailableAsync(), $"Qdrant is not reachable at {Host}:{Port}.");

        var collection = $"localrag_test_{Guid.NewGuid():N}";
        var original = CreateStore(collection);
        var resized = CreateStore(collection, new VectorStoreOptions
        {
            Host = Host,
            Port = Port,
            CollectionName = collection,
            VectorSize = 8,
        });
        try
        {
            await original.EnsureCollectionAsync();

            var exception = await Assert.ThrowsAsync<InvalidOperationException>(() => resized.EnsureCollectionAsync());

            Assert.Contains("4-dimension", exception.Message, StringComparison.Ordinal);
            Assert.Contains("VectorStore:VectorSize is 8", exception.Message, StringComparison.Ordinal);
            await original.EnsureCollectionAsync();
        }
        finally
        {
            await original.DeleteCollectionAsync();
        }
    }

    [SkippableFact]
    [Trait("Category", IntegrationGuard.Category)]
    public async Task EnsureCollectionAsync_AppliesConfiguredTuningToNewCollection()
    {
        IntegrationGuard.Require(await IsQdrantAvailableAsync(), $"Qdrant is not reachable at {Host}:{Port}.");

        var collection = $"localrag_test_{Guid.NewGuid():N}";
        var store = CreateStore(collection, new VectorStoreOptions
        {
            Host = Host,
            Port = Port,
            CollectionName = collection,
            VectorSize = 4,
            OnDiskVectors = true,
            HnswM = 32,
            HnswEfConstruct = 128,
            ShardNumber = 2,
            ReplicationFactor = 1,
            WriteConsistencyFactor = 1,
            EnableScalarQuantization = true,
        });
        using var client = new QdrantClient(Host, Port);
        try
        {
            await store.EnsureCollectionAsync();
            var config = (await client.GetCollectionInfoAsync(collection)).Config;

            Assert.Equal(Memory.Cold, config.Params.VectorsConfig.Params.Memory);
            Assert.Equal(2u, config.Params.ShardNumber);
            Assert.Equal(1u, config.Params.ReplicationFactor);
            Assert.Equal(1u, config.Params.WriteConsistencyFactor);
            Assert.Equal(32u, config.HnswConfig.M);
            Assert.Equal(128u, config.HnswConfig.EfConstruct);
            Assert.Equal(QuantizationType.Int8, config.QuantizationConfig.Scalar.Type);
        }
        finally
        {
            await store.DeleteCollectionAsync();
        }
    }

    [SkippableFact]
    [Trait("Category", IntegrationGuard.Category)]
    public async Task LateWriteFromPriorGeneration_IsIsolatedFromActiveIndex()
    {
        IntegrationGuard.Require(await IsQdrantAvailableAsync(), $"Qdrant is not reachable at {Host}:{Port}.");

        var collection = $"localrag_test_{Guid.NewGuid():N}";
        var generations = new MutableIndexGenerationStore();
        var context = new IndexGenerationContext();
        var store = new QdrantVectorStore(
            Options.Create(new VectorStoreOptions
            {
                Host = Host,
                Port = Port,
                CollectionName = collection,
                VectorSize = 4,
            }),
            NullLogger<QdrantVectorStore>.Instance,
            generations,
            context);
        float[] vector = [1f, 0f, 0f, 0f];
        var chunk = new ChunkMetadata
        {
            ChunkId = "late-write",
            SourceType = CitationSourceType.Document,
            SourceKey = "row",
            Text = "stale",
            Label = "row",
        };

        try
        {
            await store.EnsureCollectionAsync();
            using (context.Enter(1))
            {
                await store.EnsureCollectionAsync();
            }

            await generations.AdvanceAsync(0);
            using (context.Enter(0))
            {
                await store.UpsertAsync([chunk], [vector]);
            }

            Assert.Empty(await store.SearchAsync(vector, 10));
        }
        finally
        {
            using (context.Enter(0))
            {
                await store.DeleteCollectionAsync();
            }

            using (context.Enter(1))
            {
                await store.DeleteCollectionAsync();
            }
        }
    }

    [SkippableFact]
    [Trait("Category", IntegrationGuard.Category)]
    public async Task CanUpsertAndSearch_WhenQdrantAvailable()
    {
        IntegrationGuard.Require(
            await IsQdrantAvailableAsync(),
            $"Qdrant is not reachable at {Host}:{Port}. Start it with 'docker compose up -d qdrant'.");

        var store = CreateStore(collectionName: $"localrag_test_{Guid.NewGuid():N}");

        try
        {
            await store.EnsureCollectionAsync();

            var chunk = new ChunkMetadata
            {
                ChunkId = "test-chunk-1",
                SourceType = CitationSourceType.Document,
                SourceKey = "test-doc.pdf",
                Position = 3,
                Text = "Hello from the integration test",
                Label = "test-doc.pdf, page 3",
            };

            float[] vector = [0.1f, 0.2f, 0.3f, 0.4f];

            await store.UpsertAsync(new[] { chunk }, new[] { vector });

            var results = await store.SearchAsync(vector, topK: 1);

            var hit = Assert.Single(results);
            Assert.Equal("test-chunk-1", hit.Chunk.ChunkId);
            Assert.Equal(CitationSourceType.Document, hit.Chunk.SourceType);
            Assert.Equal("test-doc.pdf", hit.Chunk.SourceKey);
            Assert.Equal(3, hit.Chunk.Position);
            Assert.Equal("test-doc.pdf, page 3", hit.Chunk.Label);
            Assert.InRange(hit.Score, 0.99f, 1.0f);
        }
        finally
        {
            await store.DeleteCollectionAsync();
        }
    }

    [SkippableFact]
    [Trait("Category", IntegrationGuard.Category)]
    public async Task UpsertAsync_ReplayingChunksOverwritesPointsAndPreservesOtherSources()
    {
        IntegrationGuard.Require(await IsQdrantAvailableAsync(), $"Qdrant is not reachable at {Host}:{Port}.");

        var store = CreateStore($"localrag_test_{Guid.NewGuid():N}");
        float[] vector = [1f, 0f, 0f, 0f];
        try
        {
            await store.EnsureCollectionAsync();
            var original = new[]
            {
                new ChunkMetadata { ChunkId = "table-row-0", SourceType = CitationSourceType.Document, SourceKey = "row", SourceVersion = "1", Position = 0, Text = "first", Label = "row" },
                new ChunkMetadata { ChunkId = "table-row-1", SourceType = CitationSourceType.Document, SourceKey = "row", SourceVersion = "1", Position = 1, Text = "second", Label = "row" },
            };
            var other = new ChunkMetadata { ChunkId = "other-0", SourceType = CitationSourceType.Document, SourceKey = "other", SourceVersion = "1", Text = "unrelated", Label = "other" };
            await store.UpsertAsync(original, [vector, vector]);
            await store.UpsertAsync([other], [vector]);

            await store.UpsertAsync(original, [vector, vector]);
            await store.DeleteBySourceAsync("row", "1");
            var replayed = await store.SearchAsync(vector, 10, new VectorSearchFilter { SourceKey = "row" });
            Assert.Equal(new[] { "table-row-0", "table-row-1" }, replayed.Select(hit => hit.Chunk.ChunkId).OrderBy(id => id));
            Assert.All(replayed, hit => Assert.Equal("1", hit.Chunk.SourceVersion));

            var updated = new ChunkMetadata { ChunkId = "table-row-0", SourceType = CitationSourceType.Document, SourceKey = "row", SourceVersion = "2", Position = 0, Text = "shorter", Label = "row" };
            await store.UpsertAsync([updated], [vector]);
            await store.DeleteBySourceAsync("row", "2");
            await store.UpsertAsync([updated], [vector]);
            await store.DeleteBySourceAsync("row", "2");

            var current = Assert.Single(await store.SearchAsync(vector, 10, new VectorSearchFilter { SourceKey = "row" }));
            Assert.Equal("table-row-0", current.Chunk.ChunkId);
            Assert.Equal("2", current.Chunk.SourceVersion);
            Assert.Equal("shorter", current.Chunk.Text);
            var unrelated = Assert.Single(await store.SearchAsync(vector, 10, new VectorSearchFilter { SourceKey = "other" }));
            Assert.Equal("other-0", unrelated.Chunk.ChunkId);
        }
        finally
        {
            await store.DeleteCollectionAsync();
        }
    }

    [SkippableFact]
    [Trait("Category", IntegrationGuard.Category)]
    public async Task DeleteBySourceAsync_RemovesOlderAndLegacyPoints_WhenQdrantAvailable()
    {
        IntegrationGuard.Require(await IsQdrantAvailableAsync(), $"Qdrant is not reachable at {Host}:{Port}.");

        var store = CreateStore(collectionName: $"localrag_test_{Guid.NewGuid():N}");
        float[] vector = [1f, 0f, 0f, 0f];

        try
        {
            await store.EnsureCollectionAsync();

            var chunks = new[]
            {
                new ChunkMetadata
                {
                    ChunkId = "legacy-chunk",
                    SourceType = CitationSourceType.Document,
                    SourceKey = "source-1",
                    Text = "legacy content",
                    Label = "source-1",
                },
                new ChunkMetadata
                {
                    ChunkId = "old-version-chunk",
                    SourceType = CitationSourceType.Document,
                    SourceKey = "source-1",
                    SourceVersion = "version-1",
                    Text = "old content",
                    Label = "source-1",
                },
                new ChunkMetadata
                {
                    ChunkId = "current-version-chunk",
                    SourceType = CitationSourceType.Document,
                    SourceKey = "source-1",
                    SourceVersion = "version-2",
                    Text = "current content",
                    Label = "source-1",
                },
                new ChunkMetadata
                {
                    ChunkId = "other-source-chunk",
                    SourceType = CitationSourceType.Document,
                    SourceKey = "source-2",
                    SourceVersion = "version-1",
                    Text = "other source content",
                    Label = "source-2",
                },
            };

            await store.UpsertAsync(chunks, Enumerable.Repeat(vector, chunks.Length).ToArray());
            await store.DeleteBySourceAsync("source-1", exceptVersion: "version-2");

            var retained = await store.SearchAsync(vector, topK: 10, filter: new VectorSearchFilter { SourceKey = "source-1" });
            var retainedHit = Assert.Single(retained);
            Assert.Equal("current-version-chunk", retainedHit.Chunk.ChunkId);
            Assert.Equal("version-2", retainedHit.Chunk.SourceVersion);

            await store.DeleteBySourceAsync("source-1");

            var deleted = await store.SearchAsync(vector, topK: 10, filter: new VectorSearchFilter { SourceKey = "source-1" });
            Assert.Empty(deleted);
            var unrelated = await store.SearchAsync(vector, topK: 10, filter: new VectorSearchFilter { SourceKey = "source-2" });
            Assert.Equal("other-source-chunk", Assert.Single(unrelated).Chunk.ChunkId);
        }
        finally
        {
            await store.DeleteCollectionAsync();
        }
    }

    [SkippableFact]
    [Trait("Category", IntegrationGuard.Category)]
    public async Task DeleteBySourceAsync_RestrictsDeletionToSourceScope_WhenQdrantAvailable()
    {
        IntegrationGuard.Require(await IsQdrantAvailableAsync(), $"Qdrant is not reachable at {Host}:{Port}.");

        var store = CreateStore(collectionName: $"localrag_test_{Guid.NewGuid():N}");
        float[] vector = [1f, 0f, 0f, 0f];
        try
        {
            await store.EnsureCollectionAsync();
            var chunks = new[]
            {
                new ChunkMetadata { ChunkId = "scope-a-old", SourceType = CitationSourceType.Document, SourceKey = "shared", SourceScope = "mapping-a", SourceVersion = "1", Text = "old", Label = "old" },
                new ChunkMetadata { ChunkId = "scope-a-current", SourceType = CitationSourceType.Document, SourceKey = "shared", SourceScope = "mapping-a", SourceVersion = "2", Text = "current", Label = "current" },
                new ChunkMetadata { ChunkId = "scope-b", SourceType = CitationSourceType.Document, SourceKey = "shared", SourceScope = "mapping-b", SourceVersion = "1", Text = "other mapping", Label = "other mapping" },
                new ChunkMetadata { ChunkId = "legacy-unscoped", SourceType = CitationSourceType.Url, SourceKey = "shared", SourceVersion = "1", Text = "legacy", Label = "legacy" },
            };
            await store.UpsertAsync(chunks, Enumerable.Repeat(vector, chunks.Length).ToArray());

            await store.DeleteBySourceAsync("shared", exceptVersion: "2", sourceScope: "mapping-a");

            var retained = await store.SearchAsync(vector, topK: 10, filter: new VectorSearchFilter { SourceKey = "shared" });
            Assert.Equal(
                new[] { "legacy-unscoped", "scope-a-current", "scope-b" },
                retained.Select(result => result.Chunk.ChunkId).OrderBy(id => id));
            Assert.Equal("mapping-a", retained.Single(result => result.Chunk.ChunkId == "scope-a-current").Chunk.SourceScope);

            await store.DeleteBySourceAsync("shared", sourceScope: "mapping-a");

            var afterDelete = await store.SearchAsync(vector, topK: 10, filter: new VectorSearchFilter { SourceKey = "shared" });
            Assert.Equal(new[] { "legacy-unscoped", "scope-b" }, afterDelete.Select(result => result.Chunk.ChunkId).OrderBy(id => id));
        }
        finally
        {
            await store.DeleteCollectionAsync();
        }
    }

    [SkippableFact]
    [Trait("Category", IntegrationGuard.Category)]
    public async Task Parts_KeepRecordAndMappingIdentityDuringReplacementAndDeletion()
    {
        IntegrationGuard.Require(await IsQdrantAvailableAsync(), $"Qdrant is not reachable at {Host}:{Port}.");

        var store = CreateStore($"localrag_test_{Guid.NewGuid():N}");
        float[] vector = [1f, 0f, 0f, 0f];
        try
        {
            await store.EnsureCollectionAsync();
            var chunks = new[]
            {
                new ChunkMetadata { ChunkId = "chunk-0", SourceType = CitationSourceType.SqlRow, SourceKey = "row", SourceScope = "mapping", PartKey = "text:title", SourceVersion = "1", Text = "title", Label = "row" },
                new ChunkMetadata { ChunkId = "chunk-1", SourceType = CitationSourceType.SqlRow, SourceKey = "row", SourceScope = "mapping", PartKey = "text:title", SourceVersion = "1", Text = "old title tail", Label = "row" },
                new ChunkMetadata { ChunkId = "chunk-0", SourceType = CitationSourceType.Document, SourceKey = "row", SourceScope = "mapping", PartKey = "file:attachment", SourceVersion = "1", Text = "file", Label = "row" },
                new ChunkMetadata { ChunkId = "chunk-0", SourceType = CitationSourceType.SqlRow, SourceKey = "other", SourceScope = "mapping", PartKey = "text:title", SourceVersion = "1", Text = "other row", Label = "other" },
                new ChunkMetadata { ChunkId = "chunk-0", SourceType = CitationSourceType.SqlRow, SourceKey = "row", SourceScope = "other-mapping", PartKey = "text:title", SourceVersion = "1", Text = "other mapping", Label = "row" },
            };
            await store.UpsertAsync(chunks, Enumerable.Repeat(vector, chunks.Length).ToArray());
            Assert.Equal(5, (await store.SearchAsync(vector, 10)).Count);

            var replacement = new ChunkMetadata
            {
                ChunkId = "chunk-0", SourceType = CitationSourceType.SqlRow, SourceKey = "row",
                SourceScope = "mapping", PartKey = "text:title", SourceVersion = "2", Text = "new title", Label = "row",
                Record = new Dictionary<string, string> { ["Title"] = "عنوان" },
            };
            await store.UpsertAsync([replacement], [vector]);
            await store.DeleteBySourceAsync("row", "2", sourceScope: "mapping", partKey: "text:title");
            var afterUpdate = await store.SearchAsync(vector, 10);
            Assert.Equal(4, afterUpdate.Count);
            Assert.Contains(afterUpdate, hit => hit.Chunk.PartKey == "text:title" && hit.Chunk.Text == "new title");
            Assert.Equal("عنوان", afterUpdate.Single(hit => hit.Chunk.Text == "new title").Chunk.Record!["Title"]);
            Assert.Contains(afterUpdate, hit => hit.Chunk.PartKey == "file:attachment" && hit.Chunk.Text == "file");

            await store.DeleteBySourceAsync("row", sourceScope: "mapping", partKey: "text:title");
            var afterPartDelete = await store.SearchAsync(vector, 10);
            Assert.Equal(3, afterPartDelete.Count);
            Assert.Contains(afterPartDelete, hit => hit.Chunk.Text == "file");

            await store.DeleteBySourceAsync("row", sourceScope: "mapping");
            var afterRecordDelete = await store.SearchAsync(vector, 10);
            Assert.Equal(new[] { "other mapping", "other row" }, afterRecordDelete.Select(hit => hit.Chunk.Text).OrderBy(text => text));
        }
        finally
        {
            await store.DeleteCollectionAsync();
        }
    }

    [SkippableFact]
    [Trait("Category", IntegrationGuard.Category)]
    public async Task SearchAsync_PreservesRankingLimitsCombinedFiltersAndScoreThreshold_WhenQdrantAvailable()
    {
        IntegrationGuard.Require(await IsQdrantAvailableAsync(), $"Qdrant is not reachable at {Host}:{Port}.");

        var store = CreateStore($"localrag_test_{Guid.NewGuid():N}");
        try
        {
            await store.EnsureCollectionAsync();
            var chunks = new[]
            {
                new ChunkMetadata { ChunkId = "best", SourceType = CitationSourceType.Document, SourceKey = "shared", SourceVersion = "hash", Position = 3, Text = "best text", Label = "best label", Url = "https://legacy.example/files/a%20b.pdf" },
                new ChunkMetadata { ChunkId = "second", SourceType = CitationSourceType.Url, SourceKey = "shared", Text = "url text", Label = "url label" },
                new ChunkMetadata { ChunkId = "third", SourceType = CitationSourceType.Document, SourceKey = "other", Text = "other text", Label = "other label" },
            };
            await store.UpsertAsync(chunks, [[1f, 0f, 0f, 0f], [0.8f, 0.6f, 0f, 0f], [0f, 1f, 0f, 0f]]);

            var ranked = await store.SearchAsync([1f, 0f, 0f, 0f], 2);
            Assert.Equal(new[] { "best", "second" }, ranked.Select(result => result.Chunk.ChunkId));
            Assert.True(ranked[0].Score > ranked[1].Score);
            Assert.Equal("hash", ranked[0].Chunk.SourceVersion);
            Assert.Equal(3, ranked[0].Chunk.Position);
            Assert.Equal("best text", ranked[0].Chunk.Text);
            Assert.Equal("best label", ranked[0].Chunk.Label);
            Assert.Equal("https://legacy.example/files/a%20b.pdf", ranked[0].Chunk.Url);
            Assert.Null(ranked[1].Chunk.Url);

            var filtered = await store.SearchAsync([1f, 0f, 0f, 0f], 10,
                new VectorSearchFilter { SourceKey = "shared", SourceType = CitationSourceType.Url });
            Assert.Equal("second", Assert.Single(filtered).Chunk.ChunkId);
            var missing = await store.SearchAsync([1f, 0f, 0f, 0f], 10,
                new VectorSearchFilter { SourceKey = "other", SourceType = CitationSourceType.Url });
            Assert.Empty(missing);

            // Cosine scores against [1,0,0,0]: best 1.0, second 0.8, third 0.0.
            var relevant = await store.SearchAsync([1f, 0f, 0f, 0f], 10, new VectorSearchFilter { ScoreThreshold = 0.5f });
            Assert.Equal(new[] { "best", "second" }, relevant.Select(result => result.Chunk.ChunkId));
            var strict = await store.SearchAsync([1f, 0f, 0f, 0f], 10,
                new VectorSearchFilter { SourceKey = "shared", ScoreThreshold = 0.9f });
            Assert.Equal("best", Assert.Single(strict).Chunk.ChunkId);
        }
        finally
        {
            await store.DeleteCollectionAsync();
        }
    }

    [SkippableFact]
    [Trait("Category", IntegrationGuard.Category)]
    public async Task SearchAsync_AppliesSourceTypeFilter_WhenQdrantAvailable()
    {
        IntegrationGuard.Require(await IsQdrantAvailableAsync(), $"Qdrant is not reachable at {Host}:{Port}.");

        var store = CreateStore(collectionName: $"localrag_test_{Guid.NewGuid():N}");

        try
        {
            await store.EnsureCollectionAsync();

            var docChunk = new ChunkMetadata
            {
                ChunkId = "doc-chunk",
                SourceType = CitationSourceType.Document,
                SourceKey = "doc.pdf",
                Text = "document text",
                Label = "doc.pdf",
            };

            var urlChunk = new ChunkMetadata
            {
                ChunkId = "url-chunk",
                SourceType = CitationSourceType.Url,
                SourceKey = "https://example.com",
                Text = "url text",
                Label = "https://example.com",
            };

            float[] vector = [1f, 0f, 0f, 0f];

            await store.UpsertAsync(new[] { docChunk, urlChunk }, new[] { vector, vector });

            var filtered = await store.SearchAsync(
                vector,
                topK: 10,
                filter: new VectorSearchFilter { SourceType = CitationSourceType.Url });

            var hit = Assert.Single(filtered);
            Assert.Equal("url-chunk", hit.Chunk.ChunkId);
            Assert.Equal(CitationSourceType.Url, hit.Chunk.SourceType);
        }
        finally
        {
            await store.DeleteCollectionAsync();
        }
    }

    private static QdrantVectorStore CreateStore(
        string collectionName = "localrag_test",
        VectorStoreOptions? settings = null)
    {
        var options = Options.Create(settings ?? new VectorStoreOptions
        {
            Host = Host,
            Port = Port,
            CollectionName = collectionName,
            VectorSize = 4,
        });

        return new QdrantVectorStore(
            options,
            NullLogger<QdrantVectorStore>.Instance,
            new TestIndexGenerationStore(),
            new IndexGenerationContext());
    }

    [Fact]
    public void GetGenerationCollectionName_UsesConfiguredNameForInitialGeneration()
    {
        Assert.Equal("localrag", QdrantVectorStore.GetGenerationCollectionName("localrag", 0));
        Assert.Equal("localrag__g7", QdrantVectorStore.GetGenerationCollectionName("localrag", 7));
    }

    private sealed class TestIndexGenerationStore : IIndexGenerationStore
    {
        public Task<long> GetCurrentAsync(CancellationToken cancellationToken = default) => Task.FromResult(0L);

        public Task<long> AdvanceAsync(long expectedCurrent, CancellationToken cancellationToken = default) =>
            Task.FromResult(expectedCurrent + 1);
    }

    private sealed class MutableIndexGenerationStore : IIndexGenerationStore
    {
        private long _current;

        public Task<long> GetCurrentAsync(CancellationToken cancellationToken = default) =>
            Task.FromResult(Interlocked.Read(ref _current));

        public Task<long> AdvanceAsync(long expectedCurrent, CancellationToken cancellationToken = default)
        {
            if (Interlocked.CompareExchange(ref _current, expectedCurrent + 1, expectedCurrent) != expectedCurrent)
            {
                throw new InvalidOperationException("The vector index generation changed.");
            }

            return Task.FromResult(expectedCurrent + 1);
        }
    }

    private static async Task<bool> IsQdrantAvailableAsync()
    {
        // Fast reachability probe with a short timeout, so the suite skips
        // quickly on machines without a Qdrant container instead of waiting for
        // the gRPC client's full connection timeout.
        try
        {
            using var client = new TcpClient();
            using var cts = new CancellationTokenSource(TimeSpan.FromMilliseconds(500));
            await client.ConnectAsync(Host, Port, cts.Token);
            return true;
        }
        catch
        {
            return false;
        }
    }
}
