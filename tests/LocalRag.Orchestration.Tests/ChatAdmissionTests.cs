using LocalRag.Orchestration;
using Microsoft.Extensions.Options;
using Xunit;

namespace LocalRag.Orchestration.Tests;

public sealed class ChatAdmissionTests
{
    [Fact]
    public async Task AcquireAsync_EnforcesTurnLimitPerUser()
    {
        using var admission = new ChatAdmission(Options.Create(new ChatAdmissionOptions
        {
            TurnsPerMinute = 1,
            MaxConcurrentTurns = 2,
        }));

        using var first = await admission.AcquireAsync("user-1");
        using var sameUser = await admission.AcquireAsync("user-1");
        using var anotherUser = await admission.AcquireAsync("user-2");

        Assert.NotNull(first);
        Assert.Null(sameUser);
        Assert.NotNull(anotherUser);
    }

    [Fact]
    public async Task AcquireAsync_QueuesWithinBoundAndRejectsOverflow()
    {
        using var admission = new ChatAdmission(Options.Create(new ChatAdmissionOptions
        {
            TurnsPerMinute = 10,
            MaxConcurrentTurns = 1,
            QueueLimit = 1,
        }));

        var first = await admission.AcquireAsync("user-1");
        Assert.NotNull(first);
        var queuedTask = admission.AcquireAsync("user-2").AsTask();
        Assert.False(queuedTask.IsCompleted);

        var overflow = await admission.AcquireAsync("user-3");
        Assert.Null(overflow);

        first.Dispose();
        using var queued = await queuedTask;
        Assert.NotNull(queued);
    }
}
