namespace LocalRag.SyncState.Tests;

/// <summary>In-memory <see cref="IAdminSettingsStore"/> for tests.</summary>
internal sealed class FakeAdminSettingsStore : IAdminSettingsStore
{
    public Dictionary<string, string> Values { get; } = new();

    public Task<string?> GetAsync(string key, CancellationToken cancellationToken = default) =>
        Task.FromResult(Values.TryGetValue(key, out var value) ? value : null);

    public Task SetAsync(string key, string value, CancellationToken cancellationToken = default)
    {
        Values[key] = value;
        return Task.CompletedTask;
    }

    public Task<string?> GetSecretAsync(string key, CancellationToken cancellationToken = default) =>
        GetAsync(key, cancellationToken);

    public Task SetSecretAsync(string key, string value, CancellationToken cancellationToken = default) =>
        SetAsync(key, value, cancellationToken);
}
