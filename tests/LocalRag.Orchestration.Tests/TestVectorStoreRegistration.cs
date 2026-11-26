using LocalRag.Data.VectorStore;
using LocalRag.Shared;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace LocalRag.Orchestration.Tests;

internal static class TestVectorStoreRegistration
{
    public static IServiceCollection AddTestVectorStore(
        this IServiceCollection services,
        IConfiguration configuration)
    {
        services.AddSingleton<IIndexGenerationStore, TestIndexGenerationStore>();
        services.AddSingleton<IndexGenerationContext>();
        return services.AddVectorStore(configuration);
    }

    private sealed class TestIndexGenerationStore : IIndexGenerationStore
    {
        private long _generation;

        public Task<long> GetCurrentAsync(CancellationToken cancellationToken = default) =>
            Task.FromResult(Volatile.Read(ref _generation));

        public Task<long> AdvanceAsync(long expectedCurrent, CancellationToken cancellationToken = default)
        {
            var next = checked(expectedCurrent + 1);
            if (Interlocked.CompareExchange(ref _generation, next, expectedCurrent) != expectedCurrent)
            {
                throw new InvalidOperationException("The test index generation changed unexpectedly.");
            }

            return Task.FromResult(next);
        }
    }
}
