using System.Numerics.Tensors;
using System.Text.RegularExpressions;
using Jiten.Core;
using Jiten.Core.Data;
using Jiten.Parser.Data;
using Jiten.Parser.Scoring;

namespace Jiten.Parser.NameDiscovery;

public sealed record ExtractedNameCandidate(
    string Span,
    NameCandidateClass Class,
    int RawCount,
    double[] Features,
    float[] ContextVector,
    bool HasNamingAnchor,
    int TotalHonorifics,
    double LoneKanjiPrefixRate,
    string Snippet1,
    string Snippet2);

/// <summary>The training export and the live parser both call this, so any change to a cue or a feature needs a new export and a retrained model.</summary>
public static partial class NameCandidateExtractor
{
    private const int MaxKanjiSpanLength = 4;
    private const int ContextWindowTokens = 4;

    private static readonly HashSet<char> NumeralOrSkipKanji =
    [
        '一', '二', '三', '四', '五', '六', '七', '八', '九', '十', '百', '千', '万', '億', '兆', '零', '何',
        '第', '年', '歳', '月', '日', '時', '分', '秒', '回', '番', '目', '仝'
    ];

    internal static readonly HashSet<char> LeadingPronounOrCommonKanji =
    [
        '私', '俺', '僕', '君', '彼', '誰', '皆', '今', '新', '旧', '大', '小', '全', '各', '別', '他', '無', '非', '未'
    ];

    internal static bool IsKanjiRunStopChar(char c) =>
        c is '様' or '君' or '殿' or '氏' or '嬢' or '卿' or '王' or '姫' or '達' or '中' or '校' or '館' or '店' or '駅' or '社' or '院' or '寺' or '城' or '家' or '族' or '団' or '隊' or '軍';

    private static readonly HashSet<char> VocPrevChars = ['「', '『', '、', '！', '？', '\n', '　', ' ', '（', '(', '…', '―'];
    private static readonly HashSet<char> VocNextChars = ['、', '！', '？', 'っ', '…', '―', '」', '』', '\n'];
    private static readonly HashSet<char> NakaSeparators = ['・', '゠', '=', '＝'];

    [GeneratedRegex(@"^[ーッァィゥェォャュョ]+$|^(.)\1+$")]
    private static partial Regex BadKatakanaRegex();

    [GeneratedRegex(@"^(?:殿下|陛下|閣下|卿|様|さま|王(?![国都家城宮室政朝権冠座位]))")]
    private static partial Regex NobleHonorificRegex();

    [GeneratedRegex(@"^(?:さん|くん|ちゃん|様|さま|殿下|陛下|閣下|殿(?![堂宇])|氏(?![族名])|君(?![主臨])|嬢(?![王様])|先生|先輩|師匠|隊長|団長|卿|姫(?![騎士様])|王(?![国都家城宮室政朝権冠座位]))")]
    private static partial Regex HonorificRegex();

    [GeneratedRegex(@"^(?:たん|きゅん|っち|にい|ねえ|兄ちゃん|姉ちゃん|兄さん|姉さん|お兄|お姉)")]
    private static partial Regex ShortHonorificRegex();

    [GeneratedRegex(@"^(?:たち|達|ら[はがもにをの])")]
    private static partial Regex PluralTachiRegex();

    /// <summary>と and って are left out of the particles: they follow quoted things as readily as people.</summary>
    [GeneratedRegex(@"^[はがもにを](?:言|答|笑|微笑|叫|呟|つぶや|頷|うなず|首を|怒|泣|驚|黙|尋|訊|頼|助|謝|苦笑|溜息|ため息|呆|睨|話しか|語りか|問いか|口ごも|眉を|目を[見細丸伏閉]|顔を[上赤俯背]|声を[上出掛]|手を[伸振差握]|と呼)")]
    private static partial Regex StrictHumanVerbRegex();

    /// <summary>Only nouns a person owns; places and generic nouns (部屋, こと) follow things too (ホテルの部屋).</summary>
    [GeneratedRegex(@"^の(?:顔|声|手|目|瞳|髪|肩|背中|言葉|名前|せい|表情|笑顔|視線|頬|頰|唇|胸|気持ち|心|部下|父|母|兄|姉|弟|妹|友達|友人|仲間|恋人|妻|夫|娘|息子)")]
    private static partial Regex StrictHumanPossRegex();

    [GeneratedRegex(@"[」』]と$")]
    private static partial Regex QuoteSpeakerPrevRegex();

    [GeneratedRegex(@"^[はがも]、?[「『]")]
    private static partial Regex QuoteSpeakerNextRegex();

    /// <summary>Counts only together with <see cref="IntroSelfNextRegex"/> (俺はXだ。); either half alone is ordinary prose.</summary>
    [GeneratedRegex(@"(?:名前は|名は|俺は|私は|僕は|あたしは|わしは)[「『《]?$")]
    private static partial Regex IntroSelfPrevRegex();

    [GeneratedRegex(@"^[」』》]?(?:だ[。！]|です[。！]|と申します|と言います|といいます|っていう|って言う)")]
    private static partial Regex IntroSelfNextRegex();

    [GeneratedRegex(@"(?:名前は|その名は|名乗っ?たのは|名は)[「『《]?$")]
    private static partial Regex IntroStrictPrevRegex();

    [GeneratedRegex(@"^[」』》]?(?:という名前?|と名乗|って名前|と呼んでくれ|と呼んでくださ|と呼びなさい|と呼ばれ(?:る|てい|た))")]
    private static partial Regex IntroStrictNextRegex();

    [GeneratedRegex(@"^(?:王国|王都|帝国|共和国|公国|街道|都市|遺跡|ダンジョン|ギルド|領|島|山|川|森|海|谷|村|町|市|県|州|学園|学院|高校|大学|中学校|小学校|中学|小学|神社|教会|病院|駅|ビル|モール|カフェ|レストラン|ホテル|城|宮|殿堂)")]
    private static partial Regex PlaceSuffixRegex();

    [GeneratedRegex(@"^(?:系|製|型|的|用|化|率|度|感|類|風|式|版|級|円|ドル|％|%|ミリ|センチ|キロ|グラム|メートル|同士|を(?:食|飲|使|買|作|壊|撃|着|装備|発動|唱|やっ|やる|して|する|探|手に入|入れ|出|開け|閉め|受け|上げ|下げ|回|引|押|打|鳴ら|つけ|消|観|読)|が(?:鳴|光|落|壊|爆発|発動|開|閉|動|止ま|並|並ん|映|流)|の(?:仕事|画面|スイッチ|確保|状態|機能|効果|性能|価格|値段|種類|方法|使い方|電源|ボタン|サイズ|重さ|味|匂い|香り|成分|素材|材料|色|形|数人|一人|二人|三人|全員|中|上|下|前|横|後ろ))")]
    private static partial Regex ObjNextRegex();

    [GeneratedRegex(@"(?:[0-9０-９一二三四五六七八九十百千万億]人?の?|[いしき]い|この|その|あの|どの|ある|別の|新しい|古い|旧式の|普通の|特別な|昔の|情けない|魔法の|巨大な|小さな|黒い|白い|赤い|青い|安い|高い|高級な|有名な|学校の|会社の|小説の|下着の|巨乳の)$")]
    private static partial Regex DetPrevRegex();

    [GeneratedRegex(@"[\u4E00-\u9FFF][きぎしじちびみり]$")]
    private static partial Regex KanjiOkuriPrefixRegex();

    [GeneratedRegex(@"(?:^|[\s「『、！？はがをにでとのもへや])[おご]$")]
    private static partial Regex OGoPrefixRegex();

    /// <summary>A work with a character called ミルク still has people drinking milk; an occurrence used as a thing or a place stays a word.</summary>
    public static bool IsLiteralOccurrenceVeto(string sentenceText, int pos, int len)
    {
        int end = Math.Min(sentenceText.Length, pos + len);
        string prev10 = pos > 0 ? sentenceText[Math.Max(0, pos - 10)..pos] : "";
        string next14 = end < sentenceText.Length ? sentenceText[end..Math.Min(sentenceText.Length, end + 14)] : "";
        return ObjNextRegex().IsMatch(next14) || DetPrevRegex().IsMatch(prev10) || PlaceSuffixRegex().IsMatch(next14);
    }

    /// <summary>Only は, が and も count before a verb: 空に手を伸ばす and 空を睨む are done to things.</summary>
    internal static (bool Acts, bool Owns, bool IsCalled) CuesAround(string text, int pos, int length)
    {
        int end = Math.Min(text.Length, pos + length);
        char prevCh = pos > 0 ? text[pos - 1] : '\n';
        char nextCh = end < text.Length ? text[end] : '\n';
        string next14 = text[end..Math.Min(text.Length, end + 14)];
        return (nextCh is 'は' or 'が' or 'も' && StrictHumanVerbRegex().IsMatch(next14),
                StrictHumanPossRegex().IsMatch(next14),
                VocPrevChars.Contains(prevCh) && VocNextChars.Contains(nextCh));
    }

    private sealed class OccRecord
    {
        public int DocOffset;
        public bool IsHon;
        public bool IsNoble;
        public bool IsPlural;
        public bool IsVoc;
        public bool IsHv;
        public bool IsPoss;
        public bool IsQSpk;
        public bool IsIntro;
        public bool IsNaka;
        public bool IsNakaPerson;
        public bool IsObj;
        public bool IsDet;
        public bool IsPlace;
        public bool IsBoundPrev;
        public bool IsBoundNext;
        public bool HasLoneKanjiPrefix;
        public bool IsAnchor;
        public bool KeptWholeBySudachi;
        public bool IsNounOrUnknownPos;
        public string[] ContextLemmas = [];
        public string Snippet = "";
    }

    public static List<ExtractedNameCandidate> Extract(
        List<List<SentenceInfo>> allTexts,
        NameLexicon lexicon,
        NamePhonotactics phonotactics,
        FranchiseSpanDfCache dfCache,
        NameDiscoveryModel? model = null,
        bool maskAnchors = false,
        bool maskHonorifics = false)
    {
        int totalChars = 0;
        int totalSentences = 0;
        int quoteSentences = 0;
        var singleKanjiCounts = new Dictionary<char, int>();

        foreach (var sentences in allTexts)
        {
            foreach (var sent in sentences)
            {
                totalChars += sent.Text.Length;
                totalSentences++;
                if (sent.Text.Contains('「') || sent.Text.Contains('『'))
                    quoteSentences++;

                foreach (var (w, _, _) in sent.Words)
                {
                    if (w.Text.Length == 1 && JapaneseTextHelper.IsKanji(w.Text[0]))
                        singleKanjiCounts[w.Text[0]] = singleKanjiCounts.GetValueOrDefault(w.Text[0]) + 1;
                }
            }
        }

        if (totalChars < 1500)
            return [];

        double docQuoteRate = totalSentences > 0 ? (double)quoteSentences / totalSentences : 0.0;
        var kataOccs = new Dictionary<string, List<OccRecord>>(StringComparer.Ordinal);
        var kanjiOccs = new Dictionary<string, List<OccRecord>>(StringComparer.Ordinal);

        int runningOffset = 0;
        foreach (var sentences in allTexts)
        {
            foreach (var sent in sentences)
            {
                ExtractSentence(sent, runningOffset, lexicon, dfCache, kataOccs, kanjiOccs);
                runningOffset += sent.Text.Length + 1;
            }
        }

        var wsd = WsdModel.Current;
        var results = new List<ExtractedNameCandidate>();

        foreach (var (span, occs) in kataOccs)
        {
            NameCandidateClass cls;
            if (lexicon.ExactKatakana.ContainsKey(span))
                cls = NameCandidateClass.ExactKataCommon;
            else if (lexicon.ReadingKatakana.ContainsKey(span))
                cls = NameCandidateClass.KanaReadKatakana;
            else
                cls = NameCandidateClass.UnlistedKatakana;

            var cand = BuildCandidate(span, cls, occs, totalChars, docQuoteRate, singleKanjiCounts, lexicon, phonotactics, dfCache, wsd, model, maskAnchors, maskHonorifics);
            if (cand != null)
                results.Add(cand);
        }

        foreach (var (span, occs) in kanjiOccs)
        {
            var cand = BuildCandidate(span, NameCandidateClass.KanjiRun, occs, totalChars, docQuoteRate, singleKanjiCounts, lexicon, phonotactics, dfCache, wsd, model, maskAnchors, maskHonorifics);
            if (cand != null)
                results.Add(cand);
        }

        return results;
    }

    private static void ExtractSentence(
        SentenceInfo sent,
        int baseOffset,
        NameLexicon lexicon,
        FranchiseSpanDfCache dfCache,
        Dictionary<string, List<OccRecord>> kataOccs,
        Dictionary<string, List<OccRecord>> kanjiOccs)
    {
        var words = sent.Words;
        var text = sent.Text;
        int n = words.Count;
        if (n == 0 || text.Length == 0)
            return;

        int i = 0;
        while (i < n)
        {
            if (!StartsKatakanaRun(words, i))
            {
                i++;
                continue;
            }

            var parts = new List<(string Text, int TokenStart, int TokenCount, int CharPos, int CharEnd, bool KeptWhole, bool IsNounPos)>();
            int seqStart = i;
            int cur = i;

            while (cur < n)
            {
                int pStart = cur;
                int pPos = words[cur].position;
                int pEnd = pPos + words[cur].length;
                bool allNoun = IsNounOrUnknown(words[cur].word.PartOfSpeech);
                var sb = new System.Text.StringBuilder(words[cur].word.Text);
                int pToks = 1;
                cur++;

                while (cur < n && words[cur].position == pEnd && IsKatakanaCandidateToken(words[cur].word))
                {
                    sb.Append(words[cur].word.Text);
                    pEnd += words[cur].length;
                    allNoun &= IsNounOrUnknown(words[cur].word.PartOfSpeech);
                    pToks++;
                    cur++;
                }

                parts.Add((sb.ToString(), pStart, pToks, pPos, pEnd, pToks == 1, allNoun));

                if (cur + 1 < n
                    && words[cur].position == pEnd
                    && words[cur].word.Text.Length == 1
                    && NakaSeparators.Contains(words[cur].word.Text[0])
                    && words[cur + 1].position == pEnd + 1
                    && IsKatakanaCandidateToken(words[cur + 1].word))
                {
                    cur++;
                    continue;
                }
                break;
            }

            int seqEnd = cur - 1;
            int fullStartPos = parts[0].CharPos;
            int fullEndPos = parts[^1].CharEnd;
            bool isNaka = parts.Count > 1;

            bool hasUnlistedPartner = false;
            if (isNaka)
            {
                foreach (var p in parts)
                {
                    if (p.Text.Length >= 3
                        && !lexicon.ExactKatakana.ContainsKey(p.Text)
                        && !lexicon.ReadingKatakana.ContainsKey(p.Text))
                    {
                        dfCache.TryGet(p.Text, isKanji: false, out float partnerDf, out _);
                        if (float.IsNaN(partnerDf) || partnerDf <= 3f)
                        {
                            hasUnlistedPartner = true;
                            break;
                        }
                    }
                }
            }

            var outer = ComputeOuterCues(text, words, seqStart, seqEnd, fullStartPos, fullEndPos, baseOffset, isNaka, hasUnlistedPartner);

            foreach (var p in parts)
            {
                if (p.Text.Length is < 2 or > 14 || BadKatakanaRegex().IsMatch(p.Text))
                    continue;
                if (p.Text.EndsWith('ッ') && p.Text.Length <= 3)
                    continue;

                var rec = new OccRecord
                {
                    DocOffset = outer.DocOffset,
                    IsHon = outer.IsHon,
                    IsNoble = outer.IsNoble,
                    IsPlural = outer.IsPlural,
                    IsVoc = outer.IsVoc,
                    IsHv = outer.IsHv,
                    IsPoss = outer.IsPoss,
                    IsQSpk = outer.IsQSpk,
                    IsIntro = outer.IsIntro,
                    IsNaka = isNaka,
                    IsNakaPerson = outer.IsNakaPerson,
                    IsObj = outer.IsObj,
                    IsDet = outer.IsDet,
                    IsPlace = outer.IsPlace,
                    IsBoundPrev = outer.IsBoundPrev,
                    IsBoundNext = outer.IsBoundNext,
                    HasLoneKanjiPrefix = outer.HasLoneKanjiPrefix,
                    IsAnchor = outer.IsAnchor,
                    KeptWholeBySudachi = p.KeptWhole,
                    IsNounOrUnknownPos = p.IsNounPos,
                    ContextLemmas = outer.ContextLemmas,
                    Snippet = outer.Snippet,
                };

                if (!kataOccs.TryGetValue(p.Text, out var list))
                    kataOccs[p.Text] = list = [];
                list.Add(rec);
            }

            i = cur;
        }

        int k = 0;
        while (k < n)
        {
            if (!IsKanjiRunStartToken(words[k].word, lexicon)
                || (words[k].word.Text.Length == 1 && LeadingPronounOrCommonKanji.Contains(words[k].word.Text[0])))
            {
                k++;
                continue;
            }

            int runStart = k;
            int runPos = words[k].position;
            int runEnd = runPos + words[k].length;
            int singleCount = words[k].word.Text.Length == 1 ? 1 : 0;
            var sb = new System.Text.StringBuilder(words[k].word.Text);
            k++;

            while (k < n && words[k].position == runEnd && IsKanjiRunStartToken(words[k].word, lexicon))
            {
                var wtxt = words[k].word.Text;
                if (wtxt.Length == 1 && IsKanjiRunStopChar(wtxt[0]))
                    break;
                if (sb.Length + wtxt.Length > MaxKanjiSpanLength)
                    break;
                sb.Append(wtxt);
                runEnd += words[k].length;
                if (wtxt.Length == 1) singleCount++;
                k++;
            }

            if (words[runStart].word.Text.Length > 1 && k < n && words[k].position == runEnd
                && words[k].word.Text is [var next] && IsKanjiRunStartToken(words[k].word, lexicon) && !IsKanjiRunStopChar(next)
                && singleCount >= 2 && singleCount == k - runStart - 1)
            {
                k = runStart + 1;
                continue;
            }

            int tokenCount = k - runStart;
            string span = sb.ToString();

            if (tokenCount >= 2 && singleCount >= 1 && span.Length is >= 2 and <= MaxKanjiSpanLength
                && !lexicon.JmDictKanji.ContainsKey(span)
                && !ContainsSkipKanji(span))
            {
                var outer = ComputeOuterCues(text, words, runStart, k - 1, runPos, runEnd, baseOffset, isNaka: false, hasUnlistedPartner: false);
                outer.KeptWholeBySudachi = false;
                outer.IsNounOrUnknownPos = true;

                if (!kanjiOccs.TryGetValue(span, out var list))
                    kanjiOccs[span] = list = [];
                list.Add(outer);
            }
        }
    }

    private static OccRecord ComputeOuterCues(
        string text,
        List<(WordInfo word, int position, int length)> words,
        int seqStart,
        int seqEnd,
        int startPos,
        int endPos,
        int baseOffset,
        bool isNaka,
        bool hasUnlistedPartner)
    {
        char prevCh = startPos > 0 ? text[startPos - 1] : '\n';
        char nextCh = endPos < text.Length ? text[endPos] : '\n';
        string prev10 = startPos > 0 ? text[Math.Max(0, startPos - 10)..startPos] : "";
        string next14 = endPos < text.Length ? text[endPos..Math.Min(text.Length, endPos + 14)] : "";
        bool endsWithSmallTsu = endPos > startPos && text[endPos - 1] == 'ッ';

        bool isNoble = NobleHonorificRegex().IsMatch(next14);
        bool isHon = HonorificRegex().IsMatch(next14) || (!endsWithSmallTsu && ShortHonorificRegex().IsMatch(next14));
        bool isPlural = PluralTachiRegex().IsMatch(next14);
        bool isVoc = (VocPrevChars.Contains(prevCh)
                      || prev10.EndsWith("おい", StringComparison.Ordinal)
                      || prev10.EndsWith("ねえ", StringComparison.Ordinal)
                      || prev10.EndsWith("なあ", StringComparison.Ordinal)
                      || prev10.EndsWith("なぁ", StringComparison.Ordinal)
                      || prev10.EndsWith("ほら", StringComparison.Ordinal))
                     && VocNextChars.Contains(nextCh);
        bool isHv = StrictHumanVerbRegex().IsMatch(next14);
        bool isPoss = StrictHumanPossRegex().IsMatch(next14);
        bool isQSpk = QuoteSpeakerPrevRegex().IsMatch(prev10) || QuoteSpeakerNextRegex().IsMatch(next14);
        bool isIntro = (IntroSelfPrevRegex().IsMatch(prev10) && IntroSelfNextRegex().IsMatch(next14))
                       || IntroStrictPrevRegex().IsMatch(prev10)
                       || IntroStrictNextRegex().IsMatch(next14);
        bool isNakaPerson = isNaka && (isHon || isPlural || isHv || isPoss || isQSpk);
        bool isPlace = PlaceSuffixRegex().IsMatch(next14);
        bool isObj = ObjNextRegex().IsMatch(next14);
        bool isDet = DetPrevRegex().IsMatch(prev10);
        bool isBoundPrev = JapaneseTextHelper.IsKanji(prevCh)
                           || KanjiOkuriPrefixRegex().IsMatch(prev10)
                           || OGoPrefixRegex().IsMatch(prev10);
        bool isBoundNext = JapaneseTextHelper.IsKanji(nextCh) && !isHon && !isPlace;
        bool hasLoneKanjiPrefix = JapaneseTextHelper.IsKanji(prevCh)
                                  && (startPos < 2 || !JapaneseTextHelper.IsKanji(text[startPos - 2]));
        bool isAnchor = isIntro || (isNakaPerson && hasUnlistedPartner);

        var lemmas = new List<string>(2 * ContextWindowTokens);
        for (int j = Math.Max(0, seqStart - ContextWindowTokens); j < seqStart; j++)
            AddContextLemma(words[j].word, lemmas);
        for (int j = seqEnd + 1; j < Math.Min(words.Count, seqEnd + 1 + ContextWindowTokens); j++)
            AddContextLemma(words[j].word, lemmas);

        int s0 = Math.Max(0, startPos - 16);
        int s1 = Math.Min(text.Length, endPos + 20);
        string snippet = text[s0..s1].Replace('\n', '↵').Replace('\r', ' ');

        return new OccRecord
        {
            DocOffset = baseOffset + startPos,
            IsHon = isHon,
            IsNoble = isNoble,
            IsPlural = isPlural,
            IsVoc = isVoc,
            IsHv = isHv,
            IsPoss = isPoss,
            IsQSpk = isQSpk,
            IsIntro = isIntro,
            IsNaka = isNaka,
            IsNakaPerson = isNakaPerson,
            IsObj = isObj,
            IsDet = isDet,
            IsPlace = isPlace,
            IsBoundPrev = isBoundPrev,
            IsBoundNext = isBoundNext,
            HasLoneKanjiPrefix = hasLoneKanjiPrefix,
            IsAnchor = isAnchor,
            ContextLemmas = lemmas.ToArray(),
            Snippet = snippet,
        };
    }

    private static void AddContextLemma(WordInfo w, List<string> target)
    {
        if (w.PartOfSpeech is PartOfSpeech.SupplementarySymbol or PartOfSpeech.BlankSpace or PartOfSpeech.Particle or PartOfSpeech.Auxiliary)
            return;
        string lemma = !string.IsNullOrEmpty(w.DictionaryForm) && w.DictionaryForm != "*" ? w.DictionaryForm : w.Text;
        if (!string.IsNullOrEmpty(lemma))
            target.Add(lemma);
    }

    internal static bool IsKatakanaCandidateToken(WordInfo w)
    {
        if (string.IsNullOrEmpty(w.Text) || !NameLexicon.IsPureKatakana(w.Text))
            return false;
        if (w.PartOfSpeech is PartOfSpeech.IAdjective or PartOfSpeech.Verb or PartOfSpeech.Interjection
            or PartOfSpeech.Adverb or PartOfSpeech.AdverbTo or PartOfSpeech.Filler
            or PartOfSpeech.Particle or PartOfSpeech.Auxiliary or PartOfSpeech.Pronoun)
            return false;
        return true;
    }

    /// <summary>A demonstrative glued to more katakana is the start of a name (アレ|スター), never the word "that".</summary>
    internal static bool StartsKatakanaRun(List<(WordInfo word, int position, int length)> words, int index) =>
        IsKatakanaCandidateToken(words[index].word)
        || (IsKatakanaDemonstrative(words[index].word.Text)
            && index + 1 < words.Count
            && NameDiscoveryRuntime.IsAdjacent(words, index + 1)
            && IsKatakanaCandidateToken(words[index + 1].word));

    internal static bool IsKatakanaDemonstrative(string text) => text is "アレ" or "コレ" or "ソレ" or "ドレ";

    private static bool IsNounOrUnknown(PartOfSpeech pos) =>
        pos is PartOfSpeech.Noun or PartOfSpeech.Name or PartOfSpeech.Unknown or PartOfSpeech.CommonNoun;

    /// <summary>A single kanji, or a listed person name the tokenizer kept whole beside one (炭|治郎); two ordinary compounds side by side (正体|隠蔽) are not a name.</summary>
    internal static bool IsKanjiRunStartToken(WordInfo w, NameLexicon lexicon)
    {
        if (string.IsNullOrEmpty(w.Text) || !NameLexicon.IsAllKanji(w.Text))
            return false;
        if (w.Text.Length == 1)
            return true;
        return w.Text.Length <= 3 && !lexicon.JmDictKanji.ContainsKey(w.Text) && lexicon.JmnPersonSpans.Contains(w.Text);
    }

    internal static bool ContainsSkipKanji(string span)
    {
        for (int i = 0; i < span.Length; i++)
            if (NumeralOrSkipKanji.Contains(span[i]))
                return true;
        return false;
    }

    private static ExtractedNameCandidate? BuildCandidate(
        string span,
        NameCandidateClass cls,
        List<OccRecord> occs,
        int totalChars,
        double docQuoteRate,
        Dictionary<char, int> singleKanjiCounts,
        NameLexicon lexicon,
        NamePhonotactics phonotactics,
        FranchiseSpanDfCache dfCache,
        WsdModel? wsd,
        NameDiscoveryModel? model,
        bool maskAnchors,
        bool maskHonorifics)
    {
        int rawCnt = occs.Count;
        bool isKanji = cls == NameCandidateClass.KanjiRun;
        int rank = 999_999;
        bool hasPub = false, isDerog = false, isUk = false;
        double minPieceRankLog = Math.Log(1 + 999_999.0);
        double minBind = 1.0, maxBind = 1.0;

        if (cls == NameCandidateClass.UnlistedKatakana)
        {
            if (rawCnt < 3) return null;
            minPieceRankLog = BestKatakanaSplitMaxRankLog(span, lexicon);
        }
        else if (cls == NameCandidateClass.KanjiRun)
        {
            if (rawCnt < 3) return null;
            double mn = 1.0, mx = 0.0;
            foreach (char c in span)
            {
                double sh = Math.Min(1.0, (double)rawCnt / Math.Max(1, singleKanjiCounts.GetValueOrDefault(c, rawCnt)));
                if (sh < mn) mn = sh;
                if (sh > mx) mx = sh;
            }
            minBind = mn;
            maxBind = mx;
        }
        else
        {
            var info = cls == NameCandidateClass.ExactKataCommon
                ? lexicon.ExactKatakana[span]
                : lexicon.ReadingKatakana[span];
            if (info.IsPronoun || info.IsExcludedPos)
                return null;
            if (cls == NameCandidateClass.KanaReadKatakana && rawCnt < 3)
                return null;
            if (cls == NameCandidateClass.ExactKataCommon && rawCnt < (lexicon.JmnPersonSpans.Contains(span) ? 5 : 10))
                return null;
            rank = info.MinRank;
            hasPub = info.HasPubPriority;
            isDerog = info.IsDerogOrSlang;
            isUk = info.IsUk;
            minPieceRankLog = Math.Log(1 + (double)rank);
        }

        bool hasAnchor = occs.Any(o => o.IsAnchor);
        int totalHon = occs.Count(o => o.IsHon);
        double loneKanjiPrefixRate = (double)occs.Count(o => o.HasLoneKanjiPrefix) / rawCnt;

        var featOccs = occs;
        if (maskAnchors)
            featOccs = occs.Where(o => !o.IsAnchor).ToList();
        else if (maskHonorifics)
            featOccs = occs.Where(o => !o.IsHon).ToList();

        if (featOccs.Count < 2)
            return null;

        int fc = featOccs.Count;
        int decileMask = 0;
        int hon = 0, noble = 0, plu = 0, voc = 0, hv = 0, poss = 0, qspk = 0, intro = 0;
        int naka = 0, nakaP = 0, obj = 0, det = 0, place = 0, bprev = 0, bnext = 0;
        int keptWhole = 0, nounPos = 0;

        foreach (var o in featOccs)
        {
            int dec = Math.Clamp((int)((long)o.DocOffset * 10 / Math.Max(1, totalChars)), 0, 9);
            decileMask |= 1 << dec;
            if (o.IsHon) hon++;
            if (o.IsNoble) noble++;
            if (o.IsPlural) plu++;
            if (o.IsVoc) voc++;
            if (o.IsHv) hv++;
            if (o.IsPoss) poss++;
            if (o.IsQSpk) qspk++;
            if (o.IsIntro) intro++;
            if (o.IsNaka) naka++;
            if (o.IsNakaPerson) nakaP++;
            if (o.IsObj) obj++;
            if (o.IsDet) det++;
            if (o.IsPlace) place++;
            if (o.IsBoundPrev) bprev++;
            if (o.IsBoundNext) bnext++;
            if (o.KeptWholeBySudachi) keptWhole++;
            if (o.IsNounOrUnknownPos) nounPos++;
        }

        double decileSpread = System.Numerics.BitOperations.PopCount((uint)decileMask) / 10.0;

        float[] ctxVec = ComputeWsdContextVector(featOccs, wsd);
        var (wsdLogit, wsdHSim, wsdNSim) = model != null ? model.ProjectWsdContext(ctxVec) : (0f, 0f, 0f);

        double workRatePer10k = rawCnt * 10000.0 / totalChars;
        double franchiseDf = double.NaN;
        double logBurst = double.NaN;
        if (dfCache.TryGet(span, isKanji, out float fdf, out float meanRate))
        {
            franchiseDf = fdf;
            double burst = isKanji ? workRatePer10k * 20.0 : workRatePer10k / (meanRate + 0.02);
            logBurst = Math.Log(1.0 + burst);
        }

        float phonoScore = isKanji ? phonotactics.ScoreKanji(span) : phonotactics.ScoreKatakana(span);

        var features = new double[NameDiscoveryModel.FeatureNames.Length];
        int f = 0;
        features[f++] = (int)cls;
        features[f++] = span.Length;
        features[f++] = cls == NameCandidateClass.ExactKataCommon ? 1.0 : 0.0;
        features[f++] = cls == NameCandidateClass.KanaReadKatakana ? 1.0 : 0.0;
        features[f++] = lexicon.JmnPersonSpans.Contains(span) ? 1.0 : 0.0;
        features[f++] = lexicon.JmnUnclassSpans.Contains(span) ? 1.0 : 0.0;
        features[f++] = Math.Log(1.0 + rank);
        features[f++] = hasPub ? 1.0 : 0.0;
        features[f++] = isDerog ? 1.0 : 0.0;
        features[f++] = isUk ? 1.0 : 0.0;
        features[f++] = (double)hon / fc;
        features[f++] = (double)noble / fc;
        features[f++] = (double)plu / fc;
        features[f++] = (double)voc / fc;
        features[f++] = (double)intro / fc;
        features[f++] = (double)qspk / fc;
        features[f++] = (double)hv / fc;
        features[f++] = (double)poss / fc;
        features[f++] = (double)naka / fc;
        features[f++] = naka > 0 ? (double)nakaP / naka : 0.0;
        features[f++] = (double)obj / fc;
        features[f++] = (double)det / fc;
        features[f++] = (double)place / fc;
        features[f++] = (double)bprev / fc;
        features[f++] = (double)bnext / fc;
        features[f++] = decileSpread;
        features[f++] = docQuoteRate;
        features[f++] = minBind;
        features[f++] = maxBind;
        features[f++] = (double)keptWhole / fc;
        features[f++] = (double)nounPos / fc;
        features[f++] = phonoScore;
        features[f++] = minPieceRankLog;
        features[f++] = wsdLogit;
        features[f++] = wsdHSim;
        features[f++] = wsdNSim;
        features[f++] = franchiseDf;
        features[f++] = logBurst;

        string snip1 = occs[0].Snippet;
        string snip2 = occs.Count > 1 ? occs[occs.Count / 2].Snippet : "";

        return new ExtractedNameCandidate(span, cls, rawCnt, features, ctxVec, hasAnchor, totalHon, loneKanjiPrefixRate, snip1, snip2);
    }

    private static float[] ComputeWsdContextVector(List<OccRecord> occs, WsdModel? wsd)
    {
        int dim = wsd?.EmbDim ?? 128;
        var sum = new float[dim];
        if (wsd == null || occs.Count == 0) return sum;

        const int MaxSampledOccurrences = 24;
        int n = occs.Count;
        int samples = Math.Min(n, MaxSampledOccurrences);
        int lemmaHits = 0;

        for (int s = 0; s < samples; s++)
        {
            int idx = samples == n ? s : (int)((long)s * n / samples);
            var lemmas = occs[idx].ContextLemmas;
            for (int j = 0; j < lemmas.Length; j++)
            {
                if (wsd.VocabToIndex.TryGetValue(lemmas[j], out int vIdx))
                {
                    TensorPrimitives.Add(sum, wsd.GetEmbeddingSpan(vIdx), sum);
                    lemmaHits++;
                }
            }
        }

        if (lemmaHits > 0)
        {
            float norm = TensorPrimitives.Norm(sum);
            if (norm > 1e-6f)
                TensorPrimitives.Divide(sum, norm, sum);
        }

        return sum;
    }

    private static double BestKatakanaSplitMaxRankLog(string span, NameLexicon lexicon)
    {
        int best = 999_999;
        var alt = lexicon.ExactKatakana.GetAlternateLookup<ReadOnlySpan<char>>();
        var s = span.AsSpan();
        for (int cut = 2; cut <= s.Length - 2; cut++)
        {
            int ra = alt.TryGetValue(s[..cut], out var ia) ? ia.MinRank : 999_999;
            int rb = alt.TryGetValue(s[cut..], out var ib) ? ib.MinRank : 999_999;
            int mx = Math.Max(ra, rb);
            if (mx < best) best = mx;
        }
        return Math.Log(1.0 + best);
    }
}
