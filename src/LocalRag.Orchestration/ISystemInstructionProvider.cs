using LocalRag.Shared;

namespace LocalRag.Orchestration;

/// <summary>
/// Supplies the current system instruction applied to every chat session.
/// Config-backed in Phase 2; replaced by a database-backed provider in Phase 8
/// without changing this contract.
/// </summary>
public interface ISystemInstructionProvider
{
    Task<SystemInstructionSettings> GetCurrentAsync(CancellationToken cancellationToken = default);
}
