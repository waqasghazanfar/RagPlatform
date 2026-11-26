namespace LocalRag.Shared;

public sealed class IndexGenerationContext
{
    private readonly AsyncLocal<long?> _current = new();

    public long? Current => _current.Value;

    public IDisposable Enter(long generation)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(generation);
        var previous = _current.Value;
        _current.Value = generation;
        return new Scope(this, previous);
    }

    private sealed class Scope(IndexGenerationContext owner, long? previous) : IDisposable
    {
        private int _disposed;

        public void Dispose()
        {
            if (Interlocked.Exchange(ref _disposed, 1) == 0)
            {
                owner._current.Value = previous;
            }
        }
    }
}
