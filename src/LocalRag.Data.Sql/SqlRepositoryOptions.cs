namespace LocalRag.Data.Sql;

/// <summary>
/// Configuration for the SQL Server data access. Bound from the <c>Sql</c>
/// configuration section. <see cref="ConnectionString"/> must point to a
/// read-only login (see solution-design.md: SQL access is read-only).
/// </summary>
public sealed class SqlRepositoryOptions
{
    public const string SectionName = "Sql";

    /// <summary>Read-only connection string to SQL Server 2012.</summary>
    public string? ConnectionString { get; init; }

    /// <summary>Timeout applied to each SQL command.</summary>
    public int CommandTimeoutSeconds { get; init; } = 15;

    /// <summary>Enables bounded SqlClient transient-error retries for the ingestion worker.</summary>
    public bool EnableTransientRetries { get; init; }

    public const int MaximumBlobBatchSize = 500;
}
