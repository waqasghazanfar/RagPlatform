using System.Diagnostics;
using System.Net;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text;
using LocalRag.Data.Sql;
using LocalRag.Documents.Parsing;
using LocalRag.Shared;
using LocalRag.SyncState;
using Microsoft.Extensions.Options;

namespace LocalRag.Ingestion.Worker;

/// <summary>
/// Revalidates due URL rows with conditional HTTP requests, enforces per-cycle and
/// response-size limits, indexes changed content with a SHA-256 version, and reconciles
/// row deletes and URL changes using per-row sync state.
/// </summary>
public sealed class UrlIngestionPipeline
{
    private readonly ISqlRepository _sql;
    private readonly DocumentParserResolver _parsers;
    private readonly ChunkEmbedder _chunkEmbedder;
    private readonly ISyncStateStore _syncState;
    private readonly HttpClient _http;
    private readonly TimeSpan _recheckInterval;
    private readonly int _maxChecksPerCycle;
    private readonly long _maxResponseBytes;

    public UrlIngestionPipeline(
        ISqlRepository sql,
        DocumentParserResolver parsers,
        ChunkEmbedder chunkEmbedder,
        ISyncStateStore syncState,
        HttpClient http,
        IOptions<IngestionOptions> options)
    {
        var ingestionOptions = options.Value;
        if (ingestionOptions.UrlRecheckInterval <= TimeSpan.Zero)
        {
            throw new ArgumentOutOfRangeException(nameof(options), "Ingestion:UrlRecheckInterval must be greater than zero.");
        }

        if (ingestionOptions.UrlMaxChecksPerCycle is < 1 or > IngestionOptions.MaximumUrlChecksPerCycle)
        {
            throw new ArgumentOutOfRangeException(
                nameof(options),
                $"Ingestion:UrlMaxChecksPerCycle must be between 1 and {IngestionOptions.MaximumUrlChecksPerCycle}.");
        }

        if (ingestionOptions.MaxUrlResponseBytes is < 1 or > IngestionOptions.MaximumUrlResponseBytes)
        {
            throw new ArgumentOutOfRangeException(
                nameof(options),
                $"Ingestion:MaxUrlResponseBytes must be between 1 and {IngestionOptions.MaximumUrlResponseBytes}.");
        }

        _sql = sql;
        _parsers = parsers;
        _chunkEmbedder = chunkEmbedder;
        _syncState = syncState;
        _http = http;
        _recheckInterval = ingestionOptions.UrlRecheckInterval;
        _maxChecksPerCycle = ingestionOptions.UrlMaxChecksPerCycle;
        _maxResponseBytes = ingestionOptions.MaxUrlResponseBytes;
    }

    public async Task<IngestionProcessingResult> ProcessQueuedAsync(
        IngestionSourceMapping mapping,
        IngestionWorkItem workItem,
        CancellationToken cancellationToken = default)
    {
        if (mapping.ContentKind != IngestionContentKind.Url)
        {
            throw new ArgumentException("A non-URL mapping cannot be processed by the URL pipeline.", nameof(mapping));
        }

        if (workItem.Operation == IngestionWorkOperation.Delete)
        {
            await RemoveRowAsync(mapping, workItem.SourceKey, cancellationToken).ConfigureAwait(false);
            return IngestionProcessingResult.Success;
        }

        if (workItem.Operation != IngestionWorkOperation.Upsert)
        {
            throw new ArgumentOutOfRangeException(nameof(workItem), "The ingestion operation is not supported.");
        }

        var row = await _sql.GetUrlRowAsync(
            mapping.TableName,
            mapping.KeyColumn,
            mapping.SourceColumn,
            workItem.SourceKey,
            cancellationToken).ConfigureAwait(false);
        if (row is null)
        {
            await RemoveRowAsync(mapping, workItem.SourceKey, cancellationToken).ConfigureAwait(false);
            return IngestionProcessingResult.Success;
        }

        var currentUrlVersion = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(row.Url)));
        if (!string.Equals(currentUrlVersion, workItem.SourceVersion, StringComparison.Ordinal))
        {
            return IngestionProcessingResult.Success;
        }

        var scope = IngestionSourceIdentity.GetScope(mapping);
        var existing = await _syncState.GetUrlRowStateAsync(scope, mapping.TableName, row.Key, cancellationToken).ConfigureAwait(false);
        if (!IsDue(existing, row.Url, DateTimeOffset.UtcNow))
        {
            return IngestionProcessingResult.Success;
        }

        using var activity = LocalRagTelemetry.ActivitySource.StartActivity("ingestion.url");
        try
        {
            await ProcessRowAsync(mapping, scope, row, existing, cancellationToken).ConfigureAwait(false);
            LocalRagTelemetry.RecordDocumentProcessed();
            return IngestionProcessingResult.Success;
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception exception)
        {
            activity?.SetStatus(ActivityStatusCode.Error, "URL ingestion failed.");
            LocalRagTelemetry.RecordDocumentFailed();
            return new IngestionProcessingResult(false, IsPermanentUrlFailure(exception), $"{exception.GetType().Name}: {exception.Message}");
        }
    }

    public async Task RunAsync(IngestionSourceMapping mapping, CancellationToken cancellationToken = default)
    {
        var urlRows = await _sql.GetUrlRowsAsync(mapping.TableName, mapping.KeyColumn, mapping.SourceColumn, cancellationToken).ConfigureAwait(false);
        var scope = IngestionSourceIdentity.GetScope(mapping);
        var checkedCount = 0;

        foreach (var urlRow in urlRows)
        {
            if (checkedCount >= _maxChecksPerCycle)
            {
                break;
            }

            var existing = await _syncState.GetUrlRowStateAsync(scope, mapping.TableName, urlRow.Key, cancellationToken).ConfigureAwait(false);
            if (!IsDue(existing, urlRow.Url, DateTimeOffset.UtcNow))
            {
                continue;
            }

            checkedCount++;
            using var activity = LocalRagTelemetry.ActivitySource.StartActivity("ingestion.url");
            try
            {
                await ProcessRowAsync(mapping, scope, urlRow, existing, cancellationToken).ConfigureAwait(false);
                LocalRagTelemetry.RecordDocumentProcessed();
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                throw;
            }
            catch (Exception)
            {
                activity?.SetStatus(ActivityStatusCode.Error, "URL ingestion failed.");
                LocalRagTelemetry.RecordDocumentFailed();
                throw;
            }
        }
    }

    /// <summary>
    /// A row is due when it has never been checked, when its URL changed since the last
    /// indexed URL, or when the recheck interval has elapsed.
    /// </summary>
    internal static bool IsDue(UrlRowSyncState? state, string currentUrl, DateTimeOffset now, TimeSpan recheckInterval) =>
        state is null ||
        !string.Equals(state.Url, currentUrl, StringComparison.Ordinal) ||
        state.LastCheckedUtc is null ||
        now - state.LastCheckedUtc.Value >= recheckInterval;

    private bool IsDue(UrlRowSyncState? state, string currentUrl, DateTimeOffset now) =>
        IsDue(state, currentUrl, now, _recheckInterval);

    private static bool IsPermanentUrlFailure(Exception exception) =>
        exception is DocumentExtractionException or InvalidDataException or UriFormatException or FormatException or NotSupportedException ||
        exception is HttpRequestException { StatusCode: { } statusCode } &&
        statusCode >= HttpStatusCode.BadRequest &&
        statusCode < HttpStatusCode.InternalServerError &&
        statusCode is not HttpStatusCode.RequestTimeout and not HttpStatusCode.TooManyRequests;

    /// <summary>
    /// Removes a deleted or missing row: its previously indexed URL vectors are deleted unless
    /// another row in the same mapping still indexes that URL, then the row state is removed.
    /// </summary>
    private async Task RemoveRowAsync(IngestionSourceMapping mapping, string rowKey, CancellationToken cancellationToken)
    {
        var scope = IngestionSourceIdentity.GetScope(mapping);
        var state = await _syncState.GetUrlRowStateAsync(scope, mapping.TableName, rowKey, cancellationToken).ConfigureAwait(false);
        if (state is null)
        {
            return;
        }

        await DeleteUrlVectorsIfUnusedAsync(mapping, scope, state.Url, rowKey, cancellationToken).ConfigureAwait(false);
        await _syncState.DeleteUrlRowStateAsync(scope, mapping.TableName, rowKey, cancellationToken).ConfigureAwait(false);
    }

    private async Task DeleteUrlVectorsIfUnusedAsync(
        IngestionSourceMapping mapping,
        string scope,
        string url,
        string rowKey,
        CancellationToken cancellationToken)
    {
        var usedElsewhere = await _syncState.IsUrlUsedByOtherRowAsync(
            scope,
            url,
            mapping.TableName,
            rowKey,
            cancellationToken).ConfigureAwait(false);
        if (!usedElsewhere)
        {
            await _chunkEmbedder.DeleteBySourceAsync(url, cancellationToken, scope).ConfigureAwait(false);
        }
    }

    private async Task ProcessRowAsync(
        IngestionSourceMapping mapping,
        string scope,
        UrlRow urlRow,
        UrlRowSyncState? existing,
        CancellationToken cancellationToken)
    {
        var previousUrl = existing?.Url;
        var urlChanged = existing is not null && !string.Equals(previousUrl, urlRow.Url, StringComparison.Ordinal);

        // Validators and content hash belong to the previously indexed URL, so a changed URL
        // is fetched unconditionally and indexed as a new source.
        try
        {
            await ProcessAsync(mapping, scope, urlRow, urlChanged ? null : existing, cancellationToken).ConfigureAwait(false);
        }
        catch (DocumentExtractionException exception) when (urlChanged && exception.Reason == ExtractionFailureReason.NoExtractableText)
        {
            // The row state now records the new (empty) URL, so a later run cannot see the change:
            // remove the previous URL's chunks before reporting the failure.
            await DeleteUrlVectorsIfUnusedAsync(mapping, scope, previousUrl!, urlRow.Key, cancellationToken).ConfigureAwait(false);
            throw;
        }

        if (urlChanged)
        {
            await DeleteUrlVectorsIfUnusedAsync(mapping, scope, previousUrl!, urlRow.Key, cancellationToken).ConfigureAwait(false);
        }
    }

    private async Task ProcessAsync(
        IngestionSourceMapping mapping,
        string scope,
        UrlRow urlRow,
        UrlRowSyncState? existing,
        CancellationToken cancellationToken)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, urlRow.Url);
        if (!string.IsNullOrEmpty(existing?.ETag))
        {
            if (!EntityTagHeaderValue.TryParse(existing.ETag, out var entityTag))
            {
                throw new InvalidDataException($"Stored ETag for URL '{urlRow.Url}' is invalid.");
            }

            request.Headers.IfNoneMatch.Add(entityTag);
        }

        if (existing?.LastModifiedUtc is { } lastModifiedUtc)
        {
            request.Headers.IfModifiedSince = lastModifiedUtc;
        }

        using var response = await _http.SendAsync(
            request,
            HttpCompletionOption.ResponseHeadersRead,
            cancellationToken).ConfigureAwait(false);
        var checkedUtc = DateTimeOffset.UtcNow;
        var responseLastModified = response.Content.Headers.LastModified;
        var etag = response.Headers.ETag?.ToString() ?? existing?.ETag;

        if (response.StatusCode == HttpStatusCode.NotModified)
        {
            if (existing?.ContentHash is null)
            {
                throw new InvalidOperationException($"URL '{urlRow.Url}' returned 304 without a previously indexed representation.");
            }

            await _syncState.SetUrlRowStateAsync(new UrlRowSyncState
            {
                MappingScope = scope,
                TableName = mapping.TableName,
                RowKey = urlRow.Key,
                Url = urlRow.Url,
                ContentHash = existing.ContentHash,
                ETag = etag,
                LastModifiedUtc = responseLastModified ?? existing.LastModifiedUtc,
                LastCheckedUtc = checkedUtc,
                LastSyncedUtc = existing.LastSyncedUtc,
            }, cancellationToken).ConfigureAwait(false);
            return;
        }

        response.EnsureSuccessStatusCode();
        var bytes = await ReadContentAsync(urlRow.Url, response.Content, cancellationToken).ConfigureAwait(false);
        var hash = Convert.ToHexString(SHA256.HashData(bytes));
        var contentChanged = existing?.ContentHash != hash;

        Task SaveStateAsync() => _syncState.SetUrlRowStateAsync(new UrlRowSyncState
        {
            MappingScope = scope,
            TableName = mapping.TableName,
            RowKey = urlRow.Key,
            Url = urlRow.Url,
            ContentHash = hash,
            ETag = etag,
            LastModifiedUtc = responseLastModified ?? existing?.LastModifiedUtc,
            LastCheckedUtc = checkedUtc,
            LastSyncedUtc = contentChanged ? checkedUtc : existing?.LastSyncedUtc ?? checkedUtc,
        }, cancellationToken);

        if (contentChanged)
        {
            IReadOnlyList<DocumentSection> sections;
            try
            {
                sections = await _parsers.ExtractSectionsAsync(IngestionContentKind.Url, bytes, cancellationToken).ConfigureAwait(false);
            }
            catch (DocumentExtractionException exception) when (exception.Reason == ExtractionFailureReason.NoExtractableText)
            {
                // Every row sharing this URL now sees an empty representation: remove its chunks and
                // record the hash so the page is not refetched until it changes or is due again.
                await _chunkEmbedder.DeleteBySourceAsync(urlRow.Url, cancellationToken, scope).ConfigureAwait(false);
                await SaveStateAsync().ConfigureAwait(false);
                throw;
            }

            await _chunkEmbedder.IngestAsync(
                $"{mapping.TableName}-{urlRow.Key}",
                urlRow.Url,
                CitationSourceType.Url,
                IngestionLabeling.BuildLabel(mapping, urlRow.Key),
                hash,
                sections,
                cancellationToken,
                scope).ConfigureAwait(false);
        }

        await SaveStateAsync().ConfigureAwait(false);
    }

    private async Task<byte[]> ReadContentAsync(string url, HttpContent content, CancellationToken cancellationToken)
    {
        if (content.Headers.ContentLength is long contentLength && contentLength > _maxResponseBytes)
        {
            throw new InvalidDataException(
                $"URL '{url}' response content length {contentLength} exceeds the configured maximum of {_maxResponseBytes} bytes.");
        }

        await using var stream = await content.ReadAsStreamAsync(cancellationToken).ConfigureAwait(false);
        using var buffer = new MemoryStream();
        var readBuffer = new byte[81920];
        while (true)
        {
            var bytesRead = await stream.ReadAsync(readBuffer.AsMemory(), cancellationToken).ConfigureAwait(false);
            if (bytesRead == 0)
            {
                break;
            }

            if (buffer.Length + bytesRead > _maxResponseBytes)
            {
                throw new InvalidDataException(
                    $"URL '{url}' response exceeds the configured maximum of {_maxResponseBytes} bytes.");
            }

            buffer.Write(readBuffer, 0, bytesRead);
        }

        return buffer.ToArray();
    }
}
