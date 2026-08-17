namespace LocalRag.Shared;

/// <summary>
/// The current, user-configurable system instruction applied to every chat session.
/// Backed by static config initially (Phase 2); swappable to a database-backed
/// provider in Phase 8 without changing this contract.
/// </summary>
public sealed class SystemInstructionSettings
{
    public const string SectionName = "SystemInstruction";

    public required string InstructionText { get; init; }

    public DateTimeOffset LastModified { get; init; } = DateTimeOffset.UtcNow;
}
