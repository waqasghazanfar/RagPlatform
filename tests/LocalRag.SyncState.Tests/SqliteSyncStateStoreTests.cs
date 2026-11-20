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
}
