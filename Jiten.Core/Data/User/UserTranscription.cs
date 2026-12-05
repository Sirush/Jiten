namespace Jiten.Core.Data.User;

public enum TranscriptionSource
{
    Web = 0,
    Mpv = 1,
    YouTube = 2
}

public enum TranscriptionMethod
{
    Whole = 0,
    Passive = 1,
    Stream = 2
}

public enum TranscriptionStatus
{
    Uploading = 0,
    Queued = 1,
    Active = 2,
    Finishing = 3,
    Done = 4,
    Failed = 5
}

/// <summary>How the audio reached the service; usage is reported per channel.</summary>
public enum TranscriptionChannel
{
    Web = 0,
    Mpv = 1,
    YouTubeWhole = 2,
    YouTubePassive = 3
}

public enum TranscriptionPartRole
{
    Audio = 0,
    Init = 1
}

public class UserTranscription
{
    public const int TitleMaxLength = 300;
    public const int ChannelMaxLength = 200;
    public const int ExternalIdMaxLength = 64;
    public const int StreamIdMaxLength = 64;
    public const int JobIdMaxLength = 80;
    public const int FailureReasonMaxLength = 200;

    public Guid Id { get; set; }
    public string UserId { get; set; } = default!;

    public TranscriptionSource Source { get; set; }

    /// <summary>The video ID for YouTube; one row per user and video there, so a second session continues the first.</summary>
    public string? ExternalId { get; set; }

    public string Title { get; set; } = "";
    public string? Channel { get; set; }

    /// <summary>JSON array of the words the uploader listed; input for the vocabulary sent to the worker.</summary>
    public string? Terms { get; set; }

    public TranscriptionMethod Method { get; set; }
    public TranscriptionStatus Status { get; set; }

    /// <summary>What the uploader declared; the worker's measure is <see cref="AudioSeconds"/>.</summary>
    public double DeclaredSeconds { get; set; }

    /// <summary>Length of the audio that lines exist for.</summary>
    public double AudioSeconds { get; set; }

    public long TotalBytes { get; set; }
    public long ReceivedBytes { get; set; }
    public int PartCount { get; set; }

    /// <summary>Every byte of the declared file was transcribed; such a row answers a later start as complete and is never sent again.</summary>
    public bool Complete { get; set; }

    /// <summary>The queue job that has not answered yet; a row without one has nothing running.</summary>
    public string? JobId { get; set; }

    public int JobSequence { get; set; }
    public DateTime? JobQueuedAt { get; set; }

    /// <summary>Passive and stream: lines from this time on, in <see cref="StableStreamId"/>, may still change.</summary>
    public double? StableUntil { get; set; }

    public string? StableStreamId { get; set; }
    public int LastSegmentSequence { get; set; } = -1;

    /// <summary>JSON array of <see cref="TranscriptLine"/>, ordered by start.</summary>
    public string Lines { get; set; } = "[]";

    public int LineCount { get; set; }
    public int NextLineId { get; set; } = 1;

    /// <summary>Bumped on every change to the lines; a poll names the last one it saw.</summary>
    public int Revision { get; set; }

    /// <summary>JSON array of the last changes (revision and time span), so a poll gets only the span that moved.</summary>
    public string Changes { get; set; } = "[]";

    /// <summary>JSON array of [start, end] pairs of video time that lines exist for.</summary>
    public string CoveredRanges { get; set; } = "[]";

    public string? FailureReason { get; set; }

    public DateTime CreatedAt { get; set; }
    public DateTime UpdatedAt { get; set; }
    public DateTime? LastUploadAt { get; set; }
    public DateTime? QueuedAt { get; set; }
    public DateTime? CompletedAt { get; set; }

    public TranscriptionChannel UsageChannel => ChannelFor(Source, Method);

    public static TranscriptionChannel ChannelFor(TranscriptionSource source, TranscriptionMethod method) => source switch
    {
        TranscriptionSource.Web => TranscriptionChannel.Web,
        TranscriptionSource.Mpv => TranscriptionChannel.Mpv,
        TranscriptionSource.YouTube => method == TranscriptionMethod.Passive ? TranscriptionChannel.YouTubePassive : TranscriptionChannel.YouTubeWhole,
        _ => throw new ArgumentOutOfRangeException(nameof(source), source, null)
    };
}

/// <summary>Uploaded audio waiting for the worker; the row and its file go as soon as its lines are stored.</summary>
public class UserTranscriptionPart
{
    public long Id { get; set; }
    public Guid TranscriptionId { get; set; }
    public int Sequence { get; set; }
    public TranscriptionPartRole Role { get; set; }
    public string? StreamId { get; set; }
    public double TimestampOffset { get; set; }
    public long Bytes { get; set; }
    public string StoragePath { get; set; } = default!;

    /// <summary>Position among the inputs of the job that currently carries this part; null when no job does.</summary>
    public int? JobIndex { get; set; }

    /// <summary>False until a job has carried the part once; only such parts start a new job.</summary>
    public bool Sent { get; set; }
}

/// <summary>Kept apart from the transcripts so that deleting one leaves the account's usage history intact.</summary>
public class UserTranscriptionUsage
{
    public long Id { get; set; }
    public string UserId { get; set; } = default!;

    /// <summary>Start of the UTC hour the usage fell in.</summary>
    public DateTime Hour { get; set; }

    public TranscriptionChannel Channel { get; set; }
    public double AudioSeconds { get; set; }
    public int Transcriptions { get; set; }
    public int Failures { get; set; }
    public int Refusals { get; set; }
}

public sealed record TranscriptLine(int Id, double Start, double End, string Text, bool Provisional = false);
