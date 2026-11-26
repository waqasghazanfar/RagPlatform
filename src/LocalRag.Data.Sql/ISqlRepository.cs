namespace LocalRag.Data.Sql;

/// <summary>
/// Bounded, reviewed, parameterized SQL queries for structured lookups.
/// Deliberately NOT free-form Text-to-SQL: only these specific, read-only
/// methods are exposed to the LLM (see solution-design.md rationale).
/// </summary>
public interface ISqlRepository
{
    /// <summary>Returns a single order by id, or <c>null</c> if not found.</summary>
    Task<OrderRecord?> GetOrderByIdAsync(int orderId, CancellationToken cancellationToken = default);

    /// <summary>Returns orders whose customer name contains the given text.</summary>
    Task<IReadOnlyList<OrderRecord>> SearchOrdersByCustomerAsync(
        string customerName,
        CancellationToken cancellationToken = default);

    /// <summary>Returns the current change-tracking version of the database.</summary>
    Task<long> GetCurrentChangeVersionAsync(CancellationToken cancellationToken = default);

    /// <summary>Returns the minimum valid change-tracking version for a table, or null if tracking is unavailable.</summary>
    Task<long?> GetMinimumValidChangeVersionAsync(string tableName, CancellationToken cancellationToken = default);

    /// <summary>Returns one ordered page of current table keys for a full snapshot.</summary>
    Task<IReadOnlyList<string>> GetSnapshotKeysAsync(
        string tableName,
        string keyColumn,
        int pageSize,
        string? afterKey,
        CancellationToken cancellationToken = default);

    /// <summary>Returns one ordered page of changes between the stored and captured versions.</summary>
    Task<IReadOnlyList<ChangedRow>> GetChangedRowsAsync(
        string tableName,
        string keyColumn,
        long lastVersion,
        long currentVersion,
        int pageSize,
        ChangedRow? after,
        CancellationToken cancellationToken = default);

    /// <summary>Returns the VARBINARY blob content for the given row keys.</summary>
    Task<IReadOnlyList<BlobRow>> GetBlobRowsAsync(
        string tableName,
        string keyColumn,
        string sourceColumn,
        IReadOnlyList<string> keys,
        CancellationToken cancellationToken = default);

    /// <summary>Returns a text, HTML or XML column's value for the given row keys.</summary>
    Task<IReadOnlyList<TextRow>> GetTextRowsAsync(
        string tableName,
        string keyColumn,
        string sourceColumn,
        IReadOnlyList<string> keys,
        CancellationToken cancellationToken = default);

    /// <summary>Returns all (key, URL) pairs from a table's URL column.</summary>
    Task<IReadOnlyList<UrlRow>> GetUrlRowsAsync(
        string tableName,
        string keyColumn,
        string sourceColumn,
        CancellationToken cancellationToken = default);

    /// <summary>Returns one ordered page of URL rows for bounded detector scans.</summary>
    Task<IReadOnlyList<UrlRow>> GetUrlRowsPageAsync(
        string tableName,
        string keyColumn,
        string sourceColumn,
        int pageSize,
        string? afterKey,
        CancellationToken cancellationToken = default);

    /// <summary>Returns one URL row by its source key, or null if it no longer exists.</summary>
    Task<UrlRow?> GetUrlRowAsync(
        string tableName,
        string keyColumn,
        string sourceColumn,
        string key,
        CancellationToken cancellationToken = default);

    /// <summary>Returns true if a table with the given name exists (INFORMATION_SCHEMA).</summary>
    Task<bool> TableExistsAsync(string tableName, CancellationToken cancellationToken = default);

    /// <summary>Returns true if a column exists in the given table (INFORMATION_SCHEMA).</summary>
    Task<bool> ColumnExistsAsync(string tableName, string columnName, CancellationToken cancellationToken = default);
}
