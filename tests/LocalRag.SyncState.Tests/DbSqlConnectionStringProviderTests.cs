using Xunit;

namespace LocalRag.SyncState.Tests;

public class DbSqlConnectionStringProviderTests
{
    [Fact]
    public async Task PrefersAppliedUserConnection_OverConfiguredAndLegacyValues()
    {
        var store = new FakeAdminSettingsStore();
        store.Values[AdminSettingKeys.ActiveUserSqlConnectionString] = "Server=selected;Database=Db";
        store.Values[AdminSettingKeys.SqlConnectionString] = "Server=legacy;Database=Db";
        var provider = new DbSqlConnectionStringProvider(store, "Server=configured;Database=Db");

        Assert.Equal("Server=selected;Database=Db", await provider.GetConnectionStringAsync());
    }

    [Fact]
    public async Task PrefersConfiguredConnectionString_OverSavedValue()
    {
        var store = new FakeAdminSettingsStore();
        store.Values[AdminSettingKeys.SqlConnectionString] = "Server=saved;Database=Db";
        var provider = new DbSqlConnectionStringProvider(store, "Server=configured;Database=Db");

        Assert.Equal("Server=configured;Database=Db", await provider.GetConnectionStringAsync());
    }

    [Theory]
    [InlineData(null)]
    [InlineData("  ")]
    public async Task UsesSavedValue_WhenNothingIsConfigured(string? configured)
    {
        var store = new FakeAdminSettingsStore();
        store.Values[AdminSettingKeys.SqlConnectionString] = "Server=saved;Database=Db";
        var provider = new DbSqlConnectionStringProvider(store, configured);

        Assert.Equal("Server=saved;Database=Db", await provider.GetConnectionStringAsync());
    }

    [Fact]
    public async Task ReturnsNull_WhenNeitherConfiguredNorSaved()
    {
        var store = new FakeAdminSettingsStore();
        store.Values[AdminSettingKeys.SqlConnectionString] = " ";
        var provider = new DbSqlConnectionStringProvider(store, null);

        Assert.Null(await provider.GetConnectionStringAsync());
    }
}
