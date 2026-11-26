using LocalRag.Data.Sql;
using Microsoft.Data.SqlClient;
using Microsoft.Extensions.Options;
using Xunit;

namespace LocalRag.Ingestion.Worker.Tests;

public sealed class AvelynProOrderLookupTests
{
    [SkippableFact]
    [Trait("Category", IntegrationGuard.Category)]
    public async Task ConfiguredDatabase_ReadsAnOrderWithoutChangingIt()
    {
        var connectionString = Environment.GetEnvironmentVariable("LOCALRAG_AVELYNPRO_TEST_CONNECTION");
        IntegrationGuard.Require(!string.IsNullOrWhiteSpace(connectionString), "Set LOCALRAG_AVELYNPRO_TEST_CONNECTION.");
        Assert.NotNull(connectionString);
        var options = Options.Create(new SqlRepositoryOptions
        {
            ConnectionString = connectionString,
            OrderLookupSchema = SqlOrderLookupSchema.AvelynPro,
        });
        var repository = new SqlServerRepository(options);
        await using var connection = new SqlConnection(connectionString);
        await connection.OpenAsync();
        await using var command = new SqlCommand(
            "SELECT TOP (1) Id, CreatedDate, Gross, OrderStatus FROM dbo.[Order] ORDER BY Id", connection);
        await using var reader = await command.ExecuteReaderAsync();
        IntegrationGuard.Require(await reader.ReadAsync(), "The AvelynPro test database has no orders.");
        var id = reader.GetInt32(0);
        var date = reader.IsDBNull(1) ? (DateTime?)null : reader.GetDateTime(1);
        var gross = reader.GetDecimal(2);
        var statusCode = reader.GetInt32(3);

        var order = await repository.GetOrderByIdAsync(id);
        Assert.NotNull(order);
        Assert.Equal(id, order.OrderId);
        Assert.Equal(date, order.OrderDate);
        Assert.Equal(gross, order.TotalAmount);
        Assert.Equal($"code {statusCode} (meaning not configured)", order.Status);
        Assert.Equal("created date", order.DateLabel);
        Assert.Equal("gross amount", order.TotalLabel);
        Assert.Empty(await repository.SearchOrdersByCustomerAsync($"no-such-{Guid.NewGuid():N}"));
    }

    [SkippableFact]
    [Trait("Category", IntegrationGuard.Category)]
    public async Task SyntheticDatabase_HandlesNullsLiteralSearchAndResultLimit()
    {
        var connectionString = Environment.GetEnvironmentVariable("LOCALRAG_SYNTHETIC_SQL_CONNECTION");
        IntegrationGuard.Require(!string.IsNullOrWhiteSpace(connectionString), "Set LOCALRAG_SYNTHETIC_SQL_CONNECTION.");
        Assert.NotNull(connectionString);
        var database = $"localrag_order_test_{Guid.NewGuid():N}";
        var master = new SqlConnectionStringBuilder(connectionString) { InitialCatalog = "master", Pooling = false };
        var source = new SqlConnectionStringBuilder(master.ConnectionString) { InitialCatalog = database };
        var created = false;
        try
        {
            await ExecuteAsync(master.ConnectionString, $"CREATE DATABASE [{database}]");
            created = true;
            await ExecuteAsync(source.ConnectionString,
                "CREATE TABLE dbo.Customer (Id int NOT NULL PRIMARY KEY, CustomerName nvarchar(max) NULL); " +
                "CREATE TABLE dbo.[Order] (Id int NOT NULL PRIMARY KEY, CustomerId int NULL, " +
                "CreatedDate datetime NULL, Gross decimal(18,2) NOT NULL, OrderStatus int NOT NULL); " +
                "INSERT dbo.Customer VALUES (1, N'Acme%_[ test'), (2, N'AcmeZZ test'), " +
                "(3, N'Long name ' + REPLICATE(N' ', 300)); " +
                "INSERT dbo.[Order] VALUES (1, NULL, NULL, 12.34, 7), (2, 1, '20240101', 99.50, 3), " +
                "(28, 3, '20240101', 1.00, 0); " +
                "DECLARE @i int = 3; WHILE @i <= 27 BEGIN " +
                "INSERT dbo.[Order] VALUES (@i, 2, '20240201', 1.00, 0); SET @i = @i + 1; END");
            var repository = new SqlServerRepository(Options.Create(new SqlRepositoryOptions
            {
                ConnectionString = source.ConnectionString,
                OrderLookupSchema = SqlOrderLookupSchema.AvelynPro,
            }));

            var anonymous = await repository.GetOrderByIdAsync(1);
            Assert.NotNull(anonymous);
            Assert.Equal("Unknown customer", anonymous.CustomerName);
            Assert.Null(anonymous.OrderDate);
            Assert.Equal("code 7 (meaning not configured)", anonymous.Status);
            Assert.Equal(12.34m, anonymous.TotalAmount);
            Assert.Null(await repository.GetOrderByIdAsync(1000));
            Assert.Empty(await repository.SearchOrdersByCustomerAsync("Unknown customer"));
            var literal = Assert.Single(await repository.SearchOrdersByCustomerAsync("Acme%_["));
            Assert.Equal(2, literal.OrderId);
            Assert.Equal("Acme%_[ test", literal.CustomerName);
            Assert.Equal(99.50m, literal.TotalAmount);
            Assert.Empty(await repository.SearchOrdersByCustomerAsync("Acme' OR 1=1--"));
            var longName = Assert.Single(await repository.SearchOrdersByCustomerAsync("Long name"));
            Assert.Equal(256, longName.CustomerName.Length);
            Assert.EndsWith("...", longName.CustomerName);
            var limited = await repository.SearchOrdersByCustomerAsync("AcmeZZ");
            Assert.Equal(20, limited.Count);
            Assert.Equal(Enumerable.Range(8, 20).Reverse(), limited.Select(order => order.OrderId));
        }
        finally
        {
            if (created)
            {
                await ExecuteAsync(master.ConnectionString, $"DROP DATABASE [{database}]");
            }
        }
    }

    [Theory]
    [InlineData("")]
    [InlineData("  ")]
    public async Task Search_RejectsEmptyCustomerName(string customerName)
    {
        var repository = new SqlServerRepository(Options.Create(new SqlRepositoryOptions
        {
            OrderLookupSchema = SqlOrderLookupSchema.AvelynPro,
        }));
        await Assert.ThrowsAsync<ArgumentException>(() => repository.SearchOrdersByCustomerAsync(customerName));
        await Assert.ThrowsAsync<ArgumentException>(() => repository.SearchOrdersByCustomerAsync(new string('x', 129)));
    }

    private static async Task ExecuteAsync(string connectionString, string sql)
    {
        await using var connection = new SqlConnection(connectionString);
        await connection.OpenAsync();
        await using var command = new SqlCommand(sql, connection);
        await command.ExecuteNonQueryAsync();
    }
}
