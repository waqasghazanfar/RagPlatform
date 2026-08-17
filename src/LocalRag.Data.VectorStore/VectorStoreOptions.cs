using Qdrant.Client.Grpc;

namespace LocalRag.Data.VectorStore;

/// <summary>
/// Configuration for the Qdrant-backed vector store. Bound from the
/// <c>VectorStore</c> configuration section via <c>AddVectorStore</c>.
/// </summary>
public sealed class VectorStoreOptions
{
    public const string SectionName = "VectorStore";

    /// <summary>Qdrant host name or IP address.</summary>
    public string Host { get; init; } = "localhost";

    /// <summary>Qdrant gRPC port (6334 by default; the REST API is 6333).</summary>
    public int Port { get; init; } = 6334;

    /// <summary>Use TLS to reach Qdrant.</summary>
    public bool Https { get; init; }

    /// <summary>Optional Qdrant API key. Left null for local development.</summary>
    public string? ApiKey { get; init; }

    /// <summary>Name of the Qdrant collection that stores all chunks.</summary>
    public string CollectionName { get; init; } = "localrag";

    /// <summary>
    /// Dimensionality of the embedding vectors. This must match the embedding
    /// model configured in Phase 2 (e.g. 768 for <c>nomic-embed-text</c>).
    /// </summary>
    public ulong VectorSize { get; init; } = 768;

    /// <summary>Distance metric used for similarity search.</summary>
    public Distance Distance { get; init; } = Distance.Cosine;
}
