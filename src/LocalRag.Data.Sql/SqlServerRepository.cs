using Dapper;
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

    private int CommandTimeoutSeconds => _options.CommandTimeoutSeconds;

    public SqlServerRepository(IOptions<SqlRepositoryOptions> options)
    {
        _options = options.Value;
        if (_options.CommandTimeoutSeconds <= 0)
        {
            throw new ArgumentOutOfRangeException(
                nameof(options),
                "Sql:CommandTimeoutSeconds must be greater than zero.");
        }
    }

    public async Task<OrderRecord?> GetOrderByIdAsync(int orderId, CancellationToken cancellationToken = default)
    {
        await using var connection = CreateConnection();
        var command = new CommandDefinition(
            "SELECT OrderId, CustomerName, OrderDate, Status, TotalAmount FROM Orders WHERE OrderId = @OrderId",
            new { OrderId = orderId },
            commandTimeout: CommandTimeoutSeconds,
            cancellationToken: cancellationToken);
        return await connection.QuerySingleOrDefaultAsync<OrderRecord>(command).ConfigureAwait(false);
    }

    public async Task<IReadOnlyList<OrderRecord>> SearchOrdersByCustomerAsync(
        string customerName,
        CancellationToken cancellationToken = default)
    {
        await using var connection = CreateConnection();
        var command = new CommandDefinition(
            "SELECT TOP 20 OrderId, CustomerName, OrderDate, Status, TotalAmount FROM Orders WHERE CustomerName LIKE @Pattern",
            new { Pattern = "%" + customerName + "%" },
            commandTimeout: CommandTimeoutSeconds,
            cancellationToken: cancellationToken);
        var rows = await connection.QueryAsync<OrderRecord>(command).ConfigureAwait(false);

        return rows.ToList();
    }

    public async Task<long> GetCurrentChangeVersionAsync(CancellationToken cancellationToken = default)
    {
        await using var connection = CreateConnection();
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
        await using var connection = CreateConnection();
        var command = new CommandDefinition(
            "SELECT CHANGE_TRACKING_MIN_VALID_VERSION(OBJECT_ID(@TableName));",
            new { TableName = tableName },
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

        await using var connection = CreateConnection();
        var quotedKey = SqlIdentifier.Quote(keyColumn);
        var sql =
            $"SELECT TOP (@PageSize) {quotedKey} FROM {SqlIdentifier.Quote(tableName)} " +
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

        await using var connection = CreateConnection();
        var quotedKey = SqlIdentifier.Quote(keyColumn);
        var sql =
            $"SELECT TOP (@PageSize) CT.SYS_CHANGE_VERSION AS Version, " +
            $"CT.SYS_CHANGE_OPERATION AS Operation, CT.{quotedKey} AS [Key] " +
            $"FROM CHANGETABLE(CHANGES {SqlIdentifier.Quote(tableName)}, @Version) AS CT " +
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

        await using var connection = CreateConnection();
        var sql =
            $"SELECT {SqlIdentifier.Quote(keyColumn)} AS [Key], {SqlIdentifier.Quote(sourceColumn)} AS Content " +
            $"FROM {SqlIdentifier.Quote(tableName)} WHERE {SqlIdentifier.Quote(keyColumn)} IN @Keys";

        var command = new CommandDefinition(
            sql,
            new { Keys = keys },
            commandTimeout: CommandTimeoutSeconds,
            cancellationToken: cancellationToken);
        var rows = await connection.QueryAsync<BlobRow>(command).ConfigureAwait(false);

        return rows.ToList();
    }

    public async Task<IReadOnlyList<UrlRow>> GetUrlRowsAsync(
        string tableName,
        string keyColumn,
        string sourceColumn,
        CancellationToken cancellationToken = default)
    {
        await using var connection = CreateConnection();
        var sql =
            $"SELECT {SqlIdentifier.Quote(keyColumn)} AS [Key], {SqlIdentifier.Quote(sourceColumn)} AS Url " +
            $"FROM {SqlIdentifier.Quote(tableName)}";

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

        await using var connection = CreateConnection();
        var quotedKey = SqlIdentifier.Quote(keyColumn);
        var sql =
            $"SELECT TOP (@PageSize) {quotedKey} AS [Key], {SqlIdentifier.Quote(sourceColumn)} AS Url " +
            $"FROM {SqlIdentifier.Quote(tableName)} WHERE (@AfterKey IS NULL OR {quotedKey} > @AfterKey) " +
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
        await using var connection = CreateConnection();
        var sql =
            $"SELECT {SqlIdentifier.Quote(keyColumn)} AS [Key], {SqlIdentifier.Quote(sourceColumn)} AS Url " +
            $"FROM {SqlIdentifier.Quote(tableName)} WHERE {SqlIdentifier.Quote(keyColumn)} = @Key";

        var command = new CommandDefinition(
            sql,
            new { Key = key },
            commandTimeout: CommandTimeoutSeconds,
            cancellationToken: cancellationToken);
        return await connection.QuerySingleOrDefaultAsync<UrlRow>(command).ConfigureAwait(false);
    }

    public async Task<bool> TableExistsAsync(string tableName, CancellationToken cancellationToken = default)
    {
        await using var connection = CreateConnection();
        var command = new CommandDefinition(
            "SELECT COUNT(1) FROM INFORMATION_SCHEMA.TABLES WHERE TABLE_NAME = @Name",
            new { Name = tableName },
            commandTimeout: CommandTimeoutSeconds,
            cancellationToken: cancellationToken);
        var count = await connection.ExecuteScalarAsync<int>(command).ConfigureAwait(false);

        return count > 0;
    }

    public async Task<bool> ColumnExistsAsync(string tableName, string columnName, CancellationToken cancellationToken = default)
    {
        await using var connection = CreateConnection();
        var command = new CommandDefinition(
            "SELECT COUNT(1) FROM INFORMATION_SCHEMA.COLUMNS WHERE TABLE_NAME = @Table AND COLUMN_NAME = @Column",
            new { Table = tableName, Column = columnName },
            commandTimeout: CommandTimeoutSeconds,
            cancellationToken: cancellationToken);
        var count = await connection.ExecuteScalarAsync<int>(command).ConfigureAwait(false);

        return count > 0;
    }

    private SqlConnection CreateConnection()
    {
        if (string.IsNullOrWhiteSpace(_options.ConnectionString))
        {
            throw new InvalidOperationException(
                $"'{SqlRepositoryOptions.SectionName}:ConnectionString' is not configured. " +
                "Provide a read-only SQL Server connection string.");
        }

        var connection = new SqlConnection(_options.ConnectionString);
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
