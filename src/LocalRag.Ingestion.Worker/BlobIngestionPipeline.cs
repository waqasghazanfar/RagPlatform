using System.Diagnostics;
using System.Globalization;
using System.Text;
using LocalRag.Data.Sql;
using LocalRag.Documents.Parsing;
using LocalRag.Shared;
using LocalRag.SyncState;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace LocalRag.Ingestion.Worker;

/// <summary>
/// Ingests SQL rows whose content is a BLOB (PDF, Word, Excel, CSV, image) or a text, HTML or XML
/// column: reads changed rows (via SQL change tracking), extracts and parses the content, chunks,
/// embeds, upserts to Qdrant, then advances the per-table change-tracking watermark.
/// </summary>
public sealed class BlobIngestionPipeline : IIngestionWorkItemProcessor
{
    private readonly ISqlRepository _sql;
    private readonly DocumentParserResolver _parsers;
    private readonly ChunkEmbedder _chunkEmbedder;
    private readonly ISyncStateStore _syncState;
    private readonly IDocumentIngestionStatusStore _documentStatuses;
    private readonly int _changePageSize;
    private readonly int _maxDocumentAttempts;
    private readonly ILogger<BlobIngestionPipeline> _logger;

    public BlobIngestionPipeline(
        ISqlRepository sql,
        DocumentParserResolver parsers,
        ChunkEmbedder chunkEmbedder,
        ISyncStateStore syncState,
        IDocumentIngestionStatusStore documentStatuses,
        IOptions<IngestionOptions> options,
        ILogger<BlobIngestionPipeline> logger)
    {
        _sql = sql;
        _parsers = parsers;
        _chunkEmbedder = chunkEmbedder;
        _syncState = syncState;
        _documentStatuses = documentStatuses;
        _logger = logger;
        _changePageSize = options.Value.ChangePageSize;
        _maxDocumentAttempts = options.Value.MaxDocumentAttempts;
        if (_maxDocumentAttempts is < 1 or > 10)
        {
            throw new ArgumentOutOfRangeException(nameof(options), "Ingestion:MaxDocumentAttempts must be between 1 and 10.");
        }

        if (_changePageSize is <= 0 or > SqlRepositoryOptions.MaximumBlobBatchSize)
        {
            throw new ArgumentOutOfRangeException(
                nameof(options),
                $"Ingestion:ChangePageSize must be between 1 and {SqlRepositoryOptions.MaximumBlobBatchSize}.");
        }
    }

    public async Task<IngestionProcessingResult> ProcessQueuedAsync(
        IngestionSourceMapping mapping,
        IngestionWorkItem workItem,
        CancellationToken cancellationToken = default)
    {
        if (mapping.ContentKind is IngestionContentKind.Url or IngestionContentKind.FileLink)
        {
            throw new ArgumentException($"A {mapping.ContentKind} mapping cannot be processed by the BLOB pipeline.", nameof(mapping));
        }

        if (workItem.Operation == IngestionWorkOperation.Delete)
        {
            await _chunkEmbedder.DeleteBySourceAsync(
                workItem.SourceKey,
                cancellationToken,
                IngestionSourceIdentity.GetScope(mapping)).ConfigureAwait(false);
            await _documentStatuses.DeleteAsync(mapping.TableName, workItem.SourceKey, cancellationToken).ConfigureAwait(false);
            return IngestionProcessingResult.Success;
        }

        if (workItem.Operation != IngestionWorkOperation.Upsert)
        {
            throw new ArgumentOutOfRangeException(nameof(workItem), "The ingestion operation is not supported.");
        }

        var failures = await IngestBlobBatchAsync(
            mapping,
            [workItem.SourceKey],
            new Dictionary<string, string>(StringComparer.Ordinal) { [workItem.SourceKey] = workItem.SourceVersion },
            cancellationToken).ConfigureAwait(false);
        if (failures.Count == 0)
        {
            return IngestionProcessingResult.Success;
        }

        var failure = failures[0];
        return new IngestionProcessingResult(
            false,
            IsPermanentDocumentFailure(failure),
            $"{failure.GetType().Name}: {failure.Message}");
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
        var retryableFailures = await _documentStatuses.GetRetryableFailuresAsync(
            mapping.TableName,
            _maxDocumentAttempts,
            _changePageSize,
            cancellationToken).ConfigureAwait(false);
        if (retryableFailures.Count > 0)
        {
            var retryKeys = retryableFailures.Select(status => status.DocumentKey).ToArray();
            var retryVersions = retryableFailures.ToDictionary(
                status => status.DocumentKey,
                status => status.SourceVersion,
                StringComparer.Ordinal);
            await IngestBlobBatchAsync(mapping, retryKeys, retryVersions, cancellationToken).ConfigureAwait(false);
        }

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
                await IngestBlobBatchAsync(mapping, keys, sourceVersions, cancellationToken).ConfigureAwait(false);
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
                            await _chunkEmbedder.DeleteBySourceAsync(
                                change.Key,
                                cancellationToken,
                                IngestionSourceIdentity.GetScope(mapping)).ConfigureAwait(false);
                            await _documentStatuses.DeleteAsync(mapping.TableName, change.Key, cancellationToken).ConfigureAwait(false);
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
                    await IngestBlobBatchAsync(mapping, keys, sourceVersions, cancellationToken).ConfigureAwait(false);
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

    private async Task<IReadOnlyList<Exception>> IngestBlobBatchAsync(
        IngestionSourceMapping mapping,
        IReadOnlyList<string> keys,
        IReadOnlyDictionary<string, string> sourceVersions,
        CancellationToken cancellationToken)
    {
        var failures = new List<Exception>();
        var isText = mapping.ContentKind == IngestionContentKind.Text;
        var blobsByKey = isText
            ? new Dictionary<string, BlobRow>(StringComparer.Ordinal)
            : (await _sql.GetBlobRowsAsync(
                mapping.TableName,
                mapping.KeyColumn,
                mapping.SourceColumn,
                keys,
                cancellationToken).ConfigureAwait(false)).ToDictionary(blob => blob.Key, StringComparer.Ordinal);
        var textsByKey = isText
            ? (await _sql.GetTextRowsAsync(
                mapping.TableName,
                mapping.KeyColumn,
                mapping.SourceColumn,
                keys,
                cancellationToken).ConfigureAwait(false)).ToDictionary(row => row.Key, StringComparer.Ordinal)
            : new Dictionary<string, TextRow>(StringComparer.Ordinal);

        foreach (var key in keys)
        {
            using var activity = LocalRagTelemetry.ActivitySource.StartActivity("ingestion.document");
            var sourceVersion = sourceVersions[key];
            try
            {
                var sections = await ExtractSectionsAsync(mapping, key, blobsByKey, textsByKey, cancellationToken).ConfigureAwait(false);
                if (sections.Count == 0)
                {
                    // A NULL or empty text value has no content: remove earlier chunks; this is not a failure.
                    await _chunkEmbedder.DeleteBySourceAsync(
                        key,
                        cancellationToken,
                        IngestionSourceIdentity.GetScope(mapping)).ConfigureAwait(false);
                }
                else
                {
                    await _chunkEmbedder.IngestAsync(
                        $"{mapping.TableName}-{key}",
                        key,
                        isText ? CitationSourceType.SqlRow : CitationSourceType.Document,
                        IngestionLabeling.BuildLabel(mapping, key),
                        sourceVersion,
                        sections,
                        cancellationToken,
                        IngestionSourceIdentity.GetScope(mapping)).ConfigureAwait(false);
                }
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                throw;
            }
            catch (Exception exception)
            {
                activity?.SetStatus(ActivityStatusCode.Error, "Document ingestion failed.");
                if (exception is DocumentExtractionException { Reason: ExtractionFailureReason.NoExtractableText })
                {
                    // The source now has no searchable content, so its earlier chunks must stop matching.
                    await _chunkEmbedder.DeleteBySourceAsync(
                        key,
                        cancellationToken,
                        IngestionSourceIdentity.GetScope(mapping)).ConfigureAwait(false);
                }

                var error = $"{exception.GetType().Name}: {exception.Message}";
                var permanentFailure = IsPermanentDocumentFailure(exception);
                var failure = await _documentStatuses.RecordFailureAsync(
                    mapping.TableName,
                    key,
                    sourceVersion,
                    error,
                    permanentFailure ? 1 : _maxDocumentAttempts,
                    cancellationToken).ConfigureAwait(false);
                _logger.LogWarning(
                    "Document {TableName}/{DocumentKey} at source version {SourceVersion} failed on attempt {Attempt}/{MaximumAttempts}: {Error}",
                    mapping.TableName,
                    key,
                    sourceVersion,
                    failure.Attempts,
                    _maxDocumentAttempts,
                    failure.LastError);
                LocalRagTelemetry.RecordDocumentFailed();
                failures.Add(exception);
                continue;
            }

            await _documentStatuses.MarkIndexedAsync(mapping.TableName, key, sourceVersion, cancellationToken).ConfigureAwait(false);
            LocalRagTelemetry.RecordDocumentProcessed();
        }

        return failures;
    }

    private async Task<IReadOnlyList<DocumentSection>> ExtractSectionsAsync(
        IngestionSourceMapping mapping,
        string key,
        IReadOnlyDictionary<string, BlobRow> blobsByKey,
        IReadOnlyDictionary<string, TextRow> textsByKey,
        CancellationToken cancellationToken)
    {
        if (mapping.ContentKind == IngestionContentKind.Text)
        {
            if (!textsByKey.TryGetValue(key, out var row))
            {
                throw new InvalidOperationException("The source row was not returned by SQL Server.");
            }

            if (string.IsNullOrWhiteSpace(row.Text))
            {
                return Array.Empty<DocumentSection>();
            }

            try
            {
                return await _parsers
                    .ExtractSectionsAsync(IngestionContentKind.Text, Encoding.UTF8.GetBytes(row.Text), cancellationToken)
                    .ConfigureAwait(false);
            }
            catch (DocumentExtractionException exception) when (exception.Reason == ExtractionFailureReason.NoExtractableText)
            {
                // Markup without text (for example "<p></p>") is an empty value, not a failed document.
                return Array.Empty<DocumentSection>();
            }
        }

        if (!blobsByKey.TryGetValue(key, out var blob))
        {
            throw new InvalidOperationException("The source row or its content was not returned by SQL Server.");
        }

        return await _parsers.ExtractSectionsAsync(mapping.ContentKind, blob.Content, cancellationToken).ConfigureAwait(false);
    }

    private static bool IsPermanentDocumentFailure(Exception exception) =>
        exception is DocumentExtractionException or InvalidDataException or NotSupportedException or FormatException;
}
