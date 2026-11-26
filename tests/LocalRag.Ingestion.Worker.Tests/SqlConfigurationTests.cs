using LocalRag.Data.Sql;
using Microsoft.Data.SqlClient;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using Xunit;

namespace LocalRag.Ingestion.Worker.Tests;

public sealed class SqlConfigurationTests
{
    [Fact]
    public void OrderLookupSchema_BindsFromConfigurationAndRejectsUnsupportedValues()
    {
        var configuration = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["Sql:OrderLookupSchema"] = "AvelynPro",
        }).Build();
        using var provider = new ServiceCollection().AddSqlRepository(configuration).BuildServiceProvider();
        Assert.Equal(SqlOrderLookupSchema.AvelynPro, provider.GetRequiredService<IOptions<SqlRepositoryOptions>>().Value.OrderLookupSchema);
        Assert.Throws<ArgumentOutOfRangeException>(() => new SqlServerRepository(Options.Create(new SqlRepositoryOptions
        {
            OrderLookupSchema = (SqlOrderLookupSchema)999,
        })));
    }

    [Theory]
    [InlineData("Documents", "[Documents]")]
    [InlineData("Production.ProductDescription", "[Production].[ProductDescription]")]
    [InlineData("dbo.[Orders]", "[dbo].[Orders]")]
    public void QuoteObject_QuotesOneAndTwoPartNames(string name, string expected)
    {
        Assert.Equal(expected, SqlIdentifier.QuoteObject(name));
    }

    [Theory]
    [InlineData("a.b.c")]
    [InlineData("Production.")]
    [InlineData("x]; DROP TABLE y--")]
    public void QuoteObject_RejectsInvalidNames(string name)
    {
        Assert.Throws<ArgumentException>(() => SqlIdentifier.QuoteObject(name));
    }

    [Fact]
    public void Quote_RejectsSchemaQualifiedColumnNames()
    {
        Assert.Throws<ArgumentException>(() => SqlIdentifier.Quote("Production.Name"));
    }

    [Fact]
    public void QuoteObject_HandlesCatalogNamesWithDotsAndBracketsWithoutAcceptingSqlFragments()
    {
        var objectName = $"{SqlSchemaCatalog.QuoteIngestionIdentifier("schema.name")}.{SqlSchemaCatalog.QuoteIngestionIdentifier("table]name")}";
        Assert.Equal("[schema.name].[table]]name]", SqlIdentifier.QuoteObject(objectName));
        Assert.Equal(("schema.name", "table]name"), SqlIdentifier.SplitObjectName(objectName));
        Assert.Throws<ArgumentException>(() => SqlIdentifier.QuoteObject("[schema].[table]; DROP TABLE x"));
        Assert.Throws<ArgumentException>(() => SqlIdentifier.Quote("[name]; DROP TABLE x"));
    }

    [Fact]
    public void CompositeKey_RoundTripsAndRejectsInvalidOrOversizedValues()
    {
        var encoded = SqlCompositeKey.Encode(["a\"b", "عربي"]);
        var values = SqlCompositeKey.Decode(encoded, ["First", "Second"]);
        Assert.Equal("a\"b", values["First"]);
        Assert.Equal("عربي", values["Second"]);
        Assert.Throws<InvalidDataException>(() => SqlCompositeKey.Decode(encoded, ["First", "Second", "Third"]));
        Assert.Throws<InvalidDataException>(() => SqlCompositeKey.Decode("not-json", ["First", "Second"]));
        Assert.Throws<InvalidDataException>(() => SqlCompositeKey.Encode([new string('x', 510), "b"]));
        Assert.Equal("  ", SqlCompositeKey.Decode(SqlCompositeKey.Encode(["  "]), ["Key"])["Key"]);
    }

    [Fact]
    public void KeySelection_UsesEncodedKeysOrContentIdentityWhenNecessary()
    {
        static SqlCatalogColumn Key(string type, int length) => new(1, "Key", type, length, false, true);
        Assert.False(SqlSchemaCatalog.IsUsablePrimaryKey([], out _));
        Assert.True(SqlSchemaCatalog.IsUsablePrimaryKey([Key("int", 4)], out var integerEncoded));
        Assert.False(integerEncoded);
        Assert.True(SqlSchemaCatalog.IsUsablePrimaryKey([Key("nvarchar", 20)], out var stringEncoded));
        Assert.True(stringEncoded);
        Assert.True(SqlSchemaCatalog.IsUsablePrimaryKey([Key("int", 4), Key("nvarchar", 20)], out var compositeEncoded));
        Assert.True(compositeEncoded);
        Assert.False(SqlSchemaCatalog.IsUsablePrimaryKey([Key("nvarchar", 200)], out _));
        Assert.False(SqlSchemaCatalog.IsUsablePrimaryKey([Key("decimal", 9)], out _));
    }

    [Fact]
    public void ConfiguredProvider_AddsPasswordFromPasswordFile()
    {
        var passwordFile = Path.GetTempFileName();
        try
        {
            File.WriteAllText(passwordFile, "S3cret;Pa$$\r\n");
            var provider = new ConfiguredSqlConnectionStringProvider(Options.Create(new SqlRepositoryOptions
            {
                ConnectionString = "Server=localhost,14333;Database=AdventureWorks2022;User Id=localrag_reader",
                PasswordFile = passwordFile,
            }));

            var builder = new SqlConnectionStringBuilder(provider.ConnectionString);

            Assert.Equal("S3cret;Pa$$", builder.Password);
            Assert.Equal("AdventureWorks2022", builder.InitialCatalog);
        }
        finally
        {
            File.Delete(passwordFile);
        }
    }

    [Fact]
    public void ConfiguredProvider_FailsClearly_WhenPasswordFileIsMissing()
    {
        var options = Options.Create(new SqlRepositoryOptions
        {
            ConnectionString = "Server=localhost;Database=Db;User Id=reader",
            PasswordFile = Path.Combine(Path.GetTempPath(), $"missing-{Guid.NewGuid():N}"),
        });

        var exception = Assert.Throws<FileNotFoundException>(() => new ConfiguredSqlConnectionStringProvider(options));

        Assert.Contains("Sql:PasswordFile", exception.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task ConfiguredProvider_ReturnsNull_WhenNothingIsConfigured()
    {
        var provider = new ConfiguredSqlConnectionStringProvider(Options.Create(new SqlRepositoryOptions()));

        Assert.Null(await provider.GetConnectionStringAsync());
    }
}
