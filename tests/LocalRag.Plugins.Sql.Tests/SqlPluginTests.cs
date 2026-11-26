using System.Globalization;
using LocalRag.Data.Sql;
using LocalRag.Shared;
using Xunit;

namespace LocalRag.Plugins.Sql.Tests;

/// <summary>
/// Unit tests for <see cref="SqlPlugin"/> using a fake <see cref="ISqlRepository"/>
/// — no database access required.
/// </summary>
public class SqlPluginTests
{
    [Fact]
    public async Task GetOrderByIdAsync_ReturnsFormattedOrder_AndAddsSqlRowCitation()
    {
        var repo = new FakeRepository(new OrderRecord(123, "Acme Corp", new DateTime(2024, 1, 15), "Shipped", 1234.56m));
        var collector = new SqlCitationCollector();
        var plugin = new SqlPlugin(repo, collector);

        var citations = collector.Begin();
        try
        {
            var result = await plugin.GetOrderByIdAsync("123");

            Assert.Contains("Order #123", result);
            Assert.Contains("Shipped", result);

            var citation = Assert.Single(citations);
            Assert.Equal(CitationSourceType.SqlRow, citation.SourceType);
            Assert.Equal("123", citation.Reference);
            Assert.Equal("Order #123", citation.Label);
        }
        finally
        {
            collector.End();
        }
    }

    [Theory]
    [InlineData("١٢٣")]
    [InlineData("۱۲۳")]
    public async Task GetOrderByIdAsync_ParsesArabicIndicDigits(string orderId)
    {
        var repo = new FakeRepository(new OrderRecord(123, "Acme Corp", new DateTime(2024, 1, 15), "Shipped", 1234.56m));
        var collector = new SqlCitationCollector();
        var plugin = new SqlPlugin(repo, collector);
        var citations = collector.Begin();

        try
        {
            var result = await plugin.GetOrderByIdAsync(orderId);

            Assert.Contains("Order #123", result);
            Assert.Equal("123", Assert.Single(citations).Reference);
        }
        finally
        {
            collector.End();
        }
    }

    [Fact]
    public async Task GetOrderByIdAsync_RejectsMalformedIdentifier()
    {
        var plugin = new SqlPlugin(new FakeRepository(), new SqlCitationCollector());

        await Assert.ThrowsAsync<ArgumentException>(() => plugin.GetOrderByIdAsync("order 123"));
    }

    [Theory]
    [InlineData("en-GB")]
    [InlineData("fr-FR")]
    [InlineData("ar-SA")]
    public async Task ToolResults_DoNotDependOnTheServerCulture(string culture)
    {
        var order = new OrderRecord(123, "Acme Corp", new DateTime(2024, 1, 15), "Shipped", 1234.56m);
        var collector = new SqlCitationCollector();
        var plugin = new SqlPlugin(new FakeRepository(order), collector);
        var previous = CultureInfo.CurrentCulture;
        collector.Begin();
        try
        {
            CultureInfo.CurrentCulture = CultureInfo.GetCultureInfo(culture);

            var byId = await plugin.GetOrderByIdAsync("123");
            var byCustomer = await plugin.SearchOrdersByCustomerAsync("Acme");

            Assert.Equal("Order #123: customer 'Acme Corp', date 2024-01-15, status 'Shipped', total 1,234.56.", byId);
            Assert.Equal("Order #123: status 'Shipped', date 2024-01-15, total 1,234.56.", byCustomer);
        }
        finally
        {
            CultureInfo.CurrentCulture = previous;
            collector.End();
        }
    }

    [Fact]
    public async Task GetOrderByIdAsync_ReturnsNotFound_AndAddsNoCitation()
    {
        var repo = new FakeRepository();
        var collector = new SqlCitationCollector();
        var plugin = new SqlPlugin(repo, collector);

        var citations = collector.Begin();
        try
        {
            var result = await plugin.GetOrderByIdAsync("999");

            Assert.Contains("No order found", result);
            Assert.Empty(citations);
        }
        finally
        {
            collector.End();
        }
    }

    [Fact]
    public async Task GetOrderByIdAsync_ReportsUnknownDateAndSchemaSpecificLabels()
    {
        var order = new OrderRecord(123, "Unknown customer", null, "code 7 (meaning not configured)", 12.34m)
        {
            DateLabel = "created date",
            TotalLabel = "gross amount",
        };
        var collector = new SqlCitationCollector();
        var plugin = new SqlPlugin(new FakeRepository(order), collector);
        collector.Begin();
        try
        {
            var result = await plugin.GetOrderByIdAsync("123");
            Assert.Equal("Order #123: customer 'Unknown customer', created date not recorded, status 'code 7 (meaning not configured)', gross amount 12.34.", result);
        }
        finally
        {
            collector.End();
        }
    }

    [Fact]
    public async Task SearchOrdersByCustomerAsync_ReturnsAllMatches_WithOneCitationEach()
    {
        var repo = new FakeRepository(
            new OrderRecord(1, "Acme Corp", new DateTime(2024, 1, 1), "Shipped", 100m),
            new OrderRecord(2, "Acme Corp", new DateTime(2024, 2, 1), "Pending", 200m));
        var collector = new SqlCitationCollector();
        var plugin = new SqlPlugin(repo, collector);

        var citations = collector.Begin();
        try
        {
            var result = await plugin.SearchOrdersByCustomerAsync("Acme");

            Assert.Contains("Order #1", result);
            Assert.Contains("Order #2", result);
            Assert.Equal(2, citations.Count);
            Assert.All(citations, c => Assert.Equal(CitationSourceType.SqlRow, c.SourceType));
        }
        finally
        {
            collector.End();
        }
    }

    private sealed class FakeRepository : ISqlRepository
    {
        private readonly List<OrderRecord> _orders;

        public FakeRepository(params OrderRecord[] orders) => _orders = orders.ToList();

        public Task<OrderRecord?> GetOrderByIdAsync(int orderId, CancellationToken cancellationToken = default) =>
            Task.FromResult(_orders.FirstOrDefault(o => o.OrderId == orderId));

        public Task<IReadOnlyList<OrderRecord>> SearchOrdersByCustomerAsync(
            string customerName,
            CancellationToken cancellationToken = default) =>
            Task.FromResult<IReadOnlyList<OrderRecord>>(
                _orders.Where(o => o.CustomerName.Contains(customerName, StringComparison.OrdinalIgnoreCase)).ToList());

        public Task<long> GetCurrentChangeVersionAsync(CancellationToken cancellationToken = default) =>
            Task.FromResult(0L);

        public Task<long?> GetMinimumValidChangeVersionAsync(string tableName, CancellationToken cancellationToken = default) =>
            Task.FromResult<long?>(0L);

        public Task<IReadOnlyList<string>> GetSnapshotKeysAsync(
            string tableName,
            string keyColumn,
            int pageSize,
            string? afterKey,
            CancellationToken cancellationToken = default) =>
            Task.FromResult<IReadOnlyList<string>>(Array.Empty<string>());

        public Task<IReadOnlyList<ChangedRow>> GetChangedRowsAsync(
            string tableName,
            string keyColumn,
            long lastVersion,
            long currentVersion,
            int pageSize,
            ChangedRow? after,
            CancellationToken cancellationToken = default) =>
            Task.FromResult<IReadOnlyList<ChangedRow>>(Array.Empty<ChangedRow>());

        public Task<IReadOnlyList<BlobRow>> GetBlobRowsAsync(
            string tableName, string keyColumn, string sourceColumn, IReadOnlyList<string> keys, CancellationToken cancellationToken = default) =>
            Task.FromResult<IReadOnlyList<BlobRow>>(Array.Empty<BlobRow>());

        public Task<IReadOnlyList<TextRow>> GetTextRowsAsync(
            string tableName, string keyColumn, string sourceColumn, IReadOnlyList<string> keys, CancellationToken cancellationToken = default) =>
            Task.FromResult<IReadOnlyList<TextRow>>(Array.Empty<TextRow>());

        public Task<IReadOnlyList<UrlRow>> GetUrlRowsAsync(
            string tableName, string keyColumn, string sourceColumn, CancellationToken cancellationToken = default) =>
            Task.FromResult<IReadOnlyList<UrlRow>>(Array.Empty<UrlRow>());

        public Task<IReadOnlyList<UrlRow>> GetUrlRowsPageAsync(
            string tableName, string keyColumn, string sourceColumn, int pageSize, string? afterKey, CancellationToken cancellationToken = default) =>
            Task.FromResult<IReadOnlyList<UrlRow>>(Array.Empty<UrlRow>());

        public Task<UrlRow?> GetUrlRowAsync(
            string tableName, string keyColumn, string sourceColumn, string key, CancellationToken cancellationToken = default) =>
            Task.FromResult<UrlRow?>(null);

        public Task<bool> TableExistsAsync(string tableName, CancellationToken cancellationToken = default) =>
            Task.FromResult(true);

        public Task<bool> ColumnExistsAsync(string tableName, string columnName, CancellationToken cancellationToken = default) =>
            Task.FromResult(true);
    }
}
