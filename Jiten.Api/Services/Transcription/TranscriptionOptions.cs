namespace Jiten.Api.Services.Transcription;

public class TranscriptionOptions
{
    /// <summary>Methods a new session may use, in the order clients should try them; an empty list turns new sessions off.</summary>
    public List<string> AllowedMethods { get; set; } = ["stream", "whole", "passive"];

    public double FairUseHoursPerDay { get; set; } = 100;

    public double MaxFileSeconds { get; set; } = 6 * 3600;
    public long MaxFileBytes { get; set; } = 300L * 1024 * 1024;
    public int MaxPartBytes { get; set; } = 8 * 1024 * 1024;
    public int MaxWaitingFiles { get; set; } = 20;
    public int MaxStoredTranscripts { get; set; } = 2000;

    /// <summary>Size of the inputs a stream upload is cut into; the worker gets the last one again with the next job, so a smaller size repeats less decoding.</summary>
    public int StreamInputBytes { get; set; } = 1024 * 1024;

    public int MaxSegmentBytes { get; set; } = 4 * 1024 * 1024;
    public int MaxInputsPerJob { get; set; } = 40;

    /// <summary>Audio uploads one session may have waiting for the worker; further ones are refused until some are transcribed.</summary>
    public int MaxPendingSegments { get; set; } = 60;
    public int SegmentUploadsPerMinute { get; set; } = 6;
    public int PollsPerMinute { get; set; } = 30;
    public int PartUploadsPerMinute { get; set; } = 240;

    public int SessionIdleSeconds { get; set; } = 600;
    public int AbandonedUploadSeconds { get; set; } = 3600;

    /// <summary>A job the queue no longer knows is treated as lost once it is this old.</summary>
    public int LostJobSeconds { get; set; } = 60;

    /// <summary>Spacing between one user's queued files in the queue order, so other users' files fit in between.</summary>
    public int TurnSpacingSeconds { get; set; } = 600;

    public int MaxResultBytes { get; set; } = 4 * 1024 * 1024;
    public int MaxLines { get; set; } = 40_000;
    public int MaxLineChars { get; set; } = 2000;
    public int MaxTerms { get; set; } = 100;

    /// <summary>Off until a generated list has been measured against a hand-written one.</summary>
    public bool GenerateVocabulary { get; set; }

    public int MaxConfusionsPerTerm { get; set; } = 5;
}
