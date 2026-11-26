using LocalRag.Shared;

namespace LocalRag.SyncState;

public enum UploadedDocumentStatus
{
    Pending,
    Indexed,
    Failed,
    Deleting
}

public sealed class UploadedDocument
{
    public Guid Id { get; set; }
    public required string FileName { get; set; }
    public required byte[] Content { get; set; }
    public IngestionContentKind ContentKind { get; set; }
    public UploadedDocumentStatus Status { get; set; }
    public DateTimeOffset CreatedUtc { get; set; }
    public DateTimeOffset UpdatedUtc { get; set; }
    public long? IndexedGeneration { get; set; }
    public string? LastError { get; set; }
}

public sealed record UploadedDocumentSummary(
    Guid Id,
    string FileName,
    UploadedDocumentStatus Status,
    DateTimeOffset CreatedUtc,
    long? IndexedGeneration,
    string? LastError);
