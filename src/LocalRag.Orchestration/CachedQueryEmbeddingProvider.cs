using System.Runtime.InteropServices;
using System.Security.Cryptography;
using LocalRag.Plugins.Rag;
using LocalRag.Shared;
using Microsoft.Extensions.AI;
using Microsoft.Extensions.Caching.Hybrid;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;

namespace LocalRag.Orchestration;

internal sealed class CachedQueryEmbeddingProvider : IQueryEmbeddingProvider, IDisposable
{
    internal const long CacheSizeLimit = 16 * 1024 * 1024;
    private static readonly HybridCacheEntryOptions EntryOptions = new()
    {
        Expiration = TimeSpan.FromMinutes(5),
        LocalCacheExpiration = TimeSpan.FromMinutes(5),
        Flags = HybridCacheEntryFlags.DisableDistributedCache,
    };

    private readonly IEmbeddingGenerator<string, Embedding<float>> _generator;
    private readonly string _modelKey;
    private readonly ServiceProvider _cacheServices;
    private readonly HybridCache _cache;

    public CachedQueryEmbeddingProvider(
        IEmbeddingGenerator<string, Embedding<float>> generator,
        IOptions<LlmProviderOptions> options)
        : this(generator, options, CacheSizeLimit)
    {
    }

    internal CachedQueryEmbeddingProvider(
        IEmbeddingGenerator<string, Embedding<float>> generator,
        IOptions<LlmProviderOptions> options,
        long cacheSizeLimit)
    {
        _generator = generator;
        var llm = options.Value;
        _modelKey = Hash(LlmProviderOptions.NormalizeEndpoint(llm.ProviderKind, llm.EmbeddingEndpoint)) + ":" + Hash(llm.EmbeddingModel);

        // A separate provider keeps the size limit and local-only policy independent of other HybridCache users.
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddMemoryCache(memory => memory.SizeLimit = cacheSizeLimit);
        services.AddHybridCache();
        _cacheServices = services.BuildServiceProvider();
        _cache = _cacheServices.GetRequiredService<HybridCache>();
    }

    public async Task<float[]> EmbedAsync(string query, CancellationToken cancellationToken = default)
    {
        var key = $"query-embedding:{_modelKey}:{Hash(query)}";
        return await _cache.GetOrCreateAsync(
            key,
            async token =>
            {
                var generated = await _generator.GenerateAsync([query], cancellationToken: token).ConfigureAwait(false);
                return generated[0].Vector.ToArray();
            },
            EntryOptions,
            cancellationToken: cancellationToken).ConfigureAwait(false);
    }

    public void Dispose() => _cacheServices.Dispose();

    private static string Hash(string value) => Convert.ToHexString(SHA256.HashData(MemoryMarshal.AsBytes(value.AsSpan())));
}
