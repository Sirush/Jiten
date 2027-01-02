using Jiten.Core;
using Jiten.Core.Data;
using WanaKanaShaapu;

namespace Jiten.Parser
{
    public static partial class Parser
    {
        private static bool HasLexicalAdverbEntry(string text) =>
            HasLookupWhere(text, KanaFallback.ToNormalizedHiragana,
                           static ids => AnyNonNameWithPos(ids, PartOfSpeech.Adverb));

        private static bool HasConjunctionEntry(string text) =>
            HasLookupWhere(text, KanaFallback.None,
                           static ids => AnyNonNameWithPos(ids, PartOfSpeech.Conjunction));

        private static bool IsVolitionalSurface(string text)
        {
            if (text.Length < 2 || text[^1] != 'う') return false;
            return "おこそとのほもよろごぞどぼぽょ".IndexOf(text[^2]) >= 0;
        }

        private static bool HasLookup(string text) =>
            HasLookupWhere(text, KanaFallback.ToNormalizedHiragana, static ids => ids.Count > 0);

        private static int GetBestLookupPriority(string text)
        {
            if (!_lookups.TryGetValue(text, out var ids) || ids.Count == 0)
                return -1;
            int best = -1;
            foreach (var id in ids)
            {
                if (WordMeta.TryGetValue(id, out var m))
                {
                    var score = m.GetPriorityScore(JapaneseTextHelper.IsAllKana(text));
                    if (score > best) best = score;
                }
            }
            return best;
        }

        /// <summary>Rejects DictionaryForm homographs the surface can't conjugate from; no bases means allow.</summary>
        private static bool DeconjBasesAllow(string surface, string dictForm)
        {
            var forms = Deconjugator.Instance.Deconjugate(surface);
            bool anyRealBase = false;
            foreach (var f in forms)
            {
                if (f.Process.Length == 0) continue;
                anyRealBase = true;
                if (f.Text == dictForm) return true;
            }
            return !anyRealBase;
        }

        /// <summary>Non-edge positions only: バッカ → バカ, うるっさい → うるさい.</summary>
        private static string RemoveInternalSokuon(string text)
        {
            if (text.Length < 3) return text;
            Span<char> buf = stackalloc char[text.Length];
            int n = 0;
            for (int i = 0; i < text.Length; i++)
            {
                if (i > 0 && i < text.Length - 1 && text[i] is 'っ' or 'ッ') continue;
                buf[n++] = text[i];
            }
            return n == text.Length ? text : new string(buf[..n]);
        }

        private static bool HasPrioritizedMeta(int id) =>
            WordMeta.TryGetValue(id, out var meta) && meta.GetPriorityScore(true) > 0;

        // Unmarked archaic entries score about -350, all else above the name floor (-50); した+もの must not become 下物.
        private const int ArchaicOnlyPriorityFloor = -100;

        // One id must be both non-name and non-archaic; script-blind since the uk delta (10) never crosses the floor.
        private static bool HasUsableCompoundEntry(List<int> ids)
        {
            foreach (var id in ids)
                if (!_nameOnlyWordIds.Contains(id)
                    && WordMeta.TryGetValue(id, out var meta) && meta.GetPriorityScore(false) > ArchaicOnlyPriorityFloor)
                    return true;
            return false;
        }

        private static bool PrefixBreaksFollowingCompound(WordInfo prefix, WordInfo head, WordInfo following)
        {
            if (!PosMapper.IsNounForCompounding(following.PartOfSpeech) || following.Text.Length == 0)
                return false;

            return TryLookupUsableCompound(head.Text + following.Text, out _)
                   && !_lookups.ContainsKey(prefix.Text + head.Text + following.Text);
        }

        // matchedKey becomes the dictionary form: a uk compound only resolves under its hiragana spelling.
        private static bool TryLookupUsableCompound(string text, out string matchedKey)
        {
            if (_lookups.TryGetValue(text, out var ids) && ids.Count > 0
                && HasUsableCompoundEntry(ids))
            {
                matchedKey = text;
                return true;
            }

            var hiragana = KanaConverter.ToHiragana(text, convertLongVowelMark: false);
            if (hiragana != text && _lookups.TryGetValue(hiragana, out ids) && ids.Count > 0
                && HasUsableCompoundEntry(ids))
            {
                matchedKey = hiragana;
                return true;
            }

            matchedKey = text;
            return false;
        }

        private static int? LookupWithKanaFallback(string text, Func<string, int?> query)
        {
            var direct = query(text);
            if (direct != null) return direct;
            try
            {
                var hira = KanaConverter.ToNormalizedHiragana(text);
                if (hira != text) return query(hira);
            }
            catch
            {
            }
            return null;
        }

        // Tiers aren't interchangeable; each keeps the exact conversion its call sites rely on.
        private enum KanaFallback
        {
            None,
            ToNormalizedHiragana,
            ToHiraganaKeepLongVowelMark,
            NormalizeToHiragana,
        }

        private static bool HasLookupWhere(string text, KanaFallback fallback, Func<List<int>, bool> match)
        {
            if (_lookups.TryGetValue(text, out var ids) && match(ids))
                return true;

            string hira;
            switch (fallback)
            {
                case KanaFallback.ToHiraganaKeepLongVowelMark:
                    hira = KanaConverter.ToHiragana(text, convertLongVowelMark: false);
                    break;
                case KanaFallback.ToNormalizedHiragana:
                    try
                    {
                        hira = KanaConverter.ToNormalizedHiragana(text);
                    }
                    catch
                    {
                        return false;
                    }

                    break;
                case KanaFallback.NormalizeToHiragana:
                    try
                    {
                        hira = KanaNormalizer.Normalize(KanaConverter.ToHiragana(text));
                    }
                    catch
                    {
                        return false;
                    }

                    break;
                default:
                    return false;
            }

            return hira != text && _lookups.TryGetValue(hira, out ids) && match(ids);
        }

        private static bool AnyWithPos(List<int> ids, PartOfSpeech pos)
        {
            foreach (var id in ids)
                if (WordMeta.TryGetValue(id, out var meta) && Array.IndexOf(meta.Pos, pos) >= 0)
                    return true;
            return false;
        }

        private static bool AnyNonNameWithPos(List<int> ids, PartOfSpeech pos)
        {
            foreach (var id in ids)
                if (!_nameOnlyWordIds.Contains(id) && WordMeta.TryGetValue(id, out var meta)
                                                   && Array.IndexOf(meta.Pos, pos) >= 0)
                    return true;
            return false;
        }

        // Pins synthesised tokens (collapsed ごろごろごろ) to an entry without re-segmentation.
        private static int? GetNonNameCompoundId(string text) =>
            LookupWithKanaFallback(text, static key =>
            {
                if (!_lookups.TryGetValue(key, out var ids) || ids.Count == 0) return null;
                int? bestId = null;
                long bestRank = long.MaxValue;
                foreach (var id in ids)
                {
                    if (_nameOnlyWordIds.Contains(id)) continue;
                    long rank = _wordFrequencyRanks.TryGetValue(id, out var r) ? r : int.MaxValue;
                    // Ties break to the lowest WordId so the pin doesn't depend on _lookups' array_agg order.
                    if (bestId == null || rank < bestRank || (rank == bestRank && id < bestId))
                    {
                        bestId = id;
                        bestRank = rank;
                    }
                }
                return bestId;
            });

        private static int? GetBestNonNameFrequencyRank(string text) =>
            LookupWithKanaFallback(text, static key =>
            {
                if (!_lookups.TryGetValue(key, out var ids) || ids.Count == 0) return null;
                int? best = null;
                foreach (var id in ids)
                {
                    if (_nameOnlyWordIds.Contains(id)) continue;
                    if (_wordFrequencyRanks.TryGetValue(id, out var rank) && (best == null || rank < best))
                        best = rank;
                }
                return best;
            });

        internal static bool HasNonNameLookup(string text, PartOfSpeech pos) =>
            _lookups.TryGetValue(text, out var ids) && AnyNonNameWithPos(ids, pos);

        internal static bool HasNonNameLookup(string text) =>
            HasLookupWhere(text, KanaFallback.ToNormalizedHiragana,
                           static ids => ids.Exists(static id => !_nameOnlyWordIds.Contains(id)));

        // Separates a real conjugating lexeme from a homographic noun a deconjugation lands on (明日/あす).
        private static bool HasVerbOrAdjectiveLookup(string text) =>
            HasLookupWhere(text, KanaFallback.None,
                           static ids => AnyWithPos(ids, PartOfSpeech.Verb) || AnyWithPos(ids, PartOfSpeech.IAdjective));

        private static Data.PartialKanaForm? GetPartialKanaSpelling(string text) =>
            _partialKanaSpellings.TryGetValue(text, out var form) ? form : null;

        private static bool HasExpressionLookup(string text) =>
            HasLookupWhere(text, KanaFallback.None, static ids => AnyWithPos(ids, PartOfSpeech.Expression));

        /// <summary>Strips small vowels echoing the preceding vowel row (きゃぁ → きゃ); foreign-mora smalls (ふぁ) stay.</summary>
        private static bool TryRemoveEchoedSmallVowels(string text, out string result)
        {
            System.Text.StringBuilder? sb = null;
            for (int i = 0; i < text.Length; i++)
            {
                char c = text[i];
                char vowel = SmallVowelKanaVowel(c);
                if (i > 0 && vowel != '\0' && KanaEndsWithVowel(text[i - 1], vowel))
                {
                    sb ??= new System.Text.StringBuilder(text[..i]);
                    continue;
                }

                sb?.Append(c);
            }

            result = sb?.ToString() ?? text;
            return sb != null;
        }

        private static char SmallVowelKanaVowel(char c) => c switch
        {
            'ぁ' or 'ァ' => 'a',
            'ぃ' or 'ィ' => 'i',
            'ぅ' or 'ゥ' => 'u',
            'ぇ' or 'ェ' => 'e',
            'ぉ' or 'ォ' => 'o',
            _ => '\0',
        };

        private static bool KanaEndsWithVowel(char kana, char vowel)
        {
            var romaji = WanaKana.ToRomaji(kana.ToString());
            return romaji.Length > 0 && char.ToLowerInvariant(romaji[^1]) == vowel;
        }

        /// <summary>Contains hiragana and no katakana: a script a katakana-only loanword is never written in.</summary>
        private static bool IsHiraganaSurface(string text)
        {
            bool hasHiragana = false;
            foreach (var c in text)
            {
                if (c is >= 'ぁ' and <= 'ゖ') hasHiragana = true;
                else if (c is >= 'ァ' and <= 'ヺ') return false;
            }

            return hasHiragana;
        }

        /// <summary>Primary POS only (話, 回); a minor counter sense (何, 差し) must not make a token counter-rescorable.</summary>
        private static bool HasCounterLookup(string text) =>
            HasLookupWhere(text, KanaFallback.None, static ids =>
                ids.Exists(static id => WordMeta.TryGetValue(id, out var meta)
                                        && meta.GetPrimaryPos() == PartOfSpeech.Counter));

        /// <summary>Any counter sense (度, 発); looser than HasCounterLookup, as mora re-cuts only need it to exist.</summary>
        private static bool HasCounterSenseAvailable(string text) =>
            HasLookupWhere(text, KanaFallback.None, static ids => AnyWithPos(ids, PartOfSpeech.Counter));

        /// <summary>uk or kanji-less words; kanji-backed non-uk words (遺影) and name entries (ヒューン) reject.</summary>
        private static bool IsKanaAppropriateId(int id)
        {
            if (_nameOnlyWordIds.Contains(id)) return false;
            if (!WordMeta.TryGetValue(id, out var meta)) return false;
            if (meta.IsTrueName) return false;

            // uk is folded into priority scores at load: kana = base + 10, kanji = base - 10.
            bool isUsuallyKana = meta.PriorityScoreKana > meta.PriorityScoreKanji;
            return isUsuallyKana || !_kanjiBackedWordIds.Contains(id);
        }

        private static bool HasKanaAppropriateLookup(string text) =>
            HasLookupWhere(text, KanaFallback.ToNormalizedHiragana, static ids => ids.Exists(IsKanaAppropriateId));

        /// <summary>Whether a noun+する merge resolves through deconjugation (密着 yes, 大怪我 no).</summary>
        private static bool HasSuruVerbLookup(string text) =>
            HasLookupWhere(text, KanaFallback.None, static ids => AnyNonNameWithPos(ids, PartOfSpeech.Verb));

        private static bool IsLoanwordSpelling(string text) =>
            HasLookupWhere(text, KanaFallback.ToNormalizedHiragana, static ids =>
                ids.Exists(static id => WordMeta.TryGetValue(id, out var meta) && meta.Origin == WordOrigin.Gairaigo)
                && !ids.Exists(static id => WordMeta.TryGetValue(id, out var meta) && meta.Origin is WordOrigin.Wago or WordOrigin.Kango
                                            && !_nameOnlyWordIds.Contains(id)));

        private static bool IsNameOnlySpelling(string text) =>
            !HasNonNameLookup(text) && HasLookupWhere(text, KanaFallback.ToNormalizedHiragana, static ids => ids.Count > 0);

        private static bool HasPrioritizedNonNameLookup(string text) =>
            HasLookupWhere(text, KanaFallback.ToNormalizedHiragana, static ids =>
                ids.Exists(static id => !_nameOnlyWordIds.Contains(id)
                                        && WordMeta.TryGetValue(id, out var meta) && meta.GetPriorityScore(true) > 0));
    }
}
