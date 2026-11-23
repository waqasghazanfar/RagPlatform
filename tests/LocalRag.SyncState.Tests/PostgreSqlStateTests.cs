using LocalRag.Shared;
using LocalRag.SyncState;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace LocalRag.SyncState.Tests;

public sealed class PostgreSqlStateTests(PostgreSqlFixture fixture) : IClassFixture<PostgreSqlFixture>
{
    [Fact]
    public async Task Initializer_AppliesPostgreSqlMigrationAndStoresDataProtectionKeys()
    {
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddSyncState(fixture.ConnectionString);

        await using var provider = services.BuildServiceProvider();
        await provider.GetRequiredService<IStateDatabaseInitializer>().InitializeAsync();

        var protector = provider.GetRequiredService<ISecretProtector>();
        const string secret = "read-only-connection-string";
        var encrypted = protector.Protect(secret);
        Assert.Equal(secret, protector.Unprotect(encrypted));

        var contextFactory = provider.GetRequiredService<IDbContextFactory<SyncStateDbContext>>();
        await using var db = await contextFactory.CreateDbContextAsync();
        var appliedMigrations = await db.Database.GetAppliedMigrationsAsync();
        Assert.NotEmpty(appliedMigrations);
        Assert.True(await db.DataProtectionKeys.AnyAsync());
    }

    [Fact]
    public async Task EfSyncStateStore_PersistsWatermarksAndUrlValidators()
    {
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddSyncState(fixture.ConnectionString);

        await using var provider = services.BuildServiceProvider();
        await provider.GetRequiredService<IStateDatabaseInitializer>().InitializeAsync();

        var store = provider.GetRequiredService<ISyncStateStore>();
        var table = $"Documents-{Guid.NewGuid():N}";
        var url = $"https://example.test/{Guid.NewGuid():N}";
        var timestamp = DateTimeOffset.UtcNow;
        await store.SetLastChangeVersionAsync(table, 42);
        await store.SetUrlStateAsync(new UrlSyncState
        {
            Url = url,
            ETag = "\"version-1\"",
            LastModifiedUtc = timestamp.AddMinutes(-1),
            ContentHash = "hash-1",
            LastCheckedUtc = timestamp,
            LastSyncedUtc = timestamp,
        });

        Assert.Equal(42L, await store.GetLastChangeVersionAsync(table));
        var savedUrlState = await store.GetUrlStateAsync(url);
        Assert.NotNull(savedUrlState);
        Assert.Equal("\"version-1\"", savedUrlState.ETag);
        Assert.Equal(timestamp.AddTicks(-(timestamp.Ticks % 10)), savedUrlState.LastCheckedUtc);
        var lastModified = timestamp.AddMinutes(-1);
        Assert.Equal(lastModified.AddTicks(-(lastModified.Ticks % 10)), savedUrlState.LastModifiedUtc);

        var settings = provider.GetRequiredService<IAdminSettingsStore>();
        var cacheKey = $"cache-test-{Guid.NewGuid():N}";
        await settings.SetAsync(cacheKey, "before");
        Assert.Equal("before", await settings.GetAsync(cacheKey));
        await settings.SetAsync(cacheKey, "after");
        Assert.Equal("after", await settings.GetAsync(cacheKey));
    }

    [Fact]
    public async Task DocumentStatusStore_CountsTrackedStatusesAcrossTransitions()
    {
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddSyncState(fixture.ConnectionString);
        await using var provider = services.BuildServiceProvider();
        await provider.GetRequiredService<IStateDatabaseInitializer>().InitializeAsync();
        var statuses = provider.GetRequiredService<IDocumentIngestionStatusStore>();
        var table = $"Counts-{Guid.NewGuid():N}";
        var before = await statuses.GetCountsAsync();

        try
        {
            await statuses.MarkIndexedAsync(table, "indexed", "1");
            await statuses.RecordFailureAsync(table, "failed", "1", "failure", 2);
            await statuses.RecordFailureAsync(table, "dead", "1", "failure", 1);
            var counts = await statuses.GetCountsAsync();
            Assert.Equal(before.IndexedCount + 1, counts.IndexedCount);
            Assert.Equal(before.FailedCount + 1, counts.FailedCount);
            Assert.Equal(before.DeadLetteredCount + 1, counts.DeadLetteredCount);

            Assert.True(await statuses.RetryAsync(table, "dead"));
            await statuses.DeleteAsync(table, "indexed");
            counts = await statuses.GetCountsAsync();
            Assert.Equal(before.IndexedCount, counts.IndexedCount);
            Assert.Equal(before.FailedCount + 2, counts.FailedCount);
            Assert.Equal(before.DeadLetteredCount, counts.DeadLetteredCount);
        }
        finally
        {
            await statuses.DeleteAsync(table, "indexed");
            await statuses.DeleteAsync(table, "failed");
            await statuses.DeleteAsync(table, "dead");
        }
    }

    [Fact]
    public async Task DocumentStatusStore_DeadLettersAfterLimitAndAllowsManualRetry()
    {
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddSyncState(fixture.ConnectionString);

        await using var provider = services.BuildServiceProvider();
        await provider.GetRequiredService<IStateDatabaseInitializer>().InitializeAsync();
        var statuses = provider.GetRequiredService<IDocumentIngestionStatusStore>();
        var table = $"Documents-{Guid.NewGuid():N}";
        const string key = "poison-document";

        var firstFailure = await statuses.RecordFailureAsync(table, key, "version-1", "Invalid PDF", 2);
        Assert.Equal(DocumentIngestionStatusCode.Failed, firstFailure.Status);
        Assert.Equal(1, firstFailure.Attempts);
        Assert.Single(await statuses.GetRetryableFailuresAsync(table, 2, 10));

        var finalFailure = await statuses.RecordFailureAsync(table, key, "version-1", "Invalid PDF", 2);
        Assert.Equal(DocumentIngestionStatusCode.DeadLettered, finalFailure.Status);
        Assert.Empty(await statuses.GetRetryableFailuresAsync(table, 2, 10));
        Assert.Single(await statuses.GetFailuresAsync());

        Assert.True(await statuses.RetryAsync(table, key));
        Assert.Single(await statuses.GetRetryableFailuresAsync(table, 2, 10));
        await statuses.MarkIndexedAsync(table, key, "version-2");
        Assert.Empty(await statuses.GetFailuresAsync());
    }

    [Fact]
    public async Task ConversationStore_PersistsMessagesAndCitationsAndEnforcesUserScope()
    {
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddSyncState(fixture.ConnectionString);

        await using var provider = services.BuildServiceProvider();
        await provider.GetRequiredService<IStateDatabaseInitializer>().InitializeAsync();
        var conversations = provider.GetRequiredService<IConversationStore>();
        const string userId = "conversation-test-user";
        var id = await conversations.CreateAsync(userId, "Persisted chat");
        await conversations.AppendMessageAsync(id, userId, ChatRole.User, "Question");
        var citation = new Citation
        {
            SourceType = CitationSourceType.Document,
            Label = "Policy.pdf, page 2",
            Reference = "document-42",
        };
        await conversations.AppendMessageAsync(
            id,
            userId,
            ChatRole.Assistant,
            "Answer",
            [citation],
            tokenCount: 17);

        var loaded = await conversations.GetAsync(id, userId);
        Assert.NotNull(loaded);
        Assert.Equal("Persisted chat", loaded.Title);
        Assert.Collection(
            loaded.Messages,
            message =>
            {
                Assert.Equal(ChatRole.User, message.Role);
                Assert.Equal("Question", message.Content);
                Assert.Empty(message.Citations);
            },
            message =>
            {
                Assert.Equal(ChatRole.Assistant, message.Role);
                Assert.Equal("Answer", message.Content);
                Assert.Equal(17, message.TokenCount);
                Assert.Equal(citation.Label, Assert.Single(message.Citations).Label);
            });
        Assert.Null(await conversations.GetAsync(id, "another-user"));
        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            conversations.AppendMessageAsync(id, "another-user", ChatRole.User, "Unauthorized"));

        var replicaServices = new ServiceCollection();
        replicaServices.AddLogging();
        replicaServices.AddSyncState(fixture.ConnectionString);
        await using var replicaProvider = replicaServices.BuildServiceProvider();
        await replicaProvider.GetRequiredService<IStateDatabaseInitializer>().InitializeAsync();
        var resumed = await replicaProvider.GetRequiredService<IConversationStore>().GetAsync(id, userId);
        Assert.NotNull(resumed);
        Assert.Equal(2, resumed.Messages.Count);
        Assert.Equal("Answer", resumed.Messages[1].Content);

        Assert.Equal(1, await conversations.DeleteExpiredAsync(DateTimeOffset.UtcNow.AddSeconds(1)));
        Assert.Null(await conversations.GetAsync(id, userId));
    }

    [Fact]
    public async Task DetectionStore_EnqueuesWorkAndAdvancesWatermarkTogether()
    {
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddSyncState(fixture.ConnectionString);

        await using var provider = services.BuildServiceProvider();
        await provider.GetRequiredService<IStateDatabaseInitializer>().InitializeAsync();
        await using var store = await provider.GetRequiredService<IIngestionDetectorLock>().TryAcquireAsync();
        Assert.NotNull(store);
        var table = $"Documents-{Guid.NewGuid():N}";
        var key = $"document-{Guid.NewGuid():N}";

        await store.EnqueueBatchAndSetWatermarkAsync(
            [new DetectedIngestionWorkItem(table, key, "42", IngestionWorkOperation.Upsert)],
            table,
            42);

        var contextFactory = provider.GetRequiredService<IDbContextFactory<SyncStateDbContext>>();
        await using var db = await contextFactory.CreateDbContextAsync();
        var work = await db.IngestionWorkItems.SingleAsync(item => item.MappingId == table && item.SourceKey == key);
        var state = await db.TableSyncStates.SingleAsync(item => item.TableName == table);
        Assert.Equal("42", work.SourceVersion);
        Assert.Equal(IngestionWorkItemStatus.Pending, work.Status);
        Assert.Equal(42, state.LastChangeVersion);

        var failedTable = $"Documents-{Guid.NewGuid():N}";
        await Assert.ThrowsAsync<ArgumentOutOfRangeException>(() => store.EnqueueBatchAndSetWatermarkAsync(
            [
                new DetectedIngestionWorkItem(failedTable, "valid-before-failure", "5", IngestionWorkOperation.Upsert),
                new DetectedIngestionWorkItem(failedTable, "invalid-operation", "5", (IngestionWorkOperation)999),
            ],
            failedTable,
            5));
        Assert.False(await db.IngestionWorkItems.AnyAsync(item => item.MappingId == failedTable));
        Assert.False(await db.TableSyncStates.AnyAsync(item => item.TableName == failedTable));
    }

    [Fact]
    public async Task DetectorLock_AllowsOnlyOneConnectionAndReleasesForNextLeader()
    {
        var firstServices = new ServiceCollection();
        firstServices.AddLogging();
        firstServices.AddSyncState(fixture.ConnectionString);
        await using var firstProvider = firstServices.BuildServiceProvider();
        await firstProvider.GetRequiredService<IStateDatabaseInitializer>().InitializeAsync();

        var secondServices = new ServiceCollection();
        secondServices.AddLogging();
        secondServices.AddSyncState(fixture.ConnectionString);
        await using var secondProvider = secondServices.BuildServiceProvider();
        var firstLock = firstProvider.GetRequiredService<IIngestionDetectorLock>();
        var secondLock = secondProvider.GetRequiredService<IIngestionDetectorLock>();

        await using (var firstLease = await firstLock.TryAcquireAsync())
        {
            Assert.NotNull(firstLease);
            Assert.Null(await secondLock.TryAcquireAsync());
        }

        await using var secondLease = await secondLock.TryAcquireAsync();
        Assert.NotNull(secondLease);
    }
}
