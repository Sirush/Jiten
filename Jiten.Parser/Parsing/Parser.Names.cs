using System.Collections.Concurrent;
using System.Text;
using Jiten.Core;
using Jiten.Core.Data;
using Jiten.Core.Data.JMDict;
using Jiten.Parser.Diagnostics;
using Jiten.Parser.Grammar;
using Jiten.Parser.NameDiscovery;
using WanaKanaShaapu;

namespace Jiten.Parser
{
    public static partial class Parser
    {
        private static readonly HashSet<string> PersonHonorifics =
            [..TransitionRuleSets.HonorificSuffixes, "たん", "先生", "課長", "部長", "姉さん", "兄さん"];

        /// <summary>さん after these is childish or playful, so it is no sign of a name.</summary>
        internal static readonly HashSet<string> HonorificExclusions =
        [
            "うさぎ", "ウサギ", "兎",
            "くま", "クマ", "熊",
            "たぬき", "タヌキ", "狸",
            "きつね", "キツネ", "狐",
            "さる", "サル", "猿",
            "つる", "ツル", "鶴",
            "かめ", "カメ", "亀",
            "ねずみ", "ネズミ", "鼠",
            "りす", "リス", "栗鼠",
            "ねこ", "ネコ", "猫",
            "いるか", "イルカ", "海豚",
            "へび", "ヘビ", "蛇",
            "やぎ", "ヤギ", "山羊",
            "しか", "シカ", "鹿",
            "ぱんだ", "パンダ",
            "さめ", "サメ", "鮫",
            "かに", "カニ", "蟹",
            "かえる", "カエル", "蛙",
            "おおかみ", "オオカミ", "狼",
            "ひつじ", "ヒツジ", "羊",
            "もぐら", "モグラ", "土竜",
            "いか", "イカ", "烏賊",
            "おうむ", "オウム", "鸚鵡",
        ];

        private static void MarkPersonNameHonorificContexts(List<SentenceInfo> sentences)
        {
            foreach (var sentence in sentences)
            {
                if (sentence.Words.Count < 2)
                    continue;

                for (int i = 0; i < sentence.Words.Count - 1; i++)
                {
                    var current = sentence.Words[i].word;
                    var next = sentence.Words[i + 1].word;

                    if (!PersonHonorifics.Contains(next.Text))
                        continue;

                    if (HonorificExclusions.Contains(current.Text) || current.Text is "姫" or "妃")
                        continue;

                    // Katakana noun + person honorific is a foreign name, which Sudachi doesn't tag as a proper noun.
                    if (current.PartOfSpeech == PartOfSpeech.Noun && WanaKana.IsKatakana(current.Text))
                    {
                        current.IsPersonNameContext = true;
                        continue;
                    }

                    if (!PosMapper.IsNameLikeSudachiNoun(
                                                         current.PartOfSpeech,
                                                         current.PartOfSpeechSection1,
                                                         current.PartOfSpeechSection2,
                                                         current.PartOfSpeechSection3))
                        continue;

                    if (!current.HasPartOfSpeechSection(PartOfSpeechSection.PersonName) &&
                        !current.HasPartOfSpeechSection(PartOfSpeechSection.FamilyName) &&
                        !current.HasPartOfSpeechSection(PartOfSpeechSection.Name))
                        continue;

                    current.IsPersonNameContext = true;
                }
            }
        }

        private static void PropagatePersonNameContexts(List<List<SentenceInfo>> allTexts)
        {
            var confirmedNames = new HashSet<string>();

            foreach (var sentences in allTexts)
            foreach (var sentence in sentences)
            foreach (var (word, _, _) in sentence.Words)
                if (word.IsPersonNameContext)
                    confirmedNames.Add(word.Text);

            if (confirmedNames.Count == 0)
                return;

            foreach (var sentences in allTexts)
            foreach (var sentence in sentences)
            foreach (var (word, _, _) in sentence.Words)
            {
                if (word.IsPersonNameContext)
                    continue;

                if (!confirmedNames.Contains(word.Text))
                    continue;

                if (!PosMapper.IsNameLikeSudachiNoun(
                                                     word.PartOfSpeech,
                                                     word.PartOfSpeechSection1,
                                                     word.PartOfSpeechSection2,
                                                     word.PartOfSpeechSection3))
                    continue;

                if (!word.HasPartOfSpeechSection(PartOfSpeechSection.PersonName) &&
                    !word.HasPartOfSpeechSection(PartOfSpeechSection.FamilyName) &&
                    !word.HasPartOfSpeechSection(PartOfSpeechSection.Name))
                    continue;

                word.IsPersonNameContext = true;
            }
        }

        private static void PropagatePersonNameContexts(List<SentenceInfo> sentences)
        {
            PropagatePersonNameContexts(new List<List<SentenceInfo>> { sentences });
        }

        private static bool IsNameSplitCandidate(WordInfo w) =>
            (PosMapper.IsNounForCompounding(w.PartOfSpeech) || w.PartOfSpeech == PartOfSpeech.Counter
             // 乃/之 in names (希里乃, 竜之介) come back as the archaic genitive particle
             || (w.PartOfSpeech == PartOfSpeech.Particle && w.Text is "乃" or "之"))
            && w.Text.Length > 0
            && (w.Text.All(JapaneseTextHelper.IsKanji) || WanaKana.IsKatakana(w.Text));

        /// <summary>An honorific-confirmed name (七海さん) re-joins its splits (七|海) document-wide; else counters win (二|条).</summary>
        private static void MergeConfirmedNameSplits(List<List<SentenceInfo>> allTexts)
        {
            var confirmed = new HashSet<string>();

            foreach (var sentences in allTexts)
            foreach (var sentence in sentences)
            {
                var words = sentence.Words;
                for (int i = 0; i < words.Count; i++)
                {
                    if (words[i].word.IsPersonNameContext && words[i].word.Text.Length >= 2)
                        confirmed.Add(words[i].word.Text);

                    if (i + 2 >= words.Count || !PersonHonorifics.Contains(words[i + 2].word.Text))
                        continue;

                    var a = words[i].word;
                    var b = words[i + 1].word;
                    if (!IsNameSplitCandidate(a) || !IsNameSplitCandidate(b))
                        continue;

                    var joined = a.Text + b.Text;
                    if (joined.Length > 6)
                        continue;

                    if (_lookups.TryGetValue(joined, out var ids) && ids.Any(id => _nameOnlyWordIds.Contains(id)))
                        confirmed.Add(joined);
                }
            }

            if (confirmed.Count == 0)
                return;

            foreach (var sentences in allTexts)
            foreach (var sentence in sentences)
            {
                var words = sentence.Words;
                for (int i = 0; i < words.Count - 1; i++)
                {
                    var (a, posA, lenA) = words[i];
                    var (b, _, lenB) = words[i + 1];
                    if (!IsNameSplitCandidate(a) || !IsNameSplitCandidate(b))
                        continue;

                    var joined = a.Text + b.Text;
                    if (!confirmed.Contains(joined))
                        continue;

                    var mergedWord = a.Recut(joined, a.Reading + b.Reading, pos: PartOfSpeech.Noun, end: b.EndOffset).PinTo(null);
                    mergedWord.IsPersonNameContext = true;
                    words[i] = (mergedWord, posA, lenA + lenB);
                    words.RemoveAt(i + 1);
                }
            }
        }

        public static bool NameDiscoveryEnabled { get; set; } = true;

        /// <summary>Off leaves only the honorific fallback of <see cref="NameDiscoveryRuntime"/>.</summary>
        public static bool MlNameDiscoveryEnabled { get; set; } =
            Environment.GetEnvironmentVariable("JITEN_NO_ML_NAME_DISCOVERY") == null;

        private const string KanjiHonorifics = "様君殿氏嬢";

        /// <summary>Kanji that follow an unknown name as real words of their own (霞空様, 霞空達, 三車家).</summary>
        private const string KanjiNameSuffixes = KanjiHonorifics + "達家";

        private static bool IsNameEntry(DeckDictionaryEntry entry) =>
            entry.EntryType is DeckDictionaryEntryType.Name or DeckDictionaryEntryType.DiscoveredName;

        private static bool HasNameOnlyLookup(string surface) =>
            _lookups.TryGetValue(surface, out var ids) && ids.Exists(static id => _nameOnlyWordIds.Contains(id));

        /// <summary>A listed full name with no entry of its own counts as its listed parts (寄河景 → 寄河 + 景) when exactly one cut into known names exists; otherwise it stays one unknown token.</summary>
        private static void SplitUnknownFullNames(List<List<SentenceInfo>> allTexts,
                                                  Dictionary<string, DeckDictionaryEntry> entriesBySurface,
                                                  ParserDiagnostics? diagnostics = null)
        {
            HashSet<string>? knownParts = null;
            var cuts = new Dictionary<string, List<string>?>();

            foreach (var sentences in allTexts)
            foreach (var sentence in sentences)
            {
                var words = sentence.Words;
                for (int i = words.Count - 1; i >= 0; i--)
                {
                    var (word, position, _) = words[i];
                    var surface = word.Text;
                    if (surface.Length < 2 || !entriesBySurface.TryGetValue(surface, out var entry) || !IsNameEntry(entry))
                        continue;
                    if (_lookups.TryGetValue(surface, out var ids) && ids.Count > 0)
                        continue;

                    if (!cuts.TryGetValue(surface, out var parts))
                    {
                        knownParts ??= entriesBySurface.Where(e => IsNameEntry(e.Value) && HasNameOnlyLookup(e.Key))
                                                       .Select(e => e.Key)
                                                       .ToHashSet();
                        parts = UniqueCut(surface, knownParts);
                        cuts[surface] = parts;
                    }

                    if (parts == null)
                        continue;

                    diagnostics?.LogParserEvent("SplitUnknownFullNames", "split", [surface], parts.ToArray(),
                                                "listed full name without a lookup split into its listed parts");

                    words.RemoveAt(i);
                    int offset = 0;
                    for (int p = 0; p < parts.Count; p++)
                    {
                        var part = parts[p];
                        var partWord = word.Recut(part, string.Empty, start: word.At(offset), end: word.At(offset + part.Length));
                        partWord.IsPersonNameContext = true;
                        words.Insert(i + p, (partWord, position + offset, part.Length));
                        offset += part.Length;
                    }
                }
            }
        }

        private static List<string>? UniqueCut(string surface, HashSet<string> parts)
        {
            const int ambiguous = 2;
            var ways = new int[surface.Length + 1];
            var nextCut = new int[surface.Length + 1];
            ways[surface.Length] = 1;

            for (int start = surface.Length - 1; start >= 0; start--)
            for (int end = start + 1; end <= surface.Length; end++)
            {
                if (ways[end] == 0 || (start == 0 && end == surface.Length) || !parts.Contains(surface[start..end]))
                    continue;

                ways[start] = Math.Min(ambiguous, ways[start] + ways[end]);
                nextCut[start] = end;
            }

            if (ways[0] != 1)
                return null;

            var cut = new List<string>();
            for (int start = 0; start < surface.Length; start = nextCut[start])
                cut.Add(surface[start..nextCut[start]]);

            return cut;
        }

        /// <summary>Lookups key readings in hiragana, so a katakana name with no exact spelling (リリィ) is found under its hiragana key.</summary>
        private static async Task<DeckWord?> ResolveAsNameEntry(string surface,
                                                                 ConcurrentDictionary<int, JmDictWord>? batchWordCache)
        {
            if ((!_lookups.TryGetValue(surface, out var candidates) || candidates.Count == 0)
                && (!WanaKana.IsKatakana(surface)
                    || !_lookups.TryGetValue(WanaKana.ToHiragana(surface), out candidates)
                    || candidates.Count == 0))
                return null;

            var wordCache = await GetWordsWithCache(candidates, batchWordCache);

            // Lookups fold hiragana and katakana (ひなた hits ヒナタ-only names), so an exact spelling beats lookup order.
            DeckWord? fallback = null;
            foreach (var id in candidates.OrderBy(id => wordCache.TryGetValue(id, out var w) && w.CachedPOS.Contains(PartOfSpeech.Name) ? 0 : 1))
            {
                if (!wordCache.TryGetValue(id, out var word)) continue;
                if (!word.CachedPOS.All(p => p is PartOfSpeech.Name or PartOfSpeech.Unknown)) continue;

                var readingIndex = GetBestReadingIndex(word, surface);
                if (readingIndex == 255) readingIndex = 0;

                var deckWord = new DeckWord
                {
                    WordId = word.WordId, OriginalText = surface, ReadingIndex = readingIndex,
                    PartsOfSpeech = [..word.CachedPOS], Origin = word.Origin
                };
                if (word.Forms.Any(f => f.ReadingIndex == readingIndex && f.Text == surface))
                    return deckWord;

                fallback ??= deckWord;
            }

            return fallback;
        }

        private static byte[]? BuildUserDictCsv(List<DeckDictionaryEntry>? entries)
        {
            if (entries is not { Count: > 0 }) return null;

            var sb = new StringBuilder();
            foreach (var entry in entries.OrderByDescending(e => e.Surface.Trim().Length))
            {
                var surface = entry.Surface.Trim();
                if (surface.Length < 2 || surface.Contains(',') || surface.Contains('\n')) continue;
                if (IsRiskyNameEntry(surface)) continue;

                var cost = -9000 - surface.Length * 100;
                var pos = entry.EntryType switch
                {
                    DeckDictionaryEntryType.Name or DeckDictionaryEntryType.DiscoveredName => "名詞,固有名詞,人名,一般,*,*",
                    _ => "名詞,普通名詞,一般,*,*,*"
                };
                sb.Append(surface).Append(",5146,5146,").Append(cost).Append(',')
                  .Append(surface).Append(',')
                  .Append(pos).Append(',')
                  .Append(surface).Append(',')
                  .Append(surface)
                  .AppendLine(",*,*,*,*,*");
            }

            return sb.Length > 0 ? Encoding.UTF8.GetBytes(sb.ToString()) : null;
        }

        /// <summary>Short all-hiragana names collide with ordinary words, so they stay out of the user dictionary and only override in a person-name context.</summary>
        public static bool IsRiskyNameEntry(string surface) =>
            surface.Length <= 2 && WanaKana.IsHiragana(surface);
    }
}
