using System.Security.Cryptography;
using Microsoft.Extensions.Caching.Hybrid;

namespace LocalRag.SyncState;

public sealed class CachedAdminSettingsStore(
    IAdminSettingsStore inner,
    HybridCache cache,
    ISecretProtector secretProtector) : IAdminSettingsStore
{
    private static readonly HybridCacheEntryOptions CacheOptions = new()
    {
        Expiration = TimeSpan.FromSeconds(30),
        LocalCacheExpiration = TimeSpan.FromSeconds(30),
    };

    public async Task<string?> GetAsync(string key, CancellationToken cancellationToken = default)
    {
        if (key is AdminSettingKeys.ActiveUserSqlConnectionString
            or AdminSettingKeys.PendingUserSqlConnectionString
            or AdminSettingKeys.AppliedSqlConnectionRequest
            or AdminSettingKeys.PendingSourceSelection
            or AdminSettingKeys.IngestionSources)
        {
            return await inner.GetAsync(key, cancellationToken).ConfigureAwait(false);
        }

        return await cache.GetOrCreateAsync(
            GetCacheKey(key),
            token => new ValueTask<string?>(inner.GetAsync(key, token)),
            CacheOptions,
            cancellationToken: cancellationToken).ConfigureAwait(false);
    }

    public async Task SetAsync(string key, string value, CancellationToken cancellationToken = default)
    {
        await inner.SetAsync(key, value, cancellationToken).ConfigureAwait(false);
        await cache.RemoveAsync(GetCacheKey(key), cancellationToken).ConfigureAwait(false);
    }

    public async Task<string?> GetSecretAsync(string key, CancellationToken cancellationToken = default)
    {
        var encrypted = await GetAsync(key, cancellationToken).ConfigureAwait(false);
        if (encrypted is null)
        {
            return null;
        }

        try
        {
            return secretProtector.Unprotect(encrypted);
        }
        catch (CryptographicException exception)
        {
            if (key is AdminSettingKeys.ActiveUserSqlConnectionString or AdminSettingKeys.PendingUserSqlConnectionString)
            {
                throw new InvalidOperationException("The saved SQL connection could not be decrypted.", exception);
            }

            return null;
        }
    }

    public Task SetSecretAsync(string key, string value, CancellationToken cancellationToken = default) =>
        SetAsync(key, secretProtector.Protect(value), cancellationToken);

    private static string GetCacheKey(string key) => $"admin-setting:{key}";
}
