using LocalRag.Data.Sql;
using LocalRag.Shared;
using Microsoft.Data.SqlClient;
using Microsoft.Extensions.Options;
using Xunit;

namespace LocalRag.Ingestion.Worker.Tests;

/// <summary>
/// Opt-in tests of <see cref="SqlServerRepository"/> against the AdventureWorks2022 sample database
/// (compatibility level 110, change tracking on the mapped tables, read-only login).
/// </summary>
public sealed class AdventureWorksRepositoryIntegrationTests
{
    private const string Descriptions = "Production.ProductDescription";

    [SkippableFact]
    [Trait("Category", IntegrationGuard.Category)]
    public async Task SchemaCatalog_PagesVisibleTablesAndListsColumnMetadata()
    {
        await AdventureWorksDatabase.RequireRepositoryAsync();
        var options = Options.Create(new SqlRepositoryOptions
        {
            ConnectionString = Environment.GetEnvironmentVariable(AdventureWorksDatabase.ConnectionVariable),
            PasswordFile = Environment.GetEnvironmentVariable(AdventureWorksDatabase.PasswordFileVariable),
        });
        var catalog = new SqlSchemaCatalog(new ConfiguredSqlConnectionStringProvider(options), options);
        var tables = new List<SqlCatalogTable>();
        int? after = null;
        while (true)
        {
            var page = await catalog.GetTablesAsync(after);
            tables.AddRange(page.Take(SqlSchemaCatalog.PageSize));
            if (page.Count <= SqlSchemaCatalog.PageSize)
            {
                break;
            }

            after = page[SqlSchemaCatalog.PageSize - 1].ObjectId;
        }

        Assert.Equal(tables.Count, tables.Select(table => table.ObjectId).Distinct().Count());
        var afterFirst = await catalog.GetTablesAsync(tables[0].ObjectId);
        Assert.All(afterFirst, table => Assert.True(table.ObjectId > tables[0].ObjectId));
        var descriptions = Assert.Single(tables, table =>
            table.SchemaName == "Production" && table.TableName == "ProductDescription");
        Assert.True(descriptions.ChangeTrackingEnabled);
        var columns = await catalog.GetColumnsAsync(descriptions.ObjectId);
        var key = Assert.Single(columns, column => column.Name == "ProductDescriptionID");
        var description = Assert.Single(columns, column => column.Name == "Description");
        Assert.True(key.IsPrimaryKey);
        Assert.Equal("int", key.DataType);
        Assert.False(description.IsPrimaryKey);
        Assert.Equal("nvarchar", description.DataType);
        Assert.Empty(await catalog.GetColumnsAsync(descriptions.ObjectId, columns[^1].ColumnId));
    }

    [SkippableFact]
    [Trait("Category", IntegrationGuard.Category)]
    public async Task SchemaCatalog_ListsAndScansViewsAsKeylessObjects()
    {
        await AdventureWorksDatabase.RequireRepositoryAsync();
        var adminConnectionString = AdventureWorksDatabase.AdminConnectionString();
        Skip.If(adminConnectionString is null, $"Set {AdventureWorksDatabase.AdminPasswordFileVariable} to run this test.");
        var options = Options.Create(new SqlRepositoryOptions
        {
            ConnectionString = Environment.GetEnvironmentVariable(AdventureWorksDatabase.ConnectionVariable),
            PasswordFile = Environment.GetEnvironmentVariable(AdventureWorksDatabase.PasswordFileVariable),
        });
        var provider = new ConfiguredSqlConnectionStringProvider(options);
        var catalog = new SqlSchemaCatalog(provider, options);
        var reader = new SqlRecordReader(provider, options);
        var tableName = $"LocalRagViewSource_{Guid.NewGuid():N}";
        var viewName = $"LocalRagView_{Guid.NewGuid():N}";
        await using var admin = new SqlConnection(adminConnectionString);
        await admin.OpenAsync();
        try
        {
            await using (var setup = new SqlCommand(
                $"CREATE TABLE [dbo].[{tableName}] ([Number] int NOT NULL, [Text] nvarchar(100) NULL); " +
                $"INSERT INTO [dbo].[{tableName}] VALUES (1,N'first'),(2,N'second'); " +
                $"EXEC(N'CREATE VIEW [dbo].[{viewName}] AS SELECT [Number], [Text] FROM [dbo].[{tableName}]'); " +
                $"GRANT SELECT ON OBJECT::[dbo].[{viewName}] TO [localrag_reader];", admin))
            {
                await setup.ExecuteNonQueryAsync();
            }

            var view = Assert.Single(await ReadAllObjectsAsync(catalog), item => item.TableName == viewName);
            Assert.True(view.IsView);
            Assert.False(view.ChangeTrackingEnabled);
            var columns = await catalog.GetColumnsAsync(view.ObjectId);
            Assert.Equal(["Number", "Text"], columns.Select(column => column.Name));
            Assert.All(columns, column => Assert.False(column.IsPrimaryKey));

            var rows = new List<IReadOnlyDictionary<string, string?>>();
            await foreach (var row in reader.ScanKeylessAsync("dbo", viewName, ["Number", "Text"]))
            {
                rows.Add(row);
            }

            Assert.Equal(
                new (string? Number, string? Text)[] { ("1", "first"), ("2", "second") },
                rows.Select(row => (row["Number"], row["Text"])));
        }
        finally
        {
            await using var cleanup = new SqlCommand(
                $"DROP VIEW IF EXISTS [dbo].[{viewName}]; DROP TABLE IF EXISTS [dbo].[{tableName}];", admin);
            await cleanup.ExecuteNonQueryAsync();
        }
    }

    private static async Task<IReadOnlyList<SqlCatalogTable>> ReadAllObjectsAsync(SqlSchemaCatalog catalog)
    {
        var objects = new List<SqlCatalogTable>();
        int? after = null;
        while (true)
        {
            var page = await catalog.GetTablesAsync(after);
            objects.AddRange(page.Take(SqlSchemaCatalog.PageSize));
            if (page.Count <= SqlSchemaCatalog.PageSize)
            {
                return objects;
            }

            after = page[SqlSchemaCatalog.PageSize - 1].ObjectId;
        }
    }

    [SkippableFact]
    [Trait("Category", IntegrationGuard.Category)]
    public async Task RecordReader_ReadsSeveralCatalogColumnsAndRejectsUnknownNames()
    {
        await AdventureWorksDatabase.RequireRepositoryAsync();
        var options = Options.Create(new SqlRepositoryOptions
        {
            ConnectionString = Environment.GetEnvironmentVariable(AdventureWorksDatabase.ConnectionVariable),
            PasswordFile = Environment.GetEnvironmentVariable(AdventureWorksDatabase.PasswordFileVariable),
        });
        var reader = new SqlRecordReader(new ConfiguredSqlConnectionStringProvider(options), options);
        var key = new Dictionary<string, string> { ["ProductDescriptionID"] = "1367" };

        var row = await reader.ReadAsync(
            "Production", "ProductDescription", key, ["Description", "rowguid", "ModifiedDate"]);
        Assert.NotNull(row);
        Assert.Contains("دراجة", row["Description"]);
        Assert.True(Guid.TryParse(row["rowguid"], out _));
        Assert.False(string.IsNullOrWhiteSpace(row["ModifiedDate"]));
        Assert.Null(await reader.ReadAsync(
            "Production", "ProductDescription",
            new Dictionary<string, string> { ["ProductDescriptionID"] = "999999" }, ["Description"]));
        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            reader.ReadAsync("Production", "ProductDescription", key, ["Description]; SELECT 1;--"]));
    }

    [SkippableFact]
    [Trait("Category", IntegrationGuard.Category)]
    public async Task CompositeKeys_PageSnapshotsAndChangeTrackingAndReadRecords()
    {
        var repository = await AdventureWorksDatabase.RequireRepositoryAsync();
        var adminConnectionString = AdventureWorksDatabase.AdminConnectionString();
        Skip.If(adminConnectionString is null, $"Set {AdventureWorksDatabase.AdminPasswordFileVariable} to run this test.");
        var options = Options.Create(new SqlRepositoryOptions
        {
            ConnectionString = Environment.GetEnvironmentVariable(AdventureWorksDatabase.ConnectionVariable),
            PasswordFile = Environment.GetEnvironmentVariable(AdventureWorksDatabase.PasswordFileVariable),
        });
        var provider = new ConfiguredSqlConnectionStringProvider(options);
        var composite = new SqlCompositeKeyRepository(provider, options);
        var records = new SqlRecordReader(provider, options);
        var name = $"LocalRagComposite_{Guid.NewGuid():N}";
        var table = $"[dbo].[{name}]";
        var mapping = new IngestionSourceMapping
        {
            TableName = table, SchemaName = "dbo", ObjectName = name, KeyColumn = "[A]",
            RecordKeyColumns = ["A", "B"], SourceColumn = "record", RecordColumns = ["Value"],
            ContentKind = IngestionContentKind.SqlRecord, CitationLabelTemplate = "{KeyValue}",
        };
        await using var admin = new SqlConnection(adminConnectionString);
        await admin.OpenAsync();
        try
        {
            await using (var setup = new SqlCommand(
                $"CREATE TABLE {table} ([A] int NOT NULL, [B] nvarchar(40) NOT NULL, [Value] nvarchar(100), " +
                "PRIMARY KEY ([A], [B])); " +
                $"ALTER TABLE {table} ENABLE CHANGE_TRACKING; " +
                $"GRANT VIEW CHANGE TRACKING ON {table} TO [localrag_reader]; " +
                $"INSERT INTO {table} VALUES (1,N'a',N'one'),(1,N'b',N'two'),(2,N'a',N'three');", admin))
            {
                await setup.ExecuteNonQueryAsync();
            }

            var snapshot = new List<string>();
            string? cursor = null;
            while (true)
            {
                var page = await composite.GetSnapshotKeysAsync(mapping, 1, cursor);
                if (page.Count == 0) break;
                snapshot.AddRange(page);
                cursor = page[^1];
            }

            Assert.Equal(3, snapshot.Count);
            Assert.Equal("1", SqlCompositeKey.Decode(snapshot[0], mapping.RecordKeyColumns)["A"]);
            Assert.Equal("b", SqlCompositeKey.Decode(snapshot[1], mapping.RecordKeyColumns)["B"]);
            var row = await records.ReadAsync("dbo", name,
                SqlCompositeKey.Decode(snapshot[1], mapping.RecordKeyColumns), ["Value"]);
            Assert.Equal("two", row!["Value"]);

            var before = await repository.GetCurrentChangeVersionAsync();
            await using (var change = new SqlCommand(
                $"BEGIN TRANSACTION; UPDATE {table} SET [Value]=N'changed' WHERE [A]=1 AND [B]=N'a'; " +
                $"DELETE FROM {table} WHERE [A]=1 AND [B]=N'b'; " +
                $"INSERT INTO {table} VALUES (3,N'c',N'new'); COMMIT;", admin))
            {
                await change.ExecuteNonQueryAsync();
            }

            var current = await repository.GetCurrentChangeVersionAsync();
            var changes = new List<ChangedRow>();
            ChangedRow? after = null;
            while (true)
            {
                var page = await composite.GetChangedRowsAsync(mapping, before, current, 1, after);
                if (page.Count == 0) break;
                changes.AddRange(page);
                after = page[^1];
            }

            Assert.Equal(3, changes.Count);
            Assert.Equal(["U", "D", "I"], changes.Select(change => change.Operation));
            Assert.Equal(snapshot[1], changes[1].Key);
        }
        finally
        {
            await using var cleanup = new SqlCommand($"DROP TABLE IF EXISTS {table}", admin);
            await cleanup.ExecuteNonQueryAsync();
        }
    }

    [SkippableFact]
    [Trait("Category", IntegrationGuard.Category)]
    public async Task SingleStringKey_UsesEncodedValuesForPagingAndReading()
    {
        await AdventureWorksDatabase.RequireRepositoryAsync();
        var options = Options.Create(new SqlRepositoryOptions
        {
            ConnectionString = Environment.GetEnvironmentVariable(AdventureWorksDatabase.ConnectionVariable),
            PasswordFile = Environment.GetEnvironmentVariable(AdventureWorksDatabase.PasswordFileVariable),
        });
        var provider = new ConfiguredSqlConnectionStringProvider(options);
        var keys = new SqlCompositeKeyRepository(provider, options);
        var mapping = new IngestionSourceMapping
        {
            TableName = "[Production].[UnitMeasure]", SchemaName = "Production", ObjectName = "UnitMeasure",
            KeyColumn = "[UnitMeasureCode]", RecordKeyColumns = ["UnitMeasureCode"], SourceColumn = "record",
            RecordColumns = ["Name"], ContentKind = IngestionContentKind.SqlRecord, CitationLabelTemplate = "{KeyValue}",
        };
        var first = await keys.GetSnapshotKeysAsync(mapping, 1, null);
        var second = await keys.GetSnapshotKeysAsync(mapping, 1, Assert.Single(first));
        Assert.NotEmpty(second);
        Assert.NotEqual(first[0], second[0]);
        var reader = new SqlRecordReader(provider, options);
        var row = await reader.ReadAsync("Production", "UnitMeasure",
            SqlCompositeKey.Decode(first[0], mapping.RecordKeyColumns), ["Name"]);
        Assert.False(string.IsNullOrEmpty(row!["Name"]));
    }

    [SkippableFact]
    [Trait("Category", IntegrationGuard.Category)]
    public async Task KeylessRecords_StreamSelectedColumnsEvenAfterAddingPrimaryKey()
    {
        await AdventureWorksDatabase.RequireRepositoryAsync();
        var adminConnectionString = AdventureWorksDatabase.AdminConnectionString();
        Skip.If(adminConnectionString is null, $"Set {AdventureWorksDatabase.AdminPasswordFileVariable} to run this test.");
        var options = Options.Create(new SqlRepositoryOptions
        {
            ConnectionString = Environment.GetEnvironmentVariable(AdventureWorksDatabase.ConnectionVariable),
            PasswordFile = Environment.GetEnvironmentVariable(AdventureWorksDatabase.PasswordFileVariable),
        });
        var reader = new SqlRecordReader(new ConfiguredSqlConnectionStringProvider(options), options);
        var name = $"LocalRagKeyless_{Guid.NewGuid():N}";
        var table = $"[dbo].[{name}]";
        await using var admin = new SqlConnection(adminConnectionString);
        await admin.OpenAsync();
        try
        {
            await using (var setup = new SqlCommand(
                $"CREATE TABLE {table} ([Number] int NOT NULL, [Text] nvarchar(100) NULL); " +
                $"INSERT INTO {table} VALUES (1,N'first'),(1,N'first'),(2,NULL);", admin))
            {
                await setup.ExecuteNonQueryAsync();
            }

            var rows = new List<IReadOnlyDictionary<string, string?>>();
            await foreach (var row in reader.ScanKeylessAsync("dbo", name, ["Number", "Text"]))
            {
                rows.Add(row);
            }

            Assert.Equal(3, rows.Count);
            Assert.Equal(2, rows.Count(row => row["Number"] == "1" && row["Text"] == "first"));
            Assert.Contains(rows, row => row["Number"] == "2" && row["Text"] is null);

            await using (var alter = new SqlCommand(
                $"DELETE FROM {table} WHERE [Number] = 1 AND [Text] = N'first'; " +
                $"ALTER TABLE {table} ADD PRIMARY KEY ([Number]);", admin))
            {
                await alter.ExecuteNonQueryAsync();
            }

            var afterAddingKey = new List<IReadOnlyDictionary<string, string?>>();
            await foreach (var row in reader.ScanKeylessAsync("dbo", name, ["Number"]))
            {
                afterAddingKey.Add(row);
            }
            Assert.Equal("2", Assert.Single(afterAddingKey)["Number"]);
        }
        finally
        {
            await using var cleanup = new SqlCommand($"DROP TABLE IF EXISTS {table}", admin);
            await cleanup.ExecuteNonQueryAsync();
        }
    }

    [SkippableFact]
    [Trait("Category", IntegrationGuard.Category)]
    public async Task ChangeTracking_IsAvailableForSchemaQualifiedTables()
    {
        var repository = await AdventureWorksDatabase.RequireRepositoryAsync();

        var minimum = await repository.GetMinimumValidChangeVersionAsync(Descriptions);
        var current = await repository.GetCurrentChangeVersionAsync();

        Assert.NotNull(minimum);
        Assert.True(current >= minimum, $"Current version {current} is below the minimum valid version {minimum}.");
        Assert.Null(await repository.GetMinimumValidChangeVersionAsync("Sales.SalesOrderHeader"));
    }

    [SkippableFact]
    [Trait("Category", IntegrationGuard.Category)]
    public async Task SnapshotKeys_PageIntegerKeysAsStringsInNumericOrder()
    {
        var repository = await AdventureWorksDatabase.RequireRepositoryAsync();
        var keys = new List<int>();
        string? afterKey = null;

        while (true)
        {
            var page = await repository.GetSnapshotKeysAsync(Descriptions, "ProductDescriptionID", 500, afterKey);
            if (page.Count == 0)
            {
                break;
            }

            keys.AddRange(page.Select(int.Parse));
            afterKey = page[^1];
        }

        Assert.Equal(762, keys.Count);
        Assert.Equal(keys.OrderBy(key => key), keys);
        Assert.Equal(keys.Count, keys.Distinct().Count());
    }

    [SkippableFact]
    [Trait("Category", IntegrationGuard.Category)]
    public async Task TextRows_ReadUnicodeTextAndXmlColumns()
    {
        var repository = await AdventureWorksDatabase.RequireRepositoryAsync();

        var arabic = Assert.Single(await repository.GetTextRowsAsync(Descriptions, "ProductDescriptionID", "Description", ["1367"]));
        var resume = Assert.Single(await repository.GetTextRowsAsync("HumanResources.JobCandidate", "JobCandidateID", "Resume", ["1"]));
        var missing = await repository.GetTextRowsAsync(Descriptions, "ProductDescriptionID", "Description", ["999999"]);

        Assert.Equal("1367", arabic.Key);
        Assert.Contains("دراجة", arabic.Text);
        Assert.StartsWith("<ns:Resume", resume.Text);
        Assert.Empty(missing);
    }

    [SkippableFact]
    [Trait("Category", IntegrationGuard.Category)]
    public async Task TableAndColumnChecks_RespectTheSchema()
    {
        var repository = await AdventureWorksDatabase.RequireRepositoryAsync();

        Assert.True(await repository.TableExistsAsync(Descriptions));
        Assert.True(await repository.TableExistsAsync("ProductDescription"));
        Assert.False(await repository.TableExistsAsync("Sales.ProductDescription"));
        Assert.True(await repository.ColumnExistsAsync(Descriptions, "Description"));
        Assert.False(await repository.ColumnExistsAsync(Descriptions, "NoSuchColumn"));
    }

    [SkippableFact]
    [Trait("Category", IntegrationGuard.Category)]
    public async Task Orders_ReadSalesOrdersWithCustomerAndStatus()
    {
        var repository = await AdventureWorksDatabase.RequireRepositoryAsync();

        var order = await repository.GetOrderByIdAsync(43659);
        var storeOrders = await repository.SearchOrdersByCustomerAsync("Better Bike");
        var literalWildcards = await repository.SearchOrdersByCustomerAsync("%_[");

        Assert.NotNull(order);
        Assert.Equal(("Better Bike Shop", "Shipped", 23153.2339m), (order.CustomerName, order.Status, order.TotalAmount));
        Assert.Null(await repository.GetOrderByIdAsync(1));
        Assert.InRange(storeOrders.Count, 1, 20);
        Assert.All(storeOrders, row => Assert.Contains("Better Bike", row.CustomerName, StringComparison.OrdinalIgnoreCase));
        Assert.Empty(literalWildcards);
    }

    [SkippableFact]
    [Trait("Category", IntegrationGuard.Category)]
    public async Task ChangedRows_ReportAnUpdatedRowByItsKey()
    {
        var repository = await AdventureWorksDatabase.RequireRepositoryAsync();
        var adminConnectionString = AdventureWorksDatabase.AdminConnectionString();
        Skip.If(adminConnectionString is null, $"Set {AdventureWorksDatabase.AdminPasswordFileVariable} to produce a change.");
        var before = await repository.GetCurrentChangeVersionAsync();

        await using (var connection = new SqlConnection(adminConnectionString))
        {
            await connection.OpenAsync();
            await using var command = new SqlCommand(
                "UPDATE Production.ProductReview SET Comments = Comments WHERE ProductReviewID = 2",
                connection);
            Assert.Equal(1, await command.ExecuteNonQueryAsync());
        }

        var after = await repository.GetCurrentChangeVersionAsync();
        var changes = await repository.GetChangedRowsAsync("Production.ProductReview", "ProductReviewID", before, after, 500, null);

        var change = Assert.Single(changes, row => row.Key == "2");
        Assert.Equal("U", change.Operation);
        Assert.True(change.Version > before);
    }
}
