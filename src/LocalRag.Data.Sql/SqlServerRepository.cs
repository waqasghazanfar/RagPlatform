using Dapper;
using LocalRag.Shared;
using Microsoft.Data.SqlClient;
using Microsoft.Extensions.Options;

namespace LocalRag.Data.Sql;

/// <summary>
/// Dapper-backed <see cref="ISqlRepository"/> against SQL Server 2012, using a
/// read-only connection string and parameterized queries only.
/// </summary>
public sealed class SqlServerRepository : ISqlRepository
{
    private readonly SqlRepositoryOptions _options;
    private readonly ISqlConnectionStringProvider _connectionStrings;

    private int CommandTimeoutSeconds => _options.CommandTimeoutSeconds;

    public SqlServerRepository(IOptions<SqlRepositoryOptions> options)
        : this(options, new ConfiguredSqlConnectionStringProvider(options))
    {
    }

    public SqlServerRepository(IOptions<SqlRepositoryOptions> options, ISqlConnectionStringProvider connectionStrings)
    {
        _options = options.Value;
        _connectionStrings = connectionStrings;
        if (_options.CommandTimeoutSeconds <= 0)
        {
            throw new ArgumentOutOfRangeException(
                nameof(options),
                "Sql:CommandTimeoutSeconds must be greater than zero.");
        }
        if (!Enum.IsDefined(_options.OrderLookupSchema))
        {
            throw new ArgumentOutOfRangeException(nameof(options), "Sql:OrderLookupSchema is not supported.");
        }
    }

    // AdventureWorks status codes follow its documentation; AvelynPro codes are not mapped.
    private const string AdventureWorksOrderSelect =
        "SELECT h.SalesOrderID AS OrderId, " +
        "COALESCE(s.Name, p.FirstName + N' ' + p.LastName, N'Unknown customer') AS CustomerName, " +
        "h.OrderDate, " +
        "CASE h.Status WHEN 1 THEN N'In process' WHEN 2 THEN N'Approved' WHEN 3 THEN N'Backordered' " +
        "WHEN 4 THEN N'Rejected' WHEN 5 THEN N'Shipped' WHEN 6 THEN N'Cancelled' ELSE N'Unknown' END AS Status, " +
        "h.TotalDue AS TotalAmount " +
        "FROM Sales.SalesOrderHeader AS h " +
        "JOIN Sales.Customer AS c ON c.CustomerID = h.CustomerID " +
        "LEFT JOIN Sales.Store AS s ON s.BusinessEntityID = c.StoreID " +
        "LEFT JOIN Person.Person AS p ON p.BusinessEntityID = c.PersonID ";

    private const string AvelynProOrderColumns =
        "o.Id AS OrderId, COALESCE(CASE WHEN DATALENGTH(c.CustomerName) > 512 THEN LEFT(c.CustomerName, 253) + N'...' " +
        "ELSE NULLIF(c.CustomerName, N'') END, N'Unknown customer') AS CustomerName, " +
        "o.CreatedDate AS OrderDate, " +
        "N'code ' + CONVERT(nvarchar(12), o.OrderStatus) + N' (meaning not configured)' AS Status, " +
        "o.Gross AS TotalAmount FROM dbo.[Order] AS o LEFT JOIN dbo.Customer AS c ON c.Id = o.CustomerId ";

    public async Task<OrderRecord?> GetOrderByIdAsync(int orderId, CancellationToken cancellationToken = default)
    {
        await using var connection = await CreateConnectionAsync(cancellationToken).ConfigureAwait(false);
        var sql = _options.OrderLookupSchema == SqlOrderLookupSchema.AvelynPro
            ? "SELECT " + AvelynProOrderColumns + "WHERE o.Id = @OrderId"
            : AdventureWorksOrderSelect + "WHERE h.SalesOrderID = @OrderId";
        var command = new CommandDefinition(
            sql,
            new { OrderId = orderId },
            commandTimeout: CommandTimeoutSeconds,
            cancellationToken: cancellationToken);
        var order = await connection.QuerySingleOrDefaultAsync<OrderRecord>(command).ConfigureAwait(false);
        return order is null ? null : LabelOrder(order);
    }

    public async Task<IReadOnlyList<OrderRecord>> SearchOrdersByCustomerAsync(
        string customerName,
        CancellationToken cancellationToken = default)
    {
        if (_options.OrderLookupSchema == SqlOrderLookupSchema.AvelynPro &&
            (string.IsNullOrWhiteSpace(customerName) || customerName.Length > 128))
        {
            throw new ArgumentException("Customer name must contain 1 to 128 characters.", nameof(customerName));
        }

        await using var connection = await CreateConnectionAsync(cancellationToken).ConfigureAwait(false);
        var sql = _options.OrderLookupSchema == SqlOrderLookupSchema.AvelynPro
            ? "SELECT TOP 20 " + AvelynProOrderColumns +
              "WHERE c.CustomerName LIKE @Pattern ESCAPE N'\\' ORDER BY o.CreatedDate DESC, o.Id DESC"
            : "SELECT TOP 20 * FROM (" + AdventureWorksOrderSelect + ") AS o WHERE o.CustomerName LIKE @Pattern ESCAPE N'\\' " +
              "ORDER BY o.OrderDate DESC, o.OrderId DESC";
        var command = new CommandDefinition(
            sql,
            new { Pattern = "%" + EscapeLike(customerName) + "%" },
            commandTimeout: CommandTimeoutSeconds,
            cancellationToken: cancellationToken);
        var rows = await connection.QueryAsync<OrderRecord>(command).ConfigureAwait(false);

        return rows.Select(LabelOrder).ToList();
    }

    private OrderRecord LabelOrder(OrderRecord order) =>
        _options.OrderLookupSchema == SqlOrderLookupSchema.AvelynPro
            ? order with { DateLabel = "created date", TotalLabel = "gross amount" }
            : order;

    // The search text is a literal, not a pattern: wildcard characters from the model are escaped.
    private static string EscapeLike(string value) =>
        value.Replace("\\", "\\\\").Replace("%", "\\%").Replace("_", "\\_").Replace("[", "\\[");

    public async Task<long> GetCurrentChangeVersionAsync(CancellationToken cancellationToken = default)
    {
        await using var connection = await CreateConnectionAsync(cancellationToken).ConfigureAwait(false);
        var command = new CommandDefinition(
            "SELECT CHANGE_TRACKING_CURRENT_VERSION();",
            commandTimeout: CommandTimeoutSeconds,
            cancellationToken: cancellationToken);
        return await connection.ExecuteScalarAsync<long>(command).ConfigureAwait(false);
    }

    public async Task<long?> GetMinimumValidChangeVersionAsync(
        string tableName,
        CancellationToken cancellationToken = default)
    {
        await using var connection = await CreateConnectionAsync(cancellationToken).ConfigureAwait(false);
        var command = new CommandDefinition(
            "SELECT CHANGE_TRACKING_MIN_VALID_VERSION(OBJECT_ID(@TableName));",
            new { TableName = SqlIdentifier.QuoteObject(tableName) },
            commandTimeout: CommandTimeoutSeconds,
            cancellationToken: cancellationToken);
        return await connection.ExecuteScalarAsync<long?>(command).ConfigureAwait(false);
    }

    public async Task<IReadOnlyList<string>> GetSnapshotKeysAsync(
        string tableName,
        string keyColumn,
        int pageSize,
        string? afterKey,
        CancellationToken cancellationToken = default)
    {
        if (pageSize is <= 0 or > SqlRepositoryOptions.MaximumBlobBatchSize)
        {
            throw new ArgumentOutOfRangeException(
                nameof(pageSize),
                $"Page size must be between 1 and {SqlRepositoryOptions.MaximumBlobBatchSize}.");
        }

        await using var connection = await CreateConnectionAsync(cancellationToken).ConfigureAwait(false);
        var quotedKey = SqlIdentifier.Quote(keyColumn);
        var sql =
            $"SELECT TOP (@PageSize) CAST({quotedKey} AS nvarchar(1024)) FROM {SqlIdentifier.QuoteObject(tableName)} " +
            $"WHERE (@AfterKey IS NULL OR {quotedKey} > @AfterKey) ORDER BY {quotedKey}";
        var command = new CommandDefinition(
            sql,
            new { PageSize = pageSize, AfterKey = afterKey },
            commandTimeout: CommandTimeoutSeconds,
            cancellationToken: cancellationToken);
        var rows = await connection.QueryAsync<string>(command).ConfigureAwait(false);
        return rows.ToList();
    }

    public async Task<IReadOnlyList<ChangedRow>> GetChangedRowsAsync(
        string tableName,
        string keyColumn,
        long lastVersion,
        long currentVersion,
        int pageSize,
        ChangedRow? after,
        CancellationToken cancellationToken = default)
    {
        if (pageSize is <= 0 or > SqlRepositoryOptions.MaximumBlobBatchSize)
        {
            throw new ArgumentOutOfRangeException(
                nameof(pageSize),
                $"Page size must be between 1 and {SqlRepositoryOptions.MaximumBlobBatchSize}.");
        }

        await using var connection = await CreateConnectionAsync(cancellationToken).ConfigureAwait(false);
        var quotedKey = SqlIdentifier.Quote(keyColumn);
        // Columns follow ChangedRow's constructor order: Dapper binds positional records by position.
        var sql =
            $"SELECT TOP (@PageSize) CAST(CT.{quotedKey} AS nvarchar(1024)) AS [Key], " +
            $"CT.SYS_CHANGE_VERSION AS Version, CT.SYS_CHANGE_OPERATION AS Operation " +
            $"FROM CHANGETABLE(CHANGES {SqlIdentifier.QuoteObject(tableName)}, @Version) AS CT " +
            $"WHERE CT.SYS_CHANGE_VERSION <= @CurrentVersion " +
            $"AND (@AfterVersion IS NULL OR CT.SYS_CHANGE_VERSION > @AfterVersion " +
            $"OR (CT.SYS_CHANGE_VERSION = @AfterVersion AND CT.{quotedKey} > @AfterKey)) " +
            $"ORDER BY CT.SYS_CHANGE_VERSION, CT.{quotedKey}";

        var command = new CommandDefinition(
            sql,
            new
            {
                Version = lastVersion,
                CurrentVersion = currentVersion,
                PageSize = pageSize,
                AfterVersion = after?.Version,
                AfterKey = after?.Key,
            },
            commandTimeout: CommandTimeoutSeconds,
            cancellationToken: cancellationToken);
        var rows = await connection.QueryAsync<ChangedRow>(command).ConfigureAwait(false);

        return rows.ToList();
    }

    public async Task<IReadOnlyList<BlobRow>> GetBlobRowsAsync(
        string tableName,
        string keyColumn,
        string sourceColumn,
        IReadOnlyList<string> keys,
        CancellationToken cancellationToken = default)
    {
        if (keys.Count == 0)
        {
            return Array.Empty<BlobRow>();
        }

        if (keys.Count > SqlRepositoryOptions.MaximumBlobBatchSize)
        {
            throw new ArgumentOutOfRangeException(
                nameof(keys),
                $"A BLOB query cannot contain more than {SqlRepositoryOptions.MaximumBlobBatchSize} keys.");
        }

        await using var connection = await CreateConnectionAsync(cancellationToken).ConfigureAwait(false);
        var sql =
            $"SELECT CAST({SqlIdentifier.Quote(keyColumn)} AS nvarchar(1024)) AS [Key], {SqlIdentifier.Quote(sourceColumn)} AS Content " +
            $"FROM {SqlIdentifier.QuoteObject(tableName)} WHERE {SqlIdentifier.Quote(keyColumn)} IN @Keys";

        var command = new CommandDefinition(
            sql,
            new { Keys = keys },
            commandTimeout: CommandTimeoutSeconds,
            cancellationToken: cancellationToken);
        var rows = await connection.QueryAsync<BlobRow>(command).ConfigureAwait(false);

        return rows.ToList();
    }

    public async Task<IReadOnlyList<TextRow>> GetTextRowsAsync(
        string tableName,
        string keyColumn,
        string sourceColumn,
        IReadOnlyList<string> keys,
        CancellationToken cancellationToken = default)
    {
        if (keys.Count == 0)
        {
            return Array.Empty<TextRow>();
        }

        if (keys.Count > SqlRepositoryOptions.MaximumBlobBatchSize)
        {
            throw new ArgumentOutOfRangeException(
                nameof(keys),
                $"A text query cannot contain more than {SqlRepositoryOptions.MaximumBlobBatchSize} keys.");
        }

        await using var connection = await CreateConnectionAsync(cancellationToken).ConfigureAwait(false);
        // nvarchar(max) reads char, nchar, varchar, nvarchar, text, ntext and xml alike; SqlClient
        // decodes non-Unicode columns with the column collation's code page.
        var sql =
            $"SELECT CAST({SqlIdentifier.Quote(keyColumn)} AS nvarchar(1024)) AS [Key], " +
            $"CAST({SqlIdentifier.Quote(sourceColumn)} AS nvarchar(max)) AS [Text] " +
            $"FROM {SqlIdentifier.QuoteObject(tableName)} WHERE {SqlIdentifier.Quote(keyColumn)} IN @Keys";

        var command = new CommandDefinition(
            sql,
            new { Keys = keys },
            commandTimeout: CommandTimeoutSeconds,
            cancellationToken: cancellationToken);
        var rows = await connection.QueryAsync<TextRow>(command).ConfigureAwait(false);

        return rows.ToList();
    }

    public async Task<IReadOnlyList<UrlRow>> GetUrlRowsAsync(
        string tableName,
        string keyColumn,
        string sourceColumn,
        CancellationToken cancellationToken = default)
    {
        await using var connection = await CreateConnectionAsync(cancellationToken).ConfigureAwait(false);
        var sql =
            $"SELECT CAST({SqlIdentifier.Quote(keyColumn)} AS nvarchar(1024)) AS [Key], {SqlIdentifier.Quote(sourceColumn)} AS Url " +
            $"FROM {SqlIdentifier.QuoteObject(tableName)}";

        var command = new CommandDefinition(
            sql,
            commandTimeout: CommandTimeoutSeconds,
            cancellationToken: cancellationToken);
        var rows = await connection.QueryAsync<UrlRow>(command).ConfigureAwait(false);

        return rows.ToList();
    }

    public async Task<IReadOnlyList<UrlRow>> GetUrlRowsPageAsync(
        string tableName,
        string keyColumn,
        string sourceColumn,
        int pageSize,
        string? afterKey,
        CancellationToken cancellationToken = default)
    {
        if (pageSize is <= 0 or > SqlRepositoryOptions.MaximumBlobBatchSize)
        {
            throw new ArgumentOutOfRangeException(
                nameof(pageSize),
                $"Page size must be between 1 and {SqlRepositoryOptions.MaximumBlobBatchSize}.");
        }

        await using var connection = await CreateConnectionAsync(cancellationToken).ConfigureAwait(false);
        var quotedKey = SqlIdentifier.Quote(keyColumn);
        var sql =
            $"SELECT TOP (@PageSize) CAST({quotedKey} AS nvarchar(1024)) AS [Key], {SqlIdentifier.Quote(sourceColumn)} AS Url " +
            $"FROM {SqlIdentifier.QuoteObject(tableName)} WHERE (@AfterKey IS NULL OR {quotedKey} > @AfterKey) " +
            $"ORDER BY {quotedKey}";
        var command = new CommandDefinition(
            sql,
            new { PageSize = pageSize, AfterKey = afterKey },
            commandTimeout: CommandTimeoutSeconds,
            cancellationToken: cancellationToken);
        var rows = await connection.QueryAsync<UrlRow>(command).ConfigureAwait(false);
        return rows.ToList();
    }

    public async Task<UrlRow?> GetUrlRowAsync(
        string tableName,
        string keyColumn,
        string sourceColumn,
        string key,
        CancellationToken cancellationToken = default)
    {
        await using var connection = await CreateConnectionAsync(cancellationToken).ConfigureAwait(false);
        var sql =
            $"SELECT CAST({SqlIdentifier.Quote(keyColumn)} AS nvarchar(1024)) AS [Key], {SqlIdentifier.Quote(sourceColumn)} AS Url " +
            $"FROM {SqlIdentifier.QuoteObject(tableName)} WHERE {SqlIdentifier.Quote(keyColumn)} = @Key";

        var command = new CommandDefinition(
            sql,
            new { Key = key },
            commandTimeout: CommandTimeoutSeconds,
            cancellationToken: cancellationToken);
        return await connection.QuerySingleOrDefaultAsync<UrlRow>(command).ConfigureAwait(false);
    }

    public async Task<bool> TableExistsAsync(string tableName, CancellationToken cancellationToken = default)
    {
        var (schema, name) = SqlIdentifier.SplitObjectName(tableName);
        await using var connection = await CreateConnectionAsync(cancellationToken).ConfigureAwait(false);
        var command = new CommandDefinition(
            "SELECT COUNT(1) FROM INFORMATION_SCHEMA.TABLES WHERE TABLE_NAME = @Name AND (@Schema IS NULL OR TABLE_SCHEMA = @Schema)",
            new { Name = name, Schema = schema },
            commandTimeout: CommandTimeoutSeconds,
            cancellationToken: cancellationToken);
        var count = await connection.ExecuteScalarAsync<int>(command).ConfigureAwait(false);

        return count > 0;
    }

    public async Task<bool> ColumnExistsAsync(string tableName, string columnName, CancellationToken cancellationToken = default)
    {
        var (schema, name) = SqlIdentifier.SplitObjectName(tableName);
        await using var connection = await CreateConnectionAsync(cancellationToken).ConfigureAwait(false);
        var command = new CommandDefinition(
            "SELECT COUNT(1) FROM INFORMATION_SCHEMA.COLUMNS WHERE TABLE_NAME = @Table AND COLUMN_NAME = @Column " +
            "AND (@Schema IS NULL OR TABLE_SCHEMA = @Schema)",
            new { Table = name, Column = columnName, Schema = schema },
            commandTimeout: CommandTimeoutSeconds,
            cancellationToken: cancellationToken);
        var count = await connection.ExecuteScalarAsync<int>(command).ConfigureAwait(false);

        return count > 0;
    }

    private async Task<SqlConnection> CreateConnectionAsync(CancellationToken cancellationToken)
    {
        var connectionString = await _connectionStrings
            .GetConnectionStringAsync(cancellationToken)
            .ConfigureAwait(false);
        if (string.IsNullOrWhiteSpace(connectionString))
        {
            throw new InvalidOperationException(
                "No SQL Server connection string is configured. Save a read-only connection string on the " +
                $"Admin page or set '{SqlRepositoryOptions.SectionName}:ConnectionString'.");
        }

        var connection = new SqlConnection(connectionString);
        if (_options.EnableTransientRetries)
        {
            connection.RetryLogicProvider = SqlConfigurableRetryFactory.CreateExponentialRetryProvider(
                new SqlRetryLogicOption
                {
                    NumberOfTries = 3,
                    DeltaTime = TimeSpan.FromMilliseconds(500),
                    MinTimeInterval = TimeSpan.FromMilliseconds(500),
                    MaxTimeInterval = TimeSpan.FromSeconds(5),
                });
        }

        return connection;
    }
}
