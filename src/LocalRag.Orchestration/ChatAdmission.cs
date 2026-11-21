using System.Threading.RateLimiting;
using Microsoft.Extensions.Options;

namespace LocalRag.Orchestration;

public sealed class ChatAdmission : IChatAdmission, IDisposable
{
    private readonly PartitionedRateLimiter<string> _perUserLimiter;
    private readonly ConcurrencyLimiter _concurrencyLimiter;

    public ChatAdmission(IOptions<ChatAdmissionOptions> options)
    {
        var settings = options.Value;
        _perUserLimiter = PartitionedRateLimiter.Create<string, string>(userId =>
            RateLimitPartition.GetFixedWindowLimiter(
                userId,
                _ => new FixedWindowRateLimiterOptions
                {
                    PermitLimit = settings.TurnsPerMinute,
                    Window = TimeSpan.FromMinutes(1),
                    QueueLimit = 0,
                    AutoReplenishment = true,
                }));
        _concurrencyLimiter = new ConcurrencyLimiter(new ConcurrencyLimiterOptions
        {
            PermitLimit = settings.MaxConcurrentTurns,
            QueueLimit = settings.QueueLimit,
            QueueProcessingOrder = QueueProcessingOrder.OldestFirst,
        });
    }

    public async ValueTask<IChatAdmissionLease?> AcquireAsync(
        string userId,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(userId);

        var concurrencyLease = await _concurrencyLimiter.AcquireAsync(1, cancellationToken).ConfigureAwait(false);
        if (!concurrencyLease.IsAcquired)
        {
            concurrencyLease.Dispose();
            return null;
        }

        try
        {
            var userLease = await _perUserLimiter.AcquireAsync(userId, 1, cancellationToken).ConfigureAwait(false);
            if (!userLease.IsAcquired)
            {
                userLease.Dispose();
                concurrencyLease.Dispose();
                return null;
            }

            return new AdmissionLease(userLease, concurrencyLease);
        }
        catch
        {
            concurrencyLease.Dispose();
            throw;
        }
    }

    public void Dispose()
    {
        _perUserLimiter.Dispose();
        _concurrencyLimiter.Dispose();
    }

    private sealed class AdmissionLease(RateLimitLease userLease, RateLimitLease concurrencyLease)
        : IChatAdmissionLease
    {
        private RateLimitLease? _userLease = userLease;
        private RateLimitLease? _concurrencyLease = concurrencyLease;

        public void Dispose()
        {
            Interlocked.Exchange(ref _concurrencyLease, null)?.Dispose();
            Interlocked.Exchange(ref _userLease, null)?.Dispose();
        }
    }
}
