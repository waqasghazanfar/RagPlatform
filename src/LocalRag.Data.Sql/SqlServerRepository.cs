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
