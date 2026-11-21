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
/// Revalidates due URL sources with conditional HTTP requests, enforces per-cycle
/// and response-size limits, and indexes changed content with a SHA-256 version.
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
            return new IngestionProcessingResult(
                false,
                true,
                "URL mapping deletes cannot yet be reconciled to their previously indexed URL source key.");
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
            return new IngestionProcessingResult(
                false,
                true,
                "The URL mapping row no longer exists; its previously indexed URL source key cannot yet be reconciled.");
        }

        var currentUrlVersion = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(row.Url)));
        if (!string.Equals(currentUrlVersion, workItem.SourceVersion, StringComparison.Ordinal))
        {
            return IngestionProcessingResult.Success;
        }

        var existing = await _syncState.GetUrlStateAsync(row.Url, cancellationToken).ConfigureAwait(false);
        if (!IsDue(existing, DateTimeOffset.UtcNow))
        {
            return IngestionProcessingResult.Success;
        }

        using var activity = LocalRagTelemetry.ActivitySource.StartActivity("ingestion.url");
        try
        {
            await ProcessAsync(mapping, row, existing, cancellationToken).ConfigureAwait(false);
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
        var checkedCount = 0;

        foreach (var urlRow in urlRows)
        {
            if (checkedCount >= _maxChecksPerCycle)
            {
                break;
            }

            var existing = await _syncState.GetUrlStateAsync(urlRow.Url, cancellationToken).ConfigureAwait(false);
            if (!IsDue(existing, DateTimeOffset.UtcNow))
            {
                continue;
            }

            checkedCount++;
            using var activity = LocalRagTelemetry.ActivitySource.StartActivity("ingestion.url");
            try
            {
                await ProcessAsync(mapping, urlRow, existing, cancellationToken).ConfigureAwait(false);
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

    private bool IsDue(UrlSyncState? state, DateTimeOffset now) =>
        state?.LastCheckedUtc is null || now - state.LastCheckedUtc.Value >= _recheckInterval;

    private static bool IsPermanentUrlFailure(Exception exception) =>
        exception is InvalidDataException or UriFormatException or FormatException ||
        exception is HttpRequestException { StatusCode: { } statusCode } &&
        statusCode >= HttpStatusCode.BadRequest &&
        statusCode < HttpStatusCode.InternalServerError &&
        statusCode is not HttpStatusCode.RequestTimeout and not HttpStatusCode.TooManyRequests;

    private async Task ProcessAsync(
        IngestionSourceMapping mapping,
        UrlRow urlRow,
        UrlSyncState? existing,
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

        if (response.StatusCode == System.Net.HttpStatusCode.NotModified)
        {
            if (existing?.ContentHash is null)
            {
                throw new InvalidOperationException($"URL '{urlRow.Url}' returned 304 without a previously indexed representation.");
            }

            await _syncState.SetUrlStateAsync(new UrlSyncState
            {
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

        if (contentChanged)
        {
            var parser = _parsers.GetParser(IngestionContentKind.Url);
            var text = await parser.ExtractTextAsync(bytes, cancellationToken).ConfigureAwait(false);

            await _chunkEmbedder.IngestAsync(
                $"{mapping.TableName}-{urlRow.Key}",
                urlRow.Url,
                CitationSourceType.Url,
                IngestionLabeling.BuildLabel(mapping, urlRow.Key),
                hash,
                text,
                cancellationToken).ConfigureAwait(false);
        }

        await _syncState.SetUrlStateAsync(new UrlSyncState
        {
            Url = urlRow.Url,
            ContentHash = hash,
            ETag = etag,
            LastModifiedUtc = responseLastModified ?? existing?.LastModifiedUtc,
            LastCheckedUtc = checkedUtc,
            LastSyncedUtc = contentChanged ? checkedUtc : existing?.LastSyncedUtc ?? checkedUtc,
        }, cancellationToken).ConfigureAwait(false);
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
