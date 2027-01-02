using Jiten.Core;
using Jiten.Core.Data;

namespace Jiten.Parser;

/// <summary>妾 is わらわ "I" in a work where a character calls herself that (妾は…), and めかけ "mistress" elsewhere; one sentence rarely tells, so the whole work decides.</summary>
internal static class WarawaPronoun
{
    private const string Mistress = "妾";
    private const int WarawaWordId = 1347580;
    private const int MinOpeningShare = 3;

    private static readonly HashSet<string> OpeningParticles = ["は", "が", "の", "も", "に", "を", "と", "こそ", "には", "にも"];

    public static void Apply(List<List<SentenceInfo>> allTexts)
    {
        List<WordInfo> uses = [];
        int openings = 0;
        foreach (var sentence in allTexts.SelectMany(static s => s))
        {
            for (int i = 0; i < sentence.Words.Count; i++)
            {
                var word = sentence.Words[i].word;
                if (word.Text != Mistress || (i > 0 && sentence.Words[i - 1].word.Text is "お" or "御"))
                    continue;

                uses.Add(word);
                if (IsOpening(sentence, i))
                    openings++;
            }
        }

        if (openings == 0 || openings * MinOpeningShare < uses.Count)
            return;

        foreach (var word in uses)
        {
            word.PartOfSpeech = PartOfSpeech.Pronoun;
            word.Reading = "ワラワ";
            word.PinTo(WarawaWordId, 0);
        }
    }

    private static bool IsOpening(SentenceInfo sentence, int index)
    {
        int position = sentence.Words[index].position;
        if (position > 0 && char.IsLetterOrDigit(sentence.Text[position - 1]))
            return false;
        if (index + 1 >= sentence.Words.Count || !OpeningParticles.Contains(sentence.Words[index + 1].word.Text))
            return false;

        return !(sentence.Words[index + 1].word.Text == "の" && index + 2 < sentence.Words.Count
                 && sentence.Words[index + 2].word.Text.StartsWith('子'));
    }
}
