namespace LocalRag.SyncState;

/// <summary>
/// No-op <see cref="IAdminSettingsStore"/> used as a fallback when the admin
/// settings database is not configured (e.g., in unit tests).
/// </summary>
public sealed class NullAdminSettingsStore : IAdminSettingsStore
{
    public Task<string?> GetAsync(string key, CancellationToken cancellationToken = default) =>
        Task.FromResult<string?>(null);

    public Task SetAsync(string key, string value, CancellationToken cancellationToken = default) =>
        Task.CompletedTask;

    public Task<string?> GetSecretAsync(string key, CancellationToken cancellationToken = default) =>
        Task.FromResult<string?>(null);

    public Task SetSecretAsync(string key, string value, CancellationToken cancellationToken = default) =>
        Task.CompletedTask;
}
