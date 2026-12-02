namespace LocalRag.SyncState;

/// <summary>
/// The latest self-reported status of one ingestion worker process. Each worker upserts its own
/// row on a timer, so a row whose <see cref="LastHeartbeatUtc"/> is old means the process stopped
/// or cannot reach PostgreSQL.
/// </summary>
public sealed class IngestionWorkerHeartbeat
{
    public const int MaxActivityLength = 512;
    public const int MaxErrorLength = 512;

    /// <summary>How often a running worker publishes its heartbeat.</summary>
    public static readonly TimeSpan PublishInterval = TimeSpan.FromSeconds(10);

    /// <summary>A worker that has not published for this long is treated as not running.</summary>
    public static readonly TimeSpan StaleAfter = TimeSpan.FromSeconds(45);

    /// <summary>Rows of workers silent for this long are removed so the list shows current processes.</summary>
    public static readonly TimeSpan RetainFor = TimeSpan.FromDays(1);

    public string WorkerId { get; set; } = "";

    public string Role { get; set; } = "";

    public string MachineName { get; set; } = "";

    public int ProcessId { get; set; }

    public IngestionWorkerState State { get; set; }

    public string? Activity { get; set; }

    public int PollIntervalSeconds { get; set; }

    public DateTimeOffset StartedUtc { get; set; }

    public DateTimeOffset LastHeartbeatUtc { get; set; }

    public DateTimeOffset? CycleStartedUtc { get; set; }

    public DateTimeOffset? LastCycleCompletedUtc { get; set; }

    public DateTimeOffset? NextCycleUtc { get; set; }

    public string? LastError { get; set; }

    public DateTimeOffset? LastErrorUtc { get; set; }
}

public enum IngestionWorkerState
{
    Starting,
    Working,
    Idle,
    Failed,
    Stopped,
}
