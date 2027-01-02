using Jiten.Core.Data;
using WanaKanaShaapu;

namespace Jiten.Parser
{
    public static partial class Parser
    {
        private static void RepairLongVowels(List<SentenceInfo> sentences)
        {
            foreach (var sentence in sentences)
            {
                var words = sentence.Words;
                if (words.Count == 0)
                    continue;

                var result = new List<(WordInfo word, int position, int length)>(words.Count);
                int i = words.Count - 1;

                while (i >= 0)
                {
                    var word = words[i].word;

                    if (word.Text == "ー" && word.PartOfSpeech == PartOfSpeech.SupplementarySymbol)
                    {
                        if (i == 0)
                        {
                            i--;
                            continue;
                        }

                        // Sudachi splits あげるー into あげ+る+ー.
                        if (i >= 2)
                        {
                            var detached = words[i - 1].word;
                            var verbBefore = words[i - 2].word;
                            if (detached.Text is "る" or "す"
                                && detached.PartOfSpeech is PartOfSpeech.Noun or PartOfSpeech.Verb or PartOfSpeech.Auxiliary
                                && verbBefore.PartOfSpeech is PartOfSpeech.Verb or PartOfSpeech.Auxiliary)
                            {
                                verbBefore.SetText(verbBefore.Text + detached.Text);
                                int cLen = words[i - 2].length + words[i - 1].length;
                                result.Add((verbBefore, words[i - 2].position, cLen));
                                i -= 3;
                                continue;
                            }
                        }

                        bool found = false;
                        for (int combineCount = Math.Min(4, i); combineCount >= 1; combineCount--)
                        {
                            var combined = ConcatTokenTexts(words, i - combineCount, combineCount);

                            var withBar = combined + "ー";
                            string? withBarHiragana;
                            try { withBarHiragana = KanaConverter.ToHiragana(withBar); }
                            catch { withBarHiragana = null; }

                            if (withBarHiragana != null &&
                                _lookups.TryGetValue(withBarHiragana, out var idsWithBar) && idsWithBar.Count > 0)
                            {
                                var first = words[i - combineCount];
                                first.word.SetText(withBar);
                                int cLen = 0;
                                for (int j = i - combineCount; j <= i; j++)
                                    cLen += words[j].length;
                                result.Add((first.word, first.position, cLen));
                                i -= combineCount + 1;
                                found = true;
                                break;
                            }

                            string? withoutBarHiragana;
                            try { withoutBarHiragana = KanaConverter.ToHiragana(combined); }
                            catch { withoutBarHiragana = null; }

                            if (withoutBarHiragana != null &&
                                _lookups.TryGetValue(withoutBarHiragana, out var idsWithout) && idsWithout.Count > 0)
                            {
                                var first = words[i - combineCount];
                                first.word.SetText(combined);
                                int cLen = 0;
                                for (int j = i - combineCount; j < i; j++)
                                    cLen += words[j].length;
                                result.Add((first.word, first.position, cLen));
                                i -= combineCount + 1;
                                found = true;
                                break;
                            }
                        }

                        if (!found)
                        {
                            var prev = words[i - 1];
                            if (!prev.word.Text.EndsWith('ー'))
                            {
                                prev.word.SetText(prev.word.Text + "ー");
                                words[i - 1] = (prev.word, prev.position, prev.length + words[i].length);
                            }
                            i--;
                        }

                        continue;
                    }

                    if (word.Text.EndsWith('ー') && word.Text != "ー")
                    {
                        var withoutBar = word.Text.Replace("ー", "");
                        if (withoutBar.Length > 2 && WanaKana.IsKatakana(withoutBar))
                        {
                            result.Add(words[i]);
                            i--;
                            continue;
                        }

                        int maxBackward = Math.Min(5, i);
                        bool merged = false;

                        for (int k = maxBackward; k >= 1; k--)
                        {
                            bool hasParticle = false;
                            for (int j = i - k; j < i; j++)
                            {
                                var w = words[j].word;
                                if (w.PartOfSpeech == PartOfSpeech.Particle && w.DictionaryForm == w.Text)
                                {
                                    hasParticle = true;
                                    break;
                                }
                            }
                            if (hasParticle) continue;

                            var candidateSurface = ConcatTokenTexts(words, i - k, k + 1);
                            candidateSurface = MultiLongVowelRegex.Replace(candidateSurface, "ー");

                            if (TryLongVowelLookup(candidateSurface, useKanaNormalizer: false))
                            {
                                var first = words[i - k];
                                first.word.SetText(candidateSurface);
                                int cLen = 0;
                                for (int j = i - k; j <= i; j++) cLen += words[j].length;
                                result.Add((first.word, first.position, cLen));
                                i -= k + 1;
                                merged = true;
                                break;
                            }

                            var candidateKey = candidateSurface.TrimEnd('ー');
                            if (candidateKey.Length > 0 && TryLongVowelLookup(candidateKey))
                            {
                                var first = words[i - k];
                                first.word.SetText(candidateSurface);
                                int cLen = 0;
                                for (int j = i - k; j <= i; j++) cLen += words[j].length;
                                result.Add((first.word, first.position, cLen));
                                i -= k + 1;
                                merged = true;
                                break;
                            }

                        }

                        if (!merged && i > 0 && word.Text is "るー" or "すー")
                        {
                            var prev = words[i - 1];
                            var kana = word.Text[0].ToString();
                            var combined = prev.word.Text + kana;

                            bool shouldMerge =
                                TryLongVowelLookup(combined) || TryDeconjugatedLongVowelLookup(combined) ||
                                (word.Text == "るー" && prev.word.PartOfSpeech is PartOfSpeech.Verb or PartOfSpeech.Auxiliary) ||
                                (word.Text == "すー" && prev.word.Text.EndsWith('で'));

                            if (shouldMerge)
                            {
                                prev.word.SetText(combined);
                                int cLen = words[i - 1].length + words[i].length;
                                result.Add((prev.word, prev.position, cLen));
                                i -= 2;
                                merged = true;
                            }
                        }

                        if (!merged)
                        {
                            if (!TryLongVowelLookup(word.Text, useKanaNormalizer: false))
                            {
                                var singleKey = word.Text.TrimEnd('ー');

                                if (!(singleKey.Length == 2
                                      && word.PartOfSpeech is not PartOfSpeech.Auxiliary and not PartOfSpeech.Particle and not PartOfSpeech.Verb
                                      && !(word.PartOfSpeech == PartOfSpeech.Noun && !word.DictionaryForm.Contains('ー'))
                                      && !(word.PartOfSpeech == PartOfSpeech.Interjection && TryLongVowelLookup(singleKey))
                                      && TryResolveAdjStem(word, singleKey)) &&
                                    !TryLongVowelLookup(word.Text))
                                {
                                    if (singleKey.Length > 0 &&
                                        (TryLongVowelLookup(singleKey) || TryDeconjugatedLongVowelLookup(singleKey)))
                                    {
                                        if (string.IsNullOrEmpty(word.DictionaryForm) ||
                                            word.DictionaryForm == word.Text ||
                                            !TryLongVowelLookup(word.DictionaryForm))
                                        {
                                            word.SetText(singleKey);
                                        }
                                    }
                                }
                            }

                            result.Add(words[i]);
                            i--;
                        }

                        continue;
                    }

                    result.Add(words[i]);
                    i--;
                }

                result.Reverse();
                sentence.Words = result;
            }
        }

        private static bool HasLookupForCompound(string dictForm) =>
            _lookups == null || HasLookupWhere(dictForm, KanaFallback.NormalizeToHiragana,
                                               static ids => ids.Count > 0);

        private static bool TryLongVowelLookup(string text, bool useKanaNormalizer = true)
        {
            if (_lookups.TryGetValue(text, out var ids) && ids.Count > 0)
                return true;

            string hira;
            try
            {
                hira = KanaConverter.ToHiragana(text, convertLongVowelMark: false);
            }
            catch
            {
                return false;
            }

            if (hira != text && _lookups.TryGetValue(hira, out ids) && ids.Count > 0)
                return true;

            if (!useKanaNormalizer)
                return false;

            var normalized = KanaNormalizer.Normalize(hira);
            return normalized != hira && _lookups.TryGetValue(normalized, out ids) && ids.Count > 0;
        }

        /// <summary>Slang elongation as stem+い: ヤバー → ヤバい, スゴー → スゴい.</summary>
        private static bool TryResolveAdjStem(WordInfo word, string stem)
        {
            string hira;
            try
            {
                hira = KanaNormalizer.Normalize(
                                                KanaConverter.ToHiragana(stem, convertLongVowelMark: false));
            }
            catch
            {
                return false;
            }

            foreach (var form in Deconjugator.Instance.Deconjugate(hira))
            {
                if (form.Tags.Any(t => t == "adj-i") && form.Text == hira + "い" && HasIAdjectiveLookup(form.Text))
                {
                    word.SetText(stem + "い");
                    word.DictionaryForm = stem + "い";
                    word.PartOfSpeech = PartOfSpeech.IAdjective;
                    return true;
                }
            }

            return false;
        }

        /// <summary>Must be a real i-adjective; bare existence lets noun keys hijack interjections (いえー → 遺影).</summary>
        private static bool HasIAdjectiveLookup(string text) =>
            HasLookupWhere(text, KanaFallback.None, static ids => AnyWithPos(ids, PartOfSpeech.IAdjective));

        private static bool TryDeconjugatedLongVowelLookup(string candidateKey)
        {
            string hira;
            try
            {
                hira = KanaNormalizer.Normalize(
                                                KanaConverter.ToHiragana(candidateKey, convertLongVowelMark: false));
            }
            catch
            {
                return false;
            }

            foreach (var form in Deconjugator.Instance.Deconjugate(hira))
                if (TryLongVowelLookup(form.Text))
                    return true;

            return false;
        }
    }
}
