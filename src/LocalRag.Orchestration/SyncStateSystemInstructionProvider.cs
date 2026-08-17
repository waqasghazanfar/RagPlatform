using LocalRag.Shared;
using LocalRag.SyncState;

namespace LocalRag.Orchestration;

/// <summary>
/// Database-backed <see cref="ISystemInstructionProvider"/>. Reads the current
/// instruction from the admin-settings store (updated by the admin UI), so changes
/// take effect without a redeploy. Falls back to a default when unset.
/// </summary>
public sealed class SyncStateSystemInstructionProvider : ISystemInstructionProvider
{
    private const string DefaultInstruction =
        "You are a helpful assistant. Answer the user's question accurately and concisely, " +
        "using only the information available to you. When your answer draws on retrieved " +
        "sources, cite them.";

    private readonly IAdminSettingsStore _settings;

    public SyncStateSystemInstructionProvider(IAdminSettingsStore settings) => _settings = settings;

    public async Task<SystemInstructionSettings> GetCurrentAsync(CancellationToken cancellationToken = default)
    {
        var text = await _settings.GetAsync(AdminSettingKeys.SystemInstruction, cancellationToken).ConfigureAwait(false);

        if (string.IsNullOrWhiteSpace(text))
        {
            text = DefaultInstruction;
        }

        return new SystemInstructionSettings { InstructionText = text };
    }
}
