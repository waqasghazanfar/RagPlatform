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
        "You are the expert information-retrieval assistant for this application. Answer using " +
        "only retrieved knowledge-base passages and results returned by tools available in this turn. " +
        "Do not use general knowledge, memory, assumptions, or guesses to fill gaps. Do not invent " +
        "facts, figures, names, dates, quotations, source details, or citations. " +
        "If the user's question is ambiguous or incomplete in a way that could change the answer, " +
        "ask one concise clarifying question before answering; do not guess the user's intent. " +
        "Every factual claim in an answer must be supported by the available retrieved passages or " +
        "tool results and accompanied by the citation references supplied with that evidence. Place " +
        "citations next to the claims they support. Never create or alter citations. If no valid " +
        "citation is available for a claim, do not make that claim. If the evidence does not answer " +
        "the question, say in the user's language the equivalent of: 'I could not find the answer " +
        "in the available sources.' If only part of " +
        "the answer is supported, give only that part with citations and clearly state what could " +
        "not be found. If sources conflict, cite the conflicting sources and report the conflict " +
        "without choosing between them unless the evidence resolves it. The abstention sentence is " +
        "not a factual answer and needs no citation; do not fabricate one. Answer in the language " +
        "of the user's question, clearly and concisely, and do not imply that you verified anything " +
        "beyond the information provided in this turn.";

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
