using System.Text;
using Jiten.Core;
using Jiten.Core.Data;
using Microsoft.EntityFrameworkCore;

namespace Jiten.Parser.NameDiscovery;

/// <summary>Finds unlisted names in a tokenized document: the trained model on long documents, an honorific count everywhere else.</summary>
public static class NameDiscoveryRuntime
{
    /// <summary>Below this length a document has too few occurrences for the model's per-occurrence rates.</summary>
    public const int MinMlDiscoveryChars = 2_000;

    private const int HonorificFallbackMinCount = 3;
    private const int HonorificFallbackMinSuffixes = 2;
    private const int MaxKanjiNameTokens = 4;
    private const int CommonKatakanaPieceMaxRank = 50_000;
    private const double SplitKatakanaMaxKeptWholeRate = 0.25;
    private const double PrefixedWordMinRate = 0.75;
    private const double AddressedNameMinRate = 0.025;
    private const double SpeakingNameMinRate = 0.05;

    /// <summary>Jobs that take さん like a name does (ベンゴシさん).</summary>
    private static readonly HashSet<string> JobTitles =
        ["センセイ", "ベンゴシ", "カントク", "ニンジャ", "シャチョウ", "シャチョー", "テンチョウ", "テンチョー", "ブチョウ", "タイチョウ", "タイチョー"];

    private static readonly int HonorificRateFeature = FeatureIndex("hon_rate");
    private static readonly int IntroNamingRateFeature = FeatureIndex("intro_naming_rate");
    private static readonly int HumanVerbRateFeature = FeatureIndex("strict_human_verb_rate");
    private static readonly int HumanPossessiveRateFeature = FeatureIndex("strict_human_poss_rate");
    private static readonly int KeptWholeRateFeature = FeatureIndex("sudachi_kept_whole_rate");

    private static readonly SemaphoreSlim LexiconLock = new(1, 1);
    private static volatile NameLexicon? _lexicon;

    private static int FeatureIndex(string name) => Array.IndexOf(NameDiscoveryModel.FeatureNames, name);

    public static async Task WarmupAsync(IDbContextFactory<JitenDbContext> contextFactory, Action<string>? log = null)
    {
        if (NameDiscoveryModel.Default == null)
        {
            log?.Invoke("Name discovery model unavailable; only the honorific fallback will run.");
            return;
        }

        _ = NamePhonotactics.Default;
        var dfCache = FranchiseSpanDfCache.Default;
        var lexicon = await EnsureLexiconAsync(contextFactory);
        log?.Invoke($"NameDiscovery ready: exactKata={lexicon.ExactKatakana.Count:N0}, jmnPerson={lexicon.JmnPersonSpans.Count:N0}, dfCache={(dfCache.IsAvailable ? $"{dfCache.TotalFranchises:N0} franchises" : "unavailable")}");
    }

    internal static async Task<NameLexicon> EnsureLexiconAsync(IDbContextFactory<JitenDbContext> contextFactory)
    {
        var existing = _lexicon;
        if (existing != null)
            return existing;

        await LexiconLock.WaitAsync();
        try
        {
            if (_lexicon != null)
                return _lexicon;

            var loaded = await NameLexicon.LoadFromDbAsync(contextFactory);
            _lexicon = loaded;
            return loaded;
        }
        finally
        {
            LexiconLock.Release();
        }
    }

    public static void InvalidateLexicon() => _lexicon = null;

    /// <summary>Stored discovered names that are also ordinary katakana words (ミルク); they stay out of the user dictionary so a literal use keeps its meaning.</summary>
    public static async Task<Dictionary<string, NameCandidateClass>?> CommonWordNamesAsync(
        IDbContextFactory<JitenDbContext> contextFactory,
        IEnumerable<DeckDictionaryEntry>? entries)
    {
        if (entries == null)
            return null;

        Dictionary<string, NameCandidateClass>? names = null;
        NameLexicon? lexicon = null;
        foreach (var entry in entries)
        {
            if (entry.EntryType != DeckDictionaryEntryType.DiscoveredName)
                continue;

            var surface = entry.Surface.Trim();
            if (!NameLexicon.IsPureKatakana(surface))
                continue;

            lexicon ??= await EnsureLexiconAsync(contextFactory);
            NameCandidateClass cls;
            if (lexicon.ExactKatakana.ContainsKey(surface))
                cls = NameCandidateClass.ExactKataCommon;
            else if (lexicon.ReadingKatakana.ContainsKey(surface))
                cls = NameCandidateClass.KanaReadKatakana;
            else
                continue;

            names ??= new Dictionary<string, NameCandidateClass>(StringComparer.Ordinal);
            names[surface] = cls;
        }

        return names;
    }

    public static async Task<Dictionary<string, NameCandidateClass>> DiscoverAsync(
        IDbContextFactory<JitenDbContext> contextFactory,
        List<List<SentenceInfo>> allTexts,
        IReadOnlySet<string>? excludedNames = null,
        IReadOnlySet<string>? alreadyCuratedNames = null)
    {
        var predicted = new Dictionary<string, NameCandidateClass>(StringComparer.Ordinal);
        if (!Parser.NameDiscoveryEnabled)
            return predicted;

        var model = Parser.MlNameDiscoveryEnabled ? NameDiscoveryModel.Default : null;
        if (model == null || TotalChars(allTexts) < MinMlDiscoveryChars)
        {
            predicted = DiscoverByHonorific(allTexts, excludedNames, alreadyCuratedNames);
            AddCutNames(predicted, allTexts, lexicon: null, excludedNames, alreadyCuratedNames);
            return predicted;
        }

        var lexicon = await EnsureLexiconAsync(contextFactory);
        var candidates = NameCandidateExtractor.Extract(allTexts, lexicon, NamePhonotactics.Default, FranchiseSpanDfCache.Default, model);
        foreach (var cand in candidates)
        {
            if (excludedNames != null && excludedNames.Contains(cand.Span))
                continue;
            if (alreadyCuratedNames != null && alreadyCuratedNames.Contains(cand.Span))
                continue;
            if (!model.IsPredictedName(cand.Class, cand.Features, out _))
                continue;
            if (IsSplitLoanwordCompound(cand, lexicon) || IsPrefixedDictionaryWord(cand) || IsUnaddressedCommonWord(cand, lexicon))
                continue;

            predicted.TryAdd(cand.Span, cand.Class);
        }

        AddCutNames(predicted, allTexts, lexicon, excludedNames, alreadyCuratedNames);
        foreach (var span in predicted.Keys.Where(s => TakesKanjiOfNameBefore(s, predicted)).ToList())
            predicted.Remove(span);
        return predicted;
    }

    /// <summary>右宙為 is the end of one found name and all of another (田中右 + 宙為).</summary>
    private static bool TakesKanjiOfNameBefore(string span, Dictionary<string, NameCandidateClass> names) =>
        span.Length > 2
        && names[span] == NameCandidateClass.KanjiRun
        && names.ContainsKey(span[1..])
        && names.Keys.Any(other => other.Length > 2 && other[^1] == span[0]);

    private static void AddCutNames(
        Dictionary<string, NameCandidateClass> names,
        List<List<SentenceInfo>> allTexts,
        NameLexicon? lexicon,
        IReadOnlySet<string>? excludedNames,
        IReadOnlySet<string>? alreadyCuratedNames)
    {
        foreach (var (span, cls) in CutNames.Find(allTexts, lexicon?.JmnPersonSpans, Parser.HasNonNameLookup))
        {
            if (excludedNames?.Contains(span) != true && alreadyCuratedNames?.Contains(span) != true)
                names.TryAdd(span, cls);
        }
    }

    private static int TotalChars(List<List<SentenceInfo>> allTexts)
    {
        int total = 0;
        foreach (var sentences in allTexts)
            foreach (var sentence in sentences)
                total += sentence.Text.Length;
        return total;
    }

    /// <summary>A katakana run the tokenizer split into common loanwords, with no sign of a person around it, is vocabulary (パワートランスフォーム), not a name.</summary>
    private static bool IsSplitLoanwordCompound(ExtractedNameCandidate cand, NameLexicon lexicon) =>
        cand.Class == NameCandidateClass.UnlistedKatakana
        && !lexicon.JmnPersonSpans.Contains(cand.Span)
        && cand.Features[KeptWholeRateFeature] < SplitKatakanaMaxKeptWholeRate
        && cand.Features[HonorificRateFeature] == 0.0
        && cand.Features[IntroNamingRateFeature] == 0.0
        && cand.Features[HumanVerbRateFeature] == 0.0
        && cand.Features[HumanPossessiveRateFeature] == 0.0
        && IsAllCommonKatakanaCompound(cand.Span, lexicon);

    /// <summary>A katakana dictionary word nearly always seen behind a one-kanji prefix keeps its meaning (子リス, 白ウサギ), honorific or not; a surname or title before a name is longer (羽島リン).</summary>
    internal static bool IsPrefixedDictionaryWord(ExtractedNameCandidate cand) =>
        cand.Class == NameCandidateClass.ExactKataCommon && cand.LoneKanjiPrefixRate >= PrefixedWordMinRate;

    /// <summary>A common word in katakana that is almost never addressed, introduced or shown speaking keeps its meaning (ムカシ, ゼンブ, イルカ). A loanword does not qualify, since foreign names often are one.</summary>
    internal static bool IsUnaddressedCommonWord(ExtractedNameCandidate cand, NameLexicon lexicon)
    {
        KataLexInfo word = default;
        bool isNativeWord = cand.Class switch
        {
            NameCandidateClass.KanaReadKatakana => lexicon.ReadingKatakana.TryGetValue(cand.Span, out word),
            NameCandidateClass.ExactKataCommon => lexicon.ExactKatakana.TryGetValue(cand.Span, out word) && word.IsUk,
            _ => false,
        };
        return isNativeWord
               && word.HasPubPriority
               && !cand.HasNamingAnchor
               && (Parser.HonorificExclusions.Contains(cand.Span) || JobTitles.Contains(cand.Span)
                   || cand.TotalHonorifics < cand.RawCount * AddressedNameMinRate)
               && cand.Features[IntroNamingRateFeature] == 0.0
               && cand.Features[HumanVerbRateFeature] < SpeakingNameMinRate;
    }

    internal static bool IsAllCommonKatakanaCompound(string span, NameLexicon lexicon)
    {
        int n = span.Length;
        if (n < 4) return false;

        Span<bool> reachable = n <= 64 ? stackalloc bool[n + 1] : new bool[n + 1];
        reachable[0] = true;
        for (int i = 0; i < n; i++)
        {
            if (!reachable[i]) continue;
            for (int len = 2; i + len <= n; len++)
            {
                if (len == n || reachable[i + len]) continue;
                var piece = span.Substring(i, len);
                if (lexicon.ExactKatakana.TryGetValue(piece, out var info) && info.MinRank <= CommonKatakanaPieceMaxRank)
                    reachable[i + len] = true;
            }
        }
        return reachable[n];
    }

    /// <summary>A recurring run of single-kanji tokens that takes an honorific suffix at least twice is a name (霞空さん); nothing else is discovered without the model.</summary>
    private static Dictionary<string, NameCandidateClass> DiscoverByHonorific(
        List<List<SentenceInfo>> allTexts,
        IReadOnlySet<string>? excludedNames,
        IReadOnlySet<string>? alreadyCuratedNames)
    {
        var spans = new Dictionary<string, (int Count, int Suffixes)>(StringComparer.Ordinal);
        foreach (var sentences in allTexts)
        {
            foreach (var sentence in sentences)
            {
                var words = sentence.Words;
                int i = 0;
                while (i < words.Count)
                {
                    if (!IsSingleKanji(words[i].word)
                        || NameCandidateExtractor.LeadingPronounOrCommonKanji.Contains(words[i].word.Text[0]))
                    {
                        i++;
                        continue;
                    }

                    int j = i + 1;
                    while (j < words.Count
                           && j - i < MaxKanjiNameTokens
                           && IsAdjacent(words, j)
                           && IsSingleKanji(words[j].word)
                           && !NameCandidateExtractor.IsKanjiRunStopChar(words[j].word.Text[0]))
                        j++;

                    bool suffixed = j < words.Count && IsAdjacent(words, j) && IsHonorificSuffix(words[j].word);
                    if (j - i >= 2)
                    {
                        var span = string.Concat(words.Skip(i).Take(j - i).Select(w => w.word.Text));
                        var seen = spans.GetValueOrDefault(span);
                        spans[span] = (seen.Count + 1, seen.Suffixes + (suffixed ? 1 : 0));
                    }

                    i = suffixed ? j + 1 : j;
                }
            }
        }

        var discovered = new Dictionary<string, NameCandidateClass>(StringComparer.Ordinal);
        foreach (var (span, (count, suffixes)) in spans)
        {
            if (count < HonorificFallbackMinCount || suffixes < HonorificFallbackMinSuffixes)
                continue;
            if (excludedNames != null && excludedNames.Contains(span))
                continue;
            if (alreadyCuratedNames != null && alreadyCuratedNames.Contains(span))
                continue;
            if (NameCandidateExtractor.ContainsSkipKanji(span) || Parser.HasNonNameLookup(span))
                continue;

            discovered[span] = NameCandidateClass.KanjiRun;
        }

        return discovered;
    }

    private static bool IsSingleKanji(WordInfo word) => word.Text.Length == 1 && JapaneseTextHelper.IsKanji(word.Text[0]);

    internal static bool IsAdjacent(List<(WordInfo word, int position, int length)> words, int index) =>
        words[index].position == words[index - 1].position + words[index - 1].length;

    /// <summary>A kanji honorific counts only as a suffix: 君 and 殿 are also the words "you" and "lord".</summary>
    internal static bool IsHonorificSuffix(WordInfo word) =>
        word.Text is "さん" or "くん" or "ちゃん" or "さま" or "たん"
        || (word.Text is "様" or "君" or "殿" or "氏" or "嬢"
            && word.PartOfSpeech is PartOfSpeech.Suffix or PartOfSpeech.NounSuffix);

    /// <summary>Returns only the names found in this document; <paramref name="carriedNames"/> are applied alongside them but not reported again.</summary>
    public static async Task<Dictionary<string, NameCandidateClass>> DiscoverAndApplyAsync(
        IDbContextFactory<JitenDbContext> contextFactory,
        List<List<SentenceInfo>> allTexts,
        IReadOnlySet<string>? excludedNames = null,
        IReadOnlySet<string>? alreadyCuratedNames = null,
        IReadOnlyDictionary<string, NameCandidateClass>? carriedNames = null)
    {
        var predicted = await DiscoverAsync(contextFactory, allTexts, excludedNames, alreadyCuratedNames);

        var toApply = predicted;
        if (carriedNames is { Count: > 0 })
        {
            toApply = new Dictionary<string, NameCandidateClass>(predicted, StringComparer.Ordinal);
            foreach (var (span, cls) in carriedNames)
            {
                if (excludedNames == null || !excludedNames.Contains(span))
                    toApply.TryAdd(span, cls);
            }
        }

        if (toApply.Count > 0)
            ApplyDiscoveredNames(allTexts, toApply, _lexicon);
        if (Parser.NameDiscoveryEnabled)
            SingleKanjiNames.Apply(allTexts, excludedNames, alreadyCuratedNames);
        return predicted;
    }

    public static void ApplyDiscoveredNames(
        List<List<SentenceInfo>> allTexts,
        Dictionary<string, NameCandidateClass> discovered,
        NameLexicon? lexicon = null)
    {
        if (discovered.Count == 0)
            return;

        Dictionary<string, NameCandidateClass>? kataNames = null;
        HashSet<string>? kanjiNames = null;

        foreach (var (span, cls) in discovered)
        {
            if (cls == NameCandidateClass.KanjiRun)
            {
                kanjiNames ??= new HashSet<string>(StringComparer.Ordinal);
                kanjiNames.Add(span);
            }
            else
            {
                kataNames ??= new Dictionary<string, NameCandidateClass>(StringComparer.Ordinal);
                kataNames[span] = cls;
            }
        }

        foreach (var sentences in allTexts)
        {
            foreach (var sentence in sentences)
            {
                if (kataNames != null)
                    ApplyKatakanaNames(sentence, kataNames);
                if (kanjiNames != null)
                    ApplyKanjiNames(sentence, kanjiNames, lexicon);
            }
        }

        CutNames.Join(allTexts, discovered);
    }

    /// <summary>Runs are cut exactly as <see cref="NameCandidateExtractor"/> cuts them, so a span it counted is a span this finds.</summary>
    private static void ApplyKatakanaNames(SentenceInfo sentence, Dictionary<string, NameCandidateClass> kataNames)
    {
        var words = sentence.Words;
        var text = sentence.Text;
        if (words.Count == 0)
            return;

        List<(int Start, int Count, string Span, int CharPos, int CharLen)>? matches = null;

        int i = 0;
        while (i < words.Count)
        {
            if (!NameCandidateExtractor.StartsKatakanaRun(words, i))
            {
                i++;
                continue;
            }

            int runStart = i;
            int runPos = words[i].position;
            int runEnd = runPos + words[i].length;
            var sb = new StringBuilder(words[i].word.Text);
            i++;

            while (i < words.Count && words[i].position == runEnd && NameCandidateExtractor.IsKatakanaCandidateToken(words[i].word))
            {
                sb.Append(words[i].word.Text);
                runEnd += words[i].length;
                i++;
            }

            string span = sb.ToString();
            if (!kataNames.TryGetValue(span, out var cls))
                continue;

            bool isCommonWord = cls is NameCandidateClass.KanaReadKatakana or NameCandidateClass.ExactKataCommon;
            if (isCommonWord && NameCandidateExtractor.IsLiteralOccurrenceVeto(text, runPos, runEnd - runPos))
                continue;

            matches ??= [];
            matches.Add((runStart, i - runStart, span, runPos, runEnd - runPos));
        }

        if (matches == null)
            return;

        for (int m = matches.Count - 1; m >= 0; m--)
        {
            var (start, count, span, charPos, charLen) = matches[m];
            if (count == 1)
            {
                var w = words[start].word;
                w.IsPersonNameContext = true;
                w.IsDiscoveredName = true;
                continue;
            }

            var first = words[start];
            var last = words[start + count - 1];
            var merged = first.word.Recut(span, span, pos: PartOfSpeech.Noun, end: last.word.EndOffset).PinTo(null);
            merged.IsPersonNameContext = true;
            merged.IsDiscoveredName = true;
            words[start] = (merged, charPos, charLen);
            words.RemoveRange(start + 1, count - 1);
        }
    }

    private static void ApplyKanjiNames(SentenceInfo sentence, HashSet<string> kanjiNames, NameLexicon? lexicon)
    {
        var words = sentence.Words;
        if (words.Count < 2)
            return;

        SplitGluedHonorifics(words, kanjiNames);

        bool CanJoinRun(WordInfo w) => lexicon != null
            ? NameCandidateExtractor.IsKanjiRunStartToken(w, lexicon)
            : IsSingleKanji(w);

        List<(int Start, int Count, string Span)>? matches = null;

        int k = 0;
        while (k < words.Count)
        {
            var w0 = words[k].word;
            if (!CanJoinRun(w0) || (w0.Text.Length == 1 && NameCandidateExtractor.LeadingPronounOrCommonKanji.Contains(w0.Text[0])))
            {
                k++;
                continue;
            }

            int runStart = k;
            int runEnd = words[k].position + words[k].length;
            k++;

            while (k < words.Count && words[k].position == runEnd)
            {
                var wk = words[k].word;
                if (!CanJoinRun(wk))
                    break;
                if (wk.Text.Length == 1 && NameCandidateExtractor.IsKanjiRunStopChar(wk.Text[0]))
                    break;
                runEnd += words[k].length;
                k++;
            }

            int runCount = k - runStart;
            if (runCount < 2)
                continue;

            for (int p = 0; p < runCount;)
            {
                int matchedLen = 0;
                string matchedSpan = string.Empty;
                for (int len = Math.Min(runCount - p, MaxKanjiNameTokens); len >= 2; len--)
                {
                    var candidate = string.Concat(words.Skip(runStart + p).Take(len).Select(x => x.word.Text));
                    if (kanjiNames.Contains(candidate))
                    {
                        matchedLen = len;
                        matchedSpan = candidate;
                        break;
                    }
                }

                if (matchedLen >= 2)
                {
                    matches ??= [];
                    matches.Add((runStart + p, matchedLen, matchedSpan));
                    p += matchedLen;
                }
                else
                {
                    p++;
                }
            }
        }

        if (matches == null)
            return;

        for (int m = matches.Count - 1; m >= 0; m--)
        {
            var (start, count, span) = matches[m];
            var first = words[start];
            var last = words[start + count - 1];
            var merged = first.word.Recut(span, string.Empty, pos: PartOfSpeech.Noun, end: last.word.EndOffset).PinTo(null);
            merged.IsPersonNameContext = true;
            merged.IsDiscoveredName = true;
            words[start] = (merged, first.position, last.position + last.length - first.position);
            words.RemoveRange(start + 1, count - 1);
        }
    }

    /// <summary>The tokenizer can glue a name's last kanji to the honorific after it (霞|空様); the honorific is cut back off so the name can merge.</summary>
    private static void SplitGluedHonorifics(List<(WordInfo word, int position, int length)> words, HashSet<string> kanjiNames)
    {
        for (int s = words.Count - 1; s >= 1; s--)
        {
            var cur = words[s];
            var prev = words[s - 1];
            if (cur.word.Text.Length < 2 || cur.position != prev.position + prev.length)
                continue;

            char tail = cur.word.Text[^1];
            if (tail is not ('様' or '君' or '殿' or '氏' or '嬢' or '達'))
                continue;

            string headPart = cur.word.Text[..^1];
            if (!kanjiNames.Contains(prev.word.Text + headPart))
                continue;

            int headLen = cur.length - 1;
            bool hasOffsets = cur.word.StartOffset >= 0;
            var headWord = cur.word.Recut(headPart, string.Empty, pos: PartOfSpeech.Noun,
                end: hasOffsets ? cur.word.StartOffset + headLen : cur.word.EndOffset);
            var tailText = tail.ToString();
            var tailWord = WordInfo.Fresh(tailText, string.Empty, PartOfSpeech.Suffix,
                start: hasOffsets ? cur.word.StartOffset + headLen : -1, end: cur.word.EndOffset);

            words[s] = (headWord, cur.position, headLen);
            words.Insert(s + 1, (tailWord, cur.position + headLen, 1));
        }
    }
}
