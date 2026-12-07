using Jiten.Core.Data.Speech;

namespace Jiten.Api.Dtos;

public sealed record SpeechWordInputDto(string Text, string Reading, string Form, string Source, string? Revision, DateTime CreatedAt)
{
    public static SpeechWordInputDto From(SpeechWordInput row) =>
        new(row.Text, row.Reading, FormName(row.Form), row.Source == SpeechWordInputSource.Manual ? "manual" : "scan", row.Revision, row.CreatedAt);

    public static string FormName(SpeechWordInputForm form) => form == SpeechWordInputForm.Kanji ? "kanji" : "kana";

    public static SpeechWordInputForm? ParseForm(string? form) => form switch
    {
        "kana" => SpeechWordInputForm.Kana,
        "kanji" => SpeechWordInputForm.Kanji,
        _ => null
    };
}

public sealed class SaveSpeechWordInputRequest
{
    public string? Text { get; set; }
    public string? Reading { get; set; }
    public string? Form { get; set; }
}

public sealed class RemoveSpeechWordInputRequest
{
    public string? Text { get; set; }
    public string? Reading { get; set; }
}

public sealed class SetReportWordInputRequest
{
    public string? Form { get; set; }
}

public sealed class ImportSpeechWordInputsRequest
{
    public string? Revision { get; set; }

    /// <summary>Each entry is a spelling followed by its reading.</summary>
    public List<List<string>>? Words { get; set; }
}
