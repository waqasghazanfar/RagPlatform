using LocalRag.Shared;
using LocalRag.SyncState;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace LocalRag.SyncState.Tests;

public sealed class PostgreSqlStateTests(PostgreSqlFixture fixture) : IClassFixture<PostgreSqlFixture>
{
    [Fact]
    public async Task SqlRecordFileStates_AreIndependentBoundedAndGenerationScoped()
    {
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddSyncState(fixture.ConnectionString);
        await using var provider = services.BuildServiceProvider();
        await provider.GetRequiredService<IStateDatabaseInitializer>().InitializeAsync();
        var store = provider.GetRequiredService<ISqlRecordFileStateStore>();
        var generations = provider.GetRequiredService<IIndexGenerationStore>();
        var generationContext = provider.GetRequiredService<IndexGenerationContext>();
        var state = provider.GetRequiredService<ISyncStateStore>();
        var table = $"Parts-{Guid.NewGuid():N}";
        var now = DateTimeOffset.UtcNow;
        var generation = await generations.GetCurrentAsync();

        SqlRecordFileState Part(string row, string part, DateTimeOffset? checkedAt) => new()
        {
            MappingScope = "mapping",
            TableName = table,
            RowKey = row,
            PartKey = part,
            Url = $"https://example.test/{part}",
            LastCheckedUtc = checkedAt,
            LastSyncedUtc = now,
            ContentHash = part,
            ContextHash = "original-context",
        };

        using (generationContext.Enter(generation))
        {
            await store.SaveAsync(Part("row", "first", now.AddHours(-3)));
            await store.SaveAsync(Part("row", "second", now.AddHours(-2)));
            await store.SaveAsync(Part("other", "first", now.AddHours(-1)));
            await store.SaveAsync(Part("never", "first", null));
            await store.SaveAsync(Part("row:part", "one", now));
            await store.SaveAsync(Part("row", "part:one", now));
            Assert.Equal(["never", "row"], await store.GetDueRecordKeysAsync("mapping", table, now, 3));
            Assert.NotNull(await store.GetAsync("mapping", table, "row:part", "one"));
            Assert.NotNull(await store.GetAsync("mapping", table, "row", "part:one"));
            Assert.Empty(await store.GetDueRecordKeysAsync("different-mapping", table, now, 10));
            await Assert.ThrowsAsync<ArgumentOutOfRangeException>(
                () => store.GetDueRecordKeysAsync("mapping", table, now, 0));
            Assert.Equal("second", (await store.GetAsync("mapping", table, "row", "second"))?.ContentHash);

            var updated = Part("row", "first", now);
            updated.ContextHash = "new-context";
            await store.SaveAsync(updated);
            Assert.Equal("new-context", (await store.GetAsync("mapping", table, "row", "first"))?.ContextHash);
            Assert.Equal("original-context", (await store.GetAsync("mapping", table, "row", "second"))?.ContextHash);

            await store.DeletePartAsync("mapping", table, "row", "first");
            Assert.Null(await store.GetAsync("mapping", table, "row", "first"));
            Assert.NotNull(await store.GetAsync("mapping", table, "row", "second"));
            await store.DeleteRecordAsync("mapping", table, "row");
            Assert.Null(await store.GetAsync("mapping", table, "row", "second"));
            Assert.NotNull(await store.GetAsync("mapping", table, "other", "first"));
        }

        var next = await generations.AdvanceAsync(generation);
        using (generationContext.Enter(next))
        {
            Assert.Null(await store.GetAsync("mapping", table, "other", "first"));
            Assert.Empty(await store.GetDueRecordKeysAsync("mapping", table, now, 10));
        }

        await state.ClearAllAsync();
        using (generationContext.Enter(generation))
        {
            Assert.Null(await store.GetAsync("mapping", table, "other", "first"));
            await store.SaveAsync(Part("late", "first", now));
        }

        using (generationContext.Enter(next))
        {
            Assert.Null(await store.GetAsync("mapping", table, "late", "first"));
        }
    }

    [Fact]
    public async Task IndexGeneration_AdvancesAtomicallyAndRejectsStaleWriters()
    {
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddSyncState(fixture.ConnectionString);
        await using var provider = services.BuildServiceProvider();
        await provider.GetRequiredService<IStateDatabaseInitializer>().InitializeAsync();
        var generations = provider.GetRequiredService<IIndexGenerationStore>();
        var current = await generations.GetCurrentAsync();

        Assert.Equal(current + 1, await generations.AdvanceAsync(current));
        await Assert.ThrowsAsync<InvalidOperationException>(() => generations.AdvanceAsync(current));
    }

    [Fact]
    public async Task StaleGeneration_CannotExposeQueueOrRecordStateAfterReset()
    {
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddSyncState(fixture.ConnectionString);
        await using var provider = services.BuildServiceProvider();
        await provider.GetRequiredService<IStateDatabaseInitializer>().InitializeAsync();
        var generations = provider.GetRequiredService<IIndexGenerationStore>();
        var generationContext = provider.GetRequiredService<IndexGenerationContext>();
        var statuses = provider.GetRequiredService<IDocumentIngestionStatusStore>();
        var scans = provider.GetRequiredService<ISqlRecordScanStore>();
        var keyless = provider.GetRequiredService<ISqlKeylessRecordStore>();
        var queue = provider.GetRequiredService<IIngestionQueue>();
        var syncState = provider.GetRequiredService<ISyncStateStore>();
        var current = await generations.GetCurrentAsync();
        var table = $"Generation-{Guid.NewGuid():N}";

        using (generationContext.Enter(current))
        {
            await statuses.MarkIndexedAsync(table, "row", "same-content");
            await keyless.SaveAsync(table, "hash", "{\"value\":\"stale\"}", Guid.NewGuid());
            await queue.EnqueueAsync(table, "row", "old", IngestionWorkOperation.Upsert);
        }

        var next = await generations.AdvanceAsync(current);
        await syncState.ClearAllAsync();

        using (generationContext.Enter(current))
        {
            await statuses.MarkIndexedAsync(table, "row", "same-content");
            await keyless.SaveAsync(table, "hash", "{\"value\":\"stale\"}", Guid.NewGuid());
            await queue.EnqueueAsync(table, "row", "late", IngestionWorkOperation.Upsert);
        }

        using (generationContext.Enter(next))
        {
            Assert.Null(await scans.GetIndexedVersionAsync(table, "row"));
            Assert.Null(await keyless.GetAsync(table, "hash"));
            Assert.Empty(await queue.ClaimAsync(10, TimeSpan.FromMinutes(1)));
        }
    }

    [Fact]
    public async Task LifecycleLock_ExcludesResetsWhileWorkRunsAndExcludesWorkDuringReset()
    {
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddSyncState(fixture.ConnectionString);
        await using var provider = services.BuildServiceProvider();
        var lifecycle = provider.GetRequiredService<IIngestionLifecycleLock>();
        await using (var first = await lifecycle.TryAcquireWorkAsync())
        await using (var second = await lifecycle.TryAcquireWorkAsync())
        {
            Assert.NotNull(first);
            Assert.NotNull(second);
            Assert.Null(await lifecycle.TryAcquireResetAsync());
        }

        await using (var reset = await lifecycle.TryAcquireResetAsync())
        {
            Assert.NotNull(reset);
            Assert.Null(await lifecycle.TryAcquireWorkAsync());
            Assert.Null(await lifecycle.TryAcquireResetAsync());
        }

        await using var after = await lifecycle.TryAcquireWorkAsync();
        Assert.NotNull(after);
    }

    [Fact]
    public async Task KeylessRecords_TrackScansRejectCollisionsAndClearOnReset()
    {
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddSyncState(fixture.ConnectionString);
        await using var provider = services.BuildServiceProvider();
        await provider.GetRequiredService<IStateDatabaseInitializer>().InitializeAsync();
        var store = provider.GetRequiredService<ISqlKeylessRecordStore>();
        var state = provider.GetRequiredService<ISyncStateStore>();
        var table = $"Keyless-{Guid.NewGuid():N}";
        var first = Guid.NewGuid();
        var next = Guid.NewGuid();
        await store.SaveAsync(table, "a", "{\"v\":\"one\"}", first);
        await store.SaveAsync(table, "b", "{\"v\":\"two\"}", first);
        await store.SaveAsync(table, "a", "{\"v\":\"one\"}", next);

        Assert.Equal("{\"v\":\"one\"}", await store.GetAsync(table, "a"));
        Assert.Equal(["b"], await store.GetMissingKeysAsync(table, next, null, 2));
        await Assert.ThrowsAsync<InvalidOperationException>(() => store.SaveAsync(table, "a", "different", next));
        await store.RemoveMissingAsync(table, next, ["a", "b"]);
        Assert.NotNull(await store.GetAsync(table, "a"));
        Assert.Null(await store.GetAsync(table, "b"));

        await state.ClearAllAsync();
        Assert.Null(await store.GetAsync(table, "a"));
    }

    [Fact]
    public async Task SqlRecordScanStore_PagesTrackedKeysAndReturnsOnlyIndexedVersions()
    {
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddSyncState(fixture.ConnectionString);
        await using var provider = services.BuildServiceProvider();
        await provider.GetRequiredService<IStateDatabaseInitializer>().InitializeAsync();
        var statuses = provider.GetRequiredService<IDocumentIngestionStatusStore>();
        var scans = provider.GetRequiredService<ISqlRecordScanStore>();
        var table = $"Scan-{Guid.NewGuid():N}";
        try
        {
            await statuses.MarkIndexedAsync(table, "b", "hash-b");
            await statuses.MarkIndexedAsync(table, "a", "hash-a");
            await statuses.RecordFailureAsync(table, "c", "bad", "failed", 1);
            Assert.Equal(["a", "b"], await scans.GetKnownKeysAsync(table, null, 2));
            Assert.Equal(["c"], await scans.GetKnownKeysAsync(table, "b", 2));
            Assert.Equal("hash-a", await scans.GetIndexedVersionAsync(table, "a"));
            Assert.Null(await scans.GetIndexedVersionAsync(table, "c"));
        }
        finally
        {
            await statuses.DeleteAsync(table, "a");
            await statuses.DeleteAsync(table, "b");
            await statuses.DeleteAsync(table, "c");
        }
    }

    [Fact]
    public async Task ClearAll_RemovesPendingQueueAlongWithCheckpoints()
    {
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddSyncState(fixture.ConnectionString);
        await using var provider = services.BuildServiceProvider();
        await provider.GetRequiredService<IStateDatabaseInitializer>().InitializeAsync();
        var state = provider.GetRequiredService<ISyncStateStore>();
        var queue = provider.GetRequiredService<IIngestionQueue>();
        var table = $"Reset-{Guid.NewGuid():N}";
        await state.SetLastChangeVersionAsync(table, 42);
        await queue.EnqueueAsync(table, "key", "1", IngestionWorkOperation.Upsert);

        await state.ClearAllAsync();

        Assert.Null(await state.GetLastChangeVersionAsync(table));
        Assert.Equal(0, (await queue.GetMetricsAsync()).PendingCount);
    }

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
    public async Task EfSyncStateStore_TracksMissingFilesAndListsRowsDueForRecheck()
    {
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddSyncState(fixture.ConnectionString);
        await using var provider = services.BuildServiceProvider();
        await provider.GetRequiredService<IStateDatabaseInitializer>().InitializeAsync();
        var store = provider.GetRequiredService<ISyncStateStore>();
        var scope = $"mapping:{Guid.NewGuid():N}";
        var now = DateTimeOffset.UtcNow;
        UrlRowSyncState Row(string key, DateTimeOffset checkedUtc, string rowScope, int missing = 0) => new()
        {
            MappingScope = rowScope,
            TableName = "CaseFiles",
            RowKey = key,
            Url = $"https://legacy.example/files/{key}.pdf",
            LastCheckedUtc = checkedUtc,
            LastSyncedUtc = checkedUtc,
            ConsecutiveMissingCount = missing,
        };
        await store.SetUrlRowStateAsync(Row("oldest", now.AddDays(-3), scope, missing: 1));
        await store.SetUrlRowStateAsync(Row("older", now.AddDays(-2), scope));
        await store.SetUrlRowStateAsync(Row("stale-but-capped", now.AddHours(-30), scope));
        await store.SetUrlRowStateAsync(Row("fresh", now, scope));
        await store.SetUrlRowStateAsync(Row("other-mapping", now.AddDays(-5), $"mapping:{Guid.NewGuid():N}"));
        var updated = Row("older", now.AddDays(-2), scope, missing: 2);
        await store.SetUrlRowStateAsync(updated);

        var due = await store.GetUrlRowKeysCheckedBeforeAsync(scope, "CaseFiles", now.AddDays(-1), maxCount: 2);

        Assert.Equal(["oldest", "older"], due);
        Assert.Equal(2, (await store.GetUrlRowStateAsync(scope, "CaseFiles", "older"))!.ConsecutiveMissingCount);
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
