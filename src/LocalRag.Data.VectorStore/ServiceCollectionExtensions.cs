using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace LocalRag.Data.VectorStore;

/// <summary>
/// DI registration for the vector store. Registers <see cref="VectorStoreOptions"/>
/// (bound from the <c>VectorStore</c> configuration section) and the
/// <see cref="QdrantVectorStore"/> implementation as a singleton.
/// </summary>
public static class ServiceCollectionExtensions
{
    public static IServiceCollection AddVectorStore(
        this IServiceCollection services,
        IConfiguration configuration)
    {
        services.Configure<VectorStoreOptions>(
            configuration.GetSection(VectorStoreOptions.SectionName));

        services.AddSingleton<IVectorStore, QdrantVectorStore>();

        return services;
    }
}
