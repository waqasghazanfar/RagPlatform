namespace LocalRag.SyncState;

/// <summary>Persistence for admin-configurable settings (key/value), including encrypted secrets.</summary>
public interface IAdminSettingsStore
{
    Task<string?> GetAsync(string key, CancellationToken cancellationToken = default);

    Task SetAsync(string key, string value, CancellationToken cancellationToken = default);

    Task<string?> GetSecretAsync(string key, CancellationToken cancellationToken = default);

    Task SetSecretAsync(string key, string value, CancellationToken cancellationToken = default);
}
