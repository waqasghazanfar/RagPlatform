using LocalRag.Ingestion.Worker;
using Xunit;

namespace LocalRag.Ingestion.Worker.Tests;

public sealed class QueuedAllIngestionRunnerTests
{
    [Fact]
    public async Task RunOnceAsync_RunsCommandsThenDetectorThenProcessor()
    {
        var calls = new List<string>();
        var runner = new QueuedAllIngestionRunner(
            Step(calls, "commands"),
            Step(calls, "detector"),
            Step(calls, "processor"));

        await runner.RunOnceAsync();

        Assert.Equal(["commands", "detector", "processor"], calls);
    }

    [Fact]
    public async Task RunOnceAsync_StopsWhenAStepFails()
    {
        var calls = new List<string>();
        var runner = new QueuedAllIngestionRunner(
            Step(calls, "commands"),
            _ => throw new InvalidOperationException("detector failed"),
            Step(calls, "processor"));

        await Assert.ThrowsAsync<InvalidOperationException>(() => runner.RunOnceAsync());

        Assert.Equal(["commands"], calls);
    }

    [Fact]
    public async Task RunOnceAsync_DoesNotStartNextStepAfterCancellation()
    {
        using var cts = new CancellationTokenSource();
        var calls = new List<string>();
        var runner = new QueuedAllIngestionRunner(
            _ =>
            {
                calls.Add("commands");
                cts.Cancel();
                return Task.CompletedTask;
            },
            Step(calls, "detector"),
            Step(calls, "processor"));

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => runner.RunOnceAsync(cts.Token));

        Assert.Equal(["commands"], calls);
    }

    private static Func<CancellationToken, Task> Step(List<string> calls, string name) => _ =>
    {
        calls.Add(name);
        return Task.CompletedTask;
    };
}
