using System.Diagnostics;
using System.Globalization;
using LocalRag.Data.Sql;
using LocalRag.Documents.Parsing;
using LocalRag.Shared;
using LocalRag.SyncState;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace LocalRag.Ingestion.Worker;

/// <summary>
/// Ingests PDF/Word BLOBs stored in SQL tables: reads changed rows (via SQL
/// change tracking), extracts the blob, parses, chunks, embeds, upserts to
/// Qdrant, then advances the per-table change-tracking watermark.
/// </summary>
public sealed class BlobIngestionPipeline
{
    private readonly ISqlRepository _sql;
    private readonly DocumentParserResolver _parsers;
    private readonly ChunkEmbedder _chunkEmbedder;
    private readonly ISyncStateStore _syncState;
    private readonly int _changePageSize;
    private readonly ILogger<BlobIngestionPipeline> _logger;

    public BlobIngestionPipeline(
        ISqlRepository sql,
        DocumentParserResolver parsers,
        ChunkEmbedder chunkEmbedder,
        ISyncStateStore syncState,
        IOptions<IngestionOptions> options,
        ILogger<BlobIngestionPipeline> logger)
    {
        _sql = sql;
        _parsers = parsers;
        _chunkEmbedder = chunkEmbedder;
        _syncState = syncState;
        _logger = logger;
        _changePageSize = options.Value.ChangePageSize;
        if (_changePageSize is <= 0 or > SqlRepositoryOptions.MaximumBlobBatchSize)
        {
            throw new ArgumentOutOfRangeException(
                nameof(options),
                $"Ingestion:ChangePageSize must be between 1 and {SqlRepositoryOptions.MaximumBlobBatchSize}.");
        }
    }

    public async Task RunAsync(IngestionSourceMapping mapping, CancellationToken cancellationToken = default)
    {
        var storedVersion = await _syncState.GetLastChangeVersionAsync(mapping.TableName, cancellationToken).ConfigureAwait(false);
        var minimumValidVersion = await _sql.GetMinimumValidChangeVersionAsync(mapping.TableName, cancellationToken).ConfigureAwait(false);
        if (minimumValidVersion is null)
        {
            throw new InvalidOperationException(
                $"SQL Server change tracking is not available for table '{mapping.TableName}'.");
        }

        var currentVersion = await _sql.GetCurrentChangeVersionAsync(cancellationToken).ConfigureAwait(false);
        var parser = _parsers.GetParser(mapping.ContentKind);
        if (storedVersion is null || storedVersion < minimumValidVersion)
        {
            _logger.LogWarning(
                "Taking a full change-tracking snapshot for {TableName}; stored version {StoredVersion} is missing or older than minimum valid version {MinimumValidVersion}. Snapshot watermark will be {CurrentVersion}.",
                mapping.TableName,
                storedVersion,
                minimumValidVersion,
                currentVersion);

            string? afterKey = null;
            while (true)
            {
                var keys = await _sql.GetSnapshotKeysAsync(
                    mapping.TableName,
                    mapping.KeyColumn,
                    _changePageSize,
                    afterKey,
                    cancellationToken).ConfigureAwait(false);
                if (keys.Count == 0)
                {
                    break;
                }

                var sourceVersions = keys.ToDictionary(
                    key => key,
                    _ => currentVersion.ToString(CultureInfo.InvariantCulture),
                    StringComparer.Ordinal);
                await IngestBlobBatchAsync(mapping, keys, sourceVersions, parser, cancellationToken).ConfigureAwait(false);
                afterKey = keys[^1];
            }

            await _syncState.SetLastChangeVersionAsync(mapping.TableName, currentVersion, cancellationToken).ConfigureAwait(false);
            return;
        }

        var lastVersion = storedVersion.Value;
        var cursor = (ChangedRow?)null;
        var page = await _sql.GetChangedRowsAsync(
            mapping.TableName,
            mapping.KeyColumn,
            lastVersion,
            currentVersion,
            _changePageSize,
            cursor,
            cancellationToken).ConfigureAwait(false);
        if (page.Count == 0)
        {
            return;
        }

        var maxVersion = lastVersion;
        while (page.Count > 0)
        {
            foreach (var batch in page.Chunk(SqlRepositoryOptions.MaximumBlobBatchSize))
            {
                var upserts = new List<ChangedRow>(batch.Length);
                foreach (var change in batch)
                {
                    switch (change.Operation)
                    {
                        case "D":
                            await _chunkEmbedder.DeleteBySourceAsync(change.Key, cancellationToken).ConfigureAwait(false);
                            break;
                        case "I":
                        case "U":
                            upserts.Add(change);
                            break;
                        default:
                            throw new InvalidOperationException(
                                $"SQL Server returned unsupported change operation '{change.Operation}' for table '{mapping.TableName}'.");
                    }
                }

                if (upserts.Count > 0)
                {
                    var keys = upserts.Select(change => change.Key).ToArray();
                    var sourceVersions = upserts.ToDictionary(
                        change => change.Key,
                        change => change.Version.ToString(CultureInfo.InvariantCulture),
                        StringComparer.Ordinal);
                    await IngestBlobBatchAsync(mapping, keys, sourceVersions, parser, cancellationToken).ConfigureAwait(false);
                }
            }

            maxVersion = Math.Max(maxVersion, page[^1].Version);
            cursor = page[^1];
            page = await _sql.GetChangedRowsAsync(
                mapping.TableName,
                mapping.KeyColumn,
                lastVersion,
                currentVersion,
                _changePageSize,
                cursor,
                cancellationToken).ConfigureAwait(false);
        }

        await _syncState.SetLastChangeVersionAsync(mapping.TableName, maxVersion, cancellationToken).ConfigureAwait(false);
    }

    private async Task IngestBlobBatchAsync(
        IngestionSourceMapping mapping,
        IReadOnlyList<string> keys,
        IReadOnlyDictionary<string, string> sourceVersions,
        IDocumentParser parser,
        CancellationToken cancellationToken)
    {
        var blobs = await _sql.GetBlobRowsAsync(
            mapping.TableName,
            mapping.KeyColumn,
            mapping.SourceColumn,
            keys,
            cancellationToken).ConfigureAwait(false);

        foreach (var blob in blobs)
        {
            using var activity = LocalRagTelemetry.ActivitySource.StartActivity("ingestion.document");
            try
            {
                var text = await parser.ExtractTextAsync(blob.Content, cancellationToken).ConfigureAwait(false);
                await _chunkEmbedder.IngestAsync(
                    $"{mapping.TableName}-{blob.Key}",
                    blob.Key,
                    CitationSourceType.Document,
                    IngestionLabeling.BuildLabel(mapping, blob.Key),
                    sourceVersions[blob.Key],
                    text,
                    cancellationToken).ConfigureAwait(false);
                LocalRagTelemetry.RecordDocumentProcessed();
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                throw;
            }
            catch (Exception)
            {
                activity?.SetStatus(ActivityStatusCode.Error, "Document ingestion failed.");
                LocalRagTelemetry.RecordDocumentFailed();
                throw;
            }
        }
    }
}
