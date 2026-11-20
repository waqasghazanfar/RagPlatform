using Xunit;

namespace LocalRag.SyncState.Tests;

public sealed class SqliteSyncStateStoreTests
{
    [Fact]
    public async Task GetLastChangeVersionAsync_DistinguishesMissingStateFromStoredZero()
    {
        using var db = new TestDb();
        var store = new SqliteSyncStateStore(db.Factory);

        Assert.Null(await store.GetLastChangeVersionAsync("Documents"));

        await store.SetLastChangeVersionAsync("Documents", 0);

        Assert.Equal(0L, await store.GetLastChangeVersionAsync("Documents"));
    }

    [Fact]
    public async Task SetUrlStateAsync_PersistsConditionalCheckMetadata()
    {
        using var db = new TestDb();
        var store = new SqliteSyncStateStore(db.Factory);
        var lastModified = DateTimeOffset.UtcNow.AddDays(-1);
        var lastChecked = DateTimeOffset.UtcNow;

        await store.SetUrlStateAsync(new UrlSyncState
        {
            Url = "https://example.test/document",
            ETag = "\"version-1\"",
            LastModifiedUtc = lastModified,
            ContentHash = "hash-1",
            LastCheckedUtc = lastChecked,
            LastSyncedUtc = lastChecked,
        });

        var saved = await store.GetUrlStateAsync("https://example.test/document");

        Assert.NotNull(saved);
        Assert.Equal(lastModified, saved.LastModifiedUtc);
        Assert.Equal(lastChecked, saved.LastCheckedUtc);
    }

    [Fact]
    public async Task EnsureCreatedAsync_AddsConditionalMetadataColumnsToLegacyDatabase()
    {
        using var db = new TestDb(createLegacyUrlStateTable: true);
        var store = new SqliteSyncStateStore(db.Factory);
        await store.EnsureCreatedAsync();
        var checkedUtc = DateTimeOffset.UtcNow;

        await store.SetUrlStateAsync(new UrlSyncState
        {
            Url = "https://example.test/document",
            ETag = "\"version-1\"",
            ContentHash = "hash-1",
            LastCheckedUtc = checkedUtc,
            LastSyncedUtc = checkedUtc,
        });

        var saved = await store.GetUrlStateAsync("https://example.test/document");

        Assert.NotNull(saved);
        Assert.Equal(checkedUtc, saved.LastCheckedUtc);
        Assert.Null(saved.LastModifiedUtc);
    }
}
