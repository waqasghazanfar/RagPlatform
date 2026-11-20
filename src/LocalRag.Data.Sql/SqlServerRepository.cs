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
    private const int CommandTimeoutSeconds = 15;
    private readonly SqlRepositoryOptions _options;

    public SqlServerRepository(IOptions<SqlRepositoryOptions> options) => _options = options.Value;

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

    public async Task<IReadOnlyList<ChangedRow>> GetChangedRowsAsync(
        string tableName,
        string keyColumn,
        long lastVersion,
        CancellationToken cancellationToken = default)
    {
        await using var connection = CreateConnection();
        var sql =
            $"SELECT CT.SYS_CHANGE_VERSION AS Version, CT.{SqlIdentifier.Quote(keyColumn)} AS [Key] " +
            $"FROM CHANGETABLE(CHANGES {SqlIdentifier.Quote(tableName)}, @Version) AS CT";

        var command = new CommandDefinition(
            sql,
            new { Version = lastVersion },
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

        return new SqlConnection(_options.ConnectionString);
    }
}
