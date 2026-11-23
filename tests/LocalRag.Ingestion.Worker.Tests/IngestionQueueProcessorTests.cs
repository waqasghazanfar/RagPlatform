using LocalRag.Shared;
using LocalRag.SyncState;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Xunit;

namespace LocalRag.Ingestion.Worker.Tests;

public sealed class IngestionQueueProcessorTests
{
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

    private static IngestionQueueProcessor CreateProcessor(
        FakeQueue queue,
        FakeWorkProcessor workProcessor,
        IngestionOptions? options = null) => new(
        new FakeSourceProvider(),
        queue,
        new FakeProcessorLock(),
        workProcessor,
        Options.Create(options ?? new IngestionOptions { RetryInitialDelay = TimeSpan.Zero }),
        NullLogger<IngestionQueueProcessor>.Instance);

    private static IngestionWorkItem CreateItem(Guid claimToken, int attempts = 1) => new()
    {
        Id = 1,
        MappingId = "Documents",
        SourceKey = "document-1",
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
        public Task<IAsyncDisposable> AcquireAsync(
            string mappingId,
            string sourceKey,
            CancellationToken cancellationToken = default)
        {
            onAcquired?.Invoke();
            return Task.FromResult<IAsyncDisposable>(new AsyncDisposable());
        }

        private sealed class AsyncDisposable : IAsyncDisposable
        {
            public ValueTask DisposeAsync() => ValueTask.CompletedTask;
        }
    }

    private sealed class BlockingProcessorLock : IIngestionProcessorLock
    {
        public async Task<IAsyncDisposable> AcquireAsync(
            string mappingId,
            string sourceKey,
            CancellationToken cancellationToken = default)
        {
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

    private sealed class FakeQueue(IReadOnlyList<IngestionWorkItem> claims) : IIngestionQueue
    {
        public bool ClaimIsCurrent { get; set; } = true;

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
            return Task.FromResult(true);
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
            return Task.FromResult(true);
        }

        public Task<bool> DeadLetterAsync(long id, Guid claimToken, string error, CancellationToken cancellationToken = default)
        {
            DeadLettered.Add((id, claimToken, error));
            return Task.FromResult(true);
        }

        public Task<IngestionQueueMetrics> GetMetricsAsync(CancellationToken cancellationToken = default) =>
            throw new NotSupportedException();

        public Task<IReadOnlyList<IngestionWorkItem>> GetDeadLettersAsync(int maxCount = 100, CancellationToken cancellationToken = default) =>
            throw new NotSupportedException();

        public Task EnqueueAsync(
            string mappingId,
            string sourceKey,
            string sourceVersion,
            IngestionWorkOperation operation,
            CancellationToken cancellationToken = default) => Task.CompletedTask;
    }
}
