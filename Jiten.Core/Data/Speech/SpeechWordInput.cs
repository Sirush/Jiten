namespace Jiten.Core.Data.Speech;

public enum SpeechWordInputForm : short
{
    Kana = 0,
    Kanji = 1
}

public enum SpeechWordInputSource : short
{
    Scan = 0,
    Manual = 1
}

/// <summary>Which written form of a word the speech worker is given, for words where the computed choice is wrong. Keyed by spelling and reading, as that is all the worker sees.</summary>
public class SpeechWordInput
{
    public string Text { get; set; } = "";

    /// <summary>In hiragana, as JapaneseTextHelper.ToHiragana gives it, so it compares equal to the reading the word facts carry.</summary>
    public string Reading { get; set; } = "";

    public SpeechWordInputForm Form { get; set; }
    public SpeechWordInputSource Source { get; set; }
    public string? Revision { get; set; }
    public DateTime CreatedAt { get; set; }
}
