using System.Security.Cryptography;
using LocalRag.Data.Sql;
using LocalRag.Documents.Parsing;
using LocalRag.Shared;
using LocalRag.SyncState;

namespace LocalRag.Ingestion.Worker;

/// <summary>
/// Ingests files referenced by URL: reads the URL rows from SQL, detects change
/// via content hash (SHA-256), downloads, parses, chunks, embeds, upserts to
/// Qdrant, then records the new hash.
/// </summary>
public sealed class UrlIngestionPipeline
{
    private readonly ISqlRepository _sql;
    private readonly DocumentParserResolver _parsers;
    private readonly ChunkEmbedder _chunkEmbedder;
    private readonly ISyncStateStore _syncState;
    private readonly HttpClient _http;

    public UrlIngestionPipeline(
        ISqlRepository sql,
        DocumentParserResolver parsers,
        ChunkEmbedder chunkEmbedder,
        ISyncStateStore syncState,
        HttpClient http)
    {
        _sql = sql;
        _parsers = parsers;
        _chunkEmbedder = chunkEmbedder;
        _syncState = syncState;
        _http = http;
    }

    public async Task RunAsync(IngestionSourceMapping mapping, CancellationToken cancellationToken = default)
    {
        var urlRows = await _sql.GetUrlRowsAsync(mapping.TableName, mapping.KeyColumn, mapping.SourceColumn, cancellationToken).ConfigureAwait(false);

        foreach (var urlRow in urlRows)
        {
            await ProcessAsync(mapping, urlRow, cancellationToken).ConfigureAwait(false);
        }
    }

    private async Task ProcessAsync(IngestionSourceMapping mapping, UrlRow urlRow, CancellationToken cancellationToken)
    {
        using var response = await _http.GetAsync(urlRow.Url, cancellationToken).ConfigureAwait(false);
        response.EnsureSuccessStatusCode();

        var bytes = await response.Content.ReadAsByteArrayAsync(cancellationToken).ConfigureAwait(false);
        var hash = Convert.ToHexString(SHA256.HashData(bytes));

        var existing = await _syncState.GetUrlStateAsync(urlRow.Url, cancellationToken).ConfigureAwait(false);
        if (existing?.ContentHash == hash)
        {
            return; // unchanged
        }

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

        await _syncState.SetUrlStateAsync(new UrlSyncState
        {
            Url = urlRow.Url,
            ContentHash = hash,
            ETag = response.Headers.ETag?.ToString(),
            LastSyncedUtc = DateTimeOffset.UtcNow,
        }, cancellationToken).ConfigureAwait(false);
    }
}
