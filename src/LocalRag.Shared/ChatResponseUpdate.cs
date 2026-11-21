namespace LocalRag.Shared;

public sealed record ChatResponseUpdate(string? Text, IReadOnlyList<Citation>? Citations);
