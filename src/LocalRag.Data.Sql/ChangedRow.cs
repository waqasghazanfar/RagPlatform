namespace LocalRag.Data.Sql;

/// <summary>A changed row key and its change-tracking version.</summary>
public sealed record ChangedRow(string Key, long Version);
