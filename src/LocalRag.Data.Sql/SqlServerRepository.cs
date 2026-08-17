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

    public SqlServerRepository(IOptions<SqlRepositoryOptions> options) => _options = options.Value;

    public async Task<OrderRecord?> GetOrderByIdAsync(int orderId, CancellationToken cancellationToken = default)
    {
        await using var connection = CreateConnection();
        return await connection
            .QuerySingleOrDefaultAsync<OrderRecord>(
                "SELECT OrderId, CustomerName, OrderDate, Status, TotalAmount FROM Orders WHERE OrderId = @OrderId",
                new { OrderId = orderId })
            .ConfigureAwait(false);
    }

    public async Task<IReadOnlyList<OrderRecord>> SearchOrdersByCustomerAsync(
        string customerName,
        CancellationToken cancellationToken = default)
    {
        await using var connection = CreateConnection();
        var rows = await connection
            .QueryAsync<OrderRecord>(
                "SELECT OrderId, CustomerName, OrderDate, Status, TotalAmount FROM Orders WHERE CustomerName LIKE @Pattern",
                new { Pattern = "%" + customerName + "%" })
            .ConfigureAwait(false);

        return rows.ToList();
    }

    public async Task<long> GetCurrentChangeVersionAsync(CancellationToken cancellationToken = default)
    {
        await using var connection = CreateConnection();
        return await connection
            .ExecuteScalarAsync<long>("SELECT CHANGE_TRACKING_CURRENT_VERSION();")
            .ConfigureAwait(false);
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

        var rows = await connection
            .QueryAsync<ChangedRow>(sql, new { Version = lastVersion })
            .ConfigureAwait(false);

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

        var rows = await connection
            .QueryAsync<BlobRow>(sql, new { Keys = keys })
            .ConfigureAwait(false);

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

        var rows = await connection
            .QueryAsync<UrlRow>(sql)
            .ConfigureAwait(false);

        return rows.ToList();
    }

    public async Task<bool> TableExistsAsync(string tableName, CancellationToken cancellationToken = default)
    {
        await using var connection = CreateConnection();
        var count = await connection
            .ExecuteScalarAsync<int>(
                "SELECT COUNT(1) FROM INFORMATION_SCHEMA.TABLES WHERE TABLE_NAME = @Name",
                new { Name = tableName })
            .ConfigureAwait(false);

        return count > 0;
    }

    public async Task<bool> ColumnExistsAsync(string tableName, string columnName, CancellationToken cancellationToken = default)
    {
        await using var connection = CreateConnection();
        var count = await connection
            .ExecuteScalarAsync<int>(
                "SELECT COUNT(1) FROM INFORMATION_SCHEMA.COLUMNS WHERE TABLE_NAME = @Table AND COLUMN_NAME = @Column",
                new { Table = tableName, Column = columnName })
            .ConfigureAwait(false);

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
