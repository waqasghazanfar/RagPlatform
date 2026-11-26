namespace LocalRag.SyncState;

public sealed class SqlKeylessRecord
{
    public long IndexGeneration { get; set; }

    public required string TableName { get; set; }
    public required string RecordKey { get; set; }
    public required string Payload { get; set; }
    public Guid ScanId { get; set; }
}
