using LocalRag.Shared;
using Microsoft.EntityFrameworkCore;

namespace LocalRag.SyncState;

public sealed class EfUploadedDocumentStore(
    IDbContextFactory<SyncStateDbContext> contextFactory,
    IIngestionProcessorLock processorLock) : IUploadedDocumentStore
{
    private const int WorkBatchSize = 10;

    public async Task<Guid> AddAsync(string fileName, byte[] content, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(content);
        if (string.IsNullOrWhiteSpace(fileName) || fileName.Length > 255 ||
            fileName.IndexOfAny(['/', '\\']) >= 0 || fileName.Any(char.IsControl))
        {
            throw new ArgumentException("The file name must be 1 to 255 characters without paths or control characters.", nameof(fileName));
        }

        if (content.Length is < 1 or > IUploadedDocumentStore.MaxFileBytes)
        {
            throw new ArgumentException("The file must be nonempty and no larger than 20 MiB.", nameof(content));
        }

        var kind = Path.GetExtension(fileName).ToLowerInvariant() switch
        {
            ".pdf" => IngestionContentKind.PdfBlob,
            ".docx" => IngestionContentKind.WordBlob,
            ".xlsx" => IngestionContentKind.Excel,
            ".csv" => IngestionContentKind.Csv,
            ".txt" or ".html" or ".htm" => IngestionContentKind.Text,
            ".png" or ".jpg" or ".jpeg" or ".tif" or ".tiff" or ".bmp" or ".gif" => IngestionContentKind.Image,
            _ => throw new ArgumentException("Unsupported file extension.", nameof(fileName))
        };
        var now = DateTimeOffset.UtcNow;
        var document = new UploadedDocument
        {
            Id = Guid.NewGuid(),
            FileName = fileName,
            Content = content,
            ContentKind = kind,
            Status = UploadedDocumentStatus.Pending,
            CreatedUtc = now,
            UpdatedUtc = now
        };
        await using var db = await contextFactory.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);
        db.UploadedDocuments.Add(document);
        await db.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
        return document.Id;
    }

    public async Task<IReadOnlyList<UploadedDocumentSummary>> ListAsync(int offset, CancellationToken cancellationToken = default)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(offset);
        await using var db = await contextFactory.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);
        return await db.UploadedDocuments.AsNoTracking()
            .OrderByDescending(document => document.CreatedUtc).ThenBy(document => document.Id)
            .Skip(offset).Take(IUploadedDocumentStore.PageSize + 1)
            .Select(document => new UploadedDocumentSummary(document.Id, document.FileName, document.Status,
                document.CreatedUtc, document.IndexedGeneration, document.LastError))
            .ToListAsync(cancellationToken).ConfigureAwait(false);
    }

    public async Task<IReadOnlyList<Guid>> GetWorkIdsAsync(long generation, CancellationToken cancellationToken = default)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(generation);
        await using var db = await contextFactory.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);
        return await db.UploadedDocuments.AsNoTracking()
            .Where(document => document.Status == UploadedDocumentStatus.Pending ||
                document.Status == UploadedDocumentStatus.Deleting ||
                (document.Status == UploadedDocumentStatus.Indexed && document.IndexedGeneration != generation))
            .OrderBy(document => document.UpdatedUtc).ThenBy(document => document.Id)
            .Select(document => document.Id).Take(WorkBatchSize)
            .ToListAsync(cancellationToken).ConfigureAwait(false);
    }

    public async Task<UploadedDocument?> GetAsync(Guid id, CancellationToken cancellationToken = default)
    {
        await using var db = await contextFactory.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);
        return await db.UploadedDocuments.AsNoTracking().SingleOrDefaultAsync(document => document.Id == id, cancellationToken)
            .ConfigureAwait(false);
    }

    public async Task MarkIndexedAsync(Guid id, long generation, CancellationToken cancellationToken = default)
    {
        await using var db = await contextFactory.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);
        var document = await db.UploadedDocuments.FindAsync([id], cancellationToken).ConfigureAwait(false)
            ?? throw new InvalidOperationException("The uploaded document no longer exists.");
        if (document.Status == UploadedDocumentStatus.Deleting)
        {
            throw new InvalidOperationException("A deleted document cannot be marked indexed.");
        }
        document.Status = UploadedDocumentStatus.Indexed;
        document.IndexedGeneration = generation;
        document.LastError = null;
        document.UpdatedUtc = DateTimeOffset.UtcNow;
        await db.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
    }

    public async Task MarkFailedAsync(Guid id, string error, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(error);
        await using var db = await contextFactory.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);
        var document = await db.UploadedDocuments.FindAsync([id], cancellationToken).ConfigureAwait(false)
            ?? throw new InvalidOperationException("The uploaded document no longer exists.");
        document.Status = UploadedDocumentStatus.Failed;
        document.LastError = error[..Math.Min(error.Length, 2048)];
        document.UpdatedUtc = DateTimeOffset.UtcNow;
        await db.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
    }

    public async Task RetryAsync(Guid id, CancellationToken cancellationToken = default)
    {
        await using var held = await processorLock.AcquireAsync(IUploadedDocumentStore.SourceScope, id.ToString("N"), cancellationToken).ConfigureAwait(false);
        await using var db = await contextFactory.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);
        var document = await db.UploadedDocuments.FindAsync([id], cancellationToken).ConfigureAwait(false)
            ?? throw new InvalidOperationException("The uploaded document no longer exists.");
        if (document.Status != UploadedDocumentStatus.Failed)
        {
            throw new InvalidOperationException("Only a failed upload can be retried.");
        }
        document.Status = UploadedDocumentStatus.Pending;
        document.LastError = null;
        document.UpdatedUtc = DateTimeOffset.UtcNow;
        await db.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
    }

    public async Task RequestDeletionAsync(Guid id, CancellationToken cancellationToken = default)
    {
        await using var held = await processorLock.AcquireAsync(IUploadedDocumentStore.SourceScope, id.ToString("N"), cancellationToken).ConfigureAwait(false);
        await using var db = await contextFactory.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);
        var document = await db.UploadedDocuments.FindAsync([id], cancellationToken).ConfigureAwait(false)
            ?? throw new InvalidOperationException("The uploaded document no longer exists.");
        document.Status = UploadedDocumentStatus.Deleting;
        document.UpdatedUtc = DateTimeOffset.UtcNow;
        await db.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
    }

    public async Task QueueReindexAsync(CancellationToken cancellationToken = default)
    {
        await using var db = await contextFactory.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);
        var now = DateTimeOffset.UtcNow;
        await db.UploadedDocuments.Where(document => document.Status == UploadedDocumentStatus.Indexed)
            .ExecuteUpdateAsync(setters => setters
                .SetProperty(document => document.Status, UploadedDocumentStatus.Pending)
                .SetProperty(document => document.UpdatedUtc, now), cancellationToken).ConfigureAwait(false);
    }

    public async Task CompleteDeletionAsync(Guid id, CancellationToken cancellationToken = default)
    {
        await using var db = await contextFactory.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);
        var deleted = await db.UploadedDocuments.Where(document => document.Id == id && document.Status == UploadedDocumentStatus.Deleting)
            .ExecuteDeleteAsync(cancellationToken).ConfigureAwait(false);
        if (deleted != 1)
        {
            throw new InvalidOperationException("The uploaded document deletion was not pending.");
        }
    }
}
