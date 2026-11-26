using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Globalization;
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
    private const string PartKeyField = "part_key";
    private const string ReplacementTokenField = "replacement_token";
    private const string RecordField = "record";
    private const string SourceVersionField = "source_version";
    private const string AclField = "acl";
    private const string PositionField = "position";
    private const string TextField = "text";
    private const string LabelField = "label";
    private const string UrlField = "url";

    private readonly QdrantClient _client;
    private readonly VectorStoreOptions _options;
    private readonly ILogger<QdrantVectorStore> _logger;
    private readonly IIndexGenerationStore _generations;
    private readonly IndexGenerationContext _generationContext;

    public QdrantVectorStore(
        IOptions<VectorStoreOptions> options,
        ILogger<QdrantVectorStore> logger,
        IIndexGenerationStore generations,
        IndexGenerationContext generationContext)
    {
        _options = options.Value;
        _logger = logger;
        _generations = generations;
        _generationContext = generationContext;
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
        var collection = await GetCollectionNameAsync(cancellationToken).ConfigureAwait(false);
        if (await _client.CollectionExistsAsync(collection, cancellationToken).ConfigureAwait(false))
        {
            var existing = await _client.GetCollectionInfoAsync(collection, cancellationToken).ConfigureAwait(false);
            var existingSize = existing.Config.Params.VectorsConfig.Params?.Size;
            if (existingSize != _options.VectorSize)
            {
                throw new InvalidOperationException(
                    $"Qdrant collection '{collection}' stores {existingSize?.ToString(CultureInfo.InvariantCulture) ?? "unnamed or multiple"}-dimension vectors, " +
                    $"but VectorStore:VectorSize is {_options.VectorSize}. The embedding model changed: reset the vector store " +
                    "(or configure a new collection name) and re-index instead of mixing incompatible vectors.");
            }

            _logger.LogDebug("Qdrant collection '{Collection}' already exists.", collection);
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
                collection,
                vectorParams,
                shardNumber: _options.ShardNumber,
                replicationFactor: _options.ReplicationFactor,
                writeConsistencyFactor: _options.WriteConsistencyFactor,
                hnswConfig: hnswConfig,
                quantizationConfig: quantizationConfig,
                cancellationToken: cancellationToken).ConfigureAwait(false);

            _logger.LogInformation(
                "Created Qdrant collection '{Collection}' (size {Size}, distance {Distance}, shards {ShardNumber}, replicas {ReplicationFactor}).",
                collection,
                _options.VectorSize,
                _options.Distance,
                _options.ShardNumber,
                _options.ReplicationFactor);
        }

        await _client.CreatePayloadIndexAsync(
            collection,
            SourceKeyField,
            PayloadSchemaType.Keyword,
            wait: true,
            cancellationToken: cancellationToken).ConfigureAwait(false);
        await _client.CreatePayloadIndexAsync(
            collection,
            SourceScopeField,
            PayloadSchemaType.Keyword,
            wait: true,
            cancellationToken: cancellationToken).ConfigureAwait(false);
        await _client.CreatePayloadIndexAsync(
            collection,
            PartKeyField,
            PayloadSchemaType.Keyword,
            wait: true,
            cancellationToken: cancellationToken).ConfigureAwait(false);
        await _client.CreatePayloadIndexAsync(
            collection,
            SourceVersionField,
            PayloadSchemaType.Keyword,
            wait: true,
            cancellationToken: cancellationToken).ConfigureAwait(false);
        await _client.CreatePayloadIndexAsync(
            collection,
            SourceTypeField,
            PayloadSchemaType.Keyword,
            wait: true,
            cancellationToken: cancellationToken).ConfigureAwait(false);
        await _client.CreatePayloadIndexAsync(
            collection,
            AclField,
            PayloadSchemaType.Keyword,
            wait: true,
            cancellationToken: cancellationToken).ConfigureAwait(false);
    }

    public async Task<bool> CheckHealthAsync(CancellationToken cancellationToken = default)
    {
        var collection = await GetCollectionNameAsync(cancellationToken).ConfigureAwait(false);
        return await _client.CollectionExistsAsync(collection, cancellationToken).ConfigureAwait(false);
    }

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

        var collection = await GetCollectionNameAsync(cancellationToken).ConfigureAwait(false);
        var points = new List<PointStruct>(chunks.Count);
        for (var i = 0; i < chunks.Count; i++)
        {
            points.Add(BuildPoint(chunks[i], vectors[i]));
        }

        await _client.UpsertAsync(collection, points, cancellationToken: cancellationToken).ConfigureAwait(false);

        _logger.LogInformation(
            "Upserted {Count} point(s) into Qdrant collection '{Collection}'.",
            points.Count, collection);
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

        var collection = await GetCollectionNameAsync(cancellationToken).ConfigureAwait(false);
        var points = await _client.QueryAsync(
            collection,
            queryVector,
            filter: BuildFilter(filter),
            scoreThreshold: filter?.ScoreThreshold,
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
        var collection = await GetCollectionNameAsync(cancellationToken).ConfigureAwait(false);
        if (await _client.CollectionExistsAsync(collection, cancellationToken).ConfigureAwait(false))
        {
            await _client.DeleteCollectionAsync(collection, cancellationToken: cancellationToken).ConfigureAwait(false);
            _logger.LogInformation("Deleted Qdrant collection '{Collection}'.", collection);
        }
    }

    public async Task DeleteBySourceAsync(
        string sourceKey,
        string? exceptVersion = null,
        CancellationToken cancellationToken = default,
        string? sourceScope = null,
        string? partKey = null,
        string? exceptReplacementToken = null)
    {
        ValidatePartScope(sourceScope, partKey);
        if (exceptReplacementToken is not null &&
            (string.IsNullOrWhiteSpace(exceptReplacementToken) || partKey is null || exceptVersion is not null))
        {
            throw new ArgumentException("A replacement token requires a part key and cannot be combined with exceptVersion.", nameof(exceptReplacementToken));
        }

        var filter = new Filter();
        filter.Must.Add(Conditions.MatchKeyword(SourceKeyField, sourceKey));
        if (sourceScope is not null)
        {
            filter.Must.Add(Conditions.MatchKeyword(SourceScopeField, sourceScope));
        }

        if (partKey is not null)
        {
            filter.Must.Add(Conditions.MatchKeyword(PartKeyField, partKey));
        }

        if (exceptVersion is not null)
        {
            filter.MustNot.Add(Conditions.MatchKeyword(SourceVersionField, exceptVersion));
        }

        if (exceptReplacementToken is not null)
        {
            filter.MustNot.Add(Conditions.MatchKeyword(ReplacementTokenField, exceptReplacementToken));
        }

        var collection = await GetCollectionNameAsync(cancellationToken).ConfigureAwait(false);
        await _client.DeleteAsync(
            collection,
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

    public static string GetGenerationCollectionName(string collectionName, long generation)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(collectionName);
        ArgumentOutOfRangeException.ThrowIfNegative(generation);
        return generation == 0
            ? collectionName
            : $"{collectionName}__g{generation.ToString(CultureInfo.InvariantCulture)}";
    }

    private async Task<string> GetCollectionNameAsync(CancellationToken cancellationToken)
    {
        var generation = _generationContext.Current ??
            await _generations.GetCurrentAsync(cancellationToken).ConfigureAwait(false);
        return GetGenerationCollectionName(_options.CollectionName, generation);
    }

    private static PointStruct BuildPoint(ChunkMetadata chunk, float[] vector)
    {
        ValidatePartScope(chunk.SourceScope, chunk.PartKey);
        if (chunk.ReplacementToken is not null &&
            (string.IsNullOrWhiteSpace(chunk.ReplacementToken) || chunk.PartKey is null))
        {
            throw new ArgumentException("A replacement token requires a part key.", nameof(chunk));
        }

        var point = new PointStruct
        {
            Id = ToPointId(chunk.ChunkId, chunk.SourceScope, chunk.SourceKey, chunk.PartKey),
            Vectors = vector,
        };

        point.Payload.Add(ChunkIdField, chunk.ChunkId);
        point.Payload.Add(SourceTypeField, chunk.SourceType.ToString());
        point.Payload.Add(SourceKeyField, chunk.SourceKey);
        if (chunk.SourceScope is not null)
        {
            point.Payload.Add(SourceScopeField, chunk.SourceScope);
        }

        if (chunk.PartKey is not null)
        {
            point.Payload.Add(PartKeyField, chunk.PartKey);
        }

        if (chunk.ReplacementToken is not null)
        {
            point.Payload.Add(ReplacementTokenField, chunk.ReplacementToken);
        }

        if (chunk.Record is not null)
        {
            if (JsonSerializer.SerializeToUtf8Bytes(chunk.Record).Length > ChunkMetadata.MaximumRecordMetadataBytes)
            {
                throw new ArgumentException(
                    $"Record metadata cannot exceed {ChunkMetadata.MaximumRecordMetadataBytes} UTF-8 JSON bytes.",
                    nameof(chunk));
            }

            var fields = chunk.Record.ToDictionary(field => field.Key, field => (Value)field.Value);
            point.Payload.Add(RecordField, (Value)fields);
        }

        if (chunk.SourceVersion is not null)
        {
            point.Payload.Add(SourceVersionField, chunk.SourceVersion);
        }

        point.Payload.Add(TextField, chunk.Text);
        point.Payload.Add(LabelField, chunk.Label);
        if (chunk.Url is not null)
        {
            point.Payload.Add(UrlField, chunk.Url);
        }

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
            PartKey = point.Payload.TryGetValue(PartKeyField, out var partKey)
                ? partKey.StringValue
                : null,
            ReplacementToken = point.Payload.TryGetValue(ReplacementTokenField, out var replacementToken)
                ? replacementToken.StringValue
                : null,
            Record = point.Payload.TryGetValue(RecordField, out var record)
                ? record.StructValue.Fields.ToDictionary(field => field.Key, field => field.Value.StringValue)
                : null,
            SourceVersion = point.Payload.TryGetValue(SourceVersionField, out var sourceVersion)
                ? sourceVersion.StringValue
                : null,
            Position = point.Payload.TryGetValue(PositionField, out var position)
                ? (int)position.IntegerValue
                : null,
            Text = GetString(point.Payload, TextField),
            Label = GetString(point.Payload, LabelField),
            Url = point.Payload.TryGetValue(UrlField, out var url) ? url.StringValue : null,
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
    private static void ValidatePartScope(string? sourceScope, string? partKey)
    {
        if (partKey is not null && (string.IsNullOrWhiteSpace(partKey) || string.IsNullOrWhiteSpace(sourceScope)))
        {
            throw new ArgumentException("A part key must be non-empty and must have a non-empty source scope.");
        }
    }

    private static Guid ToPointId(string chunkId, string? sourceScope, string sourceKey, string? partKey)
    {
        var identity = partKey is not null
            ? JsonSerializer.SerializeToUtf8Bytes(new[] { sourceScope, sourceKey, partKey, chunkId })
            : sourceScope is null
                ? Encoding.UTF8.GetBytes(chunkId)
                : JsonSerializer.SerializeToUtf8Bytes(new[] { sourceScope, chunkId });
        var hash = MD5.HashData(identity);
        return new Guid(hash);
    }
}
