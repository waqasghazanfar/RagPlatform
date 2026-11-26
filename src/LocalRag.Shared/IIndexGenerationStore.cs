namespace LocalRag.Shared;

public interface IIndexGenerationStore
{
    Task<long> GetCurrentAsync(CancellationToken cancellationToken = default);

    Task<long> AdvanceAsync(long expectedCurrent, CancellationToken cancellationToken = default);
}
