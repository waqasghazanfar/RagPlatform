namespace LocalRag.Plugins.Rag;

/// <summary>Produces an embedding for a retrieval query.</summary>
public interface IQueryEmbeddingProvider
{
    Task<float[]> EmbedAsync(string query, CancellationToken cancellationToken = default);
}
