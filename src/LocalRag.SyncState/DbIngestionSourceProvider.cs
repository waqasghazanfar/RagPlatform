using System.Text.Json;
using LocalRag.Shared;

namespace LocalRag.SyncState;

/// <summary>
/// Reads <see cref="IngestionSourceMapping"/> records from the admin settings
/// database (JSON under <see cref="AdminSettingKeys.IngestionSources"/>), falling
/// back to the statically-configured list when unset or malformed.
/// </summary>
public sealed class DbIngestionSourceProvider : IIngestionSourceProvider
{
    private readonly IAdminSettingsStore _settings;
    private readonly IReadOnlyList<IngestionSourceMapping> _fallback;

    public DbIngestionSourceProvider(IAdminSettingsStore settings, IReadOnlyList<IngestionSourceMapping> fallback)
    {
        _settings = settings;
        _fallback = fallback;
    }

    public async Task<IReadOnlyList<IngestionSourceMapping>> GetSourcesAsync(CancellationToken cancellationToken = default)
    {
        var json = await _settings.GetAsync(AdminSettingKeys.IngestionSources, cancellationToken).ConfigureAwait(false);

        if (string.IsNullOrWhiteSpace(json))
        {
            return _fallback;
        }

        try
        {
            return JsonSerializer.Deserialize<List<IngestionSourceMapping>>(json) ?? _fallback;
        }
        catch (JsonException)
        {
            return _fallback;
        }
    }
}
