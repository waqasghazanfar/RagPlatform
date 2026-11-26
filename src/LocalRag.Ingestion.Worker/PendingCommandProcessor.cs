using LocalRag.Data.VectorStore;
using LocalRag.Data.Sql;
using LocalRag.Shared;
using LocalRag.SyncState;
using Microsoft.Extensions.Logging;
using System.Text.Json;

namespace LocalRag.Ingestion.Worker;

/// <summary>
/// Consumes admin-queued <see cref="PendingCommand"/>s: reset the vector store
/// (drop/recreate Qdrant + clear sync state) or re-ingest from scratch (clear
/// sync checkpoints).
/// </summary>
public sealed class PendingCommandProcessor
{
    private readonly IPendingCommandStore _commands;
    private readonly IVectorStore _vectorStore;
    private readonly ISyncStateStore _syncState;
    private readonly ILogger<PendingCommandProcessor> _logger;
    private readonly IAdminSettingsStore? _settings;
    private readonly ISqlDatabaseIdentityProvider? _databaseIdentity;
    private readonly IIngestionLifecycleLock? _lifecycleLock;
    private readonly IIndexGenerationStore? _indexGenerations;
    private readonly IndexGenerationContext? _generationContext;
    private readonly FileSourceRegistry? _fileSources;
    private readonly ISqlRecordReader? _recordReader;
    private readonly IUploadedDocumentStore? _uploadedDocuments;

    public PendingCommandProcessor(
        IPendingCommandStore commands,
        IVectorStore vectorStore,
        ISyncStateStore syncState,
        ILogger<PendingCommandProcessor> logger,
        IAdminSettingsStore? settings = null,
        ISqlDatabaseIdentityProvider? databaseIdentity = null,
        IIngestionLifecycleLock? lifecycleLock = null,
        IIndexGenerationStore? indexGenerations = null,
        IndexGenerationContext? generationContext = null,
        FileSourceRegistry? fileSources = null,
        ISqlRecordReader? recordReader = null,
        IUploadedDocumentStore? uploadedDocuments = null)
    {
        _commands = commands;
        _vectorStore = vectorStore;
        _syncState = syncState;
        _logger = logger;
        _settings = settings;
        _databaseIdentity = databaseIdentity;
        _lifecycleLock = lifecycleLock;
        _indexGenerations = indexGenerations;
        _generationContext = generationContext;
        _fileSources = fileSources;
        _recordReader = recordReader;
        _uploadedDocuments = uploadedDocuments;
    }

    public async Task ProcessAsync(CancellationToken cancellationToken = default)
    {
        await using var lifecycle = _lifecycleLock is null
            ? null
            : await _lifecycleLock.TryAcquireResetAsync(cancellationToken).ConfigureAwait(false);
        if (_lifecycleLock is not null && lifecycle is null)
        {
            _logger.LogInformation("Deferring pending commands until other ingestion work finishes.");
            return;
        }

        var pending = await _commands.GetPendingAsync(cancellationToken).ConfigureAwait(false);

        foreach (var command in pending)
        {
            try
            {
                await HandleAsync(command, cancellationToken).ConfigureAwait(false);
                await _commands.MarkProcessedAsync(command.Id, cancellationToken).ConfigureAwait(false);
            }
            catch (Exception ex)
            {
                // Leave unprocessed so it is retried next cycle.
                _logger.LogError(ex, "Failed to process pending command {Id} ({Type}).", command.Id, command.Type);
                if (command.Type is PendingCommandType.ApplySourceSelection or PendingCommandType.ApplySqlConnection)
                {
                    throw;
                }
            }
        }
    }

    private async Task HandleAsync(PendingCommand command, CancellationToken cancellationToken)
    {
        switch (command.Type)
        {
            case PendingCommandType.ResetVectorStore:
                await ResetIndexAsync(cancellationToken).ConfigureAwait(false);
                _logger.LogInformation("Reset vector store completed.");
                break;

            case PendingCommandType.ReingestFromScratch:
                await ReingestAsync(command.Payload, cancellationToken).ConfigureAwait(false);
                break;

            case PendingCommandType.ApplySourceSelection:
                await ApplySourceSelectionAsync(command.Payload, cancellationToken).ConfigureAwait(false);
                break;

            case PendingCommandType.ApplySqlConnection:
                await ApplySqlConnectionAsync(command.Payload, cancellationToken).ConfigureAwait(false);
                break;
        }
    }

    private async Task ApplySqlConnectionAsync(string? id, CancellationToken cancellationToken)
    {
        if (_settings is null || string.IsNullOrWhiteSpace(id))
        {
            throw new InvalidOperationException("The staged SQL connection request is missing.");
        }

        var staged = await _settings.GetSecretAsync(AdminSettingKeys.PendingUserSqlConnectionString, cancellationToken)
            .ConfigureAwait(false);
        var request = string.IsNullOrWhiteSpace(staged) ? null : JsonSerializer.Deserialize<PendingSqlConnection>(staged);
        if (request is null || string.IsNullOrWhiteSpace(request.ConnectionString))
        {
            throw new InvalidOperationException("The staged SQL connection could not be decrypted.");
        }

        if (request.Id != id)
        {
            _logger.LogInformation("Skipping superseded SQL connection request {RequestId}.", id);
            return;
        }

        await SqlSchemaCatalog.TestConnectionAsync(request.ConnectionString, cancellationToken).ConfigureAwait(false);
        await ResetIndexAsync(cancellationToken).ConfigureAwait(false);
        await _settings.SetAsync(AdminSettingKeys.IngestionSources, "[]", cancellationToken).ConfigureAwait(false);
        await _settings.SetSecretAsync(AdminSettingKeys.ActiveUserSqlConnectionString, request.ConnectionString, cancellationToken)
            .ConfigureAwait(false);
        await _settings.SetAsync(AdminSettingKeys.AppliedSqlConnectionRequest, id, cancellationToken).ConfigureAwait(false);
        _logger.LogInformation("Applied the SQL connection and reset the index and source selection.");
    }

    private async Task ApplySourceSelectionAsync(string? id, CancellationToken cancellationToken)
    {
        if (_settings is null || string.IsNullOrWhiteSpace(id))
        {
            throw new InvalidOperationException("The staged source selection or its request id is missing.");
        }

        var json = await _settings.GetAsync(AdminSettingKeys.PendingSourceSelection, cancellationToken).ConfigureAwait(false);
        var selection = string.IsNullOrWhiteSpace(json) ? null : JsonSerializer.Deserialize<PendingSourceSelection>(json);
        if (selection is null)
        {
            throw new InvalidOperationException("The staged source selection is missing or invalid.");
        }

        if (selection.Id != id)
        {
            _logger.LogInformation("Skipping superseded source selection {SelectionId}.", id);
            return;
        }

        if (_databaseIdentity is null)
        {
            throw new InvalidOperationException("The worker cannot verify the selected SQL database.");
        }

        var database = await _databaseIdentity.GetIdentityAsync(cancellationToken).ConfigureAwait(false);
        if (database.ServerName != selection.ServerName || database.DatabaseName != selection.DatabaseName)
        {
            throw new InvalidOperationException("The worker's SQL database differs from the database used to select sources.");
        }

        foreach (var mapping in selection.Sources.Where(mapping => mapping.RecordFileColumns.Count > 0))
        {
            if (mapping.ContentKind != IngestionContentKind.SqlRecord ||
                string.IsNullOrWhiteSpace(mapping.SchemaName) || string.IsNullOrWhiteSpace(mapping.ObjectName))
            {
                throw new InvalidOperationException("File columns require a valid SQL record mapping.");
            }

            mapping.GetRecordReadColumns();
            foreach (var binding in mapping.RecordFileColumns)
            {
                if (_fileSources is null || !_fileSources.TryGet(binding.FileSource, out _))
                {
                    throw new InvalidOperationException($"File source '{binding.FileSource}' is not configured on the worker.");
                }
            }

            if (_recordReader is null)
            {
                throw new InvalidOperationException("The worker cannot validate SQL record file columns.");
            }

            await _recordReader.ValidateFileColumnsAsync(mapping.SchemaName, mapping.ObjectName,
                mapping.RecordFileColumns.Select(binding => binding.Column).ToArray(), cancellationToken).ConfigureAwait(false);
        }

        await ResetIndexAsync(cancellationToken).ConfigureAwait(false);
        await _settings.SetAsync(
            AdminSettingKeys.IngestionSources, JsonSerializer.Serialize(selection.Sources), cancellationToken).ConfigureAwait(false);
        _logger.LogInformation("Applied the source selection and reset the index.");
    }

    private async Task ResetIndexAsync(CancellationToken cancellationToken)
    {
        if (_indexGenerations is null || _generationContext is null)
        {
            throw new InvalidOperationException("The vector index-generation services are not registered.");
        }

        var current = await _indexGenerations.GetCurrentAsync(cancellationToken).ConfigureAwait(false);
        var next = checked(current + 1);
        using (_generationContext.Enter(next))
        {
            await _vectorStore.EnsureCollectionAsync(cancellationToken).ConfigureAwait(false);
        }

        await _indexGenerations.AdvanceAsync(current, cancellationToken).ConfigureAwait(false);
        await _syncState.ClearAllAsync(cancellationToken).ConfigureAwait(false);
        for (var generation = 0L; generation <= current; generation++)
        {
            using (_generationContext.Enter(generation))
            {
                await _vectorStore.DeleteCollectionAsync(cancellationToken).ConfigureAwait(false);
            }
        }
    }

    private async Task ReingestAsync(string? payload, CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(payload))
        {
            if (_uploadedDocuments is null)
            {
                throw new InvalidOperationException("The uploaded-document store is not available for re-ingestion.");
            }

            await _syncState.ClearAllAsync(cancellationToken).ConfigureAwait(false);
            await _uploadedDocuments.QueueReindexAsync(cancellationToken).ConfigureAwait(false);
            _logger.LogInformation("Cleared all sync checkpoints for full re-ingest.");
            return;
        }

        throw new NotSupportedException("Re-ingestion of selected mappings is not yet supported; the command remains pending.");
    }
}
