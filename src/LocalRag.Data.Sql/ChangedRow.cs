namespace LocalRag.Data.Sql;

/// <summary>A changed row key, change-tracking version, and operation.</summary>
public sealed record ChangedRow(string Key, long Version, string Operation);
