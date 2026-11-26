using System.Diagnostics;
using System.Globalization;
using System.Security.Cryptography;
using System.Text;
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

    public IngestionDetectorRunner(
        IIngestionSourceProvider sources,
        ISqlRepository sql,
        ISyncStateStore syncState,
        IIngestionDetectorLock detectorLock,
        IOptions<IngestionOptions> options,
        ILogger<IngestionDetectorRunner> logger)
    {
        _sources = sources;
        _sql = sql;
        _syncState = syncState;
        _detectorLock = detectorLock;
        _options = options.Value;
        _logger = logger;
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
        await using var lease = await _detectorLock.TryAcquireAsync(cancellationToken).ConfigureAwait(false);
        if (lease is null)
        {
            _logger.LogDebug("Another ingestion detector holds the PostgreSQL advisory lock.");
            return;
        }

        var sources = await _sources.GetSourcesAsync(cancellationToken).ConfigureAwait(false);
        foreach (var mapping in sources)
        {
            if (mapping.ContentKind == IngestionContentKind.Url)
            {
                await DetectDueUrlsAsync(mapping, _options.UrlMaxChecksPerCycle, lease, cancellationToken).ConfigureAwait(false);
                continue;
            }

            await DetectBlobChangesAsync(mapping, lease, cancellationToken).ConfigureAwait(false);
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
            await detectionStore.EnqueueBatchAsync(dueItems, cancellationToken).ConfigureAwait(false);
        }

        return dueItems.Count;
    }

    private async Task DetectBlobChangesAsync(IngestionSourceMapping mapping, IIngestionDetectionStore detectionStore, CancellationToken cancellationToken)
    {
        var storedVersion = await _syncState.GetLastChangeVersionAsync(mapping.TableName, cancellationToken).ConfigureAwait(false);
        var minimumValidVersion = await _sql.GetMinimumValidChangeVersionAsync(mapping.TableName, cancellationToken).ConfigureAwait(false);
        if (minimumValidVersion is null)
        {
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
            await EnqueueSnapshotAsync(mapping, currentVersion, detectionStore, cancellationToken).ConfigureAwait(false);
            return;
        }

        if (storedVersion.Value >= currentVersion)
        {
            return;
        }

        var cursor = (ChangedRow?)null;
        var page = await _sql.GetChangedRowsAsync(
            mapping.TableName,
            mapping.KeyColumn,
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
            var nextPage = await _sql.GetChangedRowsAsync(
                mapping.TableName,
                mapping.KeyColumn,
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

    private async Task EnqueueSnapshotAsync(
        IngestionSourceMapping mapping,
        long currentVersion,
        IIngestionDetectionStore detectionStore,
        CancellationToken cancellationToken)
    {
        var snapshotTimer = Stopwatch.StartNew();
        var rowsEnqueued = 0;
        string? afterKey = null;
        var page = await _sql.GetSnapshotKeysAsync(
            mapping.TableName,
            mapping.KeyColumn,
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
            var nextPage = await _sql.GetSnapshotKeysAsync(
                mapping.TableName,
                mapping.KeyColumn,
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
}
