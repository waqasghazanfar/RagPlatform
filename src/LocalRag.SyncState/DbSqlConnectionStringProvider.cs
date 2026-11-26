using LocalRag.Shared;

namespace LocalRag.SyncState;

/// <summary>
/// Returns the process's configured SQL Server connection string (<c>Sql:ConnectionString</c>, with
/// <c>Sql:PasswordFile</c>) and, only when none is configured, the connection string saved
/// (encrypted) on the Admin page. Configuration wins so each deployment controls which database it
/// ingests and which least-privilege login it uses; the unauthenticated Admin page cannot override it.
/// Admin-saved reads go through the admin-settings cache, so changes apply within its expiry.
/// </summary>
public sealed class DbSqlConnectionStringProvider : ISqlConnectionStringProvider
{
    private readonly IAdminSettingsStore _settings;
    private readonly string? _configured;

    public DbSqlConnectionStringProvider(IAdminSettingsStore settings, string? configured)
    {
        _settings = settings;
        _configured = string.IsNullOrWhiteSpace(configured) ? null : configured;
    }

    public async Task<string?> GetConnectionStringAsync(CancellationToken cancellationToken = default)
    {
        var active = await _settings
            .GetSecretAsync(AdminSettingKeys.ActiveUserSqlConnectionString, cancellationToken)
            .ConfigureAwait(false);
        if (!string.IsNullOrWhiteSpace(active))
        {
            return active;
        }

        if (_configured is not null)
        {
            return _configured;
        }

        var saved = await _settings
            .GetSecretAsync(AdminSettingKeys.SqlConnectionString, cancellationToken)
            .ConfigureAwait(false);

        return string.IsNullOrWhiteSpace(saved) ? null : saved;
    }
}
