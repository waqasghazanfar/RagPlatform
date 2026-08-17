using LocalRag.Shared;
using Microsoft.Extensions.Options;

namespace LocalRag.Orchestration;

/// <summary>
/// Config-backed <see cref="ISystemInstructionProvider"/>. Reads the instruction
/// from the <c>SystemInstruction</c> configuration section (with live reload via
/// <see cref="IOptionsMonitor{T}"/>), falling back to a safe default when no
/// instruction has been configured.
/// </summary>
public sealed class ConfigurationSystemInstructionProvider : ISystemInstructionProvider
{
    private const string DefaultInstruction =
        "You are a helpful assistant. Answer the user's question accurately and concisely, " +
        "using only the information available to you. When your answer draws on retrieved " +
        "sources, cite them.";

    private readonly IOptionsMonitor<SystemInstructionSettings> _options;

    public ConfigurationSystemInstructionProvider(IOptionsMonitor<SystemInstructionSettings> options) =>
        _options = options;

    public Task<SystemInstructionSettings> GetCurrentAsync(CancellationToken cancellationToken = default)
    {
        var configured = _options.CurrentValue;

        if (string.IsNullOrWhiteSpace(configured.InstructionText))
        {
            return Task.FromResult(new SystemInstructionSettings { InstructionText = DefaultInstruction });
        }

        return Task.FromResult(configured);
    }
}
