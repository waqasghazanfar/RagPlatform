using LocalRag.Data.Sql;
using Microsoft.Data.SqlClient;
using Microsoft.Extensions.Options;
using Xunit;

namespace LocalRag.Ingestion.Worker.Tests;

public sealed class SqlSchemaSmokeTests
{
    [SkippableFact]
    [Trait("Category", IntegrationGuard.Category)]
    public async Task ConfiguredDatabase_CanDiscoverSelectedTableWithoutReadingRows()
    {
        var connectionString = Environment.GetEnvironmentVariable("LOCALRAG_SCHEMA_TEST_CONNECTION");
        var schema = Environment.GetEnvironmentVariable("LOCALRAG_SCHEMA_TEST_SCHEMA");
        var table = Environment.GetEnvironmentVariable("LOCALRAG_SCHEMA_TEST_TABLE");
        IntegrationGuard.Require(!string.IsNullOrWhiteSpace(connectionString) && !string.IsNullOrWhiteSpace(schema) && !string.IsNullOrWhiteSpace(table),
            "Set LOCALRAG_SCHEMA_TEST_CONNECTION, LOCALRAG_SCHEMA_TEST_SCHEMA and LOCALRAG_SCHEMA_TEST_TABLE.");
        Assert.NotNull(connectionString);
        Assert.NotNull(schema);
        Assert.NotNull(table);

        var options = Options.Create(new SqlRepositoryOptions { ConnectionString = connectionString });
        var catalog = new SqlSchemaCatalog(new ConfiguredSqlConnectionStringProvider(options), options);
        var identity = await catalog.GetIdentityAsync();
        Assert.Equal(new SqlConnectionStringBuilder(connectionString).InitialCatalog, identity.DatabaseName);

        SqlCatalogTable? selected = null;
        int? after = null;
        while (true)
        {
            var page = await catalog.GetTablesAsync(after);
            selected = page.Take(SqlSchemaCatalog.PageSize)
                .SingleOrDefault(item => item.SchemaName == schema && item.TableName == table);
            if (selected is not null || page.Count <= SqlSchemaCatalog.PageSize)
            {
                break;
            }

            after = page[SqlSchemaCatalog.PageSize - 1].ObjectId;
        }

        Assert.NotNull(selected);
        var columns = new List<SqlCatalogColumn>();
        var afterColumn = 0;
        while (true)
        {
            var page = await catalog.GetColumnsAsync(selected.ObjectId, afterColumn);
            columns.AddRange(page.Take(SqlSchemaCatalog.PageSize));
            if (page.Count <= SqlSchemaCatalog.PageSize)
            {
                break;
            }

            afterColumn = page[SqlSchemaCatalog.PageSize - 1].ColumnId;
        }

        Assert.NotEmpty(columns);
        var keyColumn = Environment.GetEnvironmentVariable("LOCALRAG_SCHEMA_TEST_KEY_COLUMN");
        if (!string.IsNullOrWhiteSpace(keyColumn))
        {
            Assert.Contains(columns, column => column.Name == keyColumn && column.IsPrimaryKey);
            Assert.True(SqlSchemaCatalog.IsUsablePrimaryKey(columns.Where(column => column.IsPrimaryKey).ToArray(), out _));
        }

        var textColumn = Environment.GetEnvironmentVariable("LOCALRAG_SCHEMA_TEST_TEXT_COLUMN");
        if (!string.IsNullOrWhiteSpace(textColumn))
        {
            Assert.Contains(columns, column => column.Name == textColumn && SqlRecordReader.IsMetadataSupportedType(column.DataType));
        }
    }
}
