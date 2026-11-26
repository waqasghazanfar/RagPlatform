using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using LocalRag.Shared;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Qdrant.Client;
using Qdrant.Client.Grpc;

namespace LocalRag.Data.VectorStore;

/// <summary>
/// <see cref="IVectorStore"/> implementation backed by Qdrant. Chunk metadata is
/// stored as the point payload so it can be fully reconstructed (and turned into
/// a <see cref="Citation"/> by the RAG plugin) on search.
/// </summary>
public sealed class QdrantVectorStore : IVectorStore
{
    // Payload field names. Kept as short, stable keys so they survive schema
    // evolution and can be used as filter targets by the Qdrant UI/tools.
    private const string ChunkIdField = "chunk_id";
    private const string SourceTypeField = "source_type";
    private const string SourceKeyField = "source_key";
    private const string SourceScopeField = "source_scope";
    private const string SourceVersionField = "source_version";
    private const string AclField = "acl";
    private const string PositionField = "position";
    private const string TextField = "text";
    private const string LabelField = "label";

    private readonly QdrantClient _client;
    private readonly VectorStoreOptions _options;
    private readonly ILogger<QdrantVectorStore> _logger;

    public QdrantVectorStore(IOptions<VectorStoreOptions> options, ILogger<QdrantVectorStore> logger)
    {
        _options = options.Value;
        _logger = logger;
        _client = CreateClient(_options);
    }

    private static QdrantClient CreateClient(VectorStoreOptions options)
    {
        // Branch to avoid passing a null apiKey to a non-nullable parameter.
        return string.IsNullOrEmpty(options.ApiKey)
            ? new QdrantClient(options.Host, options.Port, options.Https)
            : new QdrantClient(options.Host, options.Port, options.Https, options.ApiKey);
    }

    public async Task EnsureCollectionAsync(CancellationToken cancellationToken = default)
    {
        ValidateCollectionOptions(_options);
        if (await _client.CollectionExistsAsync(_options.CollectionName, cancellationToken).ConfigureAwait(false))
        {
            _logger.LogDebug("Qdrant collection '{Collection}' already exists.", _options.CollectionName);
        }
        else
        {
            var vectorParams = new VectorParams
            {
                Size = _options.VectorSize,
                Distance = _options.Distance,
            };
            if (_options.OnDiskVectors)
            {
                vectorParams.Memory = Memory.Cold;
            }

            var hnswConfig = new HnswConfigDiff
            {
                M = _options.HnswM,
                EfConstruct = _options.HnswEfConstruct,
            };
            var quantizationConfig = _options.EnableScalarQuantization
                ? new QuantizationConfig
                {
                    Scalar = new ScalarQuantization
                    {
                        Type = QuantizationType.Int8,
                        Quantile = 0.99f,
                        Memory = Memory.Pinned,
                    },
                }
                : null;

            await _client.CreateCollectionAsync(
                _options.CollectionName,
                vectorParams,
                shardNumber: _options.ShardNumber,
                replicationFactor: _options.ReplicationFactor,
                writeConsistencyFactor: _options.WriteConsistencyFactor,
                hnswConfig: hnswConfig,
                quantizationConfig: quantizationConfig,
                cancellationToken: cancellationToken).ConfigureAwait(false);

            _logger.LogInformation(
                "Created Qdrant collection '{Collection}' (size {Size}, distance {Distance}, shards {ShardNumber}, replicas {ReplicationFactor}).",
                _options.CollectionName,
                _options.VectorSize,
                _options.Distance,
                _options.ShardNumber,
                _options.ReplicationFactor);
        }

        await _client.CreatePayloadIndexAsync(
            _options.CollectionName,
            SourceKeyField,
            PayloadSchemaType.Keyword,
            wait: true,
            cancellationToken: cancellationToken).ConfigureAwait(false);
        await _client.CreatePayloadIndexAsync(
            _options.CollectionName,
            SourceScopeField,
            PayloadSchemaType.Keyword,
            wait: true,
            cancellationToken: cancellationToken).ConfigureAwait(false);
        await _client.CreatePayloadIndexAsync(
            _options.CollectionName,
            SourceVersionField,
            PayloadSchemaType.Keyword,
            wait: true,
            cancellationToken: cancellationToken).ConfigureAwait(false);
        await _client.CreatePayloadIndexAsync(
            _options.CollectionName,
            SourceTypeField,
            PayloadSchemaType.Keyword,
            wait: true,
            cancellationToken: cancellationToken).ConfigureAwait(false);
        await _client.CreatePayloadIndexAsync(
            _options.CollectionName,
            AclField,
            PayloadSchemaType.Keyword,
            wait: true,
            cancellationToken: cancellationToken).ConfigureAwait(false);
    }

    public Task<bool> CheckHealthAsync(CancellationToken cancellationToken = default) =>
        _client.CollectionExistsAsync(_options.CollectionName, cancellationToken);

    public async Task UpsertAsync(
        IReadOnlyList<ChunkMetadata> chunks,
        IReadOnlyList<float[]> vectors,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(chunks);
        ArgumentNullException.ThrowIfNull(vectors);

        if (chunks.Count != vectors.Count)
        {
            throw new ArgumentException(
                $"chunks and vectors must have the same length (chunks: {chunks.Count}, vectors: {vectors.Count}).",
                nameof(vectors));
        }

        if (chunks.Count == 0)
        {
            return;
        }

        var points = new List<PointStruct>(chunks.Count);
        for (var i = 0; i < chunks.Count; i++)
        {
            points.Add(BuildPoint(chunks[i], vectors[i]));
        }

        await _client.UpsertAsync(_options.CollectionName, points, cancellationToken: cancellationToken).ConfigureAwait(false);

        _logger.LogInformation(
            "Upserted {Count} point(s) into Qdrant collection '{Collection}'.",
            points.Count, _options.CollectionName);
    }

    public async Task<IReadOnlyList<VectorSearchResult>> SearchAsync(
        float[] queryVector,
        int topK,
        VectorSearchFilter? filter = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(queryVector);

        if (topK <= 0)
        {
            throw new ArgumentOutOfRangeException(nameof(topK), topK, "topK must be greater than zero.");
        }

        var points = await _client.QueryAsync(
            _options.CollectionName,
            queryVector,
            filter: BuildFilter(filter),
            limit: (ulong)topK,
            payloadSelector: true,
            cancellationToken: cancellationToken).ConfigureAwait(false);

        var results = new List<VectorSearchResult>(points.Count);
        foreach (var point in points)
        {
            results.Add(new VectorSearchResult(ToChunkMetadata(point), point.Score));
        }

        return results;
    }

    public async Task DeleteCollectionAsync(CancellationToken cancellationToken = default)
    {
        if (await _client.CollectionExistsAsync(_options.CollectionName, cancellationToken).ConfigureAwait(false))
        {
            await _client.DeleteCollectionAsync(_options.CollectionName, cancellationToken: cancellationToken).ConfigureAwait(false);
            _logger.LogInformation("Deleted Qdrant collection '{Collection}'.", _options.CollectionName);
        }
    }

    public async Task DeleteBySourceAsync(
        string sourceKey,
        string? exceptVersion = null,
        CancellationToken cancellationToken = default,
        string? sourceScope = null)
    {
        var filter = new Filter();
        filter.Must.Add(Conditions.MatchKeyword(SourceKeyField, sourceKey));
        if (sourceScope is not null)
        {
            filter.Must.Add(Conditions.MatchKeyword(SourceScopeField, sourceScope));
        }

        if (exceptVersion is not null)
        {
            filter.MustNot.Add(Conditions.MatchKeyword(SourceVersionField, exceptVersion));
        }

        await _client.DeleteAsync(
            _options.CollectionName,
            filter,
            wait: true,
            cancellationToken: cancellationToken).ConfigureAwait(false);
    }

    private static void ValidateCollectionOptions(VectorStoreOptions options)
    {
        if (options.VectorSize == 0)
        {
            throw new InvalidOperationException("VectorStore:VectorSize must be greater than zero.");
        }

        if (options.HnswM == 0 || options.HnswEfConstruct == 0)
        {
            throw new InvalidOperationException("VectorStore:HnswM and VectorStore:HnswEfConstruct must be greater than zero.");
        }

        if (options.ShardNumber == 0 || options.ReplicationFactor == 0 || options.WriteConsistencyFactor == 0)
        {
            throw new InvalidOperationException("VectorStore:ShardNumber, ReplicationFactor, and WriteConsistencyFactor must be greater than zero.");
        }

        if (options.WriteConsistencyFactor > options.ReplicationFactor)
        {
            throw new InvalidOperationException("VectorStore:WriteConsistencyFactor cannot exceed VectorStore:ReplicationFactor.");
        }
    }

    private static PointStruct BuildPoint(ChunkMetadata chunk, float[] vector)
    {
        var point = new PointStruct
        {
            Id = ToPointId(chunk.ChunkId, chunk.SourceScope),
            Vectors = vector,
        };

        point.Payload.Add(ChunkIdField, chunk.ChunkId);
        point.Payload.Add(SourceTypeField, chunk.SourceType.ToString());
        point.Payload.Add(SourceKeyField, chunk.SourceKey);
        if (chunk.SourceScope is not null)
        {
            point.Payload.Add(SourceScopeField, chunk.SourceScope);
        }

        if (chunk.SourceVersion is not null)
        {
            point.Payload.Add(SourceVersionField, chunk.SourceVersion);
        }

        point.Payload.Add(TextField, chunk.Text);
        point.Payload.Add(LabelField, chunk.Label);

        if (chunk.Position.HasValue)
        {
            // Qdrant's Value type has an implicit conversion from long (not int).
            point.Payload.Add(PositionField, (long)chunk.Position.Value);
        }

        return point;
    }

    private static ChunkMetadata ToChunkMetadata(ScoredPoint point)
    {
        return new ChunkMetadata
        {
            ChunkId = GetString(point.Payload, ChunkIdField),
            SourceType = Enum.Parse<CitationSourceType>(GetString(point.Payload, SourceTypeField)),
            SourceKey = GetString(point.Payload, SourceKeyField),
            SourceScope = point.Payload.TryGetValue(SourceScopeField, out var sourceScope)
                ? sourceScope.StringValue
                : null,
            SourceVersion = point.Payload.TryGetValue(SourceVersionField, out var sourceVersion)
                ? sourceVersion.StringValue
                : null,
            Position = point.Payload.TryGetValue(PositionField, out var position)
                ? (int)position.IntegerValue
                : null,
            Text = GetString(point.Payload, TextField),
            Label = GetString(point.Payload, LabelField),
        };
    }

    private static string GetString(IReadOnlyDictionary<string, Value> payload, string key) =>
        payload.TryGetValue(key, out var value) ? value.StringValue : string.Empty;

    private static Filter? BuildFilter(VectorSearchFilter? filter)
    {
        if (filter is null)
        {
            return null;
        }

        var must = new List<Condition>(2);

        if (filter.SourceType is { } sourceType)
        {
            must.Add(Conditions.MatchKeyword(SourceTypeField, sourceType.ToString()));
        }

        if (!string.IsNullOrEmpty(filter.SourceKey))
        {
            must.Add(Conditions.MatchKeyword(SourceKeyField, filter.SourceKey));
        }

        if (must.Count == 0)
        {
            return null;
        }

        var result = new Filter();
        result.Must.AddRange(must);
        return result;
    }

    /// <summary>
    /// Preserves legacy IDs for unscoped chunks and isolates scoped chunks by
    /// encoding their mapping and chunk ID together before hashing.
    /// </summary>
    private static Guid ToPointId(string chunkId, string? sourceScope)
    {
        var identity = sourceScope is null
            ? Encoding.UTF8.GetBytes(chunkId)
            : JsonSerializer.SerializeToUtf8Bytes(new[] { sourceScope, chunkId });
        var hash = MD5.HashData(identity);
        return new Guid(hash);
    }
}
