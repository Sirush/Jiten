using Jiten.Core;
using Jiten.Core.Data;

namespace Jiten.Parser.NameDiscovery;

/// <summary>Takes back the tokenizer's name tag from words used as ordinary vocabulary (亜人の村, 朧気な記憶, 悪魔（デーモン）達); must run once every confirmed name is marked.</summary>
internal static class NameGuesses
{
    private const int MinUses = 5;
    private const double MaxPersonRate = 0.02;
    private const double MaxBesideNameRate = 0.05;
    private const string Titles = "姫妃";

    private sealed class Tally
    {
        public int Uses;
        public int Person;
        public int BesideName;
        public bool IsConfirmed;
    }

    public static void Apply(List<List<SentenceInfo>> allTexts)
    {
        var tallies = new Dictionary<string, Tally>(StringComparer.Ordinal);
        foreach (var sentence in allTexts.SelectMany(static s => s))
        {
            for (int i = 0; i < sentence.Words.Count; i++)
            {
                var (word, position, length) = sentence.Words[i];
                if (!IsKanjiWord(word.Text))
                    continue;

                if (!tallies.TryGetValue(word.Text, out var tally))
                    tallies[word.Text] = tally = new Tally();
                tally.Uses++;
                tally.IsConfirmed |= word.IsPersonNameContext || word.IsDiscoveredName || IsAddressed(sentence.Words, i);
                var cues = NameCandidateExtractor.CuesAround(sentence.Text, position, length);
                if (cues.Acts || cues.Owns || cues.IsCalled)
                    tally.Person++;
                if (IsBesideName(sentence.Words, i))
                    tally.BesideName++;
            }
        }

        foreach (var sentence in allTexts.SelectMany(static s => s))
        {
            for (int i = 0; i < sentence.Words.Count; i++)
            {
                var word = sentence.Words[i].word;
                if (!IsGuess(word) || !Parser.HasNonNameLookup(word.Text))
                    continue;

                if (word.Text == "達")
                    TakeBack(word, PartOfSpeech.Suffix);
                else if (word.Text is [var kanji] && Titles.Contains(kanji))
                    TakeBack(word);
                else if (!IsKanjiWord(word.Text) || word.HasPartOfSpeechSection(PartOfSpeechSection.PlaceName))
                    continue;
                else if (Parser.HasNonNameLookup(word.Text, PartOfSpeech.Pronoun) && !IsBesideName(sentence.Words, i))
                    TakeBack(word, PartOfSpeech.Pronoun);
                else if (IsNaAdjective(sentence.Words, i))
                    TakeBack(word, PartOfSpeech.NaAdjective);
                else if (IsVocabulary(tallies[word.Text]) && !word.HasPartOfSpeechSection(PartOfSpeechSection.FamilyName))
                    TakeBack(word);
            }
        }
    }

    private static bool IsVocabulary(Tally t) =>
        !t.IsConfirmed && t.Uses >= MinUses && t.Person <= t.Uses * MaxPersonRate && t.BesideName <= t.Uses * MaxBesideNameRate;

    private static bool IsGuess(WordInfo word) =>
        word is { IsPersonNameContext: false, IsDiscoveredName: false, PreMatchedWordId: null } && IsTagged(word);

    private static bool IsTagged(WordInfo word) =>
        PosMapper.IsNameLikeSudachiNoun(word.PartOfSpeech, word.PartOfSpeechSection1, word.PartOfSpeechSection2, word.PartOfSpeechSection3);

    private static bool IsKanjiWord(string text) => text.Length > 1 && text.All(JapaneseTextHelper.IsKanji);

    private static bool IsBesideName(List<(WordInfo word, int position, int length)> words, int index) =>
        (index > 0 && NameDiscoveryRuntime.IsAdjacent(words, index) && IsPerson(words[index - 1].word))
        || (index + 1 < words.Count && NameDiscoveryRuntime.IsAdjacent(words, index + 1) && IsPerson(words[index + 1].word));

    private static bool IsAddressed(List<(WordInfo word, int position, int length)> words, int index) =>
        index + 1 < words.Count && NameDiscoveryRuntime.IsAdjacent(words, index + 1)
        && (NameDiscoveryRuntime.IsHonorificSuffix(words[index + 1].word) || words[index + 1].word.Text is "どの" or "先生" or "先輩");

    private static bool IsPerson(WordInfo word) =>
        word.IsPersonNameContext || word.IsDiscoveredName || (IsKanjiWord(word.Text) && !Parser.HasNonNameLookup(word.Text))
        || (IsTagged(word) && !word.HasPartOfSpeechSection(PartOfSpeechSection.PlaceName));

    private static bool IsNaAdjective(List<(WordInfo word, int position, int length)> words, int index)
    {
        if (index + 1 >= words.Count || !NameDiscoveryRuntime.IsAdjacent(words, index + 1))
            return false;

        var text = words[index].word.Text;
        return words[index + 1].word.Text switch
        {
            "な" or "なる" => Parser.HasNonNameLookup(text, PartOfSpeech.NaAdjective),
            "に" or "ながら" or "ながらも" => Parser.HasNonNameLookup(text, PartOfSpeech.NaAdjective) && !Parser.HasNonNameLookup(text, PartOfSpeech.Noun),
            _ => false
        };
    }

    /// <summary>The tokenizer's reading goes too: it is the one of the name (亜人 ツグト).</summary>
    private static void TakeBack(WordInfo word, PartOfSpeech pos = PartOfSpeech.Noun)
    {
        word.PartOfSpeech = pos;
        word.PartOfSpeechSection1 = PartOfSpeechSection.None;
        word.PartOfSpeechSection2 = PartOfSpeechSection.None;
        word.PartOfSpeechSection3 = PartOfSpeechSection.None;
        word.Reading = string.Empty;
    }
}
