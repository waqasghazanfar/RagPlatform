using System.Diagnostics;
using System.Security.Cryptography;
using System.Text.Json;
using LocalRag.Data.Sql;
using LocalRag.Documents.Parsing;
using LocalRag.Shared;
using LocalRag.SyncState;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using DetectedFormat = LocalRag.Documents.Parsing.DocumentFormat;

namespace LocalRag.Ingestion.Worker;

/// <summary>
/// Indexes files linked from SQL records (development plan RF.4-RF.7, file parts). Each record is its own source:
/// its chunks are keyed by the row key (so a file linked from several records is indexed for each of them), carry
/// the resolved file URL for citations, and are versioned by the file's SHA-256. A changed link replaces the
/// record's chunks; a file missing on <c>Ingestion:FileMissingDeleteAfter</c> consecutive checks is removed from
/// the index; login pages, denied access and invalid links fail with a reason and never reach the index.
/// </summary>
public sealed class FileLinkIngestionPipeline
{
    private readonly ISqlRepository _sql;
    private readonly DocumentParserResolver _parsers;
    private readonly ChunkEmbedder _chunkEmbedder;
    private readonly ISyncStateStore _syncState;
    private readonly IDocumentIngestionStatusStore _statuses;
    private readonly FileSourceRegistry _fileSources;
    private readonly FileDownloader _downloader;
    private readonly ILogger<FileLinkIngestionPipeline> _logger;
    private readonly int _maxDocumentAttempts;
    private readonly int _missingDeleteAfter;
    private readonly TimeProvider _time;
    private readonly ISqlRecordFileStateStore? _recordFileStates;

    public FileLinkIngestionPipeline(
        ISqlRepository sql,
        DocumentParserResolver parsers,
        ChunkEmbedder chunkEmbedder,
        ISyncStateStore syncState,
        IDocumentIngestionStatusStore statuses,
        FileSourceRegistry fileSources,
        FileDownloader downloader,
        IOptions<IngestionOptions> options,
        ILogger<FileLinkIngestionPipeline> logger,
        TimeProvider? time = null,
        ISqlRecordFileStateStore? recordFileStates = null)
    {
        _sql = sql;
        _parsers = parsers;
        _chunkEmbedder = chunkEmbedder;
        _syncState = syncState;
        _statuses = statuses;
        _fileSources = fileSources;
        _downloader = downloader;
        _logger = logger;
        _maxDocumentAttempts = options.Value.MaxDocumentAttempts;
        _missingDeleteAfter = options.Value.FileMissingDeleteAfter;
        _time = time ?? TimeProvider.System;
        _recordFileStates = recordFileStates;
    }

    public async Task<IngestionProcessingResult> ProcessQueuedAsync(
        IngestionSourceMapping mapping,
        IngestionWorkItem workItem,
        CancellationToken cancellationToken = default)
    {
        if (mapping.ContentKind != IngestionContentKind.FileLink)
        {
            throw new ArgumentException("Only file-link mappings can be processed by the file-link pipeline.", nameof(mapping));
        }

        var scope = IngestionSourceIdentity.GetScope(mapping);
        if (workItem.Operation == IngestionWorkOperation.Delete)
        {
            await RemoveRecordAsync(mapping, scope, workItem.SourceKey, cancellationToken).ConfigureAwait(false);
            return IngestionProcessingResult.Success;
        }

        if (workItem.Operation != IngestionWorkOperation.Upsert)
        {
            throw new ArgumentOutOfRangeException(nameof(workItem), "The ingestion operation is not supported.");
        }

        using var activity = LocalRagTelemetry.ActivitySource.StartActivity("ingestion.file");
        try
        {
            var outcome = await ProcessRecordAsync(mapping, scope, workItem.SourceKey, cancellationToken).ConfigureAwait(false);
            if (outcome == RecordOutcome.Indexed)
            {
                await _statuses.MarkIndexedAsync(mapping.TableName, workItem.SourceKey, workItem.SourceVersion, cancellationToken).ConfigureAwait(false);
            }

            LocalRagTelemetry.RecordDocumentProcessed();
            return IngestionProcessingResult.Success;
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception exception)
        {
            activity?.SetStatus(ActivityStatusCode.Error, "File ingestion failed.");
            var permanent = IsPermanentFailure(exception);
            var error = $"{exception.GetType().Name}: {exception.Message}";
            var failure = await _statuses.RecordFailureAsync(
                mapping.TableName,
                workItem.SourceKey,
                workItem.SourceVersion,
                error,
                permanent ? 1 : _maxDocumentAttempts,
                cancellationToken).ConfigureAwait(false);
            _logger.LogWarning(
                "Linked file of {TableName}/{RecordKey} failed on attempt {Attempt}: {Error}",
                mapping.TableName,
                workItem.SourceKey,
                failure.Attempts,
                failure.LastError);
            LocalRagTelemetry.RecordDocumentFailed();
            return new IngestionProcessingResult(false, permanent, error);
        }
    }

    internal static bool IsPermanentFailure(Exception exception) => exception switch
    {
        FileFetchException fetch => !fetch.IsTransient,
        DocumentExtractionException or UnsupportedDocumentFormatException => true,
        _ => false,
    };

    private enum RecordOutcome
    {
        Indexed,

        /// <summary>The record no longer exists; its chunks, state and status were removed.</summary>
        Removed,

        /// <summary>
        /// The file is unchanged and was already found unreadable: nothing is re-parsed and the document status
        /// keeps that failure instead of being marked indexed.
        /// </summary>
        StillUnreadable,
    }

    private async Task<RecordOutcome> ProcessRecordAsync(
        IngestionSourceMapping mapping,
        string scope,
        string key,
        CancellationToken cancellationToken)
    {
        var row = await _sql.GetUrlRowAsync(mapping.TableName, mapping.KeyColumn, mapping.SourceColumn, key, cancellationToken)
            .ConfigureAwait(false);
        if (row is null)
        {
            await RemoveRecordAsync(mapping, scope, key, cancellationToken).ConfigureAwait(false);
            return RecordOutcome.Removed;
        }

        return await ProcessFileAsync(mapping, scope, key, row.Url, mapping.FileSource, null, null, null, null, cancellationToken)
            .ConfigureAwait(false);
    }

    internal async Task<string?> ProcessPartAsync(
        IngestionSourceMapping mapping,
        string scope,
        string key,
        SqlRecordFileColumn binding,
        string? link,
        IReadOnlyDictionary<string, string?> record,
        IReadOnlyDictionary<string, string> metadata,
        string? header,
        CancellationToken cancellationToken)
    {
        var contextHash = Convert.ToHexString(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(
            new { Label = IngestionLabeling.BuildLabel(mapping, key, "", record), Header = header, Metadata = metadata })));
        var outcome = await ProcessFileAsync(
            mapping, scope, key, link, binding.FileSource, $"file:{binding.Column}", record, metadata, (header, contextHash), cancellationToken)
            .ConfigureAwait(false);
        if (outcome != RecordOutcome.StillUnreadable)
        {
            return null;
        }

        var state = await GetStateAsync(mapping, scope, key, $"file:{binding.Column}", cancellationToken).ConfigureAwait(false);
        return state?.ExtractionError ?? "The file is still unreadable.";
    }

    private async Task<RecordOutcome> ProcessFileAsync(
        IngestionSourceMapping mapping,
        string scope,
        string key,
        string? link,
        string? fileSource,
        string? partKey,
        IReadOnlyDictionary<string, string?>? record,
        IReadOnlyDictionary<string, string>? metadata,
        (string? Header, string Hash)? context,
        CancellationToken cancellationToken)
    {
        if (!_fileSources.TryGet(fileSource, out var source))
        {
            throw new FileFetchException(
                FileFetchFailureReason.InvalidLink,
                $"The mapping's file source '{fileSource}' is not configured in Ingestion:FileSources.");
        }

        var resolution = source.Resolver.Resolve(link);
        if (resolution.Kind == FileLinkResolutionKind.NoLink)
        {
            // A record without a file has nothing to index; its earlier file no longer belongs to it.
            await DeleteContentAsync(mapping, scope, key, partKey, cancellationToken).ConfigureAwait(false);
            return RecordOutcome.Indexed;
        }

        if (resolution.Kind == FileLinkResolutionKind.Invalid)
        {
            await DeleteContentAsync(mapping, scope, key, partKey, cancellationToken).ConfigureAwait(false);
            throw new FileFetchException(FileFetchFailureReason.InvalidLink, resolution.Error!);
        }

        var url = resolution.Url!.AbsoluteUri;
        var existing = await GetStateAsync(mapping, scope, key, partKey, cancellationToken).ConfigureAwait(false);
        var sameUrl = existing is not null && string.Equals(existing.Url, url, StringComparison.Ordinal);
        var indexed = sameUrl && existing!.ContentHash is not null;
        var sameContext = context is null || existing?.ContextHash == context.Value.Hash;
        var checkedUtc = _time.GetUtcNow();

        if (partKey is not null && !sameUrl)
        {
            await DeleteContentAsync(mapping, scope, key, partKey, cancellationToken).ConfigureAwait(false);
            await SaveStateAsync(mapping, scope, key, partKey, url, null, null, null, 0,
                checkedUtc, checkedUtc, null, null, cancellationToken).ConfigureAwait(false);
        }
        else if (partKey is not null && indexed && !sameContext)
        {
            await _chunkEmbedder.DeleteBySourceAsync(key, cancellationToken, scope, partKey).ConfigureAwait(false);
        }

        FileDownloadResult download;
        try
        {
            download = await _downloader.DownloadAsync(
                source,
                resolution.Url,
                indexed && sameContext ? existing!.ETag : null,
                indexed && sameContext ? existing!.LastModifiedUtc : null,
                cancellationToken).ConfigureAwait(false);
        }
        catch (FileFetchException exception) when (!exception.IsTransient)
        {
            await RecordFetchFailureAsync(mapping, scope, key, partKey, url, existing, sameUrl, indexed, exception, checkedUtc, cancellationToken)
                .ConfigureAwait(false);
            throw;
        }
        catch (FileFetchException exception) when (exception.IsTransient && partKey is not null && sameUrl)
        {
            await SaveStateAsync(mapping, scope, key, partKey, url, existing!.ContentHash, existing.ETag,
                existing.LastModifiedUtc, existing.ConsecutiveMissingCount, checkedUtc, existing.LastSyncedUtc,
                existing.ExtractionError, existing.ContextHash, cancellationToken).ConfigureAwait(false);
            throw;
        }

        if (download.NotModified)
        {
            if (!indexed || !sameContext || (existing!.ETag is null && existing.LastModifiedUtc is null))
            {
                throw new FileFetchException(FileFetchFailureReason.Unavailable,
                    "The file server returned 304 for an unconditional request.");
            }

            await SaveStateAsync(mapping, scope, key, partKey, url, existing!.ContentHash, download.ETag ?? existing.ETag,
                download.LastModifiedUtc ?? existing.LastModifiedUtc, 0, checkedUtc, existing.LastSyncedUtc, existing.ExtractionError, existing.ContextHash, cancellationToken)
                .ConfigureAwait(false);
            return existing.ExtractionError is null ? RecordOutcome.Indexed : RecordOutcome.StillUnreadable;
        }

        var hash = Convert.ToHexString(SHA256.HashData(download.Content));
        if (indexed && sameContext && string.Equals(existing!.ContentHash, hash, StringComparison.Ordinal))
        {
            await SaveStateAsync(mapping, scope, key, partKey, url, hash, download.ETag, download.LastModifiedUtc, 0, checkedUtc, existing.LastSyncedUtc,
                existing.ExtractionError, existing.ContextHash, cancellationToken).ConfigureAwait(false);
            return existing.ExtractionError is null ? RecordOutcome.Indexed : RecordOutcome.StillUnreadable;
        }

        IReadOnlyList<DocumentSection> sections;
        try
        {
            sections = await _parsers.ExtractSectionsAsync(HintFor(download), download.Content, cancellationToken).ConfigureAwait(false);
        }
        catch (Exception exception) when (exception is DocumentExtractionException or UnsupportedDocumentFormatException)
        {
            // The record now links to content that cannot be indexed, so its earlier chunks no longer describe it.
            // The hash and the error are kept so the same file is not downloaded and parsed again until it changes.
            await _chunkEmbedder.DeleteBySourceAsync(key, cancellationToken, scope, partKey).ConfigureAwait(false);
            await SaveStateAsync(mapping, scope, key, partKey, url, hash, download.ETag, download.LastModifiedUtc, 0, checkedUtc, checkedUtc,
                $"{exception.GetType().Name}: {exception.Message}", context?.Hash, cancellationToken).ConfigureAwait(false);
            throw;
        }

        await _chunkEmbedder.IngestAsync(
            $"{mapping.TableName}-{key}",
            key,
            CitationSourceType.Document,
            record is null ? IngestionLabeling.BuildLabel(mapping, key, download.FileName) :
                IngestionLabeling.BuildLabel(mapping, key, download.FileName, record),
            hash,
            sections,
            cancellationToken,
            scope,
            url,
            context?.Header,
            partKey,
            metadata).ConfigureAwait(false);
        await SaveStateAsync(mapping, scope, key, partKey, url, hash, download.ETag, download.LastModifiedUtc, 0, checkedUtc, checkedUtc, null, context?.Hash, cancellationToken)
            .ConfigureAwait(false);
        return RecordOutcome.Indexed;
    }

    private async Task RecordFetchFailureAsync(
        IngestionSourceMapping mapping,
        string scope,
        string key,
        string? partKey,
        string url,
        SqlRecordFileState? existing,
        bool sameUrl,
        bool indexed,
        FileFetchException exception,
        DateTimeOffset checkedUtc,
        CancellationToken cancellationToken)
    {
        if (!sameUrl)
        {
            // The link changed: whatever was indexed for the previous link no longer belongs to the record.
            await _chunkEmbedder.DeleteBySourceAsync(key, cancellationToken, scope, partKey).ConfigureAwait(false);
        }

        var missing = exception.Reason == FileFetchFailureReason.FileNotFound
            ? (sameUrl ? existing!.ConsecutiveMissingCount : 0) + 1
            : 0;
        if (missing >= _missingDeleteAfter)
        {
            _logger.LogWarning(
                "The linked file of {TableName}/{RecordKey} was missing on {Checks} consecutive checks; removing its chunks.",
                mapping.TableName,
                key,
                missing);
            await DeleteContentAsync(mapping, scope, key, partKey, cancellationToken).ConfigureAwait(false);
            return;
        }

        // Keep what is indexed (an outage or a credential problem should not empty the index) and record the
        // check, so the file is retried after the recheck interval instead of on every detector cycle.
        await SaveStateAsync(
            mapping,
            scope,
            key,
            partKey,
            url,
            indexed ? existing!.ContentHash : null,
            indexed ? existing!.ETag : null,
            indexed ? existing!.LastModifiedUtc : null,
            missing,
            checkedUtc,
            existing?.LastSyncedUtc ?? checkedUtc,
            indexed ? existing!.ExtractionError : null,
            indexed ? existing!.ContextHash : null,
            cancellationToken).ConfigureAwait(false);
    }

    private async Task RemoveRecordAsync(IngestionSourceMapping mapping, string scope, string key, CancellationToken cancellationToken)
    {
        await DeleteContentAsync(mapping, scope, key, null, cancellationToken).ConfigureAwait(false);
        await _statuses.DeleteAsync(mapping.TableName, key, cancellationToken).ConfigureAwait(false);
    }

    private async Task DeleteContentAsync(IngestionSourceMapping mapping, string scope, string key, string? partKey, CancellationToken cancellationToken)
    {
        await _chunkEmbedder.DeleteBySourceAsync(key, cancellationToken, scope, partKey).ConfigureAwait(false);
        if (partKey is null)
        {
            await _syncState.DeleteUrlRowStateAsync(scope, mapping.TableName, key, cancellationToken).ConfigureAwait(false);
        }
        else
        {
            await RequireRecordFileStates().DeletePartAsync(scope, mapping.TableName, key, partKey, cancellationToken).ConfigureAwait(false);
        }
    }

    private async Task<SqlRecordFileState?> GetStateAsync(
        IngestionSourceMapping mapping, string scope, string key, string? partKey, CancellationToken cancellationToken)
    {
        if (partKey is not null)
        {
            return await RequireRecordFileStates().GetAsync(scope, mapping.TableName, key, partKey, cancellationToken).ConfigureAwait(false);
        }

        var state = await _syncState.GetUrlRowStateAsync(scope, mapping.TableName, key, cancellationToken).ConfigureAwait(false);
        return state is null ? null : new SqlRecordFileState
        {
            Url = state.Url, ContentHash = state.ContentHash, ETag = state.ETag, LastModifiedUtc = state.LastModifiedUtc,
            LastCheckedUtc = state.LastCheckedUtc, LastSyncedUtc = state.LastSyncedUtc,
            ConsecutiveMissingCount = state.ConsecutiveMissingCount, ExtractionError = state.ExtractionError,
        };
    }

    private Task SaveStateAsync(
        IngestionSourceMapping mapping,
        string scope,
        string key,
        string? partKey,
        string url,
        string? contentHash,
        string? etag,
        DateTimeOffset? lastModifiedUtc,
        int missing,
        DateTimeOffset checkedUtc,
        DateTimeOffset syncedUtc,
        string? extractionError,
        string? contextHash,
        CancellationToken cancellationToken)
    {
        if (partKey is not null)
        {
            return RequireRecordFileStates().SaveAsync(new SqlRecordFileState
            {
                MappingScope = scope, TableName = mapping.TableName, RowKey = key, PartKey = partKey,
                Url = url, ContentHash = contentHash, ContextHash = contextHash, ETag = etag,
                LastModifiedUtc = lastModifiedUtc, LastCheckedUtc = checkedUtc, LastSyncedUtc = syncedUtc,
                ConsecutiveMissingCount = missing,
                ExtractionError = extractionError is { Length: > 2048 } ? extractionError[..2048] : extractionError,
            }, cancellationToken);
        }

        return _syncState.SetUrlRowStateAsync(new UrlRowSyncState
        {
            MappingScope = scope,
            TableName = mapping.TableName,
            RowKey = key,
            Url = url,
            ContentHash = contentHash,
            ETag = etag,
            LastModifiedUtc = lastModifiedUtc,
            LastCheckedUtc = checkedUtc,
            LastSyncedUtc = syncedUtc,
            ConsecutiveMissingCount = missing,
            ExtractionError = extractionError is { Length: > 2048 } ? extractionError[..2048] : extractionError,
        }, cancellationToken);
    }

    private ISqlRecordFileStateStore RequireRecordFileStates() =>
        _recordFileStates ?? throw new InvalidOperationException("The SQL record file-state store is not available.");

    /// <summary>The parser is chosen from the file's content; CSV and TSV text files keep their row structure.</summary>
    internal static IngestionContentKind HintFor(FileDownloadResult download) => DocumentFormatDetector.Detect(download.Content) switch
    {
        DetectedFormat.Pdf => IngestionContentKind.PdfBlob,
        DetectedFormat.Docx => IngestionContentKind.WordBlob,
        DetectedFormat.Xlsx => IngestionContentKind.Excel,
        DetectedFormat.Png or DetectedFormat.Jpeg or DetectedFormat.Tiff or DetectedFormat.Bmp or DetectedFormat.Gif => IngestionContentKind.Image,
        DetectedFormat.Text when download.FileName.EndsWith(".csv", StringComparison.OrdinalIgnoreCase) ||
            download.FileName.EndsWith(".tsv", StringComparison.OrdinalIgnoreCase) => IngestionContentKind.Csv,
        DetectedFormat.Text or DetectedFormat.Html => IngestionContentKind.Text,
        _ => IngestionContentKind.FileLink,
    };
}
