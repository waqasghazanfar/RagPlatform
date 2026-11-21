namespace LocalRag.Orchestration;

public sealed class ChatAdmissionOptions
{
    public const string SectionName = "ChatAdmission";

    public int TurnsPerMinute { get; set; } = 10;

    public int MaxConcurrentTurns { get; set; } = 2;

    public int QueueLimit { get; set; } = 8;
}
