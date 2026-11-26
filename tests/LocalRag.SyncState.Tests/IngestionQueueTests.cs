using LocalRag.SyncState;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;
using Xunit;

namespace LocalRag.SyncState.Tests;

public sealed class IngestionQueueTests(PostgreSqlFixture fixture) : IClassFixture<PostgreSqlFixture>
{
    [Fact]
    public async Task DetectorLock_AllowsOnlyOneHolderAndTransfersAfterRelease()
    {
        await using var provider = await CreateProviderAsync();
        var detectorLock = provider.GetRequiredService<IIngestionDetectorLock>();
        var first = await detectorLock.TryAcquireAsync();
        Assert.NotNull(first);
        try
        {
            Assert.Null(await detectorLock.TryAcquireAsync());
        }
        finally
        {
            await first.DisposeAsync();
        }

        var successor = await detectorLock.TryAcquireAsync();
        Assert.NotNull(successor);
        try
        {
            var stale = new[] { new DetectedIngestionWorkItem("disposed-test", "key", "1", IngestionWorkOperation.Upsert) };
            await Assert.ThrowsAsync<ObjectDisposedException>(() => first.EnqueueBatchAsync(stale));
            await Assert.ThrowsAsync<ObjectDisposedException>(() => first.EnqueueBatchAndSetWatermarkAsync(stale, "disposed-test", 1));
        }
        finally
        {
            await successor.DisposeAsync();
        }
    }

    [Fact]
    public async Task DetectorLock_ReleasesWhenHoldingDatabaseSessionTerminates()
    {
        var applicationName = $"detector-crash-test-{Guid.NewGuid():N}";
        var connectionString = new NpgsqlConnectionStringBuilder(fixture.ConnectionString)
        {
            ApplicationName = applicationName,
            Pooling = false,
        }.ConnectionString;
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddSyncState(connectionString);
        await using var provider = services.BuildServiceProvider();
        await provider.GetRequiredService<IStateDatabaseInitializer>().InitializeAsync();
        var detectorLock = provider.GetRequiredService<IIngestionDetectorLock>();
        var first = await detectorLock.TryAcquireAsync();
        Assert.NotNull(first);
        var mapping = $"fencing-{Guid.NewGuid():N}";
        var terminated = false;
        try
        {
            Assert.Null(await detectorLock.TryAcquireAsync());
            await using var observer = new NpgsqlConnection(fixture.ConnectionString);
            await observer.OpenAsync();
            await using var command = observer.CreateCommand();
            command.CommandText = """
                SELECT a.pid FROM pg_stat_activity a
                JOIN pg_locks l ON l.pid = a.pid
                WHERE a.application_name = @applicationName
                  AND l.locktype = 'advisory' AND l.granted AND l.objsubid = 1
                  AND l.classid::bigint = (@lockId >> 32)
                  AND l.objid::bigint = (@lockId & 4294967295::bigint)
                  AND l.database = (SELECT oid FROM pg_database WHERE datname = current_database())
                """;
            command.Parameters.AddWithValue("applicationName", applicationName);
            command.Parameters.AddWithValue("lockId", 0x4C6F63616C526167L);
            var pid = Assert.IsType<int>(await command.ExecuteScalarAsync());
            command.Parameters.Clear();
            command.CommandText = "SELECT pg_terminate_backend(@pid, 5000)";
            command.Parameters.AddWithValue("pid", pid);
            terminated = Assert.IsType<bool>(await command.ExecuteScalarAsync());
            Assert.True(terminated);

            var successor = await detectorLock.TryAcquireAsync();
            Assert.NotNull(successor);
            await using (successor)
            {
                Assert.Null(await detectorLock.TryAcquireAsync());
                await successor.EnqueueBatchAndSetWatermarkAsync(
                    [new DetectedIngestionWorkItem(mapping, "key", "new", IngestionWorkOperation.Delete)], mapping, 20);
                var stale = new[] { new DetectedIngestionWorkItem(mapping, "key", "old", IngestionWorkOperation.Upsert) };
                var batchError = await Record.ExceptionAsync(() => first.EnqueueBatchAsync(stale));
                Assert.True(batchError is NpgsqlException or InvalidOperationException, $"Unexpected error: {batchError}");
                var finalError = await Record.ExceptionAsync(() => first.EnqueueBatchAndSetWatermarkAsync(stale, mapping, 21));
                Assert.True(finalError is NpgsqlException or InvalidOperationException, $"Unexpected error: {finalError}");
                var factory = provider.GetRequiredService<IDbContextFactory<SyncStateDbContext>>();
                await using var db = await factory.CreateDbContextAsync();
                var work = await db.IngestionWorkItems.SingleAsync(item => item.MappingId == mapping);
                Assert.Equal("new", work.SourceVersion);
                Assert.Equal(IngestionWorkOperation.Delete, work.Operation);
                Assert.Equal(20, (await db.TableSyncStates.SingleAsync(item => item.TableName == mapping)).LastChangeVersion);
            }
        }
        finally
        {
            if (terminated)
            {
                var error = await Record.ExceptionAsync(() => first.DisposeAsync().AsTask());
                Assert.True(error is NpgsqlException or InvalidOperationException, $"Unexpected error: {error}");
            }
            else
            {
                await first.DisposeAsync();
            }
            var factory = provider.GetRequiredService<IDbContextFactory<SyncStateDbContext>>();
            await using var db = await factory.CreateDbContextAsync();
            await db.IngestionWorkItems.Where(item => item.MappingId == mapping).ExecuteDeleteAsync();
            await db.TableSyncStates.Where(item => item.TableName == mapping).ExecuteDeleteAsync();
        }
    }

    [Fact]
    public async Task DetectionBatch_SessionTerminationBeforeCommitRollsBackAndCanBeReplayed()
    {
        var applicationName = $"detector-interrupt-{Guid.NewGuid():N}";
        var connectionString = new NpgsqlConnectionStringBuilder(fixture.ConnectionString)
        {
            ApplicationName = applicationName,
            Pooling = false,
        }.ConnectionString;
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddSyncState(connectionString);
        await using var provider = services.BuildServiceProvider();
        await provider.GetRequiredService<IStateDatabaseInitializer>().InitializeAsync();
        var detectorLock = provider.GetRequiredService<IIngestionDetectorLock>();
        var sync = provider.GetRequiredService<ISyncStateStore>();
        var queue = provider.GetRequiredService<IIngestionQueue>();
        var factory = provider.GetRequiredService<IDbContextFactory<SyncStateDbContext>>();
        await using var db = await factory.CreateDbContextAsync();
        var mapping = $"interrupt-{Guid.NewGuid():N}";
        await sync.SetLastChangeVersionAsync(mapping, 10);
        await queue.EnqueueAsync(mapping, "existing", "old", IngestionWorkOperation.Upsert);
        var first = await detectorLock.TryAcquireAsync();
        Assert.NotNull(first);
        await using var blocker = new NpgsqlConnection(fixture.ConnectionString);
        await blocker.OpenAsync();
        await using var transaction = await blocker.BeginTransactionAsync();
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(20));
        Task? write = null;
        var terminated = false;
        var blockerReleased = false;
        try
        {
            await using var rowLock = new NpgsqlCommand("SELECT 1 FROM \"TableSyncStates\" WHERE \"TableName\" = @table FOR UPDATE", blocker, transaction);
            rowLock.Parameters.AddWithValue("table", mapping);
            Assert.Equal(1, await rowLock.ExecuteScalarAsync(timeout.Token));
            var batch = new[]
            {
                new DetectedIngestionWorkItem(mapping, "existing", "new", IngestionWorkOperation.Delete),
                new DetectedIngestionWorkItem(mapping, "new", "new", IngestionWorkOperation.Upsert),
            };
            write = first.EnqueueBatchAndSetWatermarkAsync(batch, mapping, 20, timeout.Token);

            await using var observer = new NpgsqlConnection(fixture.ConnectionString);
            await observer.OpenAsync(timeout.Token);
            await using var command = observer.CreateCommand();
            command.CommandText = """
                SELECT pid FROM pg_stat_activity
                WHERE application_name = @applicationName AND wait_event_type = 'Lock'
                  AND @blockerPid = ANY(pg_blocking_pids(pid))
                  AND query LIKE '%INSERT INTO "TableSyncStates"%'
                """;
            command.Parameters.AddWithValue("applicationName", applicationName);
            command.Parameters.AddWithValue("blockerPid", blocker.ProcessID);
            object? result;
            while ((result = await command.ExecuteScalarAsync(timeout.Token)) is null)
            {
                if (write.IsCompleted)
                {
                    await write;
                    throw new InvalidOperationException("Detector write completed before the watermark was blocked.");
                }
                await Task.Delay(25, timeout.Token);
            }

            var pid = Assert.IsType<int>(result);
            command.Parameters.Clear();
            command.CommandText = "SELECT pg_terminate_backend(@pid, 5000)";
            command.Parameters.AddWithValue("pid", pid);
            terminated = Assert.IsType<bool>(await command.ExecuteScalarAsync(timeout.Token));
            Assert.True(terminated);
            var error = await Record.ExceptionAsync(() => write);
            Assert.IsAssignableFrom<NpgsqlException>(error);
            await transaction.RollbackAsync(timeout.Token);
            blockerReleased = true;

            Assert.Equal(10, await sync.GetLastChangeVersionAsync(mapping));
            var rolledBack = await db.IngestionWorkItems.AsNoTracking().Where(item => item.MappingId == mapping).ToListAsync();
            var original = Assert.Single(rolledBack);
            Assert.Equal("old", original.SourceVersion);
            Assert.Equal(IngestionWorkOperation.Upsert, original.Operation);

            await using var successor = await detectorLock.TryAcquireAsync(timeout.Token);
            Assert.NotNull(successor);
            await successor.EnqueueBatchAndSetWatermarkAsync(batch, mapping, 20, timeout.Token);
            Assert.Equal(20, await sync.GetLastChangeVersionAsync(mapping));
            var committed = await db.IngestionWorkItems.AsNoTracking().Where(item => item.MappingId == mapping).OrderBy(item => item.SourceKey).ToListAsync();
            Assert.Equal(new[] { "existing", "new" }, committed.Select(item => item.SourceKey));
            Assert.Equal("new", committed[0].SourceVersion);
            Assert.Equal(IngestionWorkOperation.Delete, committed[0].Operation);
            Assert.Equal("new", committed[1].SourceVersion);
            Assert.Equal(IngestionWorkOperation.Upsert, committed[1].Operation);
            Assert.All(committed, item => Assert.Equal(IngestionWorkItemStatus.Pending, item.Status));
        }
        finally
        {
            timeout.Cancel();
            if (!blockerReleased)
            {
                await transaction.RollbackAsync();
            }
            if (write is not null)
            {
                await Record.ExceptionAsync(() => write);
            }
            var disposeError = await Record.ExceptionAsync(() => first.DisposeAsync().AsTask());
            if (!terminated && disposeError is not null)
            {
                throw new InvalidOperationException("Failed to release the detector lease.", disposeError);
            }
            await db.IngestionWorkItems.Where(item => item.MappingId == mapping).ExecuteDeleteAsync();
            await db.TableSyncStates.Where(item => item.TableName == mapping).ExecuteDeleteAsync();
        }
    }

    [Fact]
    public async Task DetectionBatch_RollsBackQueueChangesWhenWatermarkWriteFails()
    {
        await using var provider = await CreateProviderAsync();
        await using var detector = await provider.GetRequiredService<IIngestionDetectorLock>().TryAcquireAsync();
        Assert.NotNull(detector);
        var sync = provider.GetRequiredService<ISyncStateStore>();
        var queue = provider.GetRequiredService<IIngestionQueue>();
        var contextFactory = provider.GetRequiredService<IDbContextFactory<SyncStateDbContext>>();
        await using var db = await contextFactory.CreateDbContextAsync();
        var mapping = $"atomic-{Guid.NewGuid():N}";
        await sync.SetLastChangeVersionAsync(mapping, 10);
        await queue.EnqueueAsync(mapping, "existing", "old", IngestionWorkOperation.Upsert);
        await db.Database.ExecuteSqlRawAsync("ALTER TABLE \"TableSyncStates\" ADD CONSTRAINT \"test_reject_watermark\" CHECK (\"LastChangeVersion\" <> 999999) NOT VALID");
        try
        {
            var batch = new[]
            {
                new DetectedIngestionWorkItem(mapping, "existing", "new", IngestionWorkOperation.Delete),
                new DetectedIngestionWorkItem(mapping, "new", "new", IngestionWorkOperation.Upsert),
            };
            var exception = await Assert.ThrowsAsync<PostgresException>(() => detector.EnqueueBatchAndSetWatermarkAsync(batch, mapping, 999999));
            Assert.Equal(PostgresErrorCodes.CheckViolation, exception.SqlState);
            Assert.Equal(10, await sync.GetLastChangeVersionAsync(mapping));
            var rolledBack = await db.IngestionWorkItems.AsNoTracking().Where(item => item.MappingId == mapping).ToListAsync();
            var original = Assert.Single(rolledBack);
            Assert.Equal("old", original.SourceVersion);
            Assert.Equal(IngestionWorkOperation.Upsert, original.Operation);

            await db.Database.ExecuteSqlRawAsync("ALTER TABLE \"TableSyncStates\" DROP CONSTRAINT \"test_reject_watermark\"");
            await detector.EnqueueBatchAndSetWatermarkAsync(batch, mapping, 20);
            await detector.EnqueueBatchAndSetWatermarkAsync([], mapping, 15);
            Assert.Equal(20, await sync.GetLastChangeVersionAsync(mapping));
            var committed = await db.IngestionWorkItems.AsNoTracking().Where(item => item.MappingId == mapping).OrderBy(item => item.SourceKey).ToListAsync();
            Assert.Equal(new[] { "existing", "new" }, committed.Select(item => item.SourceKey));
            Assert.Equal("new", committed[0].SourceVersion);
            Assert.Equal(IngestionWorkOperation.Delete, committed[0].Operation);
        }
        finally
        {
            await db.Database.ExecuteSqlRawAsync("ALTER TABLE \"TableSyncStates\" DROP CONSTRAINT IF EXISTS \"test_reject_watermark\"");
            await db.IngestionWorkItems.Where(item => item.MappingId == mapping).ExecuteDeleteAsync();
            await db.TableSyncStates.Where(item => item.TableName == mapping).ExecuteDeleteAsync();
        }
    }

    [Fact]
    public async Task EnqueueAsync_CoalescesPendingWorkAndClaimsOnlyOnce()
    {
        await using var provider = await CreateProviderAsync();
        var queue = provider.GetRequiredService<IIngestionQueue>();
        var mappingId = $"mapping-{Guid.NewGuid():N}";
        var sourceKey = $"source-{Guid.NewGuid():N}";
        await queue.EnqueueAsync(mappingId, sourceKey, "version-1", IngestionWorkOperation.Upsert);
        await queue.EnqueueAsync(mappingId, sourceKey, "version-2", IngestionWorkOperation.Delete);

        var claim = Assert.Single(await queue.ClaimAsync(10, TimeSpan.FromMinutes(1)));
        Assert.Equal("version-2", claim.SourceVersion);
        Assert.Equal(IngestionWorkOperation.Delete, claim.Operation);
        Assert.Equal(1, claim.Attempts);
        Assert.Empty(await queue.ClaimAsync(10, TimeSpan.FromMinutes(1)));
        Assert.True(await queue.CompleteAsync(claim.Id, claim.ClaimToken!.Value));
        Assert.False(await queue.CompleteAsync(claim.Id, claim.ClaimToken.Value));
    }

    [Fact]
    public async Task ClaimAsync_UsesSkipLockedSoProcessorsDoNotClaimTheSameWork()
    {
        await using var provider = await CreateProviderAsync();
        var queue = provider.GetRequiredService<IIngestionQueue>();
        await queue.EnqueueAsync(
            $"mapping-{Guid.NewGuid():N}",
            $"source-{Guid.NewGuid():N}",
            "version-1",
            IngestionWorkOperation.Upsert);

        var claims = await Task.WhenAll(
            queue.ClaimAsync(1, TimeSpan.FromMinutes(1)),
            queue.ClaimAsync(1, TimeSpan.FromMinutes(1)));

        Assert.Equal(1, claims.Sum(batch => batch.Count));
    }

    [Fact]
    public async Task ClaimAsync_ReclaimsExpiredLeaseAndRejectsStaleClaimToken()
    {
        await using var provider = await CreateProviderAsync();
        var queue = provider.GetRequiredService<IIngestionQueue>();
        await queue.EnqueueAsync(
            $"mapping-{Guid.NewGuid():N}",
            $"source-{Guid.NewGuid():N}",
            "version-1",
            IngestionWorkOperation.Upsert);
        var original = Assert.Single(await queue.ClaimAsync(1, TimeSpan.FromMilliseconds(20)));
        Assert.True(await queue.IsClaimCurrentAsync(original.Id, original.ClaimToken!.Value));
        await Task.Delay(TimeSpan.FromMilliseconds(50));

        Assert.False(await queue.IsClaimCurrentAsync(original.Id, original.ClaimToken.Value));
        var reclaimed = Assert.Single(await queue.ClaimAsync(1, TimeSpan.FromMinutes(1)));

        Assert.True(await queue.IsClaimCurrentAsync(reclaimed.Id, reclaimed.ClaimToken!.Value));
        Assert.NotEqual(original.ClaimToken, reclaimed.ClaimToken);
        Assert.False(await queue.CompleteAsync(original.Id, original.ClaimToken!.Value));
        Assert.True(await queue.CompleteAsync(reclaimed.Id, reclaimed.ClaimToken!.Value));
    }

    [Fact]
    public async Task EnqueueAsync_CoalescesNewVersionBehindAnActiveClaim()
    {
        await using var provider = await CreateProviderAsync();
        var queue = provider.GetRequiredService<IIngestionQueue>();
        var mappingId = $"mapping-{Guid.NewGuid():N}";
        var sourceKey = $"source-{Guid.NewGuid():N}";
        await queue.EnqueueAsync(mappingId, sourceKey, "version-1", IngestionWorkOperation.Upsert);
        var active = Assert.Single(await queue.ClaimAsync(1, TimeSpan.FromMinutes(1)));

        await queue.EnqueueAsync(mappingId, sourceKey, "version-2", IngestionWorkOperation.Delete);
        Assert.Empty(await queue.ClaimAsync(10, TimeSpan.FromMinutes(1)));
        Assert.True(await queue.CompleteAsync(active.Id, active.ClaimToken!.Value));

        var next = Assert.Single(await queue.ClaimAsync(10, TimeSpan.FromMinutes(1)));
        Assert.Equal("version-2", next.SourceVersion);
        Assert.Equal(IngestionWorkOperation.Delete, next.Operation);
    }

    [Fact]
    public async Task RetryAsync_DeadLettersAfterMaximumAttempts()
    {
        await using var provider = await CreateProviderAsync();
        var queue = provider.GetRequiredService<IIngestionQueue>();
        await queue.EnqueueAsync(
            $"mapping-{Guid.NewGuid():N}",
            $"source-{Guid.NewGuid():N}",
            "version-1",
            IngestionWorkOperation.Upsert);
        var first = Assert.Single(await queue.ClaimAsync(1, TimeSpan.FromMinutes(1)));
        Assert.True(await queue.RetryAsync(
            first.Id,
            first.ClaimToken!.Value,
            "transient",
            DateTimeOffset.UtcNow,
            maxAttempts: 2));
        var second = Assert.Single(await queue.ClaimAsync(1, TimeSpan.FromMinutes(1)));
        Assert.True(await queue.RetryAsync(
            second.Id,
            second.ClaimToken!.Value,
            "still failing",
            DateTimeOffset.UtcNow,
            maxAttempts: 2));
        Assert.Empty(await queue.ClaimAsync(1, TimeSpan.FromMinutes(1)));

        var contextFactory = provider.GetRequiredService<IDbContextFactory<SyncStateDbContext>>();
        await using var db = await contextFactory.CreateDbContextAsync();
        var deadLetter = await db.IngestionWorkItems.SingleAsync(item => item.Id == second.Id);
        Assert.Equal(IngestionWorkItemStatus.DeadLettered, deadLetter.Status);
        Assert.Equal("still failing", deadLetter.LastError);
    }

    [Fact]
    public async Task GetMetricsAsync_ReportsPendingClaimedAndDeadLetteredCounts()
    {
        await using var provider = await CreateProviderAsync();
        var queue = provider.GetRequiredService<IIngestionQueue>();
        var before = await queue.GetMetricsAsync();
        await queue.EnqueueAsync(
            $"mapping-{Guid.NewGuid():N}",
            $"pending-{Guid.NewGuid():N}",
            "version-1",
            IngestionWorkOperation.Upsert);
        await queue.EnqueueAsync(
            $"mapping-{Guid.NewGuid():N}",
            $"dead-{Guid.NewGuid():N}",
            "version-1",
            IngestionWorkOperation.Upsert);

        var claim = Assert.Single(await queue.ClaimAsync(1, TimeSpan.FromMinutes(1)));
        var claimed = await queue.GetMetricsAsync();
        Assert.Equal(before.PendingCount + 1, claimed.PendingCount);
        Assert.Equal(before.ClaimedCount + 1, claimed.ClaimedCount);
        Assert.NotNull(claimed.OldestPendingAge);
        Assert.True(claimed.OldestPendingAge.Value >= TimeSpan.Zero);
        Assert.True(await queue.DeadLetterAsync(claim.Id, claim.ClaimToken!.Value, "permanent failure"));

        var metrics = await queue.GetMetricsAsync();
        Assert.Equal(before.PendingCount + 1, metrics.PendingCount);
        Assert.Equal(before.ClaimedCount, metrics.ClaimedCount);
        Assert.Equal(before.DeadLetteredCount + 1, metrics.DeadLetteredCount);

        var remaining = Assert.Single(await queue.ClaimAsync(1, TimeSpan.FromMinutes(1)));
        Assert.True(await queue.CompleteAsync(remaining.Id, remaining.ClaimToken!.Value));
    }

    [Fact]
    public async Task GetDeadLettersAsync_OrdersAndLimitsDeadLettersWithoutReturningPendingItems()
    {
        await using var provider = await CreateProviderAsync();
        var queue = provider.GetRequiredService<IIngestionQueue>();
        var contextFactory = provider.GetRequiredService<IDbContextFactory<SyncStateDbContext>>();
        await using var db = await contextFactory.CreateDbContextAsync();
        var updated = DateTimeOffset.UtcNow.AddDays(1);
        var items = new[]
        {
            new IngestionWorkItem { MappingId = "list-test", SourceKey = "old", SourceVersion = "1", Status = IngestionWorkItemStatus.DeadLettered, CreatedUtc = updated, UpdatedUtc = updated.AddMinutes(-1), NotBeforeUtc = updated },
            new IngestionWorkItem { MappingId = "list-test", SourceKey = "first", SourceVersion = "2", Status = IngestionWorkItemStatus.DeadLettered, CreatedUtc = updated, UpdatedUtc = updated, NotBeforeUtc = updated, LastError = "first failure" },
            new IngestionWorkItem { MappingId = "list-test", SourceKey = "second", SourceVersion = "3", Status = IngestionWorkItemStatus.DeadLettered, CreatedUtc = updated, UpdatedUtc = updated, NotBeforeUtc = updated, LastError = "second failure" },
            new IngestionWorkItem { MappingId = "list-test", SourceKey = "pending", SourceVersion = "4", Status = IngestionWorkItemStatus.Pending, CreatedUtc = updated, UpdatedUtc = updated.AddMinutes(1), NotBeforeUtc = updated },
        };
        db.IngestionWorkItems.AddRange(items);
        await db.SaveChangesAsync();

        try
        {
            var limited = await queue.GetDeadLettersAsync(2);
            var result = await queue.GetDeadLettersAsync(3);

            Assert.Equal(new[] { items[2].Id, items[1].Id }, limited.Select(item => item.Id));
            Assert.Equal(new[] { items[2].Id, items[1].Id, items[0].Id }, result.Select(item => item.Id));
            Assert.Equal(new[] { "second failure", "first failure", null }, result.Select(item => item.LastError));
            Assert.All(result, item => Assert.Equal(IngestionWorkItemStatus.DeadLettered, item.Status));
        }
        finally
        {
            await db.IngestionWorkItems.Where(item => item.MappingId == "list-test").ExecuteDeleteAsync();
        }
    }

    [Fact]
    public async Task DeadLetterIndexMigration_UpgradesWithoutLosingItemsAndSupportsOrdering()
    {
        await using var provider = await CreateProviderAsync();
        var contextFactory = provider.GetRequiredService<IDbContextFactory<SyncStateDbContext>>();
        await using var db = await contextFactory.CreateDbContextAsync();
        var migrator = db.GetService<IMigrator>();
        var mapping = $"index-test-{Guid.NewGuid():N}";
        await migrator.MigrateAsync("20261120222522_AddIngestionWorkQueue");
        try
        {
            var now = DateTimeOffset.UtcNow;
            await db.Database.ExecuteSqlInterpolatedAsync($"""
                INSERT INTO "IngestionWorkItems"
                    ("MappingId", "SourceKey", "SourceVersion", "Operation", "Status",
                     "Attempts", "CreatedUtc", "UpdatedUtc", "NotBeforeUtc")
                VALUES ({mapping}, {"source"}, {"1"}, {"Upsert"}, {"DeadLettered"},
                    {0}, {now}, {now}, {now})
                """);
            await migrator.MigrateAsync();
            Assert.True(await db.IngestionWorkItems.AsNoTracking().AnyAsync(item => item.MappingId == mapping));
            Assert.False(db.Database.HasPendingModelChanges());

            await db.Database.OpenConnectionAsync();
            await using var command = db.Database.GetDbConnection().CreateCommand();
            command.CommandText = "SET enable_seqscan = off";
            await command.ExecuteNonQueryAsync();
            command.CommandText = "EXPLAIN SELECT \"Id\" FROM \"IngestionWorkItems\" WHERE \"IndexGeneration\" = 0 AND \"Status\" = 'DeadLettered' ORDER BY \"UpdatedUtc\" DESC, \"Id\" DESC LIMIT 100";
            var plan = new List<string>();
            await using (var reader = await command.ExecuteReaderAsync())
            {
                while (await reader.ReadAsync())
                {
                    plan.Add(reader.GetString(0));
                }
            }
            Assert.Contains(plan, line => line.Contains("IX_IngestionWorkItems_IndexGeneration_Status_UpdatedUtc_Id", StringComparison.Ordinal));
            Assert.DoesNotContain(plan, line => line.Contains("Sort", StringComparison.Ordinal));
        }
        finally
        {
            await migrator.MigrateAsync();
            await db.IngestionWorkItems.Where(item => item.MappingId == mapping).ExecuteDeleteAsync();
        }
    }

    [Theory]
    [InlineData(0)]
    [InlineData(1001)]
    public async Task GetDeadLettersAsync_RejectsInvalidLimits(int limit)
    {
        await using var provider = await CreateProviderAsync();
        var queue = provider.GetRequiredService<IIngestionQueue>();
        await Assert.ThrowsAsync<ArgumentOutOfRangeException>(() => queue.GetDeadLettersAsync(limit));
    }

    [Fact]
    public async Task DeadLetterAsync_RecordsPermanentFailureWithoutAnotherRetry()
    {
        await using var provider = await CreateProviderAsync();
        var queue = provider.GetRequiredService<IIngestionQueue>();
        await queue.EnqueueAsync(
            $"mapping-{Guid.NewGuid():N}",
            $"source-{Guid.NewGuid():N}",
            "version-1",
            IngestionWorkOperation.Upsert);
        var claim = Assert.Single(await queue.ClaimAsync(1, TimeSpan.FromMinutes(1)));

        Assert.True(await queue.DeadLetterAsync(claim.Id, claim.ClaimToken!.Value, "unsupported format"));
        Assert.Empty(await queue.ClaimAsync(1, TimeSpan.FromMinutes(1)));

        var contextFactory = provider.GetRequiredService<IDbContextFactory<SyncStateDbContext>>();
        await using var db = await contextFactory.CreateDbContextAsync();
        var deadLetter = await db.IngestionWorkItems.SingleAsync(item => item.Id == claim.Id);
        Assert.Equal(IngestionWorkItemStatus.DeadLettered, deadLetter.Status);
        Assert.Equal("unsupported format", deadLetter.LastError);
    }

    [Fact]
    public async Task RequeueDeadLetterAsync_ResetsItemToPendingWithFreshAttempts()
    {
        await using var provider = await CreateProviderAsync();
        var queue = provider.GetRequiredService<IIngestionQueue>();
        var (id, _, _) = await CreateDeadLetterAsync(queue);

        Assert.Equal(DeadLetterRequeueResult.Requeued, await queue.RequeueDeadLetterAsync(id));

        var item = await LoadWorkItemAsync(provider, id);
        Assert.Equal(IngestionWorkItemStatus.Pending, item.Status);
        Assert.Equal(0, item.Attempts);
        Assert.Null(item.ClaimToken);
        Assert.Null(item.ClaimedUntilUtc);
        var reclaimed = Assert.Single(await queue.ClaimAsync(1, TimeSpan.FromMinutes(1)));
        Assert.Equal(id, reclaimed.Id);
    }

    [Fact]
    public async Task RequeueDeadLetterAsync_WhenNewerPendingItemExists_ClosesDeadLetterAsSuperseded()
    {
        await using var provider = await CreateProviderAsync();
        var queue = provider.GetRequiredService<IIngestionQueue>();
        var (id, mappingId, sourceKey) = await CreateDeadLetterAsync(queue);
        await queue.EnqueueAsync(mappingId, sourceKey, "version-2", IngestionWorkOperation.Upsert);

        Assert.Equal(DeadLetterRequeueResult.Superseded, await queue.RequeueDeadLetterAsync(id));

        var item = await LoadWorkItemAsync(provider, id);
        Assert.Equal(IngestionWorkItemStatus.Completed, item.Status);
        var pending = Assert.Single(await queue.ClaimAsync(5, TimeSpan.FromMinutes(1)));
        Assert.NotEqual(id, pending.Id);
        Assert.Equal("version-2", pending.SourceVersion);
    }

    [Fact]
    public async Task RequeueDeadLetterAsync_WhenNewerItemCompleted_ClosesDeadLetterAsSuperseded()
    {
        await using var provider = await CreateProviderAsync();
        var queue = provider.GetRequiredService<IIngestionQueue>();
        var (id, mappingId, sourceKey) = await CreateDeadLetterAsync(queue);
        await queue.EnqueueAsync(mappingId, sourceKey, "version-2", IngestionWorkOperation.Upsert);
        var newer = Assert.Single(await queue.ClaimAsync(1, TimeSpan.FromMinutes(1)));
        Assert.True(await queue.CompleteAsync(newer.Id, newer.ClaimToken!.Value));

        Assert.Equal(DeadLetterRequeueResult.Superseded, await queue.RequeueDeadLetterAsync(id));

        var item = await LoadWorkItemAsync(provider, id);
        Assert.Equal(IngestionWorkItemStatus.Completed, item.Status);
        Assert.Empty(await queue.ClaimAsync(1, TimeSpan.FromMinutes(1)));
    }

    [Fact]
    public async Task DiscardDeadLetterAsync_ClosesItemAndKeepsLastError()
    {
        await using var provider = await CreateProviderAsync();
        var queue = provider.GetRequiredService<IIngestionQueue>();
        var (id, _, _) = await CreateDeadLetterAsync(queue);

        Assert.True(await queue.DiscardDeadLetterAsync(id));

        var item = await LoadWorkItemAsync(provider, id);
        Assert.Equal(IngestionWorkItemStatus.Completed, item.Status);
        Assert.Equal("permanent failure", item.LastError);
        Assert.DoesNotContain(await queue.GetDeadLettersAsync(100), deadLetter => deadLetter.Id == id);
        Assert.False(await queue.DiscardDeadLetterAsync(id));
    }

    [Fact]
    public async Task DeadLetterCommands_IgnoreMissingAndNonDeadLetteredItems()
    {
        await using var provider = await CreateProviderAsync();
        var queue = provider.GetRequiredService<IIngestionQueue>();
        await queue.EnqueueAsync(
            $"mapping-{Guid.NewGuid():N}",
            $"source-{Guid.NewGuid():N}",
            "version-1",
            IngestionWorkOperation.Upsert);
        var claim = Assert.Single(await queue.ClaimAsync(1, TimeSpan.FromMinutes(1)));

        Assert.Equal(DeadLetterRequeueResult.NotFound, await queue.RequeueDeadLetterAsync(claim.Id));
        Assert.False(await queue.DiscardDeadLetterAsync(claim.Id));
        Assert.Equal(DeadLetterRequeueResult.NotFound, await queue.RequeueDeadLetterAsync(long.MaxValue));
        Assert.False(await queue.DiscardDeadLetterAsync(long.MaxValue));

        var item = await LoadWorkItemAsync(provider, claim.Id);
        Assert.Equal(IngestionWorkItemStatus.Claimed, item.Status);
    }

    private static async Task<(long Id, string MappingId, string SourceKey)> CreateDeadLetterAsync(IIngestionQueue queue)
    {
        var mappingId = $"mapping-{Guid.NewGuid():N}";
        var sourceKey = $"source-{Guid.NewGuid():N}";
        await queue.EnqueueAsync(mappingId, sourceKey, "version-1", IngestionWorkOperation.Upsert);
        var claim = Assert.Single(await queue.ClaimAsync(1, TimeSpan.FromMinutes(1)));
        Assert.True(await queue.DeadLetterAsync(claim.Id, claim.ClaimToken!.Value, "permanent failure"));
        return (claim.Id, mappingId, sourceKey);
    }

    private static async Task<IngestionWorkItem> LoadWorkItemAsync(ServiceProvider provider, long id)
    {
        var contextFactory = provider.GetRequiredService<IDbContextFactory<SyncStateDbContext>>();
        await using var db = await contextFactory.CreateDbContextAsync();
        return await db.IngestionWorkItems.AsNoTracking().SingleAsync(item => item.Id == id);
    }

    private async Task<ServiceProvider> CreateProviderAsync()
    {
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddSyncState(fixture.ConnectionString);
        var provider = services.BuildServiceProvider();
        await provider.GetRequiredService<IStateDatabaseInitializer>().InitializeAsync();
        return provider;
    }
}
