using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace LocalRag.SyncState;

public static class ConversationRetentionPolicy
{
    public static readonly TimeSpan InactivityPeriod = TimeSpan.FromDays(90);
}

public sealed class ConversationRetentionService(
    IConversationStore conversations,
    ILogger<ConversationRetentionService> logger) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                var cutoff = DateTimeOffset.UtcNow - ConversationRetentionPolicy.InactivityPeriod;
                var deletedCount = await conversations.DeleteExpiredAsync(cutoff, stoppingToken).ConfigureAwait(false);
                if (deletedCount > 0)
                {
                    logger.LogInformation("Deleted {ConversationCount} conversations beyond the retention period.", deletedCount);
                }
            }
            catch (Exception exception) when (!stoppingToken.IsCancellationRequested)
            {
                logger.LogError(exception, "Conversation retention cleanup failed.");
            }

            await Task.Delay(TimeSpan.FromHours(24), stoppingToken).ConfigureAwait(false);
        }
    }
}
