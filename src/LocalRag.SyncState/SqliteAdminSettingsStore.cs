using System.Security.Cryptography;
using Microsoft.EntityFrameworkCore;

namespace LocalRag.SyncState;

/// <summary>EF Core (SQLite) implementation of <see cref="IAdminSettingsStore"/>.</summary>
public sealed class SqliteAdminSettingsStore : IAdminSettingsStore
{
    private readonly IDbContextFactory<SyncStateDbContext> _factory;
    private readonly ISecretProtector _protector;

    public SqliteAdminSettingsStore(IDbContextFactory<SyncStateDbContext> factory, ISecretProtector protector)
    {
        _factory = factory;
        _protector = protector;
    }

    public async Task<string?> GetAsync(string key, CancellationToken cancellationToken = default)
    {
        await using var db = await _factory.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);
        var setting = await db.AdminSettings.FindAsync(new object[] { key }, cancellationToken).ConfigureAwait(false);
        return setting?.Value;
    }

    public async Task SetAsync(string key, string value, CancellationToken cancellationToken = default)
    {
        await using var db = await _factory.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);
        var setting = await db.AdminSettings.FindAsync(new object[] { key }, cancellationToken).ConfigureAwait(false);

        if (setting is null)
        {
            db.AdminSettings.Add(new AdminSetting { Key = key, Value = value });
        }
        else
        {
            setting.Value = value;
        }

        await db.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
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
            return _protector.Unprotect(encrypted);
        }
        catch (CryptographicException)
        {
            // The data-protection key ring changed (e.g., keys not persisted across
            // a container rebuild). Treat as "not set" so the admin can re-enter it.
            return null;
        }
    }

    public Task SetSecretAsync(string key, string value, CancellationToken cancellationToken = default) =>
        SetAsync(key, _protector.Protect(value), cancellationToken);
}
