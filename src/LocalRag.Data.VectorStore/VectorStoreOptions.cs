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
    /// Dimensionality of the embedding vectors. This must match the configured
    /// embedding model (1024 for <c>bge-m3</c>, chosen by the ML.0 evaluation).
    /// </summary>
    public ulong VectorSize { get; init; } = 1024;

    /// <summary>Distance metric used for similarity search.</summary>
    public Distance Distance { get; init; } = Distance.Cosine;

    /// <summary>Store dense vectors on disk instead of keeping all vector data in memory.</summary>
    public bool OnDiskVectors { get; init; }

    /// <summary>HNSW graph connectivity (Qdrant default: 16).</summary>
    public uint HnswM { get; init; } = 16;

    /// <summary>HNSW construction search width (Qdrant default: 100).</summary>
    public uint HnswEfConstruct { get; init; } = 100;

    /// <summary>Number of collection shards (Qdrant default: 1).</summary>
    public uint ShardNumber { get; init; } = 1;

    /// <summary>Number of shard replicas; greater than one requires a distributed Qdrant deployment.</summary>
    public uint ReplicationFactor { get; init; } = 1;

    /// <summary>Required replica acknowledgements for writes; must not exceed the replication factor.</summary>
    public uint WriteConsistencyFactor { get; init; } = 1;

    /// <summary>Enable optional int8 scalar quantization to reduce vector memory usage.</summary>
    public bool EnableScalarQuantization { get; init; }
}
