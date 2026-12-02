using System.Diagnostics;
using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using LocalRag.Data.Sql;
using LocalRag.Shared;
using LocalRag.SyncState;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace LocalRag.Ingestion.Worker;

public sealed class IngestionDetectorRunner : IIngestionRunner
{
    private readonly IIngestionSourceProvider _sources;
    private readonly ISqlRepository _sql;
    private readonly ISyncStateStore _syncState;
    private readonly IIngestionDetectorLock _detectorLock;
    private readonly IngestionOptions _options;
    private readonly ILogger<IngestionDetectorRunner> _logger;
    private readonly ISqlRecordScanStore? _recordScanStore;
    private readonly ISqlCompositeKeyRepository? _compositeKeys;
    private readonly ISqlRecordReader? _recordReader;
    private readonly ISqlKeylessRecordStore? _keylessStore;
    private readonly IIngestionLifecycleLock? _lifecycleLock;
    private readonly IPendingCommandStore? _commands;
    private readonly IIndexGenerationStore? _indexGenerations;
    private readonly IndexGenerationContext? _generationContext;
    private readonly ISqlRecordFileStateStore? _recordFileStates;
    private readonly WorkerActivity? _activity;

    public const string FullScanVersion = "fullscan";

    public IngestionDetectorRunner(
        IIngestionSourceProvider sources,
        ISqlRepository sql,
        ISyncStateStore syncState,
        IIngestionDetectorLock detectorLock,
        IOptions<IngestionOptions> options,
        ILogger<IngestionDetectorRunner> logger,
        ISqlRecordScanStore? recordScanStore = null,
        ISqlCompositeKeyRepository? compositeKeys = null,
        ISqlRecordReader? recordReader = null,
        ISqlKeylessRecordStore? keylessStore = null,
        IIngestionLifecycleLock? lifecycleLock = null,
        IPendingCommandStore? commands = null,
        IIndexGenerationStore? indexGenerations = null,
        IndexGenerationContext? generationContext = null,
        ISqlRecordFileStateStore? recordFileStates = null,
        WorkerActivity? activity = null)
    {
        _activity = activity;
        _sources = sources;
        _sql = sql;
        _syncState = syncState;
        _detectorLock = detectorLock;
        _options = options.Value;
        _logger = logger;
        _recordScanStore = recordScanStore;
        _compositeKeys = compositeKeys;
        _recordReader = recordReader;
        _keylessStore = keylessStore;
        _lifecycleLock = lifecycleLock;
        _commands = commands;
        _indexGenerations = indexGenerations;
        _generationContext = generationContext;
        _recordFileStates = recordFileStates;
        if (_options.ChangePageSize is < 1 or > SqlRepositoryOptions.MaximumBlobBatchSize)
        {
            throw new ArgumentOutOfRangeException(
                nameof(options),
                $"Ingestion:ChangePageSize must be between 1 and {SqlRepositoryOptions.MaximumBlobBatchSize}.");
        }

        if (_options.SnapshotRowsPerMinute is < 1 or > IngestionOptions.MaximumSnapshotRowsPerMinute)
        {
            throw new ArgumentOutOfRangeException(
                nameof(options),
                $"Ingestion:SnapshotRowsPerMinute must be between 1 and {IngestionOptions.MaximumSnapshotRowsPerMinute}.");
        }

        if (_options.UrlRecheckInterval <= TimeSpan.Zero ||
            _options.UrlMaxChecksPerCycle is < 1 or > IngestionOptions.MaximumUrlChecksPerCycle)
        {
            throw new ArgumentOutOfRangeException(
                nameof(options),
                $"Ingestion:UrlRecheckInterval must be positive and UrlMaxChecksPerCycle must be between 1 and {IngestionOptions.MaximumUrlChecksPerCycle}.");
        }
    }

    public async Task RunOnceAsync(CancellationToken cancellationToken = default)
    {
        await using var lifecycle = _lifecycleLock is null
            ? null
            : await _lifecycleLock.TryAcquireWorkAsync(cancellationToken).ConfigureAwait(false);
        if (_lifecycleLock is not null && lifecycle is null)
        {
            _logger.LogDebug("The ingestion lifecycle is locked for reset.");
            return;
        }

        using var generationScope = await EnterGenerationAsync(cancellationToken).ConfigureAwait(false);
        if (_commands is not null && (await _commands.GetPendingAsync(cancellationToken).ConfigureAwait(false)).Count > 0)
        {
            _activity?.Report("Waiting for a pending admin command before detecting changes");
            _logger.LogInformation("Deferring detection while an administrative command is pending.");
            return;
        }

        await using var lease = await _detectorLock.TryAcquireAsync(cancellationToken).ConfigureAwait(false);
        if (lease is null)
        {
            _logger.LogDebug("Another ingestion detector holds the PostgreSQL advisory lock.");
            return;
        }

        var sources = await _sources.GetSourcesAsync(cancellationToken).ConfigureAwait(false);
        foreach (var mapping in sources)
        {
            _activity?.Report($"Detecting changes in {mapping.TableName}");
            if (mapping.ContentKind == IngestionContentKind.Url)
            {
                await DetectDueUrlsAsync(mapping, _options.UrlMaxChecksPerCycle, lease, cancellationToken).ConfigureAwait(false);
                continue;
            }

            await DetectBlobChangesAsync(mapping, lease, cancellationToken).ConfigureAwait(false);
            if (mapping.ContentKind == IngestionContentKind.FileLink)
            {
                await DetectDueFileRechecksAsync(mapping, lease, cancellationToken).ConfigureAwait(false);
            }
            else if (mapping.ContentKind == IngestionContentKind.SqlRecord && mapping.RecordFileColumns.Count > 0)
            {
                await DetectDueRecordFileRechecksAsync(mapping, lease, cancellationToken).ConfigureAwait(false);
            }
        }

    }

    private async Task DetectDueRecordFileRechecksAsync(
        IngestionSourceMapping mapping,
        IIngestionDetectionStore detectionStore,
        CancellationToken cancellationToken)
    {
        var store = _recordFileStates ?? throw new InvalidOperationException("The SQL record file-state store is not available.");
        var now = DateTimeOffset.UtcNow;
        var dueKeys = await store.GetDueRecordKeysAsync(
            IngestionSourceIdentity.GetScope(mapping), mapping.TableName, now - _options.UrlRecheckInterval,
            _options.UrlMaxChecksPerCycle, cancellationToken).ConfigureAwait(false);
        if (dueKeys.Count > 0)
        {
            var version = FileRecheckVersionPrefix + now.ToString("yyyyMMdd'T'HHmmss'Z'", CultureInfo.InvariantCulture);
            await EnqueueInBatchesAsync(detectionStore,
                dueKeys.Select(key => new DetectedIngestionWorkItem(mapping.TableName, key, version, IngestionWorkOperation.Upsert)).ToArray(),
                cancellationToken).ConfigureAwait(false);
        }
    }

    private async Task<IDisposable?> EnterGenerationAsync(CancellationToken cancellationToken)
    {
        if (_indexGenerations is null || _generationContext is null)
        {
            if (_lifecycleLock is not null)
            {
                throw new InvalidOperationException("The ingestion index-generation services are not registered.");
            }

            return null;
        }

        var generation = await _indexGenerations.GetCurrentAsync(cancellationToken).ConfigureAwait(false);
        return _generationContext.Enter(generation);
    }

    /// <summary>
    /// Prefix of the version recorded for work items that recheck a linked file whose record did not change; the
    /// check time follows, so each recheck counts its own attempts in the document status.
    /// </summary>
    public const string FileRecheckVersionPrefix = "recheck:";

    /// <summary>
    /// Change tracking reports record changes; linked files can also change or disappear on the web server, so
    /// records whose file was last checked more than <c>UrlRecheckInterval</c> ago are queued for a conditional recheck.
    /// </summary>
    private async Task DetectDueFileRechecksAsync(
        IngestionSourceMapping mapping,
        IIngestionDetectionStore detectionStore,
        CancellationToken cancellationToken)
    {
        var now = DateTimeOffset.UtcNow;
        var dueKeys = await _syncState.GetUrlRowKeysCheckedBeforeAsync(
            IngestionSourceIdentity.GetScope(mapping),
            mapping.TableName,
            now - _options.UrlRecheckInterval,
            _options.UrlMaxChecksPerCycle,
            cancellationToken).ConfigureAwait(false);
        if (dueKeys.Count > 0)
        {
            var version = FileRecheckVersionPrefix + now.ToString("yyyyMMdd'T'HHmmss'Z'", CultureInfo.InvariantCulture);
            await EnqueueInBatchesAsync(
                detectionStore,
                dueKeys.Select(key => new DetectedIngestionWorkItem(mapping.TableName, key, version, IngestionWorkOperation.Upsert)).ToArray(),
                cancellationToken).ConfigureAwait(false);
        }
    }

    // UrlMaxChecksPerCycle may exceed the queue's batch limit.
    private static async Task EnqueueInBatchesAsync(
        IIngestionDetectionStore detectionStore,
        IReadOnlyList<DetectedIngestionWorkItem> items,
        CancellationToken cancellationToken)
    {
        foreach (var batch in items.Chunk(IIngestionDetectionStore.MaximumBatchSize))
        {
            await detectionStore.EnqueueBatchAsync(batch, cancellationToken).ConfigureAwait(false);
        }
    }

    private async Task<int> DetectDueUrlsAsync(
        IngestionSourceMapping mapping,
        int remainingChecks,
        IIngestionDetectionStore detectionStore,
        CancellationToken cancellationToken)
    {
        if (remainingChecks <= 0)
        {
            return 0;
        }

        var scope = IngestionSourceIdentity.GetScope(mapping);
        var dueItems = new List<DetectedIngestionWorkItem>(Math.Min(remainingChecks, _options.ChangePageSize));
        string? afterKey = null;
        while (dueItems.Count < remainingChecks)
        {
            var rows = await _sql.GetUrlRowsPageAsync(
                mapping.TableName,
                mapping.KeyColumn,
                mapping.SourceColumn,
                _options.ChangePageSize,
                afterKey,
                cancellationToken).ConfigureAwait(false);
            if (rows.Count == 0)
            {
                break;
            }

            foreach (var row in rows)
            {
                cancellationToken.ThrowIfCancellationRequested();
                var state = await _syncState
                    .GetUrlRowStateAsync(scope, mapping.TableName, row.Key, cancellationToken)
                    .ConfigureAwait(false);
                if (!UrlIngestionPipeline.IsDue(state, row.Url, DateTimeOffset.UtcNow, _options.UrlRecheckInterval))
                {
                    continue;
                }

                var urlVersion = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(row.Url)));
                dueItems.Add(new DetectedIngestionWorkItem(
                    mapping.TableName,
                    row.Key,
                    urlVersion,
                    IngestionWorkOperation.Upsert));
                if (dueItems.Count == remainingChecks)
                {
                    break;
                }
            }

            afterKey = rows[^1].Key;
            if (rows.Count < _options.ChangePageSize)
            {
                break;
            }
        }

        if (dueItems.Count > 0)
        {
            await EnqueueInBatchesAsync(detectionStore, dueItems, cancellationToken).ConfigureAwait(false);
        }

        return dueItems.Count;
    }

    private async Task DetectBlobChangesAsync(IngestionSourceMapping mapping, IIngestionDetectionStore detectionStore, CancellationToken cancellationToken)
    {
        if (mapping.ContentKind == IngestionContentKind.SqlRecord && mapping.IsKeylessRecord)
        {
            await DetectKeylessRecordsAsync(mapping, detectionStore, cancellationToken).ConfigureAwait(false);
            return;
        }

        var storedVersion = await _syncState.GetLastChangeVersionAsync(mapping.TableName, cancellationToken).ConfigureAwait(false);
        var minimumValidVersion = await _sql.GetMinimumValidChangeVersionAsync(mapping.TableName, cancellationToken).ConfigureAwait(false);
        if (minimumValidVersion is null)
        {
            if (mapping.ContentKind == IngestionContentKind.SqlRecord)
            {
                await DetectFullScanAsync(mapping, detectionStore, cancellationToken).ConfigureAwait(false);
                return;
            }

            throw new InvalidOperationException(
                $"SQL Server change tracking is not available for table '{mapping.TableName}'.");
        }

        var currentVersion = await _sql.GetCurrentChangeVersionAsync(cancellationToken).ConfigureAwait(false);
        if (storedVersion is null || storedVersion < minimumValidVersion)
        {
            _logger.LogWarning(
                "Enqueuing a full snapshot for {TableName}; stored version {StoredVersion} is missing or older than minimum valid version {MinimumValidVersion}. Snapshot watermark will be {CurrentVersion}.",
                mapping.TableName,
                storedVersion,
                minimumValidVersion,
                currentVersion);
            if (mapping.ContentKind == IngestionContentKind.SqlRecord)
            {
                await ReconcileRecordKeysAsync(mapping, detectionStore, cancellationToken).ConfigureAwait(false);
            }

            await EnqueueSnapshotAsync(mapping, currentVersion, detectionStore, cancellationToken).ConfigureAwait(false);
            return;
        }

        if (storedVersion.Value >= currentVersion)
        {
            return;
        }

        var cursor = (ChangedRow?)null;
        var page = await GetChangedRowsAsync(
            mapping,
            storedVersion.Value,
            currentVersion,
            _options.ChangePageSize,
            cursor,
            cancellationToken).ConfigureAwait(false);
        if (page.Count == 0)
        {
            await detectionStore.EnqueueBatchAndSetWatermarkAsync(
                Array.Empty<DetectedIngestionWorkItem>(),
                mapping.TableName,
                currentVersion,
                cancellationToken).ConfigureAwait(false);
            return;
        }

        while (page.Count > 0)
        {
            cursor = page[^1];
            var nextPage = await GetChangedRowsAsync(
                mapping,
                storedVersion.Value,
                currentVersion,
                _options.ChangePageSize,
                cursor,
                cancellationToken).ConfigureAwait(false);
            var batch = page.Select(change => new DetectedIngestionWorkItem(
                mapping.TableName,
                change.Key,
                change.Version.ToString(CultureInfo.InvariantCulture),
                change.Operation switch
                {
                    "D" => IngestionWorkOperation.Delete,
                    "I" or "U" => IngestionWorkOperation.Upsert,
                    _ => throw new InvalidOperationException(
                        $"SQL Server returned unsupported change operation '{change.Operation}' for table '{mapping.TableName}'."),
                })).ToArray();

            if (nextPage.Count == 0)
            {
                await detectionStore.EnqueueBatchAndSetWatermarkAsync(
                    batch,
                    mapping.TableName,
                    currentVersion,
                    cancellationToken).ConfigureAwait(false);
                break;
            }

            await detectionStore.EnqueueBatchAsync(batch, cancellationToken).ConfigureAwait(false);
            page = nextPage;
        }
    }

    private async Task DetectKeylessRecordsAsync(
        IngestionSourceMapping mapping, IIngestionDetectionStore detectionStore, CancellationToken cancellationToken)
    {
        if (_keylessStore is null || _recordReader is null || _recordScanStore is null ||
            string.IsNullOrEmpty(mapping.SchemaName) || string.IsNullOrEmpty(mapping.ObjectName))
        {
            throw new InvalidOperationException("The keyless SQL record reader or store is not available.");
        }

        var scanId = Guid.NewGuid();
        var timer = Stopwatch.StartNew();
        var count = 0;
        var batch = new List<DetectedIngestionWorkItem>(_options.ChangePageSize);
        await foreach (var record in _recordReader.ScanKeylessAsync(
            mapping.SchemaName, mapping.ObjectName, mapping.GetRecordReadColumns(), cancellationToken).ConfigureAwait(false))
        {
            var payload = JsonSerializer.Serialize(record);
            var key = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(payload)));
            await _keylessStore.SaveAsync(mapping.TableName, key, payload, scanId, cancellationToken).ConfigureAwait(false);
            if (await _recordScanStore.GetIndexedVersionAsync(mapping.TableName, key, cancellationToken).ConfigureAwait(false) != "scan:" + key)
            {
                batch.Add(new DetectedIngestionWorkItem(mapping.TableName, key, FullScanVersion, IngestionWorkOperation.Upsert));
            }

            count++;
            if (count % _options.ChangePageSize == 0)
            {
                await ThrottleSnapshotAsync(count, timer, cancellationToken).ConfigureAwait(false);
                if (batch.Count > 0)
                {
                    await detectionStore.EnqueueBatchAsync(batch, cancellationToken).ConfigureAwait(false);
                    batch.Clear();
                }
            }
        }

        if (count > 0)
        {
            await ThrottleSnapshotAsync(count, timer, cancellationToken).ConfigureAwait(false);
            if (batch.Count > 0)
            {
                await detectionStore.EnqueueBatchAsync(batch, cancellationToken).ConfigureAwait(false);
            }
        }

        string? after = null;
        while (true)
        {
            var missing = await _keylessStore.GetMissingKeysAsync(
                mapping.TableName, scanId, after, _options.ChangePageSize, cancellationToken).ConfigureAwait(false);
            if (missing.Count == 0)
            {
                break;
            }

            var deletions = missing.Select(key => new DetectedIngestionWorkItem(
                mapping.TableName, key, FullScanVersion, IngestionWorkOperation.Delete)).ToArray();
            await detectionStore.EnqueueBatchAsync(deletions, cancellationToken).ConfigureAwait(false);
            await _keylessStore.RemoveMissingAsync(mapping.TableName, scanId, missing, cancellationToken).ConfigureAwait(false);
            after = missing[^1];
        }
    }

    private async Task DetectFullScanAsync(
        IngestionSourceMapping mapping,
        IIngestionDetectionStore detectionStore,
        CancellationToken cancellationToken)
    {
        if (_recordScanStore is null || _recordReader is null ||
            string.IsNullOrEmpty(mapping.SchemaName) || string.IsNullOrEmpty(mapping.ObjectName))
        {
            throw new InvalidOperationException("The SQL record reader or scan store is not available.");
        }

        var timer = Stopwatch.StartNew();
        var scanned = 0;
        string? after = null;
        while (true)
        {
            var keys = await GetSnapshotKeysAsync(mapping, _options.ChangePageSize, after, cancellationToken).ConfigureAwait(false);
            if (keys.Count == 0)
            {
                break;
            }

            var batch = new List<DetectedIngestionWorkItem>(keys.Count);
            foreach (var key in keys)
            {
                var keyValues = mapping.RecordKeyColumns.Count > 0
                    ? SqlCompositeKey.Decode(key, mapping.RecordKeyColumns)
                    : new Dictionary<string, string> { [mapping.RecordKeyColumn ?? mapping.KeyColumn] = key };
                IReadOnlyDictionary<string, string?>? record;
                try
                {
                    record = await _recordReader.ReadAsync(
                        mapping.SchemaName, mapping.ObjectName, keyValues, mapping.GetRecordReadColumns(), cancellationToken).ConfigureAwait(false);
                }
                catch (InvalidDataException)
                {
                    // Queue the row so the processor records its explicit per-record failure.
                    batch.Add(new DetectedIngestionWorkItem(
                        mapping.TableName, key, FullScanVersion, IngestionWorkOperation.Upsert));
                    continue;
                }
                if (record is not null)
                {
                    var version = "scan:" + Convert.ToHexString(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(record)));
                    if (version == await _recordScanStore.GetIndexedVersionAsync(mapping.TableName, key, cancellationToken)
                        .ConfigureAwait(false))
                    {
                        continue;
                    }
                }

                batch.Add(new DetectedIngestionWorkItem(
                    mapping.TableName, key, FullScanVersion, IngestionWorkOperation.Upsert));
            }

            scanned += keys.Count;
            _activity?.Report($"Full scan of {mapping.TableName}: {scanned:N0} rows checked (no Change Tracking)");
            await ThrottleSnapshotAsync(scanned, timer, cancellationToken).ConfigureAwait(false);
            if (batch.Count > 0)
            {
                await detectionStore.EnqueueBatchAsync(batch, cancellationToken).ConfigureAwait(false);
            }

            after = keys[^1];
        }

        await ReconcileRecordKeysAsync(mapping, detectionStore, cancellationToken).ConfigureAwait(false);
    }

    private async Task ReconcileRecordKeysAsync(
        IngestionSourceMapping mapping,
        IIngestionDetectionStore detectionStore,
        CancellationToken cancellationToken)
    {
        if (_recordScanStore is null)
        {
            throw new InvalidOperationException("The SQL record scan store is not available.");
        }

        string? after = null;
        while (true)
        {
            var known = await _recordScanStore.GetKnownKeysAsync(
                mapping.TableName, after, _options.ChangePageSize, cancellationToken).ConfigureAwait(false);
            if (known.Count == 0)
            {
                break;
            }

            var currentKeys = new HashSet<string>(StringComparer.Ordinal);
            if (mapping.RecordKeyColumns.Count > 0)
            {
                if (_recordReader is null || string.IsNullOrEmpty(mapping.SchemaName) || string.IsNullOrEmpty(mapping.ObjectName))
                {
                    throw new InvalidOperationException("The composite SQL record reader is not available.");
                }

                foreach (var key in known)
                {
                    var row = await _recordReader.ReadAsync(
                        mapping.SchemaName, mapping.ObjectName, SqlCompositeKey.Decode(key, mapping.RecordKeyColumns),
                        [mapping.RecordKeyColumns[0]], cancellationToken).ConfigureAwait(false);
                    if (row is not null)
                    {
                        currentKeys.Add(key);
                    }
                }
            }
            else
            {
                var present = await _sql.GetTextRowsAsync(
                    mapping.TableName, mapping.KeyColumn, mapping.KeyColumn, known, cancellationToken).ConfigureAwait(false);
                currentKeys.UnionWith(present.Select(row => row.Key));
            }
            var removed = known.Where(key => !currentKeys.Contains(key))
                .Select(key => new DetectedIngestionWorkItem(mapping.TableName, key, FullScanVersion, IngestionWorkOperation.Delete))
                .ToArray();
            if (removed.Length > 0)
            {
                await detectionStore.EnqueueBatchAsync(removed, cancellationToken).ConfigureAwait(false);
            }

            after = known[^1];
        }
    }

    private async Task EnqueueSnapshotAsync(
        IngestionSourceMapping mapping,
        long currentVersion,
        IIngestionDetectionStore detectionStore,
        CancellationToken cancellationToken)
    {
        var snapshotTimer = Stopwatch.StartNew();
        var rowsEnqueued = 0;
        string? afterKey = null;
        var page = await GetSnapshotKeysAsync(
            mapping,
            _options.ChangePageSize,
            afterKey,
            cancellationToken).ConfigureAwait(false);

        if (page.Count == 0)
        {
            await detectionStore.EnqueueBatchAndSetWatermarkAsync(
                Array.Empty<DetectedIngestionWorkItem>(),
                mapping.TableName,
                currentVersion,
                cancellationToken).ConfigureAwait(false);
            return;
        }

        while (page.Count > 0)
        {
            afterKey = page[^1];
            var nextPage = await GetSnapshotKeysAsync(
                mapping,
                _options.ChangePageSize,
                afterKey,
                cancellationToken).ConfigureAwait(false);
            var batch = page.Select(key => new DetectedIngestionWorkItem(
                mapping.TableName,
                key,
                currentVersion.ToString(CultureInfo.InvariantCulture),
                IngestionWorkOperation.Upsert)).ToArray();
            await ThrottleSnapshotAsync(rowsEnqueued + batch.Length, snapshotTimer, cancellationToken).ConfigureAwait(false);

            if (nextPage.Count == 0)
            {
                await detectionStore.EnqueueBatchAndSetWatermarkAsync(
                    batch,
                    mapping.TableName,
                    currentVersion,
                    cancellationToken).ConfigureAwait(false);
                break;
            }

            await detectionStore.EnqueueBatchAsync(batch, cancellationToken).ConfigureAwait(false);
            rowsEnqueued += batch.Length;
            page = nextPage;
        }
    }

    private async Task ThrottleSnapshotAsync(
        int rowsEnqueued,
        Stopwatch timer,
        CancellationToken cancellationToken)
    {
        var targetElapsed = TimeSpan.FromMinutes((double)rowsEnqueued / _options.SnapshotRowsPerMinute);
        var delay = targetElapsed - timer.Elapsed;
        if (delay > TimeSpan.Zero)
        {
            await Task.Delay(delay, cancellationToken).ConfigureAwait(false);
        }

    }

    private Task<IReadOnlyList<string>> GetSnapshotKeysAsync(
        IngestionSourceMapping mapping, int pageSize, string? after, CancellationToken cancellationToken) =>
        mapping.ContentKind == IngestionContentKind.SqlRecord && mapping.RecordKeyColumns.Count > 0
            ? (_compositeKeys ?? throw new InvalidOperationException("The composite key repository is not available."))
                .GetSnapshotKeysAsync(mapping, pageSize, after, cancellationToken)
            : _sql.GetSnapshotKeysAsync(mapping.TableName, mapping.KeyColumn, pageSize, after, cancellationToken);

    private Task<IReadOnlyList<ChangedRow>> GetChangedRowsAsync(
        IngestionSourceMapping mapping, long lastVersion, long currentVersion, int pageSize,
        ChangedRow? after, CancellationToken cancellationToken) =>
        mapping.ContentKind == IngestionContentKind.SqlRecord && mapping.RecordKeyColumns.Count > 0
            ? (_compositeKeys ?? throw new InvalidOperationException("The composite key repository is not available."))
                .GetChangedRowsAsync(mapping, lastVersion, currentVersion, pageSize, after, cancellationToken)
            : _sql.GetChangedRowsAsync(mapping.TableName, mapping.KeyColumn, lastVersion, currentVersion, pageSize, after, cancellationToken);
}
