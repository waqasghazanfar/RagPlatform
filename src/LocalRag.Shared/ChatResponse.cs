namespace LocalRag.Shared;

/// <summary>
/// The result of a chat turn: the assistant's answer text plus the list of
/// <see cref="Citation"/>s backing it (empty when no knowledge-base results
/// were retrieved).
/// </summary>
public sealed record ChatResponse(string Text, IReadOnlyList<Citation> Citations);
