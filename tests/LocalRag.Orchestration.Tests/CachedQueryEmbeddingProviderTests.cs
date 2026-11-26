using LocalRag.Data.VectorStore;
using LocalRag.Plugins.Rag;
using LocalRag.Shared;
using Microsoft.Extensions.AI;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using Xunit;

namespace LocalRag.Orchestration.Tests;

public sealed class CachedQueryEmbeddingProviderTests
{
    [Fact]
    public async Task RepeatedQuery_IsCached_AndDistinctQueryIsEmbedded()
    {
        var generator = new FakeGenerator();
        using var provider = CreateProvider(generator);

        var first = await provider.EmbedAsync("alpha");
        first[0] = 999;
        var repeated = await provider.EmbedAsync("alpha");
        var different = await provider.EmbedAsync("beta");

        Assert.Equal(new[] { 1f, 2f }, repeated);
        Assert.Equal(new[] { 1f, 2f }, different);
        Assert.Equal(new[] { "alpha", "beta" }, generator.Queries);
    }

    [Fact]
    public async Task FailedEmbedding_IsNotCached()
    {
        var generator = new FakeGenerator { FailNext = true };
        using var provider = CreateProvider(generator);

        await Assert.ThrowsAsync<InvalidOperationException>(() => provider.EmbedAsync("alpha"));
        Assert.Equal(new[] { 1f, 2f }, await provider.EmbedAsync("alpha"));
        Assert.Equal(new[] { "alpha", "alpha" }, generator.Queries);
    }

    [Fact]
    public async Task CancelledRequest_DoesNotReturnCachedValue()
    {
        var generator = new FakeGenerator();
        using var provider = CreateProvider(generator);
        await provider.EmbedAsync("alpha");
        using var cancellation = new CancellationTokenSource();
        cancellation.Cancel();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => provider.EmbedAsync("alpha", cancellation.Token));
        Assert.Single(generator.Queries);
    }

    [Fact]
    public async Task EntryLargerThanCacheLimit_IsNotRetained()
    {
        var generator = new FakeGenerator();
        using var provider = new CachedQueryEmbeddingProvider(generator, CreateOptions(), 1);

        await provider.EmbedAsync("alpha");
        await provider.EmbedAsync("alpha");

        Assert.Equal(new[] { "alpha", "alpha" }, generator.Queries);
    }

    [Fact]
    public async Task DistinctUnpairedSurrogates_DoNotShareAnEmbedding()
    {
        var generator = new FakeGenerator();
        using var provider = CreateProvider(generator);

        await provider.EmbedAsync("\ud800");
        await provider.EmbedAsync("\ud801");

        Assert.Equal(2, generator.Queries.Count);
    }

    [Fact]
    public async Task CancellingOneOfTwoConcurrentCallers_DoesNotCancelTheOther()
    {
        var generator = new BlockingGenerator();
        using var provider = new CachedQueryEmbeddingProvider(generator, CreateOptions());
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        using var cancellation = CancellationTokenSource.CreateLinkedTokenSource(timeout.Token);
        var first = provider.EmbedAsync("alpha", cancellation.Token);
        await generator.Started.Task.WaitAsync(timeout.Token);
        var second = provider.EmbedAsync("alpha", timeout.Token);
        try
        {
            cancellation.Cancel();
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => first);
            generator.Release.TrySetResult();
            Assert.Equal(new[] { 1f, 2f }, await second.WaitAsync(timeout.Token));
            Assert.Equal(1, generator.CallCount);
            Assert.Equal(new[] { 1f, 2f }, await provider.EmbedAsync("alpha", timeout.Token));
            Assert.Equal(1, generator.CallCount);
        }
        finally
        {
            generator.Release.TrySetResult();
        }
    }

    [Fact]
    public async Task OrchestrationRegistration_UsesCacheForRagSearches()
    {
        var generator = new FakeGenerator();
        var store = new RecordingStore();
        var configuration = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["Llm:Endpoint"] = "http://localhost:11434/v1",
            ["Llm:ModelId"] = "chat",
            ["Llm:EmbeddingModelId"] = "embedding",
        }).Build();
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddOrchestration(configuration);
        services.AddSingleton<IEmbeddingGenerator<string, Embedding<float>>>(generator);
        services.AddSingleton<IVectorStore>(store);
        using var provider = services.BuildServiceProvider();
        var plugin = provider.GetRequiredService<RagPlugin>();

        await plugin.SearchAsync("question");
        await plugin.SearchAsync("question");

        Assert.Equal(new[] { "question" }, generator.Queries);
        Assert.Equal(2, store.SearchCount);
        Assert.Equal(new[] { 1f, 2f }, store.LastVector);
    }

    private static CachedQueryEmbeddingProvider CreateProvider(FakeGenerator generator) => new(generator, CreateOptions());

    private static IOptions<LlmProviderOptions> CreateOptions() =>
        Options.Create(new LlmProviderOptions { Endpoint = "http://localhost:11434/v1", ModelId = "chat", EmbeddingModelId = "embedding" });

    private sealed class RecordingStore : IVectorStore
    {
        public int SearchCount { get; private set; }
        public float[]? LastVector { get; private set; }
        public Task<IReadOnlyList<VectorSearchResult>> SearchAsync(float[] queryVector, int topK, VectorSearchFilter? filter = null, CancellationToken cancellationToken = default)
        {
            SearchCount++;
            LastVector = queryVector;
            return Task.FromResult<IReadOnlyList<VectorSearchResult>>([]);
        }
        public Task<bool> CheckHealthAsync(CancellationToken cancellationToken = default) => throw new NotSupportedException();
        public Task EnsureCollectionAsync(CancellationToken cancellationToken = default) => throw new NotSupportedException();
        public Task UpsertAsync(IReadOnlyList<ChunkMetadata> chunks, IReadOnlyList<float[]> vectors, CancellationToken cancellationToken = default) => throw new NotSupportedException();
        public Task DeleteBySourceAsync(string sourceKey, string? exceptVersion = null, CancellationToken cancellationToken = default, string? sourceScope = null, string? partKey = null, string? exceptReplacementToken = null) => throw new NotSupportedException();
        public Task DeleteCollectionAsync(CancellationToken cancellationToken = default) => throw new NotSupportedException();
    }

    private sealed class BlockingGenerator : IEmbeddingGenerator<string, Embedding<float>>
    {
        public TaskCompletionSource Started { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public TaskCompletionSource Release { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public int CallCount { get; private set; }

        public async Task<GeneratedEmbeddings<Embedding<float>>> GenerateAsync(
            IEnumerable<string> values, EmbeddingGenerationOptions? options = null, CancellationToken cancellationToken = default)
        {
            CallCount++;
            Started.TrySetResult();
            await Release.Task.WaitAsync(cancellationToken);
            return new GeneratedEmbeddings<Embedding<float>>([new Embedding<float>(new float[] { 1, 2 })]);
        }

        public object? GetService(Type serviceType, object? key = null) => null;
        public void Dispose() { }
    }

    private sealed class FakeGenerator : IEmbeddingGenerator<string, Embedding<float>>
    {
        public List<string> Queries { get; } = [];
        public bool FailNext { get; set; }

        public Task<GeneratedEmbeddings<Embedding<float>>> GenerateAsync(
            IEnumerable<string> values, EmbeddingGenerationOptions? options = null, CancellationToken cancellationToken = default)
        {
            cancellationToken.ThrowIfCancellationRequested();
            Queries.AddRange(values);
            if (FailNext)
            {
                FailNext = false;
                throw new InvalidOperationException("Embedding failed.");
            }
            return Task.FromResult(new GeneratedEmbeddings<Embedding<float>>([new Embedding<float>(new float[] { 1, 2 })]));
        }

        public object? GetService(Type serviceType, object? key = null) => null;
        public void Dispose() { }
    }
}
