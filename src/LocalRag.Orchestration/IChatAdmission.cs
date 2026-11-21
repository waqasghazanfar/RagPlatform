namespace LocalRag.Orchestration;

public interface IChatAdmission
{
    ValueTask<IChatAdmissionLease?> AcquireAsync(string userId, CancellationToken cancellationToken = default);
}

public interface IChatAdmissionLease : IDisposable
{
}
