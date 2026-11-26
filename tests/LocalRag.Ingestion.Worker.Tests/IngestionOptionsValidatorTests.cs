using LocalRag.Shared;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using Xunit;

namespace LocalRag.Ingestion.Worker.Tests;

public sealed class IngestionOptionsValidatorTests
{
    [Fact]
    public void AddIngestion_BindsAndValidatesSqlRecordFileColumns()
    {
        using var provider = BuildProvider(new Dictionary<string, string?>
        {
            ["Ingestion:FileSources:Legacy:BaseUrl"] = "https://legacy.example/files",
            ["Ingestion:Sources:0:TableName"] = "dbo.CaseFiles",
            ["Ingestion:Sources:0:KeyColumn"] = "CaseId",
            ["Ingestion:Sources:0:SourceColumn"] = "record",
            ["Ingestion:Sources:0:ContentKind"] = "SqlRecord",
            ["Ingestion:Sources:0:CitationLabelTemplate"] = "{KeyValue}",
            ["Ingestion:Sources:0:RecordFileColumns:0:Column"] = "FilePath",
            ["Ingestion:Sources:0:RecordFileColumns:0:FileSource"] = "legacy",
        });

        var mapping = Assert.Single(provider.GetRequiredService<IOptions<IngestionOptions>>().Value.Sources);
        Assert.Equal("FilePath", Assert.Single(mapping.RecordFileColumns).Column);
        Assert.Equal(["FilePath"], mapping.GetRecordReadColumns());
    }

    [Fact]
    public void Validate_RejectsUnknownOrDuplicateSqlRecordFileSources()
    {
        var options = new IngestionOptions
        {
            Sources =
            [
                new IngestionSourceMapping
                {
                    TableName = "Cases", KeyColumn = "Id", SourceColumn = "record",
                    ContentKind = IngestionContentKind.SqlRecord, CitationLabelTemplate = "{KeyValue}",
                    RecordFileColumns =
                    [
                        new() { Column = "Path", FileSource = "missing" },
                        new() { Column = "Path", FileSource = "missing" },
                    ],
                },
            ],
        };
        AssertFails(options, "unique column name");
        options = new IngestionOptions { Sources = [new IngestionSourceMapping
        {
            TableName = "Cases", KeyColumn = "Id", SourceColumn = "record",
            ContentKind = IngestionContentKind.SqlRecord, CitationLabelTemplate = "{KeyValue}",
            RecordFileColumns = [new() { Column = "Path", FileSource = "missing" }],
        }] };
        AssertFails(options, "unknown file source");
    }

    [Fact]
    public void Validate_AcceptsAFileLinkMappingBoundToAConfiguredSource()
    {
        var result = new IngestionOptionsValidator().Validate(null, Options(Source(), fileSource: "legacy"));

        Assert.True(result.Succeeded, result.FailureMessage);
    }

    [Theory]
    [InlineData(null, "set FileSource")]
    [InlineData("missing", "set FileSource")]
    public void Validate_RequiresFileLinkMappingsToNameAConfiguredSource(string? fileSource, string expected) =>
        AssertFails(Options(Source(), fileSource), expected);

    [Fact]
    public void Validate_RejectsFileSourceOnOtherMappings() =>
        AssertFails(Options(Source(), "legacy", IngestionContentKind.PdfBlob), "only FileLink mappings use");

    [Theory]
    [InlineData("ftp://legacy.example/files/", FileSourceAuthMode.None, "absolute HTTP or HTTPS URL")]
    [InlineData("https://legacy.example/files/?x=1", FileSourceAuthMode.None, "query string")]
    [InlineData("http://legacy.example/files/", FileSourceAuthMode.Basic, "requires an HTTPS BaseUrl")]
    public void Validate_RejectsUnsafeBaseUrls(string baseUrl, FileSourceAuthMode mode, string expected) =>
        AssertFails(Options(new FileSourceOptions
        {
            BaseUrl = baseUrl,
            Auth = new FileSourceAuthOptions { Mode = mode, UserName = "svc", Password = "secret" },
        }, "legacy"), expected);

    [Theory]
    [InlineData(null, null, "exactly one of Password and PasswordFile")]
    [InlineData("secret", "secret.txt", "exactly one of Password and PasswordFile")]
    [InlineData(null, "does-not-exist.txt", "PasswordFile does not exist")]
    public void Validate_RequiresExactlyOneBasicPasswordSource(string? password, string? passwordFile, string expected) =>
        AssertFails(Options(Source(new FileSourceAuthOptions
        {
            Mode = FileSourceAuthMode.Basic,
            UserName = "svc",
            Password = password,
            PasswordFile = passwordFile,
        }), "legacy"), expected);

    [Fact]
    public void Validate_RejectsInvalidHeaderNamesAndHostLists()
    {
        var options = Options(new FileSourceOptions
        {
            BaseUrl = "https://legacy.example/files/",
            AllowedHosts = ["archive.example"],
            Auth = new FileSourceAuthOptions { Mode = FileSourceAuthMode.Header, HeaderName = "X Api Key", HeaderValue = "k" },
        }, "legacy");

        var result = new IngestionOptionsValidator().Validate(null, options);

        Assert.Contains(result.Failures!, failure => failure.Contains("valid HTTP header name"));
        Assert.Contains(result.Failures!, failure => failure.Contains("must include the BaseUrl host"));
    }

    [Fact]
    public void AddIngestion_BindsFileSourcesAndFileLinkMappingsFromConfiguration()
    {
        using var provider = BuildProvider(new Dictionary<string, string?>
        {
            ["Ingestion:FileSources:Legacy:BaseUrl"] = "https://legacy.example/files",
            ["Ingestion:FileSources:Legacy:StripPrefixes:0"] = @"\\fileserver\docs\",
            ["Ingestion:FileSources:Legacy:Auth:Mode"] = "Header",
            ["Ingestion:FileSources:Legacy:Auth:HeaderName"] = "X-Api-Key",
            ["Ingestion:FileSources:Legacy:Auth:HeaderValue"] = "key-123",
            ["Ingestion:Sources:0:TableName"] = "dbo.CaseFiles",
            ["Ingestion:Sources:0:KeyColumn"] = "CaseId",
            ["Ingestion:Sources:0:SourceColumn"] = "FilePath",
            ["Ingestion:Sources:0:ContentKind"] = "FileLink",
            ["Ingestion:Sources:0:FileSource"] = "legacy",
            ["Ingestion:Sources:0:CitationLabelTemplate"] = "Case #{KeyValue} ({FileName})",
        });

        var options = provider.GetRequiredService<IOptions<IngestionOptions>>().Value;

        Assert.Equal("legacy", Assert.Single(options.Sources).FileSource);
        Assert.True(provider.GetRequiredService<FileSourceRegistry>().TryGet("LEGACY", out var source));
        Assert.Equal(FileSourceAuthMode.Header, source.AuthMode);
        Assert.Equal("https://legacy.example/files/2019/a.pdf", source.Resolver.Resolve(@"\\fileserver\docs\2019\a.pdf").Url!.AbsoluteUri);
    }

    [Fact]
    public void AddIngestion_RejectsAFileLinkMappingWithoutAConfiguredSource()
    {
        using var provider = BuildProvider(new Dictionary<string, string?>
        {
            ["Ingestion:Sources:0:TableName"] = "dbo.CaseFiles",
            ["Ingestion:Sources:0:KeyColumn"] = "CaseId",
            ["Ingestion:Sources:0:SourceColumn"] = "FilePath",
            ["Ingestion:Sources:0:ContentKind"] = "FileLink",
            ["Ingestion:Sources:0:FileSource"] = "legacy",
            ["Ingestion:Sources:0:CitationLabelTemplate"] = "Case #{KeyValue}",
        });

        var exception = Assert.Throws<OptionsValidationException>(() => provider.GetRequiredService<IOptions<IngestionOptions>>().Value);

        Assert.Contains("set FileSource", exception.Message);
    }

    private static ServiceProvider BuildProvider(Dictionary<string, string?> settings)
    {
        settings["State:ConnectionString"] = "Host=localhost;Database=localrag;Username=localrag";
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddIngestion(new ConfigurationBuilder().AddInMemoryCollection(settings).Build());
        return services.BuildServiceProvider();
    }

    private static void AssertFails(IngestionOptions options, string expected)
    {
        var result = new IngestionOptionsValidator().Validate(null, options);

        Assert.True(result.Failed);
        Assert.Contains(result.Failures!, failure => failure.Contains(expected, StringComparison.Ordinal));
    }

    private static FileSourceOptions Source(FileSourceAuthOptions? auth = null) => new()
    {
        BaseUrl = "https://legacy.example/files/",
        Auth = auth ?? new FileSourceAuthOptions(),
    };

    private static IngestionOptions Options(
        FileSourceOptions source,
        string? fileSource,
        IngestionContentKind kind = IngestionContentKind.FileLink) => new()
        {
            FileSources = new(StringComparer.OrdinalIgnoreCase) { ["legacy"] = source },
            Sources =
            [
                new IngestionSourceMapping
                {
                    TableName = "CaseFiles",
                    KeyColumn = "CaseId",
                    SourceColumn = "FilePath",
                    ContentKind = kind,
                    FileSource = fileSource,
                    CitationLabelTemplate = "Case #{KeyValue}",
                },
            ],
        };
}
