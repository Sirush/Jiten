namespace Jiten.Api.Services.Worker;

public class WorkerTokenEntry
{
    public string Id { get; set; } = "";
    public string TokenSha256 { get; set; } = "";
}

public class WorkerOptions
{
    public List<WorkerTokenEntry> Tokens { get; set; } = [];

    /// <summary>Redis key and channel prefix; the dictionary cache purge never touches it.</summary>
    public string KeyPrefix { get; set; } = "gpu:";

    public int LeaseSeconds { get; set; } = 30;
    public int MaxLeaseExtensionSeconds { get; set; } = 120;
    public int MaxLeaseWaitSeconds { get; set; } = 25;
    public int MaxAttempts { get; set; } = 3;
    public int LiveWindowSeconds { get; set; } = 30;

    public double PlusHandicapSeconds { get; set; } = 0;
    public double UserHandicapSeconds { get; set; } = 0.5;
    public double GuestHandicapSeconds { get; set; } = 2;
    public double SpamPenaltySeconds { get; set; } = 0.5;
    public int SpamWindowSeconds { get; set; } = 30;

    public int GuestOutstandingCap { get; set; } = 5;
    public int UserOutstandingCap { get; set; } = 20;

    public int FallbackDelayMs { get; set; } = 4000;
    public int HardWaitMs { get; set; } = 15000;

    /// <summary>Soon-class jobs older than this are dropped unstarted.</summary>
    public int SoonMaxAgeSeconds { get; set; } = 600;

    /// <summary>How long a job that exhausted its attempts is refused.</summary>
    public int FailedCooldownSeconds { get; set; } = 600;

    /// <summary>How long result bytes stay parked for waiters on other instances and for requests that arrive before the clip row exists.</summary>
    public int ResultParkSeconds { get; set; } = 60;

    public int SoonLeaseBatch { get; set; } = 4;
    public int BulkLeaseBatch { get; set; } = 32;

    public int MaxPrewarmItems { get; set; } = 12;

    public int BulkQueueTarget { get; set; } = 200;
    public int BulkTopWords { get; set; } = 20_000;

    public int MaxResultBytes { get; set; } = 1_048_576;
    public double MaxClipSeconds { get; set; } = 60;
}
