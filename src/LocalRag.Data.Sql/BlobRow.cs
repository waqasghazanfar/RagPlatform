namespace LocalRag.Data.Sql;

/// <summary>A row's key together with its VARBINARY blob content.</summary>
public sealed record BlobRow(string Key, byte[] Content);
