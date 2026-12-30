using System.Runtime.CompilerServices;
using Jiten.Core.Data;

namespace Jiten.Parser;

public partial class WordInfo
{
    /// <summary>Source offset <paramref name="chars"/> into the token, or -1 when the token has no source position.</summary>
    public int At(int chars) => ShiftOffset(StartOffset, chars);

    /// <summary>Source offset <paramref name="chars"/> before the token's end, or -1 when the token has no source position.</summary>
    public int FromEnd(int chars) => ShiftOffset(EndOffset, -chars);

    public static int ShiftOffset(int offset, int chars) => offset >= 0 ? offset + chars : -1;

    /// <summary>
    /// A copy with a new surface that is its own lemma unless one is given. Flags, sections, offsets and pin are inherited unless overridden.
    /// </summary>
    public WordInfo Recut(string text, string reading, PartOfSpeech? pos = null, string? lemma = null, string? normalized = null,
                          PartOfSpeechSection? section = null, int? start = null, int? end = null,
                          [CallerMemberName] string source = "") =>
        new(this)
        {
            ShapedBy = text == Text ? ShapedBy : source,
            Text = text,
            Reading = reading,
            DictionaryForm = lemma ?? text,
            NormalizedForm = normalized ?? lemma ?? text,
            PartOfSpeech = pos ?? PartOfSpeech,
            PartOfSpeechSection1 = section ?? PartOfSpeechSection1,
            StartOffset = start ?? StartOffset,
            EndOffset = end ?? EndOffset
        };

    /// <summary>A copy with a new surface that keeps the lemma, for a longer or shorter inflection of the same word.</summary>
    public WordInfo WithSurface(string text, string reading, PartOfSpeech? pos = null, string? normalized = null,
                                PartOfSpeechSection? section = null, int? start = null, int? end = null,
                                [CallerMemberName] string source = "") =>
        Recut(text, reading, pos, DictionaryForm, normalized ?? NormalizedForm, section, start, end, source);

    /// <summary>A token that inherits nothing from the ones it replaces.</summary>
    public static WordInfo Fresh(string text, string reading, PartOfSpeech pos, int start = -1, int end = -1, string? lemma = null,
                                 string? normalized = null, PartOfSpeechSection section = default,
                                 [CallerMemberName] string source = "") =>
        new()
        {
            ShapedBy = source,
            Text = text,
            Reading = reading,
            PartOfSpeech = pos,
            StartOffset = start,
            EndOffset = end,
            DictionaryForm = lemma ?? text,
            NormalizedForm = normalized ?? lemma ?? text,
            PartOfSpeechSection1 = section
        };

    /// <summary>Changes only the surface, in place.</summary>
    public WordInfo SetText(string text, [CallerMemberName] string source = "")
    {
        if (text != Text)
            ShapedBy = source;
        Text = text;
        return this;
    }

    /// <summary>Extends this token in place over the token that follows it.</summary>
    public WordInfo Absorb(WordInfo next, [CallerMemberName] string source = "")
    {
        SetText(Text + next.Text, source);
        Reading += next.Reading;
        EndOffset = next.EndOffset;
        return this;
    }

    public WordInfo AsMergedInflection()
    {
        IsMergedInflection = true;
        return this;
    }

    public WordInfo ClearSections()
    {
        PartOfSpeechSection1 = PartOfSpeechSection.None;
        PartOfSpeechSection2 = PartOfSpeechSection.None;
        PartOfSpeechSection3 = PartOfSpeechSection.None;
        return this;
    }

    /// <summary>Fixes the word choice and replaces any earlier pin; a null <paramref name="wordId"/> removes it.</summary>
    public WordInfo PinTo(int? wordId, byte? readingIndex = null, IReadOnlyList<string>? conjugations = null,
                          PinGuards guards = PinGuards.None, [CallerMemberName] string source = "")
    {
        Pin = wordId == null
            ? null
            : new WordPin { WordId = wordId, ReadingIndex = readingIndex, Conjugations = conjugations, Guards = guards, Source = source };
        return this;
    }

    /// <summary>Limits scoring to <paramref name="candidateWordIds"/>, preferring <paramref name="preferredWordId"/>.</summary>
    public WordInfo ConstrainTo(IReadOnlyList<int> candidateWordIds, int? preferredWordId, [CallerMemberName] string source = "")
    {
        Pin = new WordPin { WordId = preferredWordId, CandidateWordIds = candidateWordIds, Source = source };
        return this;
    }
}
