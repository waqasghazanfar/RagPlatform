using LocalRag.Data.Sql;
using LocalRag.Documents.Parsing;
using LocalRag.Shared;
using LocalRag.SyncState;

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

    public BlobIngestionPipeline(
        ISqlRepository sql,
        DocumentParserResolver parsers,
        ChunkEmbedder chunkEmbedder,
        ISyncStateStore syncState)
    {
        _sql = sql;
        _parsers = parsers;
        _chunkEmbedder = chunkEmbedder;
        _syncState = syncState;
    }

    public async Task RunAsync(IngestionSourceMapping mapping, CancellationToken cancellationToken = default)
    {
        var lastVersion = await _syncState.GetLastChangeVersionAsync(mapping.TableName, cancellationToken).ConfigureAwait(false);
        var changed = await _sql.GetChangedRowsAsync(mapping.TableName, mapping.KeyColumn, lastVersion, cancellationToken).ConfigureAwait(false);

        if (changed.Count == 0)
        {
            return;
        }

        var blobs = await _sql.GetBlobRowsAsync(
            mapping.TableName,
            mapping.KeyColumn,
            mapping.SourceColumn,
            changed.Select(c => c.Key).ToList(),
            cancellationToken).ConfigureAwait(false);

        var parser = _parsers.GetParser(mapping.ContentKind);

        foreach (var blob in blobs)
        {
            var text = await parser.ExtractTextAsync(blob.Content, cancellationToken).ConfigureAwait(false);
            await _chunkEmbedder.IngestAsync(
                $"{mapping.TableName}-{blob.Key}",
                blob.Key,
                CitationSourceType.Document,
                IngestionLabeling.BuildLabel(mapping, blob.Key),
                text,
                cancellationToken).ConfigureAwait(false);
        }

        await _syncState.SetLastChangeVersionAsync(mapping.TableName, changed.Max(c => c.Version), cancellationToken).ConfigureAwait(false);
    }
}
