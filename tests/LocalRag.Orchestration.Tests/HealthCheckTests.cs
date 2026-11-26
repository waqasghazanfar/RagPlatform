using System.Net;
using System.Net.Http.Headers;
using LocalRag.Data.VectorStore;
using LocalRag.Shared;
using LocalRag.SyncState;
using LocalRag.Web;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Diagnostics.HealthChecks;
using Microsoft.Extensions.Options;
using Xunit;

namespace LocalRag.Orchestration.Tests;

public sealed class HealthCheckTests
{
    [Fact]
    public async Task LlmEndpointHealthCheck_RequestsModelsEndpointWithConfiguredApiKey()
    {
        var handler = new CapturingHandler(HttpStatusCode.OK);
        var check = new LlmEndpointHealthCheck(
            new SingleClientFactory(handler),
            Options.Create(new LlmProviderOptions
            {
                Chat = new ChatModelOptions
                {
                    Endpoint = "https://chat.example.test/v1",
                    ModelId = "qwen3:8b",
                    ApiKey = "chat-key",
                },
                Embedding = new EmbeddingModelOptions
                {
                    Endpoint = "https://embed.example.test/v1",
                    ModelId = "embedding-model",
                    ApiKey = "embedding-key",
                },
            }));

        var result = await check.CheckHealthAsync(new HealthCheckContext());

        Assert.Equal(HealthStatus.Healthy, result.Status);
        Assert.Equal(new Uri("https://chat.example.test/v1/models"), handler.RequestUri);
        Assert.Equal(new AuthenticationHeaderValue("Bearer", "chat-key"), handler.Authorization);
    }

    [Fact]
    public async Task LlmEndpointHealthCheck_ReturnsUnhealthyWhenModelsEndpointRejectsRequest()
    {
        var check = new LlmEndpointHealthCheck(
            new SingleClientFactory(new CapturingHandler(HttpStatusCode.ServiceUnavailable)),
            Options.Create(new LlmProviderOptions
            {
                Endpoint = "http://llm.example.test/v1",
                ModelId = "qwen3:8b",
            }));

        var result = await check.CheckHealthAsync(new HealthCheckContext());

        Assert.Equal(HealthStatus.Unhealthy, result.Status);
    }

    [Fact]
    public async Task SyncStateHealthCheck_ReturnsHealthyWhenSchemaIsAvailable()
    {
        await using var connection = new SqliteConnection("Data Source=:memory:");
        await connection.OpenAsync();
        var options = new DbContextOptionsBuilder<SyncStateDbContext>()
            .UseSqlite(connection)
            .Options;
        await using (var dbContext = new SyncStateDbContext(options))
        {
            await dbContext.Database.EnsureCreatedAsync();
        }

        var check = new SyncStateHealthCheck(new TestDbContextFactory(options));

        var result = await check.CheckHealthAsync(new HealthCheckContext());

        Assert.Equal(HealthStatus.Healthy, result.Status);
    }

    [Fact]
    public async Task QdrantHealthCheck_ReturnsHealthyWhenCollectionIsAvailable()
    {
        var check = new QdrantHealthCheck(new FakeVectorStore(isHealthy: true));

        var result = await check.CheckHealthAsync(new HealthCheckContext());

        Assert.Equal(HealthStatus.Healthy, result.Status);
    }

    [Fact]
    public async Task QdrantHealthCheck_ReturnsUnhealthyWhenCollectionIsUnavailable()
    {
        var check = new QdrantHealthCheck(new FakeVectorStore(isHealthy: false));

        var result = await check.CheckHealthAsync(new HealthCheckContext());

        Assert.Equal(HealthStatus.Unhealthy, result.Status);
    }

    private sealed class TestDbContextFactory(DbContextOptions<SyncStateDbContext> options)
        : IDbContextFactory<SyncStateDbContext>
    {
        public SyncStateDbContext CreateDbContext() => new(options);

        public Task<SyncStateDbContext> CreateDbContextAsync(CancellationToken cancellationToken = default) =>
            Task.FromResult(CreateDbContext());
    }

    private sealed class CapturingHandler(HttpStatusCode statusCode) : HttpMessageHandler
    {
        public Uri? RequestUri { get; private set; }

        public AuthenticationHeaderValue? Authorization { get; private set; }

        protected override Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request,
            CancellationToken cancellationToken)
        {
            RequestUri = request.RequestUri;
            Authorization = request.Headers.Authorization;
            return Task.FromResult(new HttpResponseMessage(statusCode));
        }
    }

    private sealed class SingleClientFactory(HttpMessageHandler handler) : IHttpClientFactory
    {
        public HttpClient CreateClient(string name) => new(handler, disposeHandler: false);
    }

    private sealed class FakeVectorStore(bool isHealthy) : IVectorStore
    {
        public Task<bool> CheckHealthAsync(CancellationToken cancellationToken = default) => Task.FromResult(isHealthy);

        public Task EnsureCollectionAsync(CancellationToken cancellationToken = default) => Task.CompletedTask;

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

        public Task DeleteCollectionAsync(CancellationToken cancellationToken = default) => Task.CompletedTask;
    }
}
