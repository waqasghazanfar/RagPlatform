using System.Text.Json;
using LocalRag.Shared;
using Xunit;

namespace LocalRag.SyncState.Tests;

public class DbIngestionSourceProviderTests
{
    private static IngestionSourceMapping MakeMapping(string table) => new()
    {
        TableName = table,
        KeyColumn = "Id",
        SourceColumn = "Payload",
        ContentKind = IngestionContentKind.PdfBlob,
        CitationLabelTemplate = "Doc #{KeyValue}",
    };

    [Fact]
    public async Task ReturnsFallback_WhenUnset()
    {
        var fallback = new[] { MakeMapping("fallback") };
        var provider = new DbIngestionSourceProvider(new FakeAdminSettingsStore(), fallback);

        var result = await provider.GetSourcesAsync();

        Assert.Equal(fallback, result);
    }

    [Fact]
    public async Task ReturnsStored_WhenSet()
    {
        var store = new FakeAdminSettingsStore();
        store.Values[AdminSettingKeys.IngestionSources] =
            JsonSerializer.Serialize(new[] { MakeMapping("stored") });
        var provider = new DbIngestionSourceProvider(store, new[] { MakeMapping("fallback") });

        var result = await provider.GetSourcesAsync();

        Assert.Single(result);
        Assert.Equal("stored", result[0].TableName);
    }

    [Fact]
    public async Task ReturnsFallback_WhenMalformedJson()
    {
        var store = new FakeAdminSettingsStore();
        store.Values[AdminSettingKeys.IngestionSources] = "not-json";
        var fallback = new[] { MakeMapping("fallback") };
        var provider = new DbIngestionSourceProvider(store, fallback);

        var result = await provider.GetSourcesAsync();

        Assert.Equal(fallback, result);
    }
}
