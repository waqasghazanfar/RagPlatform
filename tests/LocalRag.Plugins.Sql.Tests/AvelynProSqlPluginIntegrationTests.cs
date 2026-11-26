using System.Globalization;
using LocalRag.Data.Sql;
using LocalRag.Shared;
using Microsoft.Data.SqlClient;
using Microsoft.Extensions.Options;
using Xunit;

namespace LocalRag.Plugins.Sql.Tests;

public sealed class AvelynProSqlPluginIntegrationTests
{
    [AvelynProFact]
    [Trait("Category", "Integration")]
    public async Task OrderLookup_ReturnsSourceFieldsAndCitation()
    {
        var connectionString = Environment.GetEnvironmentVariable("LOCALRAG_AVELYNPRO_TEST_CONNECTION");
        Assert.False(string.IsNullOrWhiteSpace(connectionString), "Set LOCALRAG_AVELYNPRO_TEST_CONNECTION.");
        await using var connection = new SqlConnection(connectionString);
        await connection.OpenAsync();
        await using var command = new SqlCommand("SELECT TOP (1) Id FROM dbo.[Order] ORDER BY Id", connection);
        var id = Assert.IsType<int>(await command.ExecuteScalarAsync());
        var repository = new SqlServerRepository(Options.Create(new SqlRepositoryOptions
        {
            ConnectionString = connectionString,
            OrderLookupSchema = SqlOrderLookupSchema.AvelynPro,
        }));
        var citations = new SqlCitationCollector();
        var plugin = new SqlPlugin(repository, citations);
        var collected = citations.Begin();
        try
        {
            var result = await plugin.GetOrderByIdAsync(id.ToString(CultureInfo.InvariantCulture));
            Assert.Contains("created date", result);
            Assert.Contains("gross amount", result);
            Assert.Contains("meaning not configured", result);
            var citation = Assert.Single(collected);
            Assert.Equal(CitationSourceType.SqlRow, citation.SourceType);
            Assert.Equal(id.ToString(CultureInfo.InvariantCulture), citation.Reference);
        }
        finally
        {
            citations.End();
        }
    }
}

public sealed class AvelynProFactAttribute : FactAttribute
{
    public AvelynProFactAttribute()
    {
        if (string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("LOCALRAG_AVELYNPRO_TEST_CONNECTION")) &&
            Environment.GetEnvironmentVariable("LOCALRAG_REQUIRE_INTEGRATION") != "1")
        {
            Skip = "Set LOCALRAG_AVELYNPRO_TEST_CONNECTION to run the AvelynPro integration test.";
        }
    }
}
