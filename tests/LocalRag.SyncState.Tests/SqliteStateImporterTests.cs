using LocalRag.SyncState;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace LocalRag.SyncState.Tests;

public sealed class SqliteStateImporterTests(PostgreSqlFixture fixture) : IClassFixture<PostgreSqlFixture>
{
    [Fact]
    public async Task ImportAsync_CopiesLegacyStateAndDataProtectionKeys_AndRejectsSecondImport()
    {
        using var tempDirectory = new TemporaryDirectory();
        var sqlitePath = Path.Combine(tempDirectory.Path, "localrag-sync.db");
        var keyDirectory = Directory.CreateDirectory(Path.Combine(tempDirectory.Path, "dp-keys"));
        var sqliteConnectionString = new Microsoft.Data.Sqlite.SqliteConnectionStringBuilder
        {
            DataSource = sqlitePath,
            Pooling = false,
        }.ToString();
        var sqliteOptions = new DbContextOptionsBuilder<SyncStateDbContext>()
            .UseSqlite(sqliteConnectionString)
            .Options;
        const string sqlConnectionString = "Server=legacy.example;Database=records;User Id=reader;Password=secret";
        string encryptedSqlConnectionString;

        var legacyDataProtectionServices = new ServiceCollection();
        legacyDataProtectionServices.AddDataProtection()
            .SetApplicationName("LocalRag")
            .PersistKeysToFileSystem(keyDirectory);
        await using (var legacyDataProtectionProvider = legacyDataProtectionServices.BuildServiceProvider())
        {
            encryptedSqlConnectionString = legacyDataProtectionProvider
                .GetRequiredService<IDataProtectionProvider>()
                .CreateProtector("LocalRag.AdminSettings")
                .Protect(sqlConnectionString);

            await using var source = new SyncStateDbContext(sqliteOptions);
            await source.Database.EnsureCreatedAsync();
            source.AdminSettings.AddRange(
                new AdminSetting { Key = AdminSettingKeys.SqlConnectionString, Value = encryptedSqlConnectionString },
                new AdminSetting { Key = AdminSettingKeys.SystemInstruction, Value = "Legacy instruction" });
            source.TableSyncStates.Add(new TableSyncState { TableName = "Documents", LastChangeVersion = 73 });
            source.UrlSyncStates.Add(new UrlSyncState
            {
                Url = "https://example.test/legacy.pdf",
                ETag = "\"etag-7\"",
                LastModifiedUtc = DateTimeOffset.UtcNow.AddDays(-2),
                ContentHash = "legacy-hash",
                LastCheckedUtc = DateTimeOffset.UtcNow.AddHours(-2),
                LastSyncedUtc = DateTimeOffset.UtcNow.AddHours(-1),
            });
            source.PendingCommands.Add(new PendingCommand
            {
                Type = PendingCommandType.ReingestFromScratch,
                Payload = "legacy-payload",
            });
            await source.SaveChangesAsync();
        }

        var services = new ServiceCollection();
        services.AddLogging();
        services.AddDataProtection().SetApplicationName("LocalRag");
        services.AddSyncState(fixture.ConnectionString);
        await using var provider = services.BuildServiceProvider();
        await provider.GetRequiredService<IStateDatabaseInitializer>().InitializeAsync();

        var importer = provider.GetRequiredService<ISqliteStateImporter>();
        var result = await importer.ImportAsync(sqlitePath);

        Assert.Equal(new SqliteStateImportResult(2, 1, 1, 1, 1), result);
        var settings = provider.GetRequiredService<IAdminSettingsStore>();
        Assert.Equal("Legacy instruction", await settings.GetAsync(AdminSettingKeys.SystemInstruction));
        Assert.Equal(sqlConnectionString, await settings.GetSecretAsync(AdminSettingKeys.SqlConnectionString));

        var syncStateStore = provider.GetRequiredService<ISyncStateStore>();
        Assert.Equal(73, await syncStateStore.GetLastChangeVersionAsync("Documents"));
        var urlState = await syncStateStore.GetUrlStateAsync("https://example.test/legacy.pdf");
        Assert.NotNull(urlState);
        Assert.Equal("\"etag-7\"", urlState.ETag);
        Assert.Equal("legacy-hash", urlState.ContentHash);

        var pendingCommands = await provider.GetRequiredService<IPendingCommandStore>().GetPendingAsync();
        var pendingCommand = Assert.Single(pendingCommands);
        Assert.Equal(PendingCommandType.ReingestFromScratch, pendingCommand.Type);
        Assert.Equal("legacy-payload", pendingCommand.Payload);
        await Assert.ThrowsAsync<InvalidOperationException>(() => importer.ImportAsync(sqlitePath));
    }

    private sealed class TemporaryDirectory : IDisposable
    {
        public string Path { get; } = Directory.CreateTempSubdirectory("localrag-state-import-").FullName;

        public void Dispose() => Directory.Delete(Path, recursive: true);
    }
}
