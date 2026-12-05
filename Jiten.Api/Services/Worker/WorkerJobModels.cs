namespace Jiten.Api.Services.Worker;

/// <summary>Numeric order is priority order; a lower class is served only when every higher one is empty.</summary>
public enum WorkerJobClass
{
    Bulk = 0,
    Soon = 1,
    Waiting = 2
}

public enum RequesterTier
{
    Guest,
    User,
    Plus
}

public enum EnqueueOutcome
{
    Created,
    Joined,
    CapExceeded,
    RecentlyFailed
}

public enum WorkerJobState
{
    None,
    Queued,
    Leased
}

public enum WorkerJobSignal
{
    Done,
    Failed
}

public sealed record WorkerRequester(string Id, RequesterTier Tier);

/// <summary>The target is opaque to the queue and never sent to a worker; it comes back on completion to say where the result goes.</summary>
public sealed record WorkerJobSpec(string Id, string Kind, string Lane, string PayloadJson, string Target = "");

public sealed record LeasedWorkerJob(string Id, string Kind, string PayloadJson, int LeaseSeconds);

public static class WorkerJobKinds
{
    public const string SpeechCapability = "speech";
    public const string SpeechWord = "speech.word";
    public const string SpeechSentence = "speech.sentence";

    public const string TranscribeCapability = "transcribe";
    public const string Transcribe = "transcribe";

    /// <summary>Transcription jobs queue under this name in their own lane; the leading character keeps it from ever matching a voice id, which is the lane of a speech job.</summary>
    public const string TranscribeLane = "+transcribe";

    public const string TranscribeJobPrefix = "tr.";
}

public static class WorkerJobScoring
{
    /// <summary>Whole milliseconds, so a score survives Lua number formatting exactly.</summary>
    public static long HandicapMs(RequesterTier tier, WorkerOptions options) => (long)Math.Round(1000 * tier switch
    {
        RequesterTier.Plus => options.PlusHandicapSeconds,
        RequesterTier.User => options.UserHandicapSeconds,
        _ => options.GuestHandicapSeconds
    });

    public static long PenaltyMs(WorkerOptions options) => (long)Math.Round(options.SpamPenaltySeconds * 1000);

    public static int LeaseBatch(WorkerJobClass jobClass, int max, WorkerOptions options) => jobClass switch
    {
        WorkerJobClass.Waiting => 1,
        WorkerJobClass.Soon => Math.Max(1, Math.Min(max, options.SoonLeaseBatch)),
        _ => Math.Max(1, Math.Min(max, options.BulkLeaseBatch))
    };

    public static int OutstandingCap(WorkerRequester requester, WorkerOptions options) =>
        requester.Tier == RequesterTier.Guest ? options.GuestOutstandingCap : options.UserOutstandingCap;
}
