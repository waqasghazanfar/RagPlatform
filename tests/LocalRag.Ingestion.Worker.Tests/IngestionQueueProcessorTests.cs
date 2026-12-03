using LocalRag.Shared;
using LocalRag.SyncState;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Xunit;

namespace LocalRag.Ingestion.Worker.Tests;

public sealed class IngestionQueueProcessorTests
{
    [Fact]
    public async Task RunOnceAsync_DefersWorkUntilPendingCommandIsProcessed()
    {
        var commands = new TestPendingCommands { Pending = true };
        var queue = new FakeQueue([CreateItem(Guid.NewGuid())]);
        var work = new FakeWorkProcessor(IngestionProcessingResult.Success);
        var processor = new IngestionQueueProcessor(
            new FakeSourceProvider(), queue, new FakeProcessorLock(), work,
            Options.Create(new IngestionOptions()), NullLogger<IngestionQueueProcessor>.Instance,
            commands: commands);

        await processor.RunOnceAsync();
        Assert.Empty(work.Processed);

        commands.Pending = false;
        await processor.RunOnceAsync();
        Assert.Single(work.Processed);
    }

    [Fact]
    public async Task RunOnceAsync_CompletesSuccessfulClaimWithItsFenceToken()
    {
        var token = Guid.NewGuid();
        var queue = new FakeQueue([CreateItem(token)]);
        var workProcessor = new FakeWorkProcessor(IngestionProcessingResult.Success);
        var processor = CreateProcessor(queue, workProcessor);

        await processor.RunOnceAsync();

        Assert.Equal(new[] { (1L, token) }, queue.Completed);
        Assert.Empty(queue.Retried);
        Assert.Empty(queue.DeadLettered);
        Assert.Equal("document-1", Assert.Single(workProcessor.Processed).WorkItem.SourceKey);
    }

    internal sealed class TestPendingCommands : IPendingCommandStore
    {
        public bool Pending { get; set; }

        public Task<IReadOnlyList<PendingCommand>> GetPendingAsync(CancellationToken cancellationToken = default) =>
            Task.FromResult<IReadOnlyList<PendingCommand>>(Pending ? [new PendingCommand()] : []);

        public Task<long> AddAsync(PendingCommandType type, string? payload, CancellationToken cancellationToken = default) =>
            throw new NotSupportedException();

        public Task MarkProcessedAsync(long id, CancellationToken cancellationToken = default) =>
            throw new NotSupportedException();
    }

    [Fact]
    public async Task RunOnceAsync_SkipsClaimThatExpiresWhileWaitingForSourceLock()
    {
        var queue = new FakeQueue([CreateItem(Guid.NewGuid())]);
        var workProcessor = new FakeWorkProcessor(IngestionProcessingResult.Success);
        var processorLock = new FakeProcessorLock(() => queue.ClaimIsCurrent = false);
        var processor = new IngestionQueueProcessor(
            new FakeSourceProvider(),
            queue,
            processorLock,
            workProcessor,
            Options.Create(new IngestionOptions { RetryInitialDelay = TimeSpan.Zero }),
            NullLogger<IngestionQueueProcessor>.Instance);

        await processor.RunOnceAsync();

        Assert.Empty(workProcessor.Processed);
        Assert.Empty(queue.Completed);
        Assert.Empty(queue.Retried);
        Assert.Empty(queue.DeadLettered);
    }

    [Fact]
    public async Task RunOnceAsync_StopsWaitingForSourceLockWhenClaimLeaseElapses()
    {
        var queue = new FakeQueue([CreateItem(Guid.NewGuid())]);
        var workProcessor = new FakeWorkProcessor(IngestionProcessingResult.Success);
        var processor = new IngestionQueueProcessor(
            new FakeSourceProvider(),
            queue,
            new BlockingProcessorLock(),
            workProcessor,
            Options.Create(new IngestionOptions
            {
                QueueClaimDuration = TimeSpan.FromMilliseconds(20),
                RetryInitialDelay = TimeSpan.Zero,
            }),
            NullLogger<IngestionQueueProcessor>.Instance);

        await processor.RunOnceAsync();

        Assert.Empty(workProcessor.Processed);
        Assert.Empty(queue.Completed);
        Assert.Empty(queue.Retried);
        Assert.Empty(queue.DeadLettered);
    }

    [Fact]
    public async Task RunOnceAsync_RetriesTransientFailureWithBoundedBackoffAndAttemptLimit()
    {
        var token = Guid.NewGuid();
        var queue = new FakeQueue([CreateItem(token, attempts: 2)]);
        var processor = CreateProcessor(
            queue,
            new FakeWorkProcessor(new IngestionProcessingResult(false, false, "temporary embedding failure")),
            new IngestionOptions { RetryInitialDelay = TimeSpan.FromSeconds(2), MaxDocumentAttempts = 4 });
        var before = DateTimeOffset.UtcNow;

        await processor.RunOnceAsync();

        var retry = Assert.Single(queue.Retried);
        Assert.Equal(1, retry.Id);
        Assert.Equal(token, retry.Token);
        Assert.Equal("temporary embedding failure", retry.Error);
        Assert.Equal(4, retry.MaximumAttempts);
        Assert.InRange(retry.NotBeforeUtc, before.AddSeconds(3), DateTimeOffset.UtcNow.AddSeconds(5));
        Assert.Empty(queue.Completed);
        Assert.Empty(queue.DeadLettered);
    }

    [Fact]
    public async Task RunOnceAsync_DeadLettersPermanentFailureWithoutRetry()
    {
        var token = Guid.NewGuid();
        var queue = new FakeQueue([CreateItem(token)]);
        var processor = CreateProcessor(
            queue,
            new FakeWorkProcessor(new IngestionProcessingResult(false, true, "unsupported document format")));

        await processor.RunOnceAsync();

        var dead = Assert.Single(queue.DeadLettered);
        Assert.Equal(1, dead.Id);
        Assert.Equal(token, dead.Token);
        Assert.Equal("unsupported document format", dead.Error);
        Assert.Empty(queue.Retried);
        Assert.Empty(queue.Completed);
    }

    [Fact]
    public async Task RunOnceAsync_StopsBatchWhenWorkerIsCancelledBetweenItems()
    {
        using var shutdown = new CancellationTokenSource();
        var queue = new FakeQueue([CreateItem(Guid.NewGuid(), id: 1), CreateItem(Guid.NewGuid(), id: 2)]);
        var processed = new List<long>();
        var workProcessor = new DelegateWorkProcessor((_, item, _) =>
        {
            processed.Add(item.Id);
            shutdown.Cancel();
            return Task.FromResult(IngestionProcessingResult.Success);
        });
        var processor = CreateProcessor(queue, workProcessor);

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => processor.RunOnceAsync(shutdown.Token));

        Assert.Equal(new[] { 1L }, processed);
        Assert.Equal(new[] { 1L }, queue.Completed.Select(c => c.Id));
        Assert.Empty(queue.Retried);
        Assert.Empty(queue.DeadLettered);
    }

    [Fact]
    public async Task RunOnceAsync_LeavesClaimUntouchedWhenWorkerIsInterruptedMidProcessing()
    {
        using var shutdown = new CancellationTokenSource();
        var queue = new FakeQueue([CreateItem(Guid.NewGuid())]);
        var processorLock = new FakeProcessorLock();
        var workProcessor = new DelegateWorkProcessor(async (_, _, ct) =>
        {
            shutdown.Cancel();
            await Task.Delay(Timeout.InfiniteTimeSpan, ct);
            return IngestionProcessingResult.Success;
        });
        var processor = CreateProcessor(queue, workProcessor, processorLock: processorLock);

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => processor.RunOnceAsync(shutdown.Token));

        // The lease is left to expire so another worker can reclaim the item.
        Assert.Empty(queue.Completed);
        Assert.Empty(queue.Retried);
        Assert.Empty(queue.DeadLettered);
        Assert.Equal(1, processorLock.Acquired);
        Assert.Equal(1, processorLock.Released);
    }

    [Fact]
    public async Task RunOnceAsync_PropagatesShutdownWhileWaitingForSourceLock()
    {
        using var shutdown = new CancellationTokenSource();
        var queue = new FakeQueue([CreateItem(Guid.NewGuid())]);
        var workProcessor = new FakeWorkProcessor(IngestionProcessingResult.Success);
        var processor = new IngestionQueueProcessor(
            new FakeSourceProvider(),
            queue,
            new BlockingProcessorLock(shutdown.Cancel),
            workProcessor,
            Options.Create(new IngestionOptions
            {
                QueueClaimDuration = TimeSpan.FromMinutes(5),
                RetryInitialDelay = TimeSpan.Zero,
            }),
            NullLogger<IngestionQueueProcessor>.Instance);

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => processor.RunOnceAsync(shutdown.Token));

        Assert.Empty(workProcessor.Processed);
        Assert.Empty(queue.Completed);
        Assert.Empty(queue.Retried);
        Assert.Empty(queue.DeadLettered);
    }

    [Fact]
    public async Task RunOnceAsync_RetriesUnexpectedProcessorExceptionAndReleasesLock()
    {
        var token = Guid.NewGuid();
        var queue = new FakeQueue([CreateItem(token)]);
        var processorLock = new FakeProcessorLock();
        var workProcessor = new DelegateWorkProcessor((_, _, _) =>
            throw new InvalidOperationException("parser crashed"));
        var processor = CreateProcessor(queue, workProcessor, processorLock: processorLock);

        await processor.RunOnceAsync();

        var retry = Assert.Single(queue.Retried);
        Assert.Equal(token, retry.Token);
        Assert.Equal("InvalidOperationException: parser crashed", retry.Error);
        Assert.Empty(queue.Completed);
        Assert.Equal(1, processorLock.Released);
    }

    [Fact]
    public async Task RunOnceAsync_RetriesInternalTimeoutThatIsNotWorkerShutdown()
    {
        var queue = new FakeQueue([CreateItem(Guid.NewGuid())]);
        var workProcessor = new DelegateWorkProcessor((_, _, _) =>
            throw new TaskCanceledException("embedding request timed out"));
        var processor = CreateProcessor(queue, workProcessor);

        await processor.RunOnceAsync();

        var retry = Assert.Single(queue.Retried);
        Assert.Equal("TaskCanceledException: embedding request timed out", retry.Error);
        Assert.Empty(queue.Completed);
        Assert.Empty(queue.DeadLettered);
    }

    [Theory]
    [InlineData("complete")]
    [InlineData("retry")]
    [InlineData("deadletter")]
    public async Task RunOnceAsync_ContinuesBatchWhenLostClaimRejectsTransition(string transition)
    {
        var queue = new FakeQueue([CreateItem(Guid.NewGuid(), id: 1), CreateItem(Guid.NewGuid(), id: 2)])
        {
            CompleteResult = false,
            RetryResult = false,
            DeadLetterResult = false,
        };
        var result = transition switch
        {
            "complete" => IngestionProcessingResult.Success,
            "retry" => new IngestionProcessingResult(false, false, "temporary"),
            _ => new IngestionProcessingResult(false, true, "permanent"),
        };
        var workProcessor = new FakeWorkProcessor(result);
        var processorLock = new FakeProcessorLock();
        var processor = CreateProcessor(queue, workProcessor, processorLock: processorLock);

        await processor.RunOnceAsync();

        Assert.Equal(new[] { 1L, 2L }, workProcessor.Processed.Select(p => p.WorkItem.Id));
        var attempted = transition switch
        {
            "complete" => queue.Completed.Select(c => c.Id),
            "retry" => queue.Retried.Select(r => r.Id),
            _ => queue.DeadLettered.Select(d => d.Id),
        };
        Assert.Equal(new[] { 1L, 2L }, attempted);
        Assert.Equal(2, processorLock.Released);
    }

    [Fact]
    public async Task RunOnceAsync_ReleasesLockWhenClaimIsLostWhileWaiting()
    {
        var queue = new FakeQueue([CreateItem(Guid.NewGuid())]);
        var processorLock = new FakeProcessorLock(() => queue.ClaimIsCurrent = false);
        var processor = CreateProcessor(
            queue,
            new FakeWorkProcessor(IngestionProcessingResult.Success),
            processorLock: processorLock);

        await processor.RunOnceAsync();

        Assert.Equal(1, processorLock.Acquired);
        Assert.Equal(1, processorLock.Released);
    }

    [Fact]
    public async Task RunOnceAsync_DeadLettersUnknownMappingWithoutTakingSourceLock()
    {
        var token = Guid.NewGuid();
        var item = CreateItem(token);
        item.MappingId = "Removed";
        var queue = new FakeQueue([item]);
        var processorLock = new FakeProcessorLock();
        var workProcessor = new FakeWorkProcessor(IngestionProcessingResult.Success);
        var processor = CreateProcessor(queue, workProcessor, processorLock: processorLock);

        await processor.RunOnceAsync();

        var dead = Assert.Single(queue.DeadLettered);
        Assert.Equal(token, dead.Token);
        Assert.Contains("Removed", dead.Error);
        Assert.Equal(0, processorLock.Acquired);
        Assert.Empty(workProcessor.Processed);
    }

    private static IngestionQueueProcessor CreateProcessor(
        FakeQueue queue,
        IIngestionWorkItemProcessor workProcessor,
        IngestionOptions? options = null,
        IIngestionProcessorLock? processorLock = null) => new(
        new FakeSourceProvider(),
        queue,
        processorLock ?? new FakeProcessorLock(),
        workProcessor,
        Options.Create(options ?? new IngestionOptions { RetryInitialDelay = TimeSpan.Zero }),
        NullLogger<IngestionQueueProcessor>.Instance);

    private static IngestionWorkItem CreateItem(Guid claimToken, int attempts = 1, long id = 1) => new()
    {
        Id = id,
        MappingId = "Documents",
        SourceKey = $"document-{id}",
        SourceVersion = "42",
        Operation = IngestionWorkOperation.Upsert,
        Status = IngestionWorkItemStatus.Claimed,
        Attempts = attempts,
        NotBeforeUtc = DateTimeOffset.UtcNow,
        ClaimToken = claimToken,
        CreatedUtc = DateTimeOffset.UtcNow,
        UpdatedUtc = DateTimeOffset.UtcNow,
    };

    private sealed class FakeProcessorLock(Action? onAcquired = null) : IIngestionProcessorLock
    {
        public int Acquired { get; private set; }
        public int Released { get; private set; }

        public Task<IAsyncDisposable> AcquireAsync(
            string mappingId,
            string sourceKey,
            CancellationToken cancellationToken = default)
        {
            Acquired++;
            onAcquired?.Invoke();
            return Task.FromResult<IAsyncDisposable>(new AsyncDisposable(this));
        }

        private sealed class AsyncDisposable(FakeProcessorLock owner) : IAsyncDisposable
        {
            public ValueTask DisposeAsync()
            {
                owner.Released++;
                return ValueTask.CompletedTask;
            }
        }
    }

    private sealed class BlockingProcessorLock(Action? onWaiting = null) : IIngestionProcessorLock
    {
        public async Task<IAsyncDisposable> AcquireAsync(
            string mappingId,
            string sourceKey,
            CancellationToken cancellationToken = default)
        {
            onWaiting?.Invoke();
            await Task.Delay(Timeout.InfiniteTimeSpan, cancellationToken);
            throw new InvalidOperationException("The lock wait was expected to be cancelled.");
        }
    }

    private sealed class FakeSourceProvider : IIngestionSourceProvider
    {
        public Task<IReadOnlyList<IngestionSourceMapping>> GetSourcesAsync(CancellationToken cancellationToken = default) =>
            Task.FromResult<IReadOnlyList<IngestionSourceMapping>>(
            [new IngestionSourceMapping
            {
                TableName = "Documents",
                KeyColumn = "Id",
                SourceColumn = "Content",
                ContentKind = IngestionContentKind.PdfBlob,
                CitationLabelTemplate = "Document #{KeyValue}",
            }]);
    }

    private sealed class FakeWorkProcessor(IngestionProcessingResult result) : IIngestionWorkItemProcessor
    {
        public List<(IngestionSourceMapping Mapping, IngestionWorkItem WorkItem)> Processed { get; } = [];

        public Task<IngestionProcessingResult> ProcessQueuedAsync(
            IngestionSourceMapping mapping,
            IngestionWorkItem workItem,
            CancellationToken cancellationToken = default)
        {
            Processed.Add((mapping, workItem));
            return Task.FromResult(result);
        }
    }

    private sealed class DelegateWorkProcessor(
        Func<IngestionSourceMapping, IngestionWorkItem, CancellationToken, Task<IngestionProcessingResult>> process)
        : IIngestionWorkItemProcessor
    {
        public Task<IngestionProcessingResult> ProcessQueuedAsync(
            IngestionSourceMapping mapping,
            IngestionWorkItem workItem,
            CancellationToken cancellationToken = default) => process(mapping, workItem, cancellationToken);
    }

    private sealed class FakeQueue(IReadOnlyList<IngestionWorkItem> claims) : IIngestionQueue
    {
        public bool ClaimIsCurrent { get; set; } = true;
        public bool CompleteResult { get; init; } = true;
        public bool RetryResult { get; init; } = true;
        public bool DeadLetterResult { get; init; } = true;

        public List<(long Id, Guid Token)> Completed { get; } = [];
        public List<(long Id, Guid Token, string Error)> DeadLettered { get; } = [];
        public List<(long Id, Guid Token, string Error, DateTimeOffset NotBeforeUtc, int MaximumAttempts)> Retried { get; } = [];

        public Task<IReadOnlyList<IngestionWorkItem>> ClaimAsync(
            int maxCount,
            TimeSpan claimDuration,
            CancellationToken cancellationToken = default) => Task.FromResult(claims);

        public Task<bool> IsClaimCurrentAsync(long id, Guid claimToken, CancellationToken cancellationToken = default) =>
            Task.FromResult(ClaimIsCurrent);

        public Task<bool> CompleteAsync(long id, Guid claimToken, CancellationToken cancellationToken = default)
        {
            Completed.Add((id, claimToken));
            return Task.FromResult(CompleteResult);
        }

        public Task<bool> RetryAsync(
            long id,
            Guid claimToken,
            string error,
            DateTimeOffset notBeforeUtc,
            int maxAttempts,
            CancellationToken cancellationToken = default)
        {
            Retried.Add((id, claimToken, error, notBeforeUtc, maxAttempts));
            return Task.FromResult(RetryResult);
        }

        public Task<bool> DeadLetterAsync(long id, Guid claimToken, string error, CancellationToken cancellationToken = default)
        {
            DeadLettered.Add((id, claimToken, error));
            return Task.FromResult(DeadLetterResult);
        }

        public Task<IngestionQueueMetrics> GetMetricsAsync(CancellationToken cancellationToken = default) =>
            throw new NotSupportedException();

        public Task<IReadOnlyList<MappingIngestionQueueMetrics>> GetMetricsByMappingAsync(CancellationToken cancellationToken = default) =>
            throw new NotSupportedException();

        public Task<IReadOnlyList<IngestionWorkItem>> GetDeadLettersAsync(int maxCount = 100, CancellationToken cancellationToken = default) =>
            throw new NotSupportedException();

        public Task<DeadLetterRequeueResult> RequeueDeadLetterAsync(long id, CancellationToken cancellationToken = default) =>
            throw new NotSupportedException();

        public Task<bool> DiscardDeadLetterAsync(long id, CancellationToken cancellationToken = default) =>
            throw new NotSupportedException();

        public Task EnqueueAsync(
            string mappingId,
            string sourceKey,
            string sourceVersion,
            IngestionWorkOperation operation,
            CancellationToken cancellationToken = default) => Task.CompletedTask;
    }
}
