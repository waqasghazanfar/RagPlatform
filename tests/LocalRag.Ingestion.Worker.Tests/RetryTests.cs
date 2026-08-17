using LocalRag.Ingestion.Worker;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace LocalRag.Ingestion.Worker.Tests;

public class RetryTests
{
    [Fact]
    public async Task ExecuteAsync_SucceedsOnFirstAttempt()
    {
        var calls = 0;

        await Retry.ExecuteAsync(
            _ => { calls++; return Task.CompletedTask; },
            maxAttempts: 3,
            initialDelay: TimeSpan.FromMilliseconds(1),
            NullLogger.Instance);

        Assert.Equal(1, calls);
    }

    [Fact]
    public async Task ExecuteAsync_RetriesThenSucceeds()
    {
        var calls = 0;

        await Retry.ExecuteAsync(
            _ =>
            {
                calls++;
                if (calls < 3)
                {
                    throw new InvalidOperationException("transient");
                }

                return Task.CompletedTask;
            },
            maxAttempts: 3,
            initialDelay: TimeSpan.FromMilliseconds(1),
            NullLogger.Instance);

        Assert.Equal(3, calls);
    }

    [Fact]
    public async Task ExecuteAsync_ThrowsAfterMaxAttempts()
    {
        var calls = 0;

        await Assert.ThrowsAsync<InvalidOperationException>(() => Retry.ExecuteAsync(
            _ => { calls++; throw new InvalidOperationException("always fails"); },
            maxAttempts: 3,
            initialDelay: TimeSpan.FromMilliseconds(1),
            NullLogger.Instance));

        Assert.Equal(3, calls);
    }
}
