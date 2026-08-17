using LocalRag.Ingestion.Worker;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Xunit;

namespace LocalRag.Ingestion.Worker.Tests;

public class IngestionBackgroundServiceTests
{
    [Fact]
    public async Task ExecuteAsync_PollsRunnerRepeatedly()
    {
        var runner = new CountingRunner();
        var service = CreateService(runner);

        using var cts = new CancellationTokenSource();
        await service.StartAsync(cts.Token);
        await Task.Delay(250);
        await service.StopAsync(CancellationToken.None);

        Assert.True(runner.Invocations >= 2, $"Expected >= 2 invocations, got {runner.Invocations}");
    }

    [Fact]
    public async Task ExecuteAsync_ContinuesAfterFailure()
    {
        var runner = new FlakyRunner(); // throws on first invocation only
        var service = CreateService(runner);

        using var cts = new CancellationTokenSource();
        await service.StartAsync(cts.Token);
        await Task.Delay(250);
        await service.StopAsync(CancellationToken.None);

        Assert.True(runner.Invocations >= 2, $"Expected >= 2 invocations, got {runner.Invocations}");
    }

    private static IngestionBackgroundService CreateService(IIngestionRunner runner)
    {
        var options = Options.Create(new IngestionOptions
        {
            PollInterval = TimeSpan.FromMilliseconds(50),
            MaxAttempts = 1,
            RetryInitialDelay = TimeSpan.Zero,
        });

        return new IngestionBackgroundService(runner, options, NullLogger<IngestionBackgroundService>.Instance);
    }

    private sealed class CountingRunner : IIngestionRunner
    {
        public int Invocations;

        public Task RunOnceAsync(CancellationToken cancellationToken = default)
        {
            Interlocked.Increment(ref Invocations);
            return Task.CompletedTask;
        }
    }

    private sealed class FlakyRunner : IIngestionRunner
    {
        public int Invocations;

        public Task RunOnceAsync(CancellationToken cancellationToken = default)
        {
            if (Interlocked.Increment(ref Invocations) == 1)
            {
                throw new InvalidOperationException("transient");
            }

            return Task.CompletedTask;
        }
    }
}
