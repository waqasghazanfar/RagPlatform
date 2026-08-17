using Xunit;

namespace LocalRag.SyncState.Tests;

public class AdminSettingsStoreTests
{
    [Fact]
    public async Task GetAsync_ReturnsNull_WhenUnset()
    {
        using var db = new TestDb();
        var store = new SqliteAdminSettingsStore(db.Factory, new FakeSecretProtector());

        Assert.Null(await store.GetAsync("missing"));
    }

    [Fact]
    public async Task SetAsync_ThenGetAsync_RoundTrips()
    {
        using var db = new TestDb();
        var store = new SqliteAdminSettingsStore(db.Factory, new FakeSecretProtector());

        await store.SetAsync("Key", "Value");

        Assert.Equal("Value", await store.GetAsync("Key"));
    }

    [Fact]
    public async Task SetAsync_OverwritesExistingValue()
    {
        using var db = new TestDb();
        var store = new SqliteAdminSettingsStore(db.Factory, new FakeSecretProtector());

        await store.SetAsync("Key", "One");
        await store.SetAsync("Key", "Two");

        Assert.Equal("Two", await store.GetAsync("Key"));
    }

    [Fact]
    public async Task SetSecretAsync_EncryptsAtRest_AndGetSecretAsync_Decrypts()
    {
        using var db = new TestDb();
        var store = new SqliteAdminSettingsStore(db.Factory, new FakeSecretProtector());

        await store.SetSecretAsync(AdminSettingKeys.SqlConnectionString, "Server=localhost;");

        // The raw stored value is encrypted (not plaintext).
        Assert.Equal("enc:Server=localhost;", await store.GetAsync(AdminSettingKeys.SqlConnectionString));
        Assert.Equal("Server=localhost;", await store.GetSecretAsync(AdminSettingKeys.SqlConnectionString));
    }

    [Fact]
    public async Task GetSecretAsync_ReturnsNull_WhenUnset()
    {
        using var db = new TestDb();
        var store = new SqliteAdminSettingsStore(db.Factory, new FakeSecretProtector());

        Assert.Null(await store.GetSecretAsync(AdminSettingKeys.SqlConnectionString));
    }
}
