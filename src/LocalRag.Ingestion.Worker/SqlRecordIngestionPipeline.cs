using System.Text;
using System.Security.Cryptography;
using System.Text.Json;
using LocalRag.Data.Sql;
using LocalRag.Documents.Parsing;
using LocalRag.Shared;
using LocalRag.SyncState;

namespace LocalRag.Ingestion.Worker;

public sealed class SqlRecordIngestionPipeline(
    ISqlRecordReader reader,
    HtmlDocumentParser textParser,
    ChunkEmbedder embedder,
    IDocumentIngestionStatusStore statuses,
    ISqlRecordScanStore? scanStore = null,
    ISqlKeylessRecordStore? keylessStore = null) : IIngestionWorkItemProcessor
{
    public async Task<IngestionProcessingResult> ProcessQueuedAsync(
        IngestionSourceMapping mapping,
        IngestionWorkItem workItem,
        CancellationToken cancellationToken = default)
    {
        var scope = IngestionSourceIdentity.GetScope(mapping);
        if (workItem.Operation == IngestionWorkOperation.Delete)
        {
            await embedder.DeleteBySourceAsync(workItem.SourceKey, cancellationToken, scope).ConfigureAwait(false);
            await statuses.DeleteAsync(mapping.TableName, workItem.SourceKey, cancellationToken).ConfigureAwait(false);
            return IngestionProcessingResult.Success;
        }

        if (workItem.Operation != IngestionWorkOperation.Upsert)
        {
            throw new ArgumentOutOfRangeException(nameof(workItem), "The ingestion operation is not supported.");
        }

        if (string.IsNullOrEmpty(mapping.SchemaName) || string.IsNullOrEmpty(mapping.ObjectName))
        {
            throw new InvalidOperationException("The selected SQL record mapping has no schema or table name.");
        }

        IReadOnlyDictionary<string, string?>? record;
        if (mapping.IsKeylessRecord)
        {
            if (keylessStore is null)
            {
                throw new InvalidOperationException("The keyless SQL record store is not available.");
            }

            var payload = await keylessStore.GetAsync(mapping.TableName, workItem.SourceKey, cancellationToken).ConfigureAwait(false);
            record = payload is null ? null : JsonSerializer.Deserialize<Dictionary<string, string?>>(payload)
                ?? throw new InvalidDataException("A stored keyless SQL record is invalid.");
        }
        else
        {
            var keyValues = mapping.RecordKeyColumns.Count > 0
                ? SqlCompositeKey.Decode(workItem.SourceKey, mapping.RecordKeyColumns)
                : new Dictionary<string, string> { [mapping.RecordKeyColumn ?? mapping.KeyColumn] = workItem.SourceKey };
            record = await reader.ReadAsync(
                mapping.SchemaName, mapping.ObjectName, keyValues, mapping.GetRecordReadColumns(), cancellationToken).ConfigureAwait(false);
        }
        if (record is null)
        {
            await embedder.DeleteBySourceAsync(workItem.SourceKey, cancellationToken, scope).ConfigureAwait(false);
            await statuses.DeleteAsync(mapping.TableName, workItem.SourceKey, cancellationToken).ConfigureAwait(false);
            return IngestionProcessingResult.Success;
        }

        var sourceVersion = workItem.SourceVersion;
        if (sourceVersion == IngestionDetectorRunner.FullScanVersion)
        {
            if (scanStore is null)
            {
                throw new InvalidOperationException("The SQL record scan store is not available.");
            }

            sourceVersion = "scan:" + Convert.ToHexString(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(record)));
            if (sourceVersion == await scanStore.GetIndexedVersionAsync(mapping.TableName, workItem.SourceKey, cancellationToken)
                .ConfigureAwait(false))
            {
                return IngestionProcessingResult.Success;
            }
        }

        var recordMetadata = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var column in mapping.RecordMetadataColumns)
        {
            if (!record.TryGetValue(column, out var value))
            {
                throw new InvalidDataException($"Record metadata column '{column}' was not returned by the SQL record reader.");
            }

            if (value is not null)
            {
                recordMetadata.Add(column, value);
            }
        }

        if (JsonSerializer.SerializeToUtf8Bytes(recordMetadata).Length > ChunkMetadata.MaximumRecordMetadataBytes)
        {
            throw new InvalidDataException(
                $"Selected record metadata exceeds {ChunkMetadata.MaximumRecordMetadataBytes} UTF-8 JSON bytes.");
        }

        var recordHeader = IngestionLabeling.BuildRecordHeader(mapping, workItem.SourceKey, record);
        var content = new StringBuilder();
        foreach (var column in mapping.RecordColumns)
        {
            if (!record.TryGetValue(column, out var columnValue))
            {
                throw new InvalidDataException($"Selected SQL record column '{column}' was not returned by the reader.");
            }

            if (string.IsNullOrWhiteSpace(columnValue))
            {
                continue;
            }

            var clean = await textParser.ExtractTextAsync(Encoding.UTF8.GetBytes(columnValue), cancellationToken)
                .ConfigureAwait(false);
            if (!string.IsNullOrWhiteSpace(clean))
            {
                content.Append(column).Append(": ").AppendLine(clean);
            }
        }

        if (content.Length == 0)
        {
            await embedder.DeleteBySourceAsync(workItem.SourceKey, cancellationToken, scope).ConfigureAwait(false);
        }
        else
        {
            await embedder.IngestAsync(
                $"{mapping.TableName}-{workItem.SourceKey}",
                workItem.SourceKey,
                CitationSourceType.SqlRow,
                IngestionLabeling.BuildLabel(mapping, workItem.SourceKey, record),
                sourceVersion,
                content.ToString(),
                cancellationToken,
                scope,
                recordHeader: recordHeader,
                partKey: "record",
                record: recordMetadata).ConfigureAwait(false);
        }

        await statuses.MarkIndexedAsync(mapping.TableName, workItem.SourceKey, sourceVersion, cancellationToken)
            .ConfigureAwait(false);
        return IngestionProcessingResult.Success;
    }
}
