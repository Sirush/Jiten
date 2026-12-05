using System.Text.Json;
using System.Text.Json.Serialization;
using Jiten.Core.Data.User;

namespace Jiten.Api.Services.Transcription;

public enum TranscriptionError
{
    Invalid,
    NotFound,
    Conflict,
    LimitReached
}

/// <summary>The code is what clients switch on and word their own text from; the message is for clients that show none of their own.</summary>
public sealed record TranscriptionRefusal(TranscriptionError Error, string Code, string Message, int? RetryAfterSeconds = null);

public readonly record struct TranscriptionOutcome<T>(T? Value, TranscriptionRefusal? Refusal)
{
    public static implicit operator TranscriptionOutcome<T>(T value) => new(value, null);
    public static implicit operator TranscriptionOutcome<T>(TranscriptionRefusal refusal) => new(default, refusal);
}

public sealed record TranscriptionStartRequest(
    string? Source,
    string? ExternalId = null,
    double DurationSeconds = 0,
    string? Method = null,
    long TotalBytes = 0,
    string? Language = null,
    string? Title = null,
    string? Channel = null,
    List<string>? Terms = null);

public sealed record TranscriptionFinishRequest(long? TotalBytes = null);

public sealed record TranscriptionStartResponse(
    Guid Id,
    string Status,
    IReadOnlyList<string> Methods,
    bool Complete,
    int Revision,
    IReadOnlyList<double[]> CoveredRanges);

public sealed record TranscriptionLookupResponse(
    Guid Id,
    string Status,
    string Method,
    bool Complete,
    int Revision,
    int LineCount,
    IReadOnlyList<double[]> CoveredRanges);

public sealed record TranscriptionDto(
    Guid Id,
    string Source,
    string? ExternalId,
    string Title,
    string? Channel,
    string Method,
    string Status,
    double AudioSeconds,
    double DeclaredSeconds,
    int LineCount,
    DateTime CreatedAt,
    DateTime? CompletedAt,
    string? FailureReason);

public sealed record TranscriptionLimits(long MaxFileBytes, double MaxFileSeconds, int PartBytes, int TitleMaxLength, double FairUseHoursPerDay);

public sealed record TranscriptionListResponse(IReadOnlyList<TranscriptionDto> Items, bool HasMore, TranscriptionLimits Limits);

public sealed record TranscriptionStatusResponse(IReadOnlyList<TranscriptionDto> Items);

public sealed record TranscriptionLinesResponse(
    int Revision,
    string Status,
    int LineCount,
    IReadOnlyList<double[]> CoveredRanges,
    double? From,
    double? To,
    IReadOnlyList<TranscriptLine>? Lines);

public sealed record TranscriptionDownload(byte[] Content, string ContentType, string FileName);

public sealed record TranscriptChange(int Revision, double From, double? To);

public sealed class WorkerTranscriptLine
{
    public double Start { get; set; }
    public double End { get; set; }
    public string? Text { get; set; }
}

public sealed class WorkerTranscriptRange
{
    public double Start { get; set; }
    public double End { get; set; }
}

public sealed class WorkerTranscriptInput
{
    public int Index { get; set; }
    public double Start { get; set; }
    public double End { get; set; }
}

public sealed class WorkerTranscriptResult
{
    public double AudioSeconds { get; set; }
    public List<WorkerTranscriptLine>? Lines { get; set; }
    public List<WorkerTranscriptRange>? Runs { get; set; }
    public List<WorkerTranscriptInput>? Inputs { get; set; }
    public double? StableUntil { get; set; }

    /// <summary>Segments mode: inputs from this index on hold audio the next job still needs.</summary>
    public int? KeepFrom { get; set; }
}

/// <summary>The lowercased member name is the wire name; a value the enum does not define throws rather than passing for another.</summary>
public static class WireName<T> where T : struct, Enum
{
    private static readonly Dictionary<string, T> Values = Enum.GetValues<T>().ToDictionary(v => v.ToString().ToLowerInvariant());

    public static string Of(T value) =>
        Enum.IsDefined(value) ? value.ToString().ToLowerInvariant() : throw new ArgumentOutOfRangeException(nameof(value), value, null);

    public static bool TryParse(string? text, out T value) => Values.TryGetValue(text?.Trim().ToLowerInvariant() ?? "", out value);
}

public static class TranscriptionJson
{
    public static readonly JsonSerializerOptions Web = new(JsonSerializerDefaults.Web)
    {
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull
    };

    public static List<TranscriptLine> Lines(string json) => JsonSerializer.Deserialize<List<TranscriptLine>>(json, Web) ?? [];
    public static List<double[]> Ranges(string json) => JsonSerializer.Deserialize<List<double[]>>(json, Web) ?? [];
    public static List<TranscriptChange> Changes(string json) => JsonSerializer.Deserialize<List<TranscriptChange>>(json, Web) ?? [];
    public static string Write<T>(T value) => JsonSerializer.Serialize(value, Web);
}

public static class TranscriptRanges
{
    private const double JoinTolerance = 0.5;

    public static List<double[]> Add(List<double[]> ranges, double start, double end)
    {
        if (end <= start) return ranges;
        var merged = new List<double[]>();
        foreach (var range in ranges.Append([start, end]).OrderBy(r => r[0]))
        {
            if (merged.Count > 0 && range[0] <= merged[^1][1] + JoinTolerance)
                merged[^1][1] = Math.Max(merged[^1][1], range[1]);
            else
                merged.Add([range[0], range[1]]);
        }

        return merged;
    }

    public static double Length(IEnumerable<double[]> ranges) => ranges.Sum(r => r[1] - r[0]);
}
