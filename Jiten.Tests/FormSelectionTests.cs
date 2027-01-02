using Jiten.Core;
using Jiten.Core.Data;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.Extensions.Configuration;

namespace Jiten.Tests;

using Xunit;
using FluentAssertions;

public class FormSelectionTests
{
    private static IDbContextFactory<JitenDbContext>? _contextFactory;

    private static IDbContextFactory<JitenDbContext> GetContextFactory()
    {
        if (_contextFactory == null)
        {
            var configuration = new ConfigurationBuilder()
                                .SetBasePath(AppDomain.CurrentDomain.BaseDirectory)
                                .AddJsonFile("sharedsettings.json", optional: false)
                                .AddEnvironmentVariables()
                                .Build();

            var optionsBuilder = new DbContextOptionsBuilder<JitenDbContext>();
            optionsBuilder.UseNpgsql(configuration.GetConnectionString("JitenDatabase"));

            _contextFactory = new PooledDbContextFactory<JitenDbContext>(optionsBuilder.Options);
        }

        return _contextFactory;
    }

    private async Task<List<DeckWord>> Parse(string text) =>
        await Jiten.Parser.Parser.ParseText(GetContextFactory(), text);

    public static IEnumerable<object[]> FormSelectionCases()
    {
        // Pure kana word should win over secondary katakana form of a kanji word
        // ママ (mama, 1129240) should beat まま (as-is, 1585410) form ママ
        yield return ["ママ", "ママ", 1129240, (byte)0];

        // Hiragana まま should resolve to まま (as-is, 1585410), not mama
        yield return ["まま", "まま", 1585410, (byte)2];

        // 拘る is こだわる, and かかわる only for what is at stake or "regardless"
        yield return ["上品さに拘らない。", "拘らない", 1004480, (byte)0];
        yield return ["見た目に拘りがある。", "拘り", 1004470, (byte)0];
        yield return ["必勝に拘り、冒険をしない男だ。", "拘り", 1004480, (byte)0];
        yield return ["命に拘る問題だ。", "拘る", 1589880, (byte)2];
        yield return ["勝敗に拘らず、来い。", "拘らず", 1589880, (byte)2];

        // つむる is to close the eyes, never 積む
        yield return ["片目をつむった。", "つむった", 1585820, (byte)2];
        yield return ["片目をつむって笑う。", "つむって", 1585820, (byte)2];
        yield return ["花をつむ。", "つむ", 1437060, (byte)2];

        // 妾 is わらわ where someone calls herself that, めかけ elsewhere
        yield return ["「妾は知らぬ。世界は妾にとって都合がよい」", "妾", 1347580, (byte)0];
        yield return ["近藤の妾が茶を運んできた。妾が、ひっこんだ。お雪は妾じゃない。女房のほかに妾が三人もある。", "妾", 2256130, (byte)0];
        yield return ["彼は妾を囲っていた。", "妾", 2256130, (byte)0];

        // Kansai dialect
        yield return ["どうしたらええねん\nそれは何や", "ねん", 2719560, (byte)0];
        yield return ["受験生やねんから。", "ねん", 2719560, (byte)0];
        yield return ["後継ぐねんて。", "ねん", 2719560, (byte)0];
        yield return ["なんでおんねん。", "おん", 1577985, (byte)1];
        yield return ["だまされてんねんで。", "ねん", 2719560, (byte)0];
        yield return ["さてと、今日は何をしようか。", "さてと", 2862112, (byte)0];
        yield return ["コレなーに？", "なーに", 2825972, (byte)0];
        yield return ["なーに、心配いらないさ。", "なーに", 2825972, (byte)0];
        yield return ["なぁに、すぐ終わるよ。", "なぁに", 2825972, (byte)0];
        yield return ["じゃあさ、娯楽室で会おうよ。", "さ", 2029120, (byte)0];
        yield return ["俺にゃあ畑しかねえ。", "にゃあ", 2264280, (byte)1];
        yield return ["若いだけの馬の骨にゃあ、とらせん。", "にゃあ", 2264280, (byte)1];
        yield return ["猫がにゃあと鳴いた。", "にゃあ", 1632330, (byte)1];
        yield return ["それなら俺も紬だにゃあ。", "にゃあ", 1632330, (byte)1];
        yield return ["見りゃわかんだろ。", "わかん", 1606560, (byte)4];
        yield return ["なんか難しかったな。わかんね。", "わかんね", 1606560, (byte)4];
        yield return ["大したことじゃないかもしれないんだけど。", "かもしれない", 1002970, (byte)1];
        yield return ["こんくらいなんてことねーよ。", "こんくらい", 2148580, (byte)4];
        yield return ["太陽の力をためるってどんくらいの時間が必要なんだ。", "どんくらい", 1009250, (byte)3];
        yield return ["こんだけありゃ今年は越せる。", "こんだけ", 2839513, (byte)0];
        yield return ["あんくらいの山なら登れる。", "あん", 1000420, (byte)2];
        yield return ["なんでぇ、いいところなのに。", "なんでぇ", 2119750, (byte)1];
        yield return ["うそーなんでぇ！？", "なんでぇ", 1611020, (byte)1];
        yield return ["指紋にちがいありません。", "ちがいありません", 1610740, (byte)2];
        yield return ["来たにちがいなかった。", "ちがいなかった", 1610740, (byte)2];
        yield return ["しごとの部屋", "しごと", 1304970, (byte)1];

        yield return ["いい男ってかんじよ。", "かんじ", 1212250, (byte)1];
        yield return ["ムードたっぷりって　かんじ～", "かんじー", 1212250, (byte)1];
        yield return ["かんじにへんかんしてるよゆうがない。", "かんじ", 1213170, (byte)1];
        yield return ["かんじを書く。", "かんじ", 1213170, (byte)1];
        yield return ["幹事を頼まれた。", "幹事", 1212110, (byte)0];

        yield return ["アナタ、怠惰デスね！", "です", 1628500, (byte)0];
        yield return ["噂をすれば何とやらデスネ。", "です", 1628500, (byte)0];
        yield return ["「あぁ、そこまでデス」", "です", 1628500, (byte)0];
        yield return ["その、通り――デス！", "です", 1628500, (byte)0];
        yield return ["デス・ロード", "デス", 1920060, (byte)0];
        yield return ["高級デスクを使う人物。", "デスク", 1083120, (byte)0];

        yield return ["帰れるやん。", "やん", 2529530, (byte)0];
        yield return ["ただの事故やんか。", "やんか", 2524260, (byte)0];
        yield return ["やんないとな。", "やんない", 1012980, (byte)2];
        yield return ["聞いてへんの？", "聞いてへん", 1591110, (byte)0];
        yield return ["そんなこと言うてへん。", "言うてへん", 1587040, (byte)0];
        yield return ["進路決まってへんのや。", "決まってへん", 1591420, (byte)0];
        yield return ["やらなあかん。", "あかん", 1000230, (byte)1];
        yield return ["なんで隠れなあかんねん。", "あかん", 1000230, (byte)1];
        yield return ["これじゃあかんな。", "あかん", 1000230, (byte)1];
        yield return ["泣いたらあかんし。", "あかん", 1000230, (byte)1];
        yield return ["はよ行かな。", "はよ", 2222810, (byte)2];
        yield return ["はよ行かな。", "行か", 1578850, (byte)0];
        yield return ["オレかて行く。", "かて", 2575950, (byte)0];
        yield return ["言いたいことあるんやったら聞く。", "やったら", 2719550, (byte)0];

        yield return ["おいしくないでやんす。", "やんす", 2064380, (byte)0];

        // A noun before よ, ね, か or さ stays itself when the next line follows without a stop
        yield return ["うまくいったわけよ\nそれはその", "わけ", 1538330, (byte)1];
        yield return ["全部あなたのせいよ\nお嫁に行けないわ", "せい", 1610040, (byte)1];
        yield return ["時間が長かったせいか\n近頃どこにいても", "せい", 1610040, (byte)1];
        yield return ["美しくなるためよ\nそれで集まった", "ため", 1157080, (byte)3];
        yield return ["キミが藤村くんか\n僕は九重だ", "くん", 1247260, (byte)1];
        yield return ["手がかりはあるはずさ。", "はず", 1476430, (byte)2];
        yield return ["此処に来たって訳さ！", "訳", 1538330, (byte)0];
        yield return ["俺なんて身体硬いからさ。", "から", 1002980, (byte)0];
        yield return ["英語に訳された。", "訳された", 1538350, (byte)0];
        yield return ["勝てるわけねーだろ。", "わけね", 1739410, (byte)2];
        yield return ["そんなはずねーだろ。", "はずね", 2847931, (byte)3];

        // Cries whose spelling is also an ordinary word
        yield return ["「おおー」と喜ぶ。", "おおー", 2711110, (byte)0];
        yield return ["おっ大丈夫ですか？", "おっ", 2770620, (byte)0];
        yield return ["仕事がおっつかない。", "おっつかない", 2643630, (byte)3];
        yield return ["だろ、オイ。", "オイ", 1001200, (byte)1];
        yield return ["ああ、いやいや。", "いやいや", 1000620, (byte)2];
        yield return ["いやいや働く。", "いやいや", 1587620, (byte)4];
        yield return ["「いえ……握手、してるんです。」", "いえ", 1583250, (byte)1];
        yield return ["オッス！", "オッス", 1180540, (byte)1];
        yield return ["おっス！", "おっス", 1180540, (byte)1];
        yield return ["子猫はオス。", "オス", 1589190, (byte)4];
        yield return ["「よう、目が覚めたか？」", "よう", 2853599, (byte)1];
        yield return ["クッソ…", "クッソ", 2834429, (byte)3];
        yield return ["さよう、さよう。", "さよう", 1789430, (byte)3];
        yield return ["「げっ、やべぇ」", "げ", 2151700, (byte)3];
        yield return ["はいだワン！", "ワン", 2844785, (byte)0];
        yield return ["ワン、トゥー、スリー。", "ワン", 1149130, (byte)1];
        yield return ["なぬ？", "なぬ", 2750120, (byte)0];
        yield return ["格好つけるな。カッコつけたいだけだ。", "カッコつけたい", 2861104, (byte)1];

        // The tokenizer tags these as given names and surnames
        yield return ["朧気な記憶を辿る。", "朧気", 1567980, (byte)0];
        yield return ["朧気ながら覚えている。", "朧気", 1567980, (byte)0];
        yield return ["貴男、弱者の前では威張り散らすのね。", "貴男", 1223615, (byte)2];
        yield return ["騎士（ナイト）達は去った。", "達", 1416220, (byte)0];
        yield return ["「姫さん」", "姫", 1602150, (byte)0];
        yield return ["亜人の村だ。亜人と戦う。亜人を見た。亜人に会う。亜人が多い。", "亜人", 2759440, (byte)0];
        yield return ["岩倉と話す。岩倉を見た。岩倉に会う。岩倉が来る。岩倉は立った。", "岩倉", 5195553, (byte)0];

        // A suffix after a verb (いない歴) stays the suffix 歴, not the stem of 歴る
        yield return ["「彼氏いない歴＝年齢でしょー？」", "歴", 2211960, (byte)0];

        // Classical attributive of a noun + adjective compound resolves to the modern lemma 気高い
        yield return ["気高き魂を持つ者", "気高き", 1222210, (byte)0];

        // オレ should resolve to 俺 (1576870), not olé (2768550)
        yield return ["オレ", "オレ", 1576870, (byte)3];

        // Pure kana gairaigo: テレビ has only kana forms
        yield return ["テレビ", "テレビ", 1080510, (byte)0];

        // 一分 before 前/後 is the time reading いっぷん (one minute, 1166290 RI1), not the
        // news-ranked いちぶ (one tenth, 1166270) the priority scorer defaults to.
        yield return ["一分前の会話を再開した", "一分", 1166290, (byte)1];

        // NといいNといい after a nominal is the enumerating "both N and N" (2844736), not the
        // priority-marked sentence-final wish "(I) hope that" (2872982), which follows a predicate.
        yield return ["小島洋子といい、なんでまたうしろの少女の事ばかり聞いてくるんじゃ？", "といい", 2844736, (byte)1];
        yield return ["今日も楽しいといい", "といい", 2872982, (byte)1];
        yield return ["約一分後におじさんが戻ってきた", "一分", 1166290, (byte)1];

        // 改 standalone before と呼ぶ is the on-reading かい (2019230), a noun/title — not the
        // okurigana suffix 改め/あらため (2035080). Sudachi normalizes the bare kanji 改 to the
        // 改め lemma (reading アラタメ); that reading must not earn the homograph the +70 bonus.
        yield return ["改とでも呼ぶべきか", "改", 2019230, (byte)0];

        // 挿入る: 挿入 is a する-verb (vs/vt), so the trailing る is not a conjugation —
        // the noun 挿入 (1399840) is emitted and る is dropped, never fused into a verb.
        yield return ["彼女の中に挿入る", "挿入", 1399840, (byte)0];

        // 入りたまえ: after a verb 連用形, たまえ is the honorific imperative suffix 給え/たまえ
        // ([suf] "please …", 2134420), not the imperative of the verb 給う (たまう, 1230220).
        // Sudachi lemmatizes たまえ → 給う (非自立可能), so the suffix entry's exact surface match
        // must not be crushed by the conjugated-identity penalty.
        yield return ["入りたまえ", "たまえ", 2134420, (byte)1];

        // 気にしない before quotative って must resolve to the idiom 気にしない (2563780), not the
        // にしな surname — the fork drops the user_dic 表現 node before って unless patched.
        yield return ["気にしないって事", "気にしない", 2563780, (byte)0];
        // 気にしなさんな (colloquial しなさるな) → lemma 気にする (1221680) via the user_dic entry.
        yield return ["気にしなさんなって", "気にしなさんな", 1221680, (byte)0];

        // 舐る (ねぶる, lick, uk) should beat 眠る's rare ねぶる reading (眠る's normal reading is ねむる)
        yield return ["その部分を舌先で探りながら、丁寧にねぶっていく。", "ねぶっていく", 1571330, (byte)2];

        // 数度 (すうど "several times") should beat the JMnedict surname 数度 (すどう)
        yield return ["東ドイツに派遣されたのは昨年末で、それから数度、掃討任務に参加している。", "数度", 1709300, (byte)0];

        // いける defaults to 行ける (go well); 生ける (arrange flowers) only with a flower object nearby.
        // Kana surface いける resolves to each word's kana form (行ける ri1 / 生ける ri2), not the kanji.
        yield return ["......いけると思います。", "いける", 1631370, (byte)1];
        yield return ["花をいける", "いける", 1587190, (byte)2];

        // katakana ツイてない is 付いてる/ツイてる "to be lucky" (1894260), not ついて "about" (1854750)
        yield return ["“ツイてない”なんて言っちゃダメ", "ツイてない", 1894260, (byte)4];

        // に対して in the full sentence (preceding clauses present) — mirrors について/にとって
        yield return ["イングヒルトだけじゃない、これまで見捨ててきた衛士たち全員に対して、俺はそう言えるのか......。", "に対して", 1009800, (byte)0];

        // 脳味噌がぶっ壊れた in the full sentence: が (case particle) and ぶっ (prefix) must both survive
        yield return ["「同じ部隊の隊員なら、脳味噌がぶっ壊れた奴とでも運命を共にしろというのか!?――それこそ無駄死にだッ!」", "が", 2028930, (byte)0];
        yield return ["「同じ部隊の隊員なら、脳味噌がぶっ壊れた奴とでも運命を共にしろというのか!?――それこそ無駄死にだッ!」", "ぶっ", 2698210, (byte)1];

        // clause-initial よって、 is the conjunction 因って "therefore" (1605970), not 依る te-form (1168660).
        // Full sentence (with 「) is the regression case: the leading quote+space made RepairQuotativeTte
        // split よっ|て → よ|って before the fix.
        yield return ["「よって、ここで慈悲の一撃を加える」", "よって", 1605970, (byte)5];

        // 全機 → ぜんき "all aircraft" (2860335), not the まさき given name (5470930). A leading dash makes
        // Sudachi pick the マサキ name reading, so the full sentence (with ――) is the regression case.
        yield return ["――全機、跳躍開始!", "全機", 2860335, (byte)0];

        // 重 before a noun (and not after a number) is the じゅう "heavy" n-prefix (2108240, 重光線
        // "heavy beam"), not the え counter (1335730, "-fold"). Sudachi tags it as a 助数詞 counter.
        yield return ["いつ重光線級から撃たれる", "重", 2108240, (byte)0];
        // …and once 重 stops being a counter, いつ resolves to 何時 "when" (1188760) instead of being
        // locked to the numeral 五/いつ (1268060) and then dropped as a short-kana misparse.
        yield return ["いつ重光線級から撃たれる", "いつ", 1188760, (byte)1];

        // Ordinal 目 written in kana め after a number+counter (３機め "the 3rd unit") is the ordinal
        // suffix 目 (1604890, "-th") pinned to the canonical 目 form (RI0) — not the derogatory 奴/め
        // (2089650). Sudachi tags kana め as 接尾辞, which routes it through the pure-suffix filter that
        // drops noun/suffix hybrids like 目, and the bare kana め→目 form (RI2) is an ExcludedMisparse.
        yield return ["３機め……！", "め", 1604890, (byte)0];
        yield return ["２回めの正直だ", "め", 1604890, (byte)0];
        // …but the derogatory/humble 奴/め (2089650) after a plain noun must stay the 奴 suffix (RI1).
        yield return ["守銭奴め", "め", 2089650, (byte)1];

        // 故 (kanji prefix) + 無き (classical attributive of 無い) fuse into 故無き, the 文語 form of
        // 故無い "without a reason" (2112310). Without the merge it splits 故|無き.
        yield return ["故無き", "故無き", 2112310, (byte)0];

        // 食べている should resolve to 食べる (1358280)
        yield return ["食べている", "食べている", 1358280, (byte)0];

        // パパ (papa, 1102140) — standalone kana word, no conflict
        yield return ["パパ", "パパ", 1102140, (byte)0];

        // いらない should resolve to 要る (1546640, uk), not 入る (1465580)
        yield return ["礼なんていらない", "いらない", 1546640, (byte)1];

        // いえない should resolve to 言える (1008860), not 癒える (1538740)
        // Both score identically — tie-broken by lower WordId
        yield return ["いえない", "いえない", 1008860, (byte)2];

        // いえる should resolve to 言える (1008860, "to be able to say"), not 癒える (1538740, "to be healed")
        // 言える has arch on one definition only — IsFullyArchaic=false prevents the -200 penalty
        yield return ["狂信的ともいえる技術信仰", "いえる", 1008860, (byte)2];

        // 得る should resolve to える (1588760, v1 ichidan), not うる (1454500, v2a-s archaic nidan)
        // Sudachi returns ウル but archaic POS penalty counteracts the ReadingMatchScore
        yield return ["得る", "得る", 1588760, (byte)0];

        yield return ["得るべし", "得る", 1588760, (byte)0];

        // 身体 in isolation: Sudachi gives reading シンタイ, so しんたい (2830705) wins via ReadingMatchScore.
        // Ruby priors favor からだ but ReadingMatchScore (+70) outweighs ruby (+30/-30 = 60pt swing).
        yield return ["身体", "身体", 2830705, (byte)0];

        // 石 should resolve to いし/rock (1382440), not こく/unit of volume (1382450)
        // Sudachi reading イシ disambiguates between homographic kanji entries
        yield return ["石", "石", 1382440, (byte)0];

        // 忌々しい should resolve to いまいましい/annoying (1587580), not ゆゆしい/grave (1605760)
        // Sudachi reading イマイマシイ disambiguates between entries sharing the same kanji form
        yield return ["忌々しい", "忌々しい", 1587580, (byte)0];

        // 泥濘 should resolve to ぬかるみ/mud (1437020), not でいねい (2863417)
        // User dic overrides Sudachi reading to ヌカルミ for the common everyday reading
        yield return ["泥濘", "泥濘", 1437020, (byte)0];

        // 表へ出る — 表 should be おもて/surface (1489340), not ひょう/chart (1489350)
        // FixReadingAmbiguity overrides Sudachi ヒョウ→オモテ when followed by directional particle without preceding noun
        yield return ["表へ出る", "表", 1489340, (byte)0];

        // メニュー表 — 表 should be ひょう/chart (1489350) when preceded by a noun
        yield return ["メニュー表を見る", "表", 1489350, (byte)0];

        // 一日 standalone → いちにち (1576260), not ついたち (2225040)
        // FixReadingAmbiguity overrides Sudachi ツイタチ→イチニチ when not preceded by a month
        yield return ["一日でこれだけやれば", "一日", 1576260, (byte)0];

        // １日 (fullwidth numeral) → いちにち (1576260)
        yield return ["忘れられない１日が", "１日", 1576260, (byte)1];

        // 七月一日 → ついたち (2225040) — month context preserves the date reading
        yield return ["七月一日に生まれた", "一日", 2225040, (byte)1];

        // 寒気がする → さむけ/chills (1210410), not かんき/cold air (2866134)
        // FixReadingAmbiguity overrides Sudachi カンキ→サムケ when followed by が+する
        yield return ["寒気がした", "寒気", 1210410, (byte)0];

        // 開いた → ひらく (1202440), not あく (1586270)
        // Stem-based ReadingMatchScore: Sudachi ヒライ stem ひら matches ひらく kana form
        yield return ["本を開いた", "開いた", 1202440, (byte)0];

        // だろう after an adverb — Sudachi tags as 助動詞 (dict form だ), should resolve to
        // だろう expression (1928670), not だる aux-v (2867372)
        yield return ["どうだろう", "だろう", 1928670, (byte)0];

        // 初めまして — Sudachi tags as 感動詞 (Interjection), should resolve to the expression
        // 初めまして (1625780), not deconjugate to 初める aux-v (1342560)
        yield return ["初めまして", "初めまして", 1625780, (byte)0];

        // よくしています — should resolve to 良くする (2257610, uk), not 浴する (2255500)
        // GetPriorityScore uk bonus disambiguates when compound lookup returns both
        yield return ["私はある２つのことをよくしています", "よくしています", 2257610, (byte)3];

        // あの before non-noun → interjection "um" (1000430), not prenominal "that" (1000420)
        yield return ["あのすみません", "あの", 1000430, (byte)0];
        yield return ["あの、もし嫌だったらいいんだけど", "あの", 1000430, (byte)0];

        // あの before noun → prenominal adjective "that" (1000420)
        yield return ["あの時は大変だった", "あの", 1000420, (byte)1];

        // Sudachi misclassifies あの as 感動詞 — FixReadingAmbiguity overrides to PrenounAdjectival
        yield return ["ちなみにあのネバネバ粘液はしっとり濃厚化粧水。", "あの", 1000420, (byte)1];
        yield return ["実はあの〝名無し〟とは少々因縁があってな。", "あの", 1000420, (byte)1];
        yield return ["柔らかく、冷たいあの見慣れた顔。", "あの", 1000420, (byte)1];
        yield return ["音無さんのあの『パンツ』発言。", "あの", 1000420, (byte)1];

        // 禍 standalone → わざわい/disaster (1295080), not か (2844158)
        // FixReadingAmbiguity overrides Sudachi カ→ワザワイ for standalone 禍
        yield return ["大戦の禍に飲み込まれた", "禍", 1295080, (byte)1];

        // 空 as から (empty, 1245280) — Sudachi gives 形状詞/ウツロ, ProcessSpecialCases overrides to noun/カラ
        yield return ["妹のベッドも空なのか？", "空", 1245280, (byte)0];

        // 空 as そら (sky, 1245290) — Sudachi gives 名詞/ソラ, ReadingMatchScore disambiguates
        yield return ["空を見上げた", "空", 1245290, (byte)0];

        // 君 as くん/Mr (1247260), not ぎみ (2697530)
        // Common word with one archaic sense: no arch penalty (has ichi1), ReadingMatchScore disambiguates
        yield return ["６君にはＡｎｃｉｅｎｔ　Ｏｒｄｅｒの廃墟まで行ってもらう。", "君", 1247260, (byte)0];

        // 後 as あと/after (1269320) in kanji — Sudachi reading アト disambiguates vs うしろ (1269410)
        yield return ["一瞬の溜めの後、少女は勢いよく俺を引っ張った。", "後", 1269320, (byte)0];

        // あと in kana — 後/after (1269320, nf01) beats 跡/trace (1383680, nf03) via top-band nf granularity
        yield return ["あとＴｈｉｅｖｅｓ　Ｃｉｒｃｌｅが例のごとくチンケな問題を起こしている。", "あと", 1269320, (byte)1];

        // 後 as あと before numeral — FixReadingAmbiguity overrides Sudachi ゴ→アト
        yield return ["今死んどけば後何年も苦しまずに済むぞ。", "後", 1269320, (byte)0];

        // メンドイ in katakana should select the katakana form (index 2), not the hiragana めんどい (index 1)
        // The katakana form is tagged sk (search-only) but exact surface match preserves it
        yield return ["メンドイ", "メンドイ", 2078360, (byte)2];

        // 因 standalone → いん/cause (1168640), not もと/origin (1260670)
        // User dic overrides Sudachi reading モト→イン for the common standalone reading
        yield return ["因の情報", "因", 1168640, (byte)0];
        yield return ["因と果の間で", "因", 1168640, (byte)0];
        yield return ["因である", "因", 1168640, (byte)0];

        // Tilde/ー as vowel elongation resolves short katakana adj-i stems
        // ヤバ～ → ヤバい (やばい, 1012840) — tilde normalised, adj stem resolved
        yield return ["ヤバ～", "ヤバい", 1012840, (byte)1];
        // スゴ～ → スゴい (すごい, 1374550) — same pattern
        yield return ["スゴ～", "スゴい", 1374550, (byte)3];

        // いけなかった → いけない (1000730), not いける (1587190)
        // Deep deconjugation chain scales down Sudachi's lemma match
        yield return ["あのいけなかったでしょうか", "いけなかった", 1000730, (byte)1];

        // いかん → 行かん expression (2829697), not 移管 suru-noun (1158230)
        // Suru-noun identity matches are filtered when DictionaryForm confirms a deconjugated verb base
        yield return ["いかんいかん、心の声が漏れそうになった。", "いかん", 2829697, (byte)1];
        yield return ["戦線を伸ばしきるわけにもいかんしこのあたりが限界か", "いかん", 2829697, (byte)1];

        // Numeral+counter words: Sudachi DictionaryForm=つ must not match colloquial つ (2798260)
        // Numeral POS exemption in ConjugatedIdentityPenalty preserves the SurfaceMatchScore
        yield return ["二つ", "二つ", 1461160, (byte)0];
        yield return ["６鼠の小説には優れた点が二つある。", "二つ", 1461160, (byte)0];
        yield return ["３つ", "３つ", 1299740, (byte)1];
        yield return ["２つ", "２つ", 1461160, (byte)1];
        yield return ["小太郎は七つであった。", "七つ", 1319220, (byte)0];
        yield return ["規定は主に四つあります", "四つ", 1307040, (byte)0];

        // 罪 after expression token → noun つみ (1296680), not suffix ザイ (2836325)
        // Sudachi merges それが into a single expression token, causing 罪 to be misclassified as suffix;
        // ReclassifyOrphanedSuffixes fixes this by detecting the non-noun predecessor
        yield return ["それが罪だと？", "罪", 1296680, (byte)0];

        // やろう as volitional of やる (1012980) → Sudachi POS=動詞, DictForm=やる
        // Identity match penalty prevents expression やろう (2083340, "seems") from outscoring the verb
        yield return ["やろうとしていることを知ってしまったら", "やろう", 1012980, (byte)2];

        // やろう as noun 野郎/guy (1537700) → Sudachi POS=名詞, DictForm=やろう (no penalty: dictForm==surface)
        yield return ["あのやろうが来た", "やろう", 1537700, (byte)1];

        // やろ (Kansai dialect, volitional of copula や) → expression やろう/やろ (2083340)
        // ExpressionConflictPenalty is softened when DictForm "や" is a prefix of surface "やろ",
        // preventing noun 夜露 (1537230, "evening dew") from winning via its coincidental やろ kana reading
        yield return ["いやもっと楽しそうにしとったやろ", "やろ", 2083340, (byte)1];

        // 長 as suffix (チョウ) should resolve to ちょう "chief/head" (1429740), not なが "long" (2647210)
        yield return ["騎士団長", "長", 1429740, (byte)0];

        // まる as prefix should resolve to 丸 "whole/complete" (1216250), not archaic verb (2706850)
        yield return ["まる二日のこと", "まる", 1216250, (byte)2];

        // 若干 should resolve to じゃっかん (1324330), not archaic そこばく (2867570)
        yield return ["若干", "若干", 1324330, (byte)0];

        // 行けよ imperative should resolve to 行く (1578850), not potential 行ける (1631370)
        yield return ["さっさと病院行けよ", "行けよ", 1578850, (byte)0];

        // 仏 standalone should resolve to ほとけ/Buddha (1501760), not フツ/France (1501740)
        yield return ["俺だって仏じゃねぇからなあ！", "仏", 1501760, (byte)0];
        yield return ["神も仏も無いこの世界で", "仏", 1501760, (byte)0];

        // 公 standalone → おおやけ/public (1273170), not こう/duke (1578630)
        // User dic overrides Sudachi reading コウ→オオヤケ for standalone 公
        yield return ["公の利益のために戦う", "公", 1273170, (byte)0];
        yield return ["公と私の区別がつかない", "公", 1273170, (byte)0];
        yield return ["彼は公だ", "公", 1273170, (byte)0];

        // 公にする compound expression (2158500) should still resolve correctly
        yield return ["彼は公にした", "公にした", 2158500, (byte)0];

        // 私 standalone → わたし/I (1311110), not し/private affairs (2728300)
        // FixReadingAmbiguity overrides Sudachi シ→ワタシ + reclassifies as Pronoun
        yield return ["この本には修行とあります私修行します", "私", 1311110, (byte)0];

        // ことにする → 事にする/to decide to (2215340), not 異にする/to differ (1640290)
        // FindValidCompoundWordId picks higher-priority expression when multiple expressions match
        yield return ["ことにしないか", "ことにしない", 2215340, (byte)1];

        // 立ち (godan masu-stem) → 立つ verb (1597040), not 立ち noun/departure (1551240)
        yield return ["宗介のそばに立ち、マオがつぶやいた。", "立ち", 1597040, (byte)0];

        // たち after pronoun → 達/pluralising suffix (1416220), not 立ち/departure (1551240)
        // ReclassifyOrphanedSuffixes preserves Suffix POS after Pronoun; POS compatibility matches suf
        yield return ["彼女たちは家を預かるプロフェッショナル", "たち", 1416220, (byte)1];

        // たち after suffix 者 → 達/pluralising suffix (1416220), not 断つ verb (1597030)
        // ReclassifyOrphanedSuffixes preserves Suffix POS after another Suffix; POS compatibility matches suf
        yield return ["覚醒者たちの頂点を極める存在となり", "たち", 1416220, (byte)1];

        // うわッ → うわっ interjection (2061250, reading index 2), not split into う + わッ
        yield return ["うわッ人呼んでる", "うわッ", 2061250, (byte)2];

        // いや as interjection → 嫌/いや (1587610, ichi1), not 弥 archaic adverb (2580180)
        // Sudachi classifies いや as 副詞; Adverb→Interjection POS compatibility allows correct match
        yield return ["悪気はなかったのいや助かった", "いや", 1587610, (byte)2];

        // 次 standalone before verb → つぎ/next (1316380), not じ/prefix (1579580)
        // FixReadingAmbiguity overrides Sudachi ジ→ツギ + reclassifies as CommonNoun
        yield return ["大丈夫才川次頑張ろう！", "次", 1316380, (byte)0];

        // 忘れてる → 忘れる/to forget (1519210), not archaic 忘る (1519190)
        // Reduced stem-fallback ReadingMatchScore (25 vs 50) prevents false stem match from outscoring ichi1 entry
        yield return ["でも何か忘れてるような気がしますけど", "忘れてる", 1519210, (byte)0];
        yield return ["みんな言うのを忘れてたけど", "忘れてた", 1519210, (byte)0];

        // 見とく → 見る (1259290) with ておく contraction, not 篤と (とくと) adverb
        // ProcessSpecialCases splits Sudachi's misparse of とくと back to とく + と
        yield return ["よく見とくといいよ", "見とく", 1259290, (byte)0];
        yield return ["食べとくといいよ", "食べとく", 1358280, (byte)0];

        // 隠れていれば → 隠れる (1170660), not archaic 隠る (1985190)
        yield return ["さすがにこれだけ隠れていれば向こうから見えはしないと思うけど", "隠れていれば", 1170660, (byte)0];

        // ふう → 風 "style/manner" (1499730), not 封 "seal" (1499580)
        yield return ["あんまりそういうふうには見えないけどなー", "ふう", 1499730, (byte)1];

        // がち (hiragana) → colloquial ガチ/serious (2653620), not 雅致/artistry (1197950)
        // User dic overrides Sudachi 名詞→形状詞 so adj-na POS filter matches the colloquial entry
        yield return ["のがちこで分かる", "がち", 2653620, (byte)0];

        // ガチ (katakana) → colloquial ガチ/serious (2653620)
        yield return ["ガチの無人島サバイバル", "ガチ", 2653620, (byte)1];
        yield return ["ガチ返しをしてきた", "ガチ", 2653620, (byte)1];
        yield return ["ガチ目の前でやられてる", "ガチ", 2653620, (byte)1];
        yield return ["ガチ惚れしそうで怖い", "ガチ", 2653620, (byte)1];

        // がちがち → onomatopoeia "stiff/rigid" (1003110), not split into がち+が+ちち
        yield return ["がちがちに緊張する", "がちがち", 1003110, (byte)1];

        // Vowel elongation ー after る-verbs — lattice-level lookup finds verb without trailing ー,
        // surface preserved with ー
        yield return ["手伝って来るー", "来るー", 1547720, (byte)0];
        yield return ["ダンジョンに潜るー", "潜るー", 1609715, (byte)0];
        yield return ["ここにおるー", "おるー", 1577985, (byte)1];
        yield return ["きっと写るーっ", "写る", 1321820, (byte)0];

        // 玩具 → おもちゃ/toy (1217070), not がんぐ (2863107)
        // User dic overrides Sudachi reading ガング→オモチャ for the common modern reading
        yield return ["俺は神連に玩具扱いされておりその一環でみぎりと知り合った。", "玩具", 1217070, (byte)0];

        // なんじ → archaic pronoun 汝/you (2015140), not verb 難じる (2174390)
        // User dic overrides Sudachi 動詞→代名詞 for the common archaic pronoun reading
        yield return ["なんじもし私の信者ならば", "なんじ", 2015140, (byte)2];

        // 気づかれずに → 気づく (1591330), not 気づかれ/気疲れ (1222530)
        yield return ["麦をかき分ける音に気づかれずに接近できるからだ。", "気づかれずに", 1591330, (byte)0];

        // 気附かぬ → 気付く (1591330) — user dic adds 気附く as verb, ぬ reclassified to auxiliary
        yield return ["気附かぬ如くゆっくり", "気附かぬ", 1591330, (byte)5];

        // 如く stays separate (not merged by CombineAuxiliary) → 如く (1466920)
        yield return ["気附かぬ如くゆっくり", "如く", 1466920, (byte)0];

        // ごとく (kana) → 如く aux-v (1466920, r1), not 五徳 noun (1268560)
        // noun-no-noun-synergy was incorrectly boosting the noun candidate after の
        yield return ["便器のごとく真っ白な歯", "ごとく", 1466920, (byte)1];
        yield return ["間男のごとく割り込んで", "ごとく", 1466920, (byte)1];

        // Noun/verb stem disambiguation: when Sudachi tags an ichidan verb 連用形 as a noun,
        // the parser should prefer the verb if it has strictly higher priority than the noun.
        // 抱え: noun "armful" (1516300, nf23) vs verb 抱える (1516310, ichi1/nf08) → verb wins
        yield return ["お姫様だっこのように抱え", "抱え", 1516310, (byte)0];

        // Regression guards: common nouns that share surface with verb stems must stay as nouns.
        // 考え: noun "thought" (1281000, ichi1/nf01) vs verb 考える (1281020, ichi1/nf10) → noun wins
        yield return ["良い考えだ", "考え", 1281000, (byte)0];
        yield return ["彼の考えに賛成する", "考え", 1281000, (byte)0];

        // 答え: noun "answer" (1449530, ichi1/nf04) vs verb 答える (1449540, news2/nf34) → noun wins
        yield return ["その答えは正しい", "答え", 1449530, (byte)0];

        // お答えする: humble form — 答え (verb stem of 答える) + する, should resolve to 答える not いらえ (2852531)
        yield return ["お答えする", "答え", 1449540, (byte)0];

        // 教え: noun "teaching" (1236890, ichi1/nf12) vs verb 教える (1236900, ichi1/nf38) → noun wins
        yield return ["先生の教えに従う", "教え", 1236890, (byte)0];

        // 訴え: noun "lawsuit" (1397710, ichi1/nf05) vs verb 訴える (1397720, ichi1/nf39) → noun wins
        yield return ["訴えを起こす", "訴え", 1397710, (byte)0];

        // Lower-priority nouns: verb should win when noun entry has low/no priority.
        // 構え: noun (1279690, no priority) vs verb 構える (1279700, ichi1) → verb wins
        yield return ["銃を構え撃った", "構え", 1279700, (byte)0];

        // 備え: noun (1485630, nf15) vs verb 備える (1244960, ichi1/ichi2/nf09) → verb wins
        yield return ["武器を備え出発した", "備え", 1244960, (byte)0];

        // 支え: noun (1310080, no priority) vs verb 支える (1310090, ichi1) → verb wins
        yield return ["体を支え立ち上がった", "支え", 1310090, (byte)0];

        // 蓄え: noun (1854350, nf30) vs verb 蓄える (1596860, ichi1/nf36) → verb wins
        yield return ["力を蓄え待った", "蓄え", 1596860, (byte)0];

        // 頭 as counter とう (1450690, ctr ichi1) after numeral, not がしら suffix (2252670, suf)
        // Sudachi tags as 接尾辞,助数詞 — ApplyContextPins reclassifies Suffix+Counter to Counter POS
        yield return ["二頭の猟犬", "頭", 1450690, (byte)0];

        // わからずじまい is JMDict 2870678 (exp, "ending up not understanding") — kept as compound
        yield return ["相変わらず瑛の母親はわからずじまいで…。", "わからずじまいで", 2870678, (byte)5];

        // チック should match the colloquial suffix (-esque/-like/-ish), not pomade stick
        yield return ["小悪魔チックに微笑む彼女。", "チック", 2846862, (byte)0];
        yield return ["乙女チックー", "チックー", 2846862, (byte)0];

        // 飛んで → 飛ぶ te-form (1429700), not obscure expression 飛んで (2248530, "zero/flying")
        // Conjugated-form identity penalty + reading match zeroing prevents the expression from outscoring the verb
        yield return ["早くどうかしないと飛んでもねえ事になるぜ", "飛んで", 1429700, (byte)0];
        yield return ["無事飛んで戻ってきたら", "飛んで", 1429700, (byte)0];

        // まぁいい → adj-ix いい (2820690), not taru-adj 易々 (2672320) or Iran-Iraq abbr (1923080)
        // Sudachi misidentifies いい as verb いう (dictForm=いう); adj-ix exemption prevents the
        // conjugated-identity penalty from firing on the correct word
        yield return ["まぁいい、タイムトラベルの真相には一歩近づいたんだ。", "いい", 2820690, (byte)0];
        yield return ["まぁいいか", "いい", 2820690, (byte)0];
        yield return ["いい", "いい", 2820690, (byte)0];

        // くさい should resolve to 臭い (1333150, adj-i), not 救済 (2673180, noun) or くさる (1497800, verb)
        yield return ["くさい", "くさい", 1333150, (byte)1];
        yield return ["とてもくさい", "くさい", 1333150, (byte)1];
        yield return ["ここがくさい", "くさい", 1333150, (byte)1];
        yield return ["すごいくさい", "くさい", 1333150, (byte)1];

        // colloquial せぇ → さい: 面倒くせぇ = 面倒くさい (1533560, adj-i)
        yield return ["面倒くせぇ", "面倒くさい", 1533560, (byte)0];

        // さ-nominalization of adj-i: 嬉しさ → 嬉しい (1219510, adj-i)
        yield return ["嬉しさで胸が熱くなる", "嬉しさ", 1219510, (byte)0];

        // 隙 in context → すき/opening (1253780), not ひま/obsolete (2861550)
        // FixReadingAmbiguity overrides Sudachi ヒマ→スキ for standalone 隙
        yield return ["いなくなった隙に奪い取る", "隙", 1253780, (byte)0];
        yield return ["意識が幼獣に向いている隙に攻撃を加えれば", "隙", 1253780, (byte)0];

        // 額 standalone → ひたい/forehead (1207510), not がく/amount (1207500)
        // FixReadingAmbiguity overrides Sudachi ガク→ヒタイ; がく primarily in compounds (金額, 総額)
        yield return ["渡は額に手をあてて、深いため息を吐く。", "額", 1207510, (byte)0];
        yield return ["額に汗が浮かぶ", "額", 1207510, (byte)0];
        yield return ["額を押さえる", "額", 1207510, (byte)0];
        yield return ["額にキスをした", "額", 1207510, (byte)0];

        // クスクス → onomatopoeia "chuckle/giggle" (2007850), not couscous (2002980) or cuscus animal (2853576)
        // on-mim POS bonus breaks the three-way tie in favour of the mimetic word
        yield return ["クスクスと笑う", "クスクス", 2007850, (byte)1];
        yield return ["わたしはクスクスと笑う。", "クスクス", 2007850, (byte)1];

        // ぬかるんで → 泥濘む/ぬかるむ "to become muddy" (2009310), not 抜かる "to make a mistake" (1478130)
        // Sudachi DictionaryForm lemma floor ensures deep deconjugation chains don't nullify Sudachi's identification
        yield return ["下がぬかるんでたから受け止めた拍子に足を滑らせただけだぞ", "ぬかるんでた", 2009310, (byte)1];

        // 割れ as ichidan verb 連用形 → 割れる "to break" (1208020), not noun 割れ "broken piece" (1208010)
        // Sudachi misclassifies as noun in sentence 1; GetPriorityScore fallback picks the verb (ichi1)
        yield return ["壁が大きくきしみ割れ無数の破片へと砕けて十三階の高さから落ちてゆく。", "割れ", 1208020, (byte)0];
        yield return ["爪が割れ剥がれそうになる…。", "割れ", 1208020, (byte)0];

        // やつら → 奴ら "they/those guys" (1913290), not つら "face" (1584690)
        yield return ["やつらの思うつぼだ", "やつら", 1913290, (byte)4];

        // ガラ (katakana) → 柄/character (1508300), not gala (2834398)
        // Katakana surface matches the katakana form (RI=2) rather than the hiragana canonical (RI=1)
        yield return ["ガラじゃないしさ", "ガラ", 1508300, (byte)2];
        yield return ["俺だってガラじゃないのは分かってるんだから", "ガラ", 1508300, (byte)2];

        // くすん → sniff/sniffle onomatopoeia (2130690), not くすむ/to be dull (1957380)
        // User dic overrides Sudachi 動詞(くすむ撥音便)→副詞 for the common onomatopoeia
        yield return ["くすんと鼻を鳴らし", "くすん", 2130690, (byte)0];

        // リス → 栗鼠/squirrel (1246890), not 離/fracture (1141430)
        // Sudachi NormalizedForm 栗鼠 matches squirrel's kanji form, overcoming fracture's gai1 priority
        yield return ["「子リスちゃん、待ちかねたではないか！」", "リス", 1246890, (byte)2];
        yield return ["ところで子リスちゃん。", "リス", 1246890, (byte)2];
        yield return ["いたいけなネコちゃんたちの味方", "ネコ", 1467640, (byte)2];
        yield return ["シカさん、ごちそう持ってきてあげたわ", "シカ", 1319030, (byte)5];
        yield return ["リスのように膨らんだ色白の頬に食べ滓がついている。", "リス", 1246890, (byte)2];
        yield return ["ところがぼくは小林君というリスのようにすばしっこい助手を持っていました。", "リス", 1246890, (byte)2];

        // つうか → conjunction "or rather" (2848301), not 通過 "passing through" (1433070)
        // User dic tokenizes as single token; Conjunction POS skips verb-fallback priority comparison
        yield return ["つうか何を迷走しているんだ。", "つうか", 2848301, (byte)5];

        // 聞ける → potential of 聞く (1591110), not archaic ichidan 聞ける "to tell" (2517260)
        // Archaic POS penalty ensures the common potential form wins over the exact surface match
        yield return ["聞ける", "聞ける", 1591110, (byte)0];
        yield return ["だから彼女が聞けたのはそこから続くやりとりだ。", "聞けた", 1591110, (byte)0];
        yield return ["娘の私ひとりの話を聞けない人が国民の声を聞けると思えないけど", "聞けない", 1591110, (byte)0];
        yield return ["いい結果が聞けるといいわね", "聞ける", 1591110, (byte)0];

        // 弾ける → potential of 弾く/ひく (1419370, "to play"), not 弾ける/はじける (1419380, "to burst")
        // Reading prefix mismatch: Sudachi reading ヒケ- ≠ はじけ-, so surface discount kicks in
        yield return ["何なら弾けるの", "弾ける", 1419370, (byte)0];
        yield return ["ギターなんて弾けないよ", "弾けない", 1419370, (byte)0];

        // 出来 as noun (でき, workmanship) should not be overridden by suru-verb 出来 (しゅったい)
        yield return ["純粋に刀剣としての出来をくらべたら、立夏の剣の方がおそらく上だ。", "出来", 1340430, (byte)0];

        // 出来ません should be 出来る (dekiru) not 出来 (しゅったい)
        yield return ["これ丈けの簡単な動作でも、手早くやればなかなか観察出来ません。", "出来ません", 1340450, (byte)0];

        // 出来なさそう should be 出来る (dekiru, 1340450) — verb + negative-appearance suffix
        yield return ["そんな量出来なさそうだけど", "出来なさそう", 1340450, (byte)0];

        // 食べなさそう should be 食べる (taberu, 1358280)
        yield return ["あいつ野菜食べなさそうだよな", "食べなさそう", 1358280, (byte)0];

        // こうやって → conjunction "thus/in this way" (2123630), not 公約/public commitment (1274880)
        // SpecialCases2 merges Sudachi's こう+やって so the direct dictionary entry wins
        yield return ["こうやって、お互いに端っこと端っこを咥えて", "こうやって", 2123630, (byte)0];
        yield return ["こうやって、直接相談に乗るためか！", "こうやって", 2123630, (byte)0];

        // こと + って must not merge — こと stays as 事 (1313580), not verb stem of ことる (Kotor, place name)
        yield return ["自分のことって自分では分からない", "こと", 1313580, (byte)2];

        // であった → である copula (1008340, r0), not 出会う (1598530)
        // である has spec1 priority; 出会う has ichi1+news1 — copula boost needed
        yield return ["一と眼でわかるはずであった", "であった", 1008340, (byte)0];

        // なし → 無し (1529560, r1 kana), not 梨/pear (1549860)
        // archaicPosTypes penalty (-75) fires on 無し due to adj-ku POS, dropping it below 梨
        yield return ["丘間に一小湾をなし", "なし", 1529560, (byte)1];

        // たった in elapsed-time context → 経つ (1251100, r1 kana たつ), not 断つ (1597030)
        // 断つ/立つ have news1; 経つ has news2 — needs context disambiguation by preceding time noun
        yield return ["四、五年たった頃に", "たった", 1251100, (byte)1];

        // ぽーず → ポーズ/pause (1124650, r0), Sudachi treats ぽ as OOV → 3 tokens
        yield return ["ぽーず", "ぽーず", 1124650, (byte)0];

        // 悪しからず → adverb あしからず (1151300, r0 kanji form), not deconjugated 悪しい (2862515)
        // POS compat check filters 1151300 (adverb vs Auxiliary token) — bypass for exact surface matches
        yield return ["悪しからず", "悪しからず", 1151300, (byte)0];

        // こいてる → 放く (2019450, r1 こく), not name Koyter (5032002 unclass)
        // Unclass name wins via direct surface lookup in rescue path
        yield return ["超余裕ブチこいてるのは確かねあの女", "こいてる", 2019450, (byte)1];

        // にらんでいる → 睨む/to glare (1569880), not 似る/to resemble (1314600)
        // 似る has "jiten" priority (+100 WordScore) but is v1; the deconjugation chain ending in v5m
        // correctly gates it out. The erroneous path went teiru→adj-i te-form→slurred negative→a-stem,
        // exploiting the intermediate v1 con_tag to pass the POS validation for the v1 word 似る.
        // Fix: validate only the last deconjugation tag (v5m), not all accumulated intermediate tags.
        yield return ["にらんでいる", "にらんでいる", 1569880, (byte)1];

        // 似ている → 似る/to resemble (1314600, v1) — regression guard: v1 verbs must still match
        // via the correct teiru→stem-te-verbal→stem-ren-less→v1 chain after the POS fix
        yield return ["似ている", "似ている", 1314600, (byte)0];

        // 飲んでいる → 飲む/to drink (1169870, v5m) — v5m+teiru pattern same as にらむ
        yield return ["飲んでいる", "飲んでいる", 1169870, (byte)0];

        // 絡んでいる → 絡む/to get entangled (1548520, v5m) — v5m+teiru pattern
        yield return ["絡んでいる", "絡んでいる", 1548520, (byte)0];

        // このにんむは → 任務/duty (1467260, n), not 似る/to resemble (1314600, v1)
        // Sudachi splits にんむ as にん (verb, dict=にる) + む (aux), CombineAuxiliary merges them back,
        // but the inherited DictionaryForm=にる gave the verb a false +100 LemmaScorer boost.
        // Fix: user dict entry at cost 3000 makes Sudachi output にんむ as a single noun (dict=にんむ),
        // removing the verb boost; む also excluded from CombineAuxiliary as a safeguard.
        yield return ["このにんむは、里長とヒノエさんから、コミツにあたえられたんだよ。", "にんむ", 1467260, (byte)1];

        yield return ["そんな心地", "そんな", 1007130, (byte)0];
        yield return ["ごめんなさいね？", "ね", 2029080, (byte)0];
        yield return ["どうして、こんな状況になっているんだろう。", "こんな", 1004880, (byte)0];

        // 無き should match the adj-pn lexical entry (2138570), not deconjugate to 無い (1529520)
        yield return ["余す所無き実力", "無き", 2138570, (byte)0];

        // 事 after なすべき expression → こと nominalizer (1313580), not じ suffix (2187200)
        // Sudachi tags 事 as 接尾辞/ジ; ReclassifyOrphanedSuffixes reclassifies it, then
        // FixReadingAmbiguity overrides ジ→コト so ReadingMatchScore goes to the correct entry
        yield return ["どうやらこの男は俺と違って、自分のなすべき事を理解しているようだった。", "事", 1313580, (byte)0];

        // べき should be "should/must" aux (1011430), not "exponent/power" noun (1564290)
        yield return ["もう少し様子を見るべきですが、場合によっては病院に搬送するかどうかも考えましょう。", "べき", 1011430, (byte)1];
        yield return ["けど、なるべきだと思ったのよね。", "べき", 1011430, (byte)1];

        yield return ["一人でシコってくれた。", "シコってくれた", 2595020, (byte)0];
        yield return [" 「……あんたはさ、考え方が古くせーんだよ」", "古くさい", 1265530, (byte)1];

        // お肉 → 肉/meat (1463520), not northern groundcone おにく (2716820)
        // CombinePrefixes reading-based path matched おにく because にく is 肉's reading;
        // おにく exclusion prevents the spurious merge so 肉 resolves correctly
        yield return ["お、お肉は余計な脂肪が付きやすいのよ。", "肉", 1463520, (byte)0];

        // キリ → 切り/限り (1383800, n/ctr/prt) "end/limit", not 霧 (1531110, n) "fog/mist"
        // 1383800 has "prt" in JMDict POS → particle-particle-penalty and orphan-counter-penalty
        // were wrongly firing; both now require CandidateIsNotNounLike so noun-primary words are exempt
        yield return ["疑いだしたらキリはない", "キリ", 1383800, (byte)5];

        // なの → expression "that's the way it is" (2425930), not nano- prefix (1090530)
        // "fem" in JMDict POS [exp, fem, col] was incorrectly mapped to PartOfSpeech.Name, triggering
        // the -50 name penalty; fix: "fem"/"masc"/"male" are register markers, not name-type tags
        yield return ["あなたたち生き人形なの", "なの", 2425930, (byte)0];
        yield return ["何をご所望なのかな", "なの", 2425930, (byte)0];
        yield return ["あんたはその程度の執事なのかい", "なの", 2425930, (byte)0];

        // なのに → conjunction "and yet; despite this" (2395490)
        // SpecialCases2 merges Sudachi's なの+に into なのに before form scoring
        yield return ["はずなのに忘れてた", "なのに", 2395490, (byte)0];

        // なので → conjunction/particle "because; since" (2827864)
        // SpecialCases2 merges Sudachi's なの+で into なので before form scoring
        yield return ["降りてもカードを晒すルールなので互いの手札が晒される", "なので", 2827864, (byte)0];

        // ではなく (adverbial form of ではない) → ではない (2823770)
        // CombineParticles merges で+は+なく into ではなく expression
        yield return ["気配といっても曖昧な何かではなく、単に落ち葉がかすれる微かな音が聞こえただけだ。", "ではなく", 2823770, (byte)1];

        // のではないか → ではないか expression (2027020), not ないか as 内科 noun
        yield return ["再生しているのではないかという兆候もある。", "ではないか", 2027020, (byte)1];
        yield return ["会長になるのではないかという呼び声も高いのだ。", "ではないか", 2027020, (byte)1];

        // standalone ないか after auxiliary → expression "won't/isn't" (2210280), not 内科 noun (1457830)
        yield return ["無駄じゃ、ないかお前も生きたくて必死なんだな。", "ないか", 2210280, (byte)0];

        // チックショー (colloquial geminated form of ちくしょう) → 畜生 (1422200)
        // Sudachi splits into チック(suffix)+ショー(noun); user_dic + NormalizedForm lookup fix recombines
        yield return ["チックショー", "チックショー", 1422200, (byte)1];

        // さん after a name should resolve to the honorific suffix (1005340), not the numeral 三 (1579350)
        // ReclassifyOrphanedSuffixes now preserves Suffix POS for さん, and Suffix tokens skip the
        // verb-fallback comparison that was selecting the high-frequency numeral
        yield return ["やっと会えました。待ってましたよ、桐島玲さん", "さん", 1005340, (byte)0];

        // 様 disambiguation: さま (honorific suffix, 1545790) vs よう (appearance/manner, 1605840)
        // After removing jiten priority from 1605840, context must drive the choice.
        // Honorific さま: after a katakana name or polite pronoun
        yield return ["私は今日からケイト様にお仕えする生き人形です", "様", 1545790, (byte)0];
        yield return ["田中様にご連絡ください", "様", 1545790, (byte)0];
        yield return ["どなた様でございましょうか", "様", 1545790, (byte)0];
        // よう: appearance/manner after demonstratives or nouns (non-honorific context)
        yield return ["この様に話す", "様", 1605840, (byte)0];
        yield return ["そんな様では困る", "様", 1605840, (byte)0];
        yield return ["生き物の様に動く", "様", 1605840, (byte)0];

        // Kansai-ben せん (negative of する): suru-noun + せん combines to the suru-verb entry
        yield return ["卑下せんでもいい", "卑下せん", 1482700, (byte)0];
        // Standalone prefix-tagged せん → 2844926 (do not / will not do)
        yield return ["遠出はせんほうがいいぞ", "せん", 2844926, (byte)0];
        // いかんせん = 如何せん (1919420), not いかん + せん
        yield return ["いかんせん、距離が離れすぎている", "いかんせん", 1919420, (byte)1];
        yield return ["いかんせん頑張ってるだけで勝てるほど甘くはない", "いかんせん", 1919420, (byte)1];
        // いいセンいってる → compound expression "to be on the right track" (2394060)
        yield return ["いいセンいってるとかいったじゃないか", "いいセンいってる", 2394060, (byte)4];
        // ノリ in katakana → 乗り (1354720, riding/enthusiasm), not 海苔 (1201620, seaweed)
        yield return ["ノリを合わせて一度話し始めると", "ノリ", 1354720, (byte)2];
        yield return ["ノリだけで応募するわけじゃありません", "ノリ", 1354720, (byte)2];
        // リッキー = Rickey/Ricky (5091164), not 六気 (2656100)
        yield return ["さすがだなリッキー", "リッキー", 5091164, (byte)0];

        // Katakana words with extra ー in the middle should match dictionary forms without it
        // アボカード → アボカド/avocado (1018410)
        yield return ["アボカードを食べる", "アボカード", 1018410, (byte)0];
        // アモローソ → アモロソ/amoroso (2434210)
        yield return ["アモローソ", "アモローソ", 2434210, (byte)0];

        // 許し should resolve to verb 許す (1232870, v5s "to forgive"), not particle ばかし (2256550, prt)
        // Kanji-surface particle exemption: particles in kanji get the conjugated-identity penalty
        yield return ["私をお許しくださいぃ！", "許し", 1232870, (byte)0];
        yield return ["あの人ならばきっとそれを許しはしないだろうから。", "許し", 1232870, (byte)0];
        yield return ["誤解しそうになった私を、お許しください", "許し", 1232870, (byte)0];

        // 背負う (1472860, せおう "carry on back") should beat 背負ってる (2831946, しょってる "conceited")
        yield return ["背負っていた籠を下ろす", "背負っていた", 1472860, (byte)0];
        yield return ["背負ってるものを完全に理解することはできない", "背負ってる", 1472860, (byte)0];
        yield return ["頭の上にある空気の重さを全部背負ってるんだ", "背負ってる", 1472860, (byte)0];
        // しょってる in kana → the expression 背負ってる (2831946, "conceited")
        yield return ["あいつしょってるよな", "しょってる", 2831946, (byte)1];

        // 刃向かい should be continuative form of 刃向かう (1601070, v5u "to strike back")
        yield return ["刃向かいやがって", "刃向かい", 1601070, (byte)2];

        // ねえ → particle/interjection "hey" (2029080), not 姉/older sister suffix (2266990)
        // Sudachi misclassifies ねえ as 名詞 with NormalizedForm=姉 in sentence context;
        // n-suf NormalizedForm bonus is reduced so the spec1 particle wins
        yield return ["ねえ君、こいつも連れてってやろうよ。", "ねえ", 2029080, (byte)2];
        yield return ["ねえ三人とも、目線こっちにちょうだい？", "ねえ", 2029080, (byte)2];
        yield return ["ねえ陽南ちゃん、あれ全部カットできなかったの？", "ねえ", 2029080, (byte)2];
        yield return ["部屋を出て行こうとした加奈が、ふと足を止め「ねえ」", "ねえ", 2029080, (byte)2];

        // ないわ should NOT merge into ナイワ (Najwa, name 5057701).
        // わ is a sentence-ending particle and should stay separate from ない (1529520, adj-i).
        yield return ["あなたがここの団長じゃあないわよね", "ない", 1529520, (byte)1];
        // ことはない is JMDict 2585230 (exp, "there's no way that") — kept as compound
        yield return ["例のプラスチック爆薬が主食になる、なんてことはないわよね", "ことはない", 2585230, (byte)3];
        yield return ["この子は悩みなんてないわよね", "ない", 1529520, (byte)1];

        // よう after verb/aux should resolve to 様 (1605840, "seeming/manner"), not
        // interjection よう (2853599) or 陽 (1605845, "positive/yang").
        yield return ["彼女は彼女で、かなり今回のことについて、いろいろと考えているようだった。", "よう", 1605840, (byte)1];
        yield return ["直哉の動揺には気付いていないようだった。", "よう", 1605840, (byte)1];
        yield return ["捜しようがないし", "よう", 1605840, (byte)1];
        yield return ["文句を垂れているようで、その場を歩きながらめちゃくちゃご機嫌そうな信田。", "よう", 1605840, (byte)1];
        yield return ["側に浮いていた黒いキューブが変形していたようなので、おそらく装備品でしょう」", "よう", 1605840, (byte)1];
        yield return ["なかったようで安心した", "よう", 1605840, (byte)1];
        yield return ["嬉しいようで照れていた", "よう", 1605840, (byte)1];
        yield return ["あの男もそのことは分かっていたようだが、それを解決したがっていた。", "よう", 1605840, (byte)1];
        yield return ["何かに感づいたようだが、オレには全く分からない。", "よう", 1605840, (byte)1];
        yield return ["朝凪さんは何もしていないのに、まるで劣っているような言い方。", "よう", 1605840, (byte)1];
        yield return ["この一二年で、すっかり腑抜けちまったようだな。", "よう", 1605840, (byte)1];

        // よし as interjection "alright" (2607690), not adverb 縦し "even if" (2607700)
        yield return ["よし分かった", "よし", 2607690, (byte)0];
        yield return ["よし起こすとするか", "よし", 2607690, (byte)0];

        // 米 standalone → こめ/rice (1508750), not べい/America (2150610)
        // User dic overrides Sudachi reading ベイ→コメ for the common standalone reading
        yield return ["米とか醤油とかは、馴染みの店が配達してくれるけどさ。", "米", 1508750, (byte)0];

        // 里 as さと/village (1550760) — Sudachi reading サト disambiguates vs り/unit of distance (1550770)
        yield return ["鬼が出て『鬼の里』に連れて行かれるからな", "里", 1550760, (byte)0];
        yield return ["虹の雨で獣人種の里が滅びた時に", "里", 1550760, (byte)0];
        // 里 as り/unit of distance (1550770) — Sudachi reading リ after numeral
        yield return ["十里も離れた場所", "里", 1550770, (byte)0];

        // Internal ー stripped: じゃなーい → じゃない expression (2755350)
        yield return ["じゃなーい", "じゃない", 2755350, (byte)2];
        // Internal ー stripped: 作ってなーい → 作ってない → 作る (1597890)
        yield return ["作ってなーい", "作ってない", 1597890, (byte)0];
        // おーい preserved as-is — real JMDict interjection (2853873)
        yield return ["おーい", "おーい", 2853873, (byte)1];

        // ドキッと / ドキっと — being startled (1009040), not 土器 (1445310)
        yield return ["俺は内心ドキッとしたが", "ドキッと", 1009040, (byte)0];
        yield return ["ちょっとドキっとしたからって", "ドキっと", 1009040, (byte)1];

        // いちゃ (contracted いては) should resolve to いる (1577980), not 射手 (1579670)
        yield return ["いちゃ駄目", "いちゃ", 1577980, (byte)1];
        yield return ["ここにいちゃまずいんじゃないか", "いちゃ", 1577980, (byte)1];

        // いない (negative of いる) should resolve to 居る (1577980), not 以内 (1155180)
        yield return ["誰もいない場所でひたすら撃ちまくって", "いない", 1577980, (byte)1];
        yield return ["どうして……貴方が……いないの？", "いない", 1577980, (byte)1];

        // 気がついて expression should resolve to 気がつく (1591050), not be split into 気+がつ+いて
        yield return ["気がついてしまう", "気がついて", 1591050, (byte)0];
        yield return ["まだ気がついていまい", "気がついて", 1591050, (byte)0];

        // Verb 連用形 + 合い compounds: nominalized form should resolve to the compound verb
        yield return ["殺し合いを始めようとしている", "殺し合い", 2640960, (byte)0];
        yield return ["胸ぐらの掴み合いが始まりそう", "掴み合い", 1847870, (byte)1];
        yield return ["じゃれ合いのような会話", "じゃれ合い", 2825730, (byte)0];
        yield return ["引っ張り合いをして", "引っ張り合い", 2761310, (byte)0];

        // ギリギリ disambiguation: "barely" (1003660) vs "grinding sound" (2832861)
        // Before copula/verb → adverb "barely" sense
        yield return ["ただでさえ去年ギリギリだったんだぞ", "ギリギリ", 1003660, (byte)2];
        yield return ["ギリギリ保っていた形勢が大きく先手に傾いていく", "ギリギリ", 1003660, (byte)2];
        yield return ["限界ギリギリの譲歩なのだろう", "ギリギリ", 1003660, (byte)2];
        // Before という → onomatopoeia "grinding" sense (adv-to synergy)
        yield return ["ギリギリという歯噛みの音が聞こえそうなくらい顔をゆがめ", "ギリギリ", 2832861, (byte)1];

        // ないない → emphatic "no way, no chance" (2835362, uk adj-i), not 内内 "private" (1582450, adv)
        // Sudachi classifies as 形容詞; POS-compatible tiebreaker prefers adj-i over POS-incompatible adv
        yield return ["いまどき大学卒業したくらいじゃ就職ないない", "ないない", 2835362, (byte)1];
        yield return ["ないない、なんにもないわよ！", "ないない", 2835362, (byte)1];
        yield return ["あたしらに恩を感じることなんてないない", "ないない", 2835362, (byte)1];

        // どの should resolve to adj-pn "which" (1920240), not suffix 殿 "Mr./Mrs." (1442500)
        yield return ["どの本を買えばいいのやら", "どの", 1920240, (byte)1];

        // 滲み出す should resolve to にじみだす (2859607), not しみだす (2158570)
        // Sudachi reading ニジミダス disambiguates; compound kept intact so form scoring uses reading
        yield return ["滲み出す", "滲み出す", 2859607, (byte)0];

        // 拳 standalone → こぶし/fist (1257740), not けん/hand game (2255310)
        // User dic overrides Sudachi 接尾辞→名詞 so the common noun reading wins
        yield return ["色が変わるほどに力いっぱい拳を握り締め語り続ける水波に、思わず数歩後ずさる。", "拳", 1257740, (byte)0];
        yield return ["それから揃えた膝の上で、きゅっと拳を形作る。", "拳", 1257740, (byte)0];
        yield return ["少年は思わず拳を握りしめた。", "拳", 1257740, (byte)0];
        yield return ["元気よく拳を突き上げ、空に向かって叫ぶ。", "拳", 1257740, (byte)0];

        // うえ → 上 "above/on top of" (1352130), not 飢える "to starve" (1224080)
        // Ichidan stem fallback should not override high-confidence noun match
        yield return ["知ったうえで行動していた", "うえ", 1352130, (byte)1];
        yield return ["理解したうえで同意したのだ", "うえ", 1352130, (byte)1];
        yield return ["何ボーッとしたうえフラフラしてんのよ", "うえ", 1352130, (byte)1];

        // そうそう → interjection "oh yes!/that's right" (1006640), not 匆匆 "busy/hurried" (2435210)
        // adverb-before-noun-penalty was tipping the balance during rederivation;
        // interjection-adverb-noun-exempt rule offsets the penalty for recognized interjections
        yield return ["そうそう、俺たちがその本屋を知ったのも冒険者ギルドからの依頼。", "そうそう", 1006640, (byte)1];
        yield return ["なんて言えばいいのかなそうそう、役の気持ちを考えるの", "そうそう", 1006640, (byte)1];

        // Verb-like suffix かねる — must resolve to かねる/かねない, not 鐘 (bell, 1352030)
        yield return ["壊してしまいかねない", "かねない", 1922120, (byte)1];
        yield return ["決めかねている", "かねている", 1256520, (byte)1];

        // してん (colloquial してる→してん) should resolve to する (1157170), not noun 支店 (1310230)
        // ConjugatedIdentityPenalty -300 for plain nouns fully cancels the coincidental surface-match
        yield return ["何してんの", "してん", 1157170, (byte)1];
        yield return ["あんた何してんのよ", "してん", 1157170, (byte)1];
        yield return ["なに抜け駆けしてんのよっ", "してん", 1157170, (byte)1];

        // や (Kansai copula) should resolve to particle/copula (2028960), not 矢 arrow (1537760)
        yield return ["ウソやで", "や", 2028960, (byte)0];

        // Kana した as a noun after genitive の is locational 下 (1184140), not the homograph 舌;
        // verbal した after の (彼のしたこと) keeps resolving to する via its verb POS.
        yield return ["机のしたに隠れた。", "した", 1184140, (byte)1];
        yield return ["彼のしたことは正しい。", "した", 1157170, (byte)1];

        // Orphaned suffix 店 (テン) should resolve to standalone noun みせ (1582120), not suffix てん (1582125)
        yield return ["昔こういう店でバイトしようとしたことがあって", "店", 1582120, (byte)0];

        // うかつすぎる → 迂闊/careless (1171890), not split into う+かつ+すぎる
        // User dic adds うかつ as 形状詞 so Sudachi recognizes it as a single token
        yield return ["うかつすぎる", "うかつすぎる", 1171890, (byte)2];

        // いってん (colloquial 言ってる→言ってん) should resolve to 言う (1587040), not いる (1577980) or 一転 (1165070)
        // Sudachi correctly identifies DictForm=いう; DictForm conflict penalty suppresses いる and 一転
        yield return ["どんな姿で買いにいってんの？", "いってん", 1587040, (byte)3];
        yield return ["今更ナニいってんの！", "いってん", 1587040, (byte)3];

        // 弄る should be いじる (1560700), not いらう (2849632) — いらう is archaic
        yield return ["シリルさんが弄ったというのは本当のようだ", "弄った", 1560700, (byte)0];
        yield return ["そこを無数の腕が乱暴に弄っていた", "弄っていた", 1560700, (byte)0];

        // たわけ split → わけ should match 訳 (not 戯け)
        yield return ["術があるったわけではない", "わけではない", 2057560, (byte)3];
        yield return ["どうしてたわけ", "わけ", 1538330, (byte)1];
        // Legitimate たわけ (戯け) should match 戯け
        yield return ["この大たわけがっ", "たわけ", 2644710, (byte)2];

        // === ニッと should be にっと (with a grin, 2747260), not 日 name (5579910) ===
        yield return ["ニッと笑った", "ニッと", 2747260, (byte)0];

        // === よる in にもよるが should be 依る (1168660), not 夜 (1536350) ===
        yield return ["懐具合にもよるが", "よる", 1168660, (byte)4];
        yield return ["規模にもよるが、", "よる", 1168660, (byte)4];
        yield return ["迷惑の定義にもよるわね。", "よる", 1168660, (byte)4];

        // === 捩る in body movement context should be 捩る/nejiru (1611090), not もじる (2793790) ===
        yield return ["二人が胸元を押さえながらショックを受けたように身体を捩る。", "捩る", 1611090, (byte)0];
        yield return ["腰を捩って", "捩って", 1611090, (byte)0];

        // === 立て in を立て should be 立てる (1551530), not prefix たて (2081610) ===
        yield return ["結合部が淫らな水音を立て、部屋に響く。", "立て", 1551530, (byte)0];
        yield return ["俺だけに見えるように親指を立て、屋敷を出ていった。", "立て", 1551530, (byte)0];

        // === 来る should be くる (1547720), not きたる (1591270) in modern contexts ===
        yield return ["来るわけねえだろ", "来る", 1547720, (byte)0];
        yield return ["ヘンな眼鏡がこっち来たー！", "来たー", 1547720, (byte)0];
        yield return ["別の場所で泣いてから来るべきだ。", "来る", 1547720, (byte)0];
        // 来てない = te-form negative of 来る, not the expression 来てる (2830009)
        yield return ["まだ来てないか", "来てない", 1547720, (byte)0];

        // === 来る in archaic context should stay きたる (1591270) ===
        yield return ["冬来りなば春遠からじ。", "来りなば", 1591270, (byte)0];

        // === 一列 should be いちれつ (1167430), not the name かずなみ (5126363) ===
        yield return ["横一列に並んだブリューナクのメンバーたちは", "一列", 1167430, (byte)0];

        // 何となく merged from 何と+なく (SpecialCases2)
        yield return ["その様子を眺めながら、今の話について何となく考えを巡らせる。", "何となく", 1599730, (byte)0];
        // 中途半端 merged from 中途+半端 (SpecialCases2)
        yield return ["こんな…任務も中途半端なまんま全滅なんて…", "中途半端", 1425050, (byte)0];
        // 常に merged from 常+に (SpecialCases2)
        yield return ["人海戦術は常に行っているもの足りないのは量じゃなくて質のほう", "常に", 1355970, (byte)0];

        // === Currently failing — tracked in MISPARSES_TO_FIX.txt ===
        // 各 in 各色 context should read かく (1204860), not おのおの (2826190)
        yield return ["号令に合わせて各色の閃光が奔り、次の瞬間には周囲一帯を劈く轟音が響き渡っていた。", "各", 1204860, (byte)0];
        // 大仰 should be おおぎょう (1413470, adj-na), not the place name Oonoki (5490075)
        yield return ["誠実どころか大仰すぎんぞ", "大仰", 1413470, (byte)0];

        // === Misparses batch 2026-04-14 (tracked in MISPARSES_TO_FIX.txt) ===
        // いけない as "must not" (1000730, exp/adj-i) — currently matches いける (1587190) instead
        yield return ["ここから出てはいけない", "いけない", 1000730, (byte)1];
        yield return ["他にしなきゃいけないことは", "いけない", 1000730, (byte)1];
        // タンゴ as tango dance (2019220) — currently matches 単語 (1417330) due to near-tie scoring
        yield return ["タンゴを踊る", "タンゴ", 2019220, (byte)0];
        // トム as the given name Tom (5055293) — currently picks 1496740 (wrong word)
        yield return ["トム・ソーヤーは読んだことあるって言ってたね", "トム", 5055293, (byte)0];
        // 汝 should resolve to 2015140 (汝/爾/なんじ, pn/arch/poet), not 1631650 (汝/己/うぬ, vulg)
        yield return ["古の誓約により、我が銃身は汝のものとなり", "汝", 2015140, (byte)0];

        // カッコウ (katakana stylisation of 格好 "appearance") should resolve to 格好 (1590480),
        // not to 郭公 cuckoo (1206270). User_dic sets NormalizedForm=格好.
        yield return ["どうしてそんなカッコウを？", "カッコウ", 1590480, (byte)2];

        // 泳ごー (volitional with elongated ー → う) should resolve to 泳ぐ (1174340) volitional,
        // not be split into 泳 (Name) + ご (Numeral) + ー. Pattern added in RepairVowelElongation.
        yield return ["手治ったら一緒に泳ごーね。", "泳ごう", 1174340, (byte)0];

        // そう + 言って (kanji 言) must NOT merge into そう言って/沿う (1176700 "to run along").
        // ProcessSpecialCases restricts the そう+いう merge to kana 言 (そういう/そういって).
        // Here そう is adverb (2137720) + 言って is 言う verb (1587040).
        yield return ["そう言ってありがたいです", "そう", 2137720, (byte)1];
        yield return ["そう言ってありがたいです", "言って", 1587040, (byte)0];
        // Regression: kana-form そういう as "such" still merges into WID 1394680.
        yield return ["そういう事だ", "そういう", 1394680, (byte)2];

        // === Group A: Sudachi mis-tagging ===
        // #2: 太鼓持ち noun (1585720), not 太鼓持 + ちかい (近い)
        yield return ["生徒会長の太鼓持ちかい？", "太鼓持ち", 1585720, (byte)0];
        // #7: 半人前 noun (1479520), not 半 + 人前で
        yield return ["例え半人前でも俺は魔術師なんだから", "半人前", 1479520, (byte)0];
        // #10: 貴様 pronoun (1223620), not 貴 prefix + 様に
        yield return ["貴様に用はないアサシン", "貴様", 1223620, (byte)0];
        // #17: なれ as 成る (1375610) potential/imperative, not 汝 pronoun (2174460)
        // (First sentence 冷静になれって collapses into the 冷静になる compound, 2557400)
        yield return ["それで冷静になれって、どんな修行僧よ。", "冷静になれ", 2557400, (byte)0];
        yield return ["誰だって、なろうと思えば、なれんだよ。", "なれ", 1375610, (byte)2];
        yield return ["誰かの特別になんてなれやしない。", "なれ", 1375610, (byte)2];

        // 殺し続ける: Sudachi mis-tags 殺 as Prefix (reading サツ) and merges し into し続ける.
        // Repair in ProcessSpecialCases: kanji-prefix whose +す is a verb → split into 殺し + 続ける.
        yield return ["殺し続ける存在だ", "殺し", 1299030, (byte)0];
        yield return ["殺し続ける存在だ", "続ける", 1405800, (byte)0];

        // 備え (noun 1485630) must win over 備える verb-stem match consistently — both occurrences.
        // Sudachi locks DictionaryForm=備え explicitly; the verb 備える should not override via stem.
        yield return ["現実は備えに備えを重ねた", "備え", 1485630, (byte)0];
        yield return ["備えに備えを重ねた", "備え", 1485630, (byte)0];

        // Positive 資格がある must not collapse to negative expression 資格がない (2159140).
        // Parser.cs negative-fallback gate requires surface to be actually negated.
        yield return ["お前はまだ継承者としての資格がある", "資格", 1312690, (byte)0];
        // Regression: genuinely negative expressions still compound-match via ない fallback
        yield return ["それは俺には関係ない", "関係ない", 2076040, (byte)0];
        yield return ["彼はびくともしません", "びくともしません", 1010720, (byte)0];

        // Sentence-final particle bonus な/ね/よ/ぞ
        // should resolve to the prt entry, not a homographic noun/name/interjection.
        yield return ["そうだな", "な", 2029110, (byte)0];
        yield return ["行くぞ", "ぞ", 2029130, (byte)0];
        yield return ["いいよ", "よ", 2029090, (byte)0];
        yield return ["うるさいわ", "わ", 2029100, (byte)0];

        // わい sentence-final particle (dialectal/emphatic) — Sudachi splits わ+い
        yield return ["慣れておるわい", "わい", 2201380, (byte)0];

        // 営 as standalone noun — Sudachi suffix reclassified to noun via user_dic
        yield return ["官の営による一大事業", "営", 1173410, (byte)0];

        // もと (元) as prefix "former" — Sudachi must not split into も+と particles
        yield return ["もと御同期の方", "もと", 1260670, (byte)5];

        // 眼差し (まなざし) — Sudachi must not split as 眼+差し向ける
        yield return ["眼差し向けるであろう", "眼差し", 1217200, (byte)0];

        // === Multi-word expressions spanning particles ===
        // 飴と鞭 (carrot and stick) — expression with particle と in the middle
        yield return ["飴と鞭", "飴と鞭", 1970680, (byte)0];

        // 腹に据えかねる — expression spanning に particle
        yield return ["腹に据えかねている", "腹に据えかねている", 2126260, (byte)0];

        // 合点がいく — expression spanning が particle; いった must not be 言った
        yield return ["合点がいった", "合点がいった", 1285130, (byte)0];

        // === Colloquial contractions ===
        // やっちまえ = やっちまう (1012780) imperative — Sudachi splits や/っち/ま/えー
        yield return ["やっちまえー！", "やっちまえー", 1012780, (byte)0];

        // === Onomatopoeia with と ===
        // ビクリと = びくりと (2207870, adv, on-mim), not Bikuri surname (5605618)
        yield return ["最初はビクリと体を引き攣らせた", "ビクリと", 2207870, (byte)3];

        // === なし absorption ===
        // 異常なし — なし (1529560) must not be absorbed as na-adj copula な + し
        yield return ["眼球運動異常なし歯肉の出血なし", "なし", 1529560, (byte)1];

        // === Greedy compound vs better split ===
        // 人見知り (1367260) should win over ただの人 (1891410) + 見知り
        yield return ["ただの人見知り", "人見知り", 1367260, (byte)0];

        // === Volitional + vowel elongation — original surface preserved ===
        // 遊ぼー → volitional of 遊ぶ (1542160), not 遊 (name) + ボー (bow)
        yield return ["遊ぼー", "遊ぼー", 1542160, (byte)0];

        // === つく homophone disambiguation ===
        // 嘘をつく → 吐く (1444150, to tell a lie), not 点く (1441400, to be lit)
        yield return ["適当な噓をつくな！", "つく", 1444150, (byte)1];
        yield return ["嘘はつかない", "つかない", 1444150, (byte)1];
        yield return ["こいつらは嘘はついていないんだろう。", "ついていない", 1444150, (byte)1];

        // ため息をつく → 吐く (1444150, to sigh), not 付く (1495740)
        yield return ["ため息もつかずに走り続けた", "つかずに", 1444150, (byte)1];

        // 水をくむ → 汲む (1229610, to draw water), not 組む (1397590, to assemble)
        yield return ["水をくむ", "くむ", 1229610, (byte)1];

        // 推測がつく → 付く (1495740, to be attached/settled), not 点く (1441400)
        yield return ["彼女自身も推測がついていた筈だ", "ついていた", 1495740, (byte)2];

        // ともつかない → 付く (1495740, to be attached), not 点く (1441400)
        yield return ["その行動力に感心とも呆れともつかない", "つかない", 1495740, (byte)2];

        // === Counter without number context ===
        // 色 should be noun (1357600), not counter (2097830) when not preceded by a number
        yield return ["世界が敵色だぜ、まったく", "色", 1357600, (byte)0];

        // === Vowel elongation on particles ===
        // けどー stripped to けど → (1004200), ケドー normalized to けど → (1004200)
        yield return ["バンフレットの校正なんだけどー", "けど", 1004200, (byte)0];
        yield return ["知ってると思うケドー", "けど", 1004200, (byte)0];

        // === Onomatopoeia vs rare nouns ===
        // コホン → cough/ahem (2579880), not 古本/secondhand book (1578510)
        yield return ["コホン、と咳払いしつつもう一度言う。", "コホン", 2579880, (byte)2];

        // === えと should be filler interjection (1001150), not sexagenary cycle 干支 (1650120) ===
        yield return ["えと", "えと", 1001150, (byte)8];

        // === 創造主 should be single word (1581250), not 創造+主たる ===
        yield return ["創造主たる", "創造主", 1581250, (byte)0];

        // === 完全無欠 should be single yojijukugo (1651155) — na-adj merges with な ===
        yield return ["完全無欠な人", "完全無欠な", 1651155, (byte)0];

        // === 諸君 should be (1344230), not 諸+君たち ===
        yield return ["諸君たち", "諸君", 1344230, (byte)0];

        // === なれど should be single conjunction (2173630) ===
        yield return ["身なれどご助力したい", "なれど", 2173630, (byte)0];

        // === 体力 should be (1409760), not 体+力無さ ===
        yield return ["体力無さすぎです", "体力", 1409760, (byte)0];

        // === 言いすぎた should resolve to verb 言い過ぎる (1848440) ===
        // Structural: transition rule drops た after noun (Sudachi classifies 言いすぎ as noun)
        yield return ["少し言いすぎたようだ許せ", "言いすぎた", 1848440, (byte)1];

        // === 強い should be adjective つよい (1236070), not verb 強いる/しいる (1236100) ===
        // Sudachi misclassifies 強い as 名詞 reading シイ; form scoring correctly picks adj-i
        // but reading-gating overrides to verb. Adj-i with exact surface match should win.
        yield return ["強いは弱いの実", "強い", 1236070, (byte)0];

        // === 訳 should be わけ (1538330), not やく (2057030) in these contexts ===
        // ん-negative folding reaches the full idiom entry (訳にはいかん = わけにはいかない).
        yield return ["残念ながらそういう訳にはいかんな", "訳にはいかん", 2057580, (byte)0];
        yield return ["自分でも訳が分からずに", "訳", 1538330, (byte)0];
        yield return ["見間違う訳がねぇ", "訳", 1538330, (byte)0];

        // === たちどころに should be adverb "at once" (1838090), not surname (5700879) ===
        yield return ["心臓の傷はたちどころに消え失せていた。", "たちどころに", 1838090, (byte)3];

        // === イキ should resolve to 行く (1578850), not 生きる (1378520) or 遺棄 (1587090) ===
        // Sudachi maps katakana イキ to 生きる; disambiguation overrides DictionaryForm to 行く
        yield return ["俺もイキました思いっきり出しました", "イキました", 1578850, (byte)2];
        yield return ["そろそろちゃんと僕と話して貰うわけには、いきませんか？", "いきません", 1578850, (byte)2];

        // === 事 in お祝い事 is ごと (2613010, nominalizing suffix), not こと ===
        yield return ["お祝い事に招かれたのですから", "事", 2613010, (byte)0];

        // === 住み易そう should resolve to 住み易い (2839799), not 住む (1334040) ===
        // Verb stem + adj-forming suffix: CombineInflections must set POS to IAdjective
        yield return ["住み易そう", "住み易そう", 2839799, (byte)1];

        // === 呼ぶ-family: verb conjugation forms must not be split by resegmentation ===
        // 呼びつけ (continuative of 呼びつける) — resegmentation was splitting to 呼び+つけ
        yield return ["何だったら俺を呼びつけでもいいし", "呼びつけ", 2870929, (byte)0];
        yield return ["ランスの呼びつけを無視して", "呼びつけ", 2870929, (byte)0];

        // 呼ばれ (continuative of 呼ばれる) — resegmentation was splitting to 呼+ばれ
        yield return ["呼ばれもしない", "呼ばれ", 1631030, (byte)0];
        yield return ["もしもセキュリティを呼ばれでもしたら", "呼ばれ", 1631030, (byte)0];

        // 呼ぼう (volitional of 呼ぶ) with emphatic long vowel mark
        yield return ["フィルチを呼ーぼう", "呼ぼう", 1266440, (byte)0];

        // 呼ばわる past tense (contracted 呼ばわった → 呼ばった)
        yield return ["彼女は強く戸を敲きつけて更に大きく呼ばった。", "呼ばった", 2870930, (byte)0];

        // ささやかれる = passive of ささやく (囁く, to whisper), not na-adj ささやか + れる
        yield return ["ささやかれるどころか", "ささやかれる", 1565670, (byte)2];

        // Should be まえ　and not ぜん
        yield return ["「前準備って……見当とかついたりするか？」", "前", 1392580, (byte)0];

        // ぶっ壊れる is not in JMDict — should split into ぶっ (prefix) + 壊れる
        yield return ["ぶっ壊れた", "壊れた", 1199900, (byte)0];

        // そうやって should be the conjunction (2772380), not 装薬 souyaku (1799180)
        yield return ["そうやって", "そうやって", 2772380, (byte)0];

        // 内儀 (wife) — WordId 1458040
        yield return ["その方はお館様のお内儀で", "内儀", 1458040, (byte)0];

        // 殿 after a name should be どの (honorific, 1442500) not でん (hall, 2859792)
        yield return ["ランド殿は反対した。", "殿", 1442500, (byte)0];

        // 町 standalone → まち/town (1603990), not ちょう/counter (2853569)
        // User dic overrides Sudachi reading チョウ→マチ for the common standalone reading
        yield return ["まずは町に戻ろう", "町", 1603990, (byte)0];

        // 大勢 → おおぜい/many people (1414220), not たいせい/general trend (1414230)
        yield return ["これほど大勢の方に参列していただき", "大勢", 1414220, (byte)0];

        // 意気軒昂 — yojijukugo compound (1156440), not split into 意気+軒昂
        yield return ["彼は意気軒昂な様子だった", "意気軒昂な", 1156440, (byte)0];

        // あーあ should preserve ー (not strip to ああ) and match 2205270 (aah!/oh no!)
        yield return ["……あーあ、馬鹿らしいことで悩んでたわ、私ってば。", "あーあ", 2205270, (byte)1];

        // ってば should combine って+ば into particle 2130420 (speaking of / I told you already)
        yield return ["……あーあ、馬鹿らしいことで悩んでたわ、私ってば。", "ってば", 2130420, (byte)1];

        // やや after case particle を should be adverb "somewhat" (1570120), not interjection "oh my!" (2771700)
        yield return ["ホープがグレイの提案をやや方向修正した。", "やや", 1570120, (byte)2];

        // 挙手せん: classical negative of 挙手する (not potential+slurred)
        yield return ["お二人は挙手せんでもよろしい", "挙手せん", 1232570, (byte)0];

        // どうあっても — expression "whatever happens; no matter what" (2250230)
        yield return ["どうあっても覆すことはできないのだから", "どうあっても", 2250230, (byte)1];

        // 節くれだった → 節くれだつ (1846970) "to be gnarled" — past tense of compound verb
        yield return ["節くれだった", "節くれだった", 1846970, (byte)0];

        // 糞 standalone → くそ/damn (1504900), not ふん/animal feces (2834408)
        yield return ["糞！", "糞", 1504900, (byte)0];

        // 鼠の糞 → ふん/droppings (2834408) — の preserves the フン reading
        yield return ["さらに黴や鼠の糞の臭いが淀んだ空気に漂っている。", "糞", 2834408, (byte)0];

        // 額 → ひたい/forehead (1207510) — body-contact context triggers ひたい
        yield return ["額にキスをした", "額", 1207510, (byte)0];

        // 皆 → みんな (1202150) — standalone 皆 is みんな in modern Japanese, not みな
        yield return ["皆で遊ぼう", "皆", 1202150, (byte)0];

        // 抱く → だく (2844997) — いだく is literary; modern 抱く is だく
        yield return ["彼女を抱く", "抱く", 2844997, (byte)0];

        // 一枚 → いちまい (1166710) — number + counter combined
        yield return ["一枚ください", "一枚", 1166710, (byte)0];

        // こと after verb+attributive must not merge with そう — hearsay そうだ, not appearance そう
        yield return ["できることそうだ。", "こと", 1313580, (byte)2];

        // こと after 言う = 事 (thing/matter), not 琴 (koto instrument)
        yield return ["ハウルさんの言うことしか", "こと", 1313580, (byte)2];

        // Colloquial ためとこう = ためておこう → 溜める (1552630)
        yield return ["よーしお小遣いためとこう！", "ためとこう", 1552630, (byte)1];

        // ぶちキレてる → ぶち切れる (2118860)
        yield return ["ぶちキレてる！", "ぶちキレてる", 2118860, (byte)2];

        // 誕生日会 as single token → birthday party (2773340)
        yield return ["まだ？お誕生日会遅れるよ", "誕生日会", 2773340, (byte)0];

        // すまなかった kept as single token (2844144)
        yield return ["余計な心配をさせてすまなかった", "すまなかった", 2844144, (byte)0];

        // いい子ぶって should match いい子ぶる (2121070), not いい子 (1835640)
        yield return ["何今さらいい子ぶってんだよ", "いい子ぶって", 2121070, (byte)0];

        // 走り高跳び as single token (1402450)
        yield return ["あなた日が落ちるまでずっと走り高跳びやってたことがあるでしょ", "走り高跳び", 1402450, (byte)0];

        // うちら should match pronoun (2868804)
        yield return ["うちらと同じく認識阻害の魔法で守られてるさかい", "うちら", 2868804, (byte)4];

        // いけず should match na-adj (2064110), not いける negative
        yield return ["いけずやわ", "いけず", 2064110, (byte)0];

        // 戦いたく should match 戦う (1596960) after 私戦 split
        yield return ["私戦いたくなんてないんです", "戦いたく", 1596960, (byte)0];

        // おおきに should match Kansai interjection (1412930), not おきに
        yield return ["煙幕焚いてもろておおきにな", "おおきに", 1412930, (byte)1];

        // 倒しちゃいます should match 倒す (1445770) via ちゃう contraction
        yield return ["倒しちゃいます", "倒しちゃいます", 1445770, (byte)0];

        // 信じて下さい → 信じる (1359040) — kanji 下さい must deconjugate like hiragana ください
        yield return ["信じて下さい", "信じて下さい", 1359040, (byte)0];

        // ではなかろうか should not match 中廊下 (2533920)
        yield return ["少し飲み過ぎではなかろうか", "ではなかろうか", 2724540, (byte)1];

        // 用事 (errands, 1546300) should not be swallowed into 私用 + 事
        yield return ["すみません私用事ができました", "用事", 1546300, (byte)0];

        // 着なきゃ should resolve to 着る (to wear, 1423000), not suffix ぎ + ない
        yield return ["本当にこれ着なきゃダメ", "着なきゃ", 1423000, (byte)0];

        // Homograph and reading disambiguation cases
        yield return ["かあ", "かあ", 2028970, (byte)0];                          // か particle, not noun カア (caw)
        yield return ["問題アリアリですよ", "アリアリ", 2007200, (byte)2];        // ありあり, not ariary currency
        yield return ["そうそうだったね", "そうそう", 1006640, (byte)1];          // interjection, not 錚々
        yield return ["とてもいとおしい", "いとおしい", 2007340, (byte)1];        // 愛おしい, not 射通す (いとおす — its renyoukei いとおし shares the stem)
        yield return ["恐れることなかれ", "なかれ", 1535750, (byte)5];           // 勿れ, not 無い
        yield return ["三つ目", "目", 1604890, (byte)0];                          // ordinal suffix, not 三つ目 noun
        yield return ["二つ目", "二つ目", 1625070, (byte)0];                      // kept: ordinal entry "second (in a series)"
        yield return ["ごろごろごろ", "ごろごろごろ", 1005020, (byte)1];          // over-repeated mimetic → ごろごろ, no conjugation
        yield return ["ゴロゴロゴロと鳴った", "ゴロゴロゴロ", 1005020, (byte)0];  // katakana run → same entry via kana-normalised lookup
        yield return ["はいはいはい、わかったよ", "はい", 1010080, (byte)0];      // interjection run → はい, not 這い這い "crawling"
        yield return ["キスをしたり", "したり", 1157170, (byte)1];               // する, not interjection したり
        yield return ["どのようなものか", "もの", 1502390, (byte)1];             // nominal もの + か, not rhetorical ものか

        // 長かった should resolve to 長い (long, 1429750), not 列長 compound + 方
        yield return ["列長かった？", "長かった", 1429750, (byte)0];

        // はいてる should resolve to 履く (to wear, 1607260), not は particle + 凍てる
        yield return ["でも、きっとパンツはいてる", "はいてる", 1607260, (byte)5];

        // 来てもろて / 来てくださる → 来る/くる (1547720), not きたる (1591270)
        yield return ["相川にウチに来てもろて", "来てもろて", 1547720, (byte)0];
        yield return ["舞さんも来てくださるんですか？", "来てくださる", 1547720, (byte)0];

        // 第一人者 as single token (1415350) — user dic entry
        yield return ["第一人者", "第一人者", 1415350, (byte)0];

        // 突然変異 as single token (1457060) — user dic entry
        yield return ["突然変異", "突然変異", 1457060, (byte)0];

        // 嘲り → noun 嘲り/ridicule (1565570), not verb 嘲る (1565590) ren'youkei
        yield return ["嘲りの笑みが浮かんでいた", "嘲り", 1565570, (byte)0];

        // くれる as auxiliary (非自立可能) → 呉れる/to give (1269130), not 暮れる/to get dark (1514960)
        yield return ["食べ残ししかくれなかったのに", "くれなかった", 1269130, (byte)1];
        yield return ["わたしの話を聞いてはくれませんでした", "くれませんでした", 1269130, (byte)1];

        // 丸暗記 as single token (1604220) — user dic entry
        yield return ["答え丸暗記させればさすがに何とかなるだろ", "丸暗記させれば", 1604220, (byte)0];

        // 得ぬ — suffix 得る ("able to") with archaic negative, should parse separately from preceding verb
        yield return ["逃れ得ぬ運命", "得ぬ", 1588760, (byte)0];

        // 打たれ強い — compound adjective (resilient)
        yield return ["打たれ強さ", "打たれ強さ", 2673090, (byte)0];

        // 全く以って — expression (utterly/completely)
        yield return ["全く以って", "全く以って", 1394820, (byte)1];

        // 同盟 before copula should be "alliance" (1599290), not "Japanese Confederation of Labor" (5744958)
        yield return ["銀河帝国と自由惑星同盟である", "同盟", 1599290, (byte)0];

        // 正気の沙汰 — JMDict removed the ではない form but the base expression should still resolve
        yield return ["正気の沙汰ではない", "正気の沙汰", 2682500, (byte)3];

        // げ suffix ("seeming") should be 2006580, not ゲ "videogame" (2812650)
        yield return ["落ち着かなさげに", "げ", 2006580, (byte)1];
        yield return ["皮肉げに笑いあう二人だが", "げ", 2006580, (byte)1];

        // ようかい should resolve to 妖怪 (1545300, ghost), not 溶解 (1546110, dissolution)
        yield return ["ようかい", "ようかい", 1545300, (byte)1];
        
        // 言うことを聞く (to obey, 2033700) — user_dic entry makes Sudachi tokenize as single verb
        yield return ["よく言うことを聞いてるね", "言うことを聞いてる", 2033700, (byte)0];

        // 凛 (dignified, 1564320) — Sudachi fuses adv-to words with their と particle into a single
        // adverb token; SplitUnattestedToAdverbs re-cuts it so the bare adj-t entry matches
        yield return ["凛とした表情で彼女の顔を見据えた", "凛", 1564320, (byte)0];

        // いけすかねぇ (colloquial negative of いけ好かない) → 2007280 (nasty/disagreeable)
        // Sudachi splits into いけす (生け簀) + か + ねぇ; SpecialCases3 recombines
        yield return ["いけすかねぇ", "いけすかねぇ", 2007280, (byte)2];

        // 人魚 (mermaid, 1367090) — Sudachi fuses 人魚姫 as proper noun (name Marina); PreprocessText splits
        yield return ["おそらく人魚姫だな", "人魚", 1367090, (byte)0];

        // ３時 should be "3 o'clock" (1300520), not 三次 "third/tertiary" (1657930)
        yield return ["時刻は、午後３時３３分。", "３時", 1300520, (byte)0];
        yield return ["午前３時過ぎの街角は、まったく人の姿がない。", "３時", 1300520, (byte)0];

        // て下さる chain deconjugates to 信じる (1359040), not 信ずる (1359070)
        yield return ["お嬢様が私のことを信じて下さっていて", "信じて下さっていて", 1359040, (byte)0];
        // ずにいる chain resolves to 気付く
        yield return ["周囲の誰もがそれに気付かずにいた", "気付かずにいた", 1591330, (byte)1];
        // め after a noun is the derogatory suffix 奴 (2089650), not 目
        yield return ["そうして欲しいがな、畜生め", "め", 2089650, (byte)1];

        // S-E script gate: pure-katakana surface with a direct katakana entry must not fold to
        // a kanji/hiragana-only homograph (家紋 / 降る)
        yield return ["カモン。", "カモン", 2806650, (byte)0];
        // フル+に now merges into the lexicalized adverb フルに (2854949) — and must never be 降る
        yield return ["五感をフルに活動する。", "フルに", 2854949, (byte)0];
        // S-E lopsided-frequency override (≥10× word-level prior between surface-exact homographs)
        yield return ["むこうはどうだった？", "むこう", 1277140, (byte)2];
        // Sudachi's むこう側 is 向こう側 written partly in kana, one word like こちら側
        yield return ["こちら側か、むこう側か", "むこう側", 1604830, (byte)0];
        yield return ["雪さん――主をカイロ代わりとはいかがなものかと", "カイロ", 1200640, (byte)2];
        // ...but it must not flip context decisions: にもよる is 依る, not the more frequent homographs
        yield return ["懐具合にもよるが", "よる", 1168660, (byte)4];
        yield return ["あんまりそういうふうには見えないけどなー", "ふう", 1499730, (byte)1];
        // NormalizedForm script-crossing guard: 屈し must not become 屈指 via Sudachi normalization
        yield return ["だが絶望はない、屈しはしない、諦観など以っての外だ。", "屈し", 1246540, (byte)0];
        // Classical attributive: 由々しき is its own entry (2423900), not a 由々しい conjugation
        yield return ["由々しき事態だと思う。", "由々しき", 2423900, (byte)0];

        // Classical す + べき merges to すべき (1006200) "should do" — including after a vs-noun:
        // 尊敬すべき → 尊敬 + すべき, NOT 尊敬す (which mis-deconjugates as a bogus short-causative).
        yield return ["己の魂を代償とする、本来なら禁忌とすべき戦術だ。", "すべき", 1006200, (byte)1];
        yield return ["それほど、大切な――尊敬すべき方です、あなたは", "尊敬", 1406400, (byte)0];
        yield return ["それほど、大切な――尊敬すべき方です、あなたは", "すべき", 1006200, (byte)1];
        // …but a real godan -す verb keeps [stem]す + べき (愛す/訳す are dictionary verbs)
        yield return ["どのみち帰投すべき基地から離れる", "すべき", 1006200, (byte)1];
        yield return ["訳すべき文章", "訳す", 1538350, (byte)0];
        // なさ+すぎる merges and deconjugates to ない instead of dropping なさ
        yield return ["こんな調査方法では、当てがなさすぎるでしょう。", "なさすぎる", 1529520, (byte)1];
        // kanji adjective stem + すぎ → 近い, not the JMnedict name 近
        yield return ["レイスはあまりにも近すぎ、私とお嬢様はあまりに密着しすぎていた。", "近すぎ", 1242130, (byte)0];
        // volitional before とする outranks the seemingness reading (走り出す, not 走り出る)
        yield return ["走り出そうとする。", "走り出そう", 1402480, (byte)0];

        // elongated いえー resolves to いえ "no" (1583250), never to 遺影 via the いえい reading key
        yield return ["「いえー、やめときます」", "いえー", 1583250, (byte)1];

        // standalone ひと is 人, not the 一 bound-prefix entry Sudachi's lexeme suggests
        yield return ["もう、しょうがないひと……ほんとう、に、しょうが、ない……", "ひと", 1580640, (byte)1];
        // ま shred rejoins its following token instead of being deleted (ま+ねた → 真似る)
        yield return ["１つまねたくらいでいい気になるな", "まねた", 1363760, (byte)1];
        // Sudachi shreds kana 〜あう into あ+う interjections; rejoined as the reciprocal 合う
        yield return ["微笑みあう私たち。", "あう", 1284430, (byte)1];
        // すっ (adverb shred) fuses with the following verb when the combined word exists
        yield return ["分かっているくせに、すっとぼける。", "すっとぼける", 2833343, (byte)4];
        // 歩兵 is infantry (news1), not the shogi pawn Sudachi's フヒョウ lexeme suggests
        yield return ["「第２５歩兵連隊にいたんだと」", "歩兵", 1514440, (byte)0];

        // lexicalized adverbs: X的+に always merges; 無性に/意地でも are curated pairs
        yield return ["反射的に首を傾けた。", "反射的に", 1480480, (byte)0];
        yield return ["ただ、外界の環境によって狂うことを選んだあの男が無性に悲しかった。", "無性に", 1611900, (byte)0];
        yield return ["意地でもここを出るぞ無名！", "意地でも", 2518220, (byte)0];

        // し(為る連用形)+んだ is ungrammatical — kana しんだ is 死んだ
        yield return ["きみをそだてたおとこもきみのなかまもすべてしんだ。", "しんだ", 1310730, (byte)1];
        // trailing small vowel stripped: なんちゃってぇ still resolves to なんちゃって
        yield return ["……なんちゃってぇ！", "なんちゃってぇ", 2202800, (byte)0];
        // 連用形 directly after genitive の is impossible — 群れ is the noun, not 群れる
        yield return ["窓から見えたのは。虚ろな瞳をした、子供たちの群れ、群れ、群れ――。", "群れ", 1247510, (byte)0];

        // === user_dic / preprocess lattice fixes ===
        // 射出される is the suru-noun, not Sudachi's archaic 射出す(いだす)
        yield return ["わたしの体は、凄まじい勢いで射出された。", "射出", 1629190, (byte)0];
        // 哂う is a rare-kanji form of 笑う; Sudachi previously dropped the OOV 哂
        yield return ["強がって哂ったりもせず", "哂ったり", 1351360, (byte)2];
        // 使い捨て must not be eaten by 捨てだし(手出し)
        yield return ["防腐処理をしてないが、所詮使い捨てだしなぁ、ま、いいか", "使い捨て", 1597750, (byte)0];
        // kana やつれる resolves to 窶れる, not や+連れて行く
        yield return ["日に日にやつれていく母親を見ていられずに、キールは逃げた", "やつれていく", 1570210, (byte)1];
        // が after conjunctive から can only start the kana verb がなる "to yell"
        yield return ["ルダ、頼むからがなるな。", "がなる", 2101910, (byte)1];
        // 一人ごちた is 独りごちる, not 一人+ごちる
        yield return ["一人ごちた", "一人ごちた", 2056450, (byte)1];
        // 間中 after a clause is あいだじゅう "during" (1215610), not まなか "half a ken"
        yield return ["会話をしている間中、どうにか呼吸を整えられた", "間中", 1215610, (byte)0];

        // ごうごう (adv-to) should match 轟々 (1593500, thundering/roaring), not go-go
        // (moved from ShouldNotMatch, where the 4-element row crashed the 2-param test)
        yield return ["ごうごうとエレベーターの音が五月蝿い。", "ごうごう", 1593500, (byte)2];

        // === drop-gate rescues and quotative guards ===
        // ギシギシいってます = 言う te-form + ます, not the ぎしぎし adverb eating い
        yield return ["なんか結界がギシギシいってますよぅ", "いってます", 1587040, (byte)3];
        // reduplicated interjection rescue
        yield return ["フン、やれやれ…………ってコラ", "やれやれ", 1013000, (byte)0];
        // ああ before なる is the demonstrative adverb, not a dropped shred
        yield return ["何故なら、彼女がああなったのはお前の責任だ。", "ああ", 2085080, (byte)0];
        // emphatic ェッ must not destroy the imperative
        yield return ["黙れェッ！", "黙れ", 1534930, (byte)0];
        // prefixed adjective decomposition
        yield return ["薄赤い", "赤い", 1383240, (byte)0];
        // noun+する decomposition for non-vs nouns
        yield return ["突然大怪我して帰ってきて", "大怪我", 2078830, (byte)0];
        // classical attributive き → base adjective
        yield return ["白き尾", "白き", 1474910, (byte)0];

        // === benefactive/presumptive chain gaps ===
        // kanji て貰う now deconjugates: する + [te-morau, want], not a chainless partial match
        yield return ["して貰いたいこと", "して貰いたい", 1157170, (byte)1];
        // Sudachi df=立てる homograph rejected; deconj finds 役に立つ with the full chain
        yield return ["少しは我々の役に立って貰わんとな", "役に立って貰わん", 1537980, (byte)0];
        // ぬじゃろう = archaic negative presumptive of 行く
        yield return ["という訳にもいかぬじゃろう", "いかぬじゃろう", 1578850, (byte)2];
        // kanji 頂きたい stays a separate token after the te-form (benefactive boundary policy)
        yield return ["頼んで頂きたいことがある", "頂きたい", 1587290, (byte)0];

        // === colloquial gemination collapse (ばっか/バッカ = 馬鹿) ===
        // katakana バッカ as a noun is 馬鹿, not 麦価 "price of wheat" or the ばかり particle
        yield return ["バッカおまえ見りゃ分かるじゃん", "バッカ", 1601260, (byte)5];
        // ばっかな (Sudachi df=ばか) is 馬鹿+な, not 幕下 "military camp"
        yield return ["貴族ってのはあんなのばっかなのか", "ばっかな", 1601260, (byte)4];
        // genuine ばかり-particle uses stay untouched (regression guards for the collapse)
        yield return ["あれ、来たばっかなのに", "ばっか", 2857403, (byte)0];
        yield return ["生クリームばっかでどうすんのよ！", "ばっか", 2857403, (byte)0];

        // === whitelist entries resolve to the right words ===
        yield return ["持っているとはいえ、獣の速度", "とはいえ", 2037320, (byte)1];
        yield return ["あいよ。", "あいよ", 2835730, (byte)1];
        yield return ["いいや。", "いいや", 2857379, (byte)0];
        yield return ["ちょっと疲れて休みが欲しいな火薬のカス取りたいなって思っただけだい！", "だい", 2097680, (byte)0];
        yield return ["悔やんでも詮無きことです、お嬢様。", "詮無き", 1824270, (byte)0];
        yield return ["主従の誓いを破りかねなかったことも事実だった。", "かねなかった", 1922120, (byte)1];
        yield return ["シドには気をつけたまえ。", "たまえ", 2134420, (byte)1];

        // === scoring fixes ===
        // exact-surface archaic expression beats junk fallbacks (was buried by the −350 arch penalty)
        yield return ["人にあらざる咆哮。", "あらざる", 2854344, (byte)3];
        // 露になった = あらわ "exposed", not dew (1560070) or Russia (1147330)
        yield return ["密着した服が露になった。", "露", 1560080, (byte)0];
        // clause-final あり after と共に is the ある continuative, not 蟻
        yield return ["私はいつでも貴女と共にあり――そして", "あり", 1296400, (byte)2];

        // === batch 3 (T-H): beam gates ===
        // suru-noun before できる keeps the noun reading (not 真似る's continuative stem)
        yield return ["それでもこのテンションだけは真似できないよ", "真似", 1363740, (byte)0];
        // 私してない = 私 + する, never 私する (わたくしする)
        yield return ["そんな表情、私してない", "してない", 1157170, (byte)1];

        // 総 before a noun (総本部) is the prefix 総(そう) 1401470, not the counter 房総(ふさ) 1519300
        yield return ["政治総本部と国家保安省が対立しているといっても", "総", 1401470, (byte)0];

        // --- misparse batch: TextProcessing forced-splits ---
        yield return ["奴らの計画通りっていうことなのかよ", "計画通り", 2540150, (byte)0];
        yield return ["すごいっしょ?", "っしょ", 2271410, (byte)0];
        yield return ["ははーん、わかったぞ。", "ははん", 2096970, (byte)2];
        yield return ["じゃあアヒルさんとかないと", "アヒル", 1191810, (byte)2];
        yield return ["す、すみませんでしたッ!", "すみません", 1295060, (byte)1];

        // --- misparse batch: imperative elongation (verb identity recovered) ---
        yield return ["――今だ、撃てぇっ!", "撃て", 1253570, (byte)0];
        yield return ["急げぇぇぇっっ!", "急げ", 1228650, (byte)0];
        yield return ["突撃にィ、移れぇぇぇ!", "移れ", 1158210, (byte)0];
        yield return ["少しはてめぇの頭で考えやがれぇっ!", "やがれ", 1012740, (byte)0];
        yield return ["中隊気をつけぇッ!", "気をつけ", 1221860, (byte)0];

        // --- misparse batch: SpecialCases2 / gates / deconjugator ---
        yield return ["ただ今戻りました", "ただ今", 1538960, (byte)1];
        yield return ["たしかにそうだ", "たしかに", 1205770, (byte)2];
        yield return ["逃げ出してきたところで", "ところで", 1343110, (byte)1];
        yield return ["使ったんだっけ", "だっけ", 2131200, (byte)0];
        yield return ["ん、ああ、あたしは行くよ", "ああ", 1565440, (byte)7];
        yield return ["少しはマシだったろ", "マシだったろ", 1611600, (byte)2];

        // --- SpecialCases2 combines: 確かに / どうこう / 何でも / あるある ---
        yield return ["性能は確かにいい", "確かに", 1205770, (byte)0];   // 確か+に kanji variant
        yield return ["田中さんがどうこうっていうの", "どうこう", 2670710, (byte)0]; // どう+こう → どうこう
        yield return ["いいや　何でも", "何でも", 1611030, (byte)0];     // 何で+も → 何でも
        yield return ["あるあるだね", "あるある", 2150380, (byte)0];     // reduplicated あるある expression, not ある
        yield return ["それアルアルだね", "アルアル", 2150380, (byte)0]; // katakana variant of the あるある pin
        // --- ApplyContextPins homograph/reading remaps ---
        yield return ["ツバを飲む音", "ツバ", 1408410, (byte)1];          // 唾 saliva, not 鍔 sword-guard
        yield return ["帽子のツバをつまんだ", "ツバ", 1433790, (byte)2];  // hat brim is 鍔 — the saliva pin skips hat context
        yield return ["刀のツバに触れた", "ツバ", 1433790, (byte)2];      // sword context → 鍔, not saliva
        yield return ["……ったく、あんたって子は", "あんた", 1979920, (byte)1]; // pronoun, not 編む past
        yield return ["武装警察軍の方々、聞こえますか", "方々", 1584100, (byte)0]; // の方々 → かたがた, not ほうぼう
        yield return ["町の方々に散らばった", "方々", 1584105, (byte)0];  // movement frame → ほうぼう, not かたがた
        yield return ["町の方々を歩き回った", "方々", 1584105, (byte)0];  // movement frame → ほうぼう, not かたがた
        yield return ["何がだい？", "だい", 2097680, (byte)0];           // clause-final question particle, not 代
        // --- compound-verb / re-cut / colloquial repairs ---
        yield return ["分かたれて、憎みあって……警戒しあう", "憎みあって", 2093060, (byte)0];  // kana 〜合う reciprocal → 憎み合う (reading 0 = kanji spelling)
        yield return ["それで早退きしたんだって", "した", 1157170, (byte)1];   // する past, not 湑む "pour out every drop"
        yield return ["それで早退きしたんだって", "んだ", 2849387, (byte)1];   // explanatory んだ survives as its own word
        yield return ["あんたの力が貸りたい。", "貸りたい", 1323560, (byte)1];    // 貸りる (=借りる), Sudachi mis-tags 貸 as noun
        yield return ["あ、ありがてぇ……！！", "ありがてぇ", 1541560, (byte)2];   // colloquial ありがたい (ai→ee)
        yield return ["神の恵みあっての勝利だった", "あって", 1296400, (byte)2];  // Xあっての idiom stays ある, not 合う
        yield return ["この前髪、切ろうかな", "前髪", 1393880, (byte)0];        // priority 前-compound keeps its own reading
        yield return ["この前置きは長いな", "前置き", 1393630, (byte)0];        // priority 前-compound keeps its own reading
        yield return ["この前掛けを外した", "前掛け", 1392720, (byte)0];        // unranked deverbal 前+V-stem compound stays whole
        yield return ["嬉しくって嬉しくって仕方ない", "嬉しくって", 1219510, (byte)0]; // geminated 〜くって = i-adj te-form
        yield return ["食欲がなくってさ", "なくって", 1529520, (byte)1];         // なくって = ない te-form, not ない+quotative
        yield return ["だからなんとなくって感じだ", "なんとなく", 1599730, (byte)2]; // adverb kept whole before quotative って
        yield return ["今以上に親ソ傾向が強くなるのは避けたい。", "ソ", 2853158, (byte)1]; // pinned ソ survives the stutter filter
        yield return ["鏡花さんは黙った。すると、彼は笑った。", "すると", 1006280, (byte)0];
        yield return ["掃除をするといい気分になる。", "する", 1157170, (byte)1];
        yield return ["ありがとな！んじゃ、行くか。", "んじゃ", 2862673, (byte)0];
        yield return ["実に美しい方だ。", "実に", 2820720, (byte)0];
        yield return ["木の実に毒がある。", "に", 2028990, (byte)0];
        yield return ["ええと、綾里千尋さん。", "ええと", 1001150, (byte)3];
        yield return ["声をかけたものの、返事はない。", "ものの", 2029030, (byte)0];
        yield return ["失ったものの大きさを知る。", "もの", 1502390, (byte)1];
        yield return ["昨日から今朝にかけて冷え込んだ。", "にかけて", 2034300, (byte)0];
        yield return ["昨日から壁にかけて飾った絵。", "壁にかけて", 2170420, (byte)0];
        yield return ["オトナのクセに、なんにも知らねえ。", "クセに", 1631830, (byte)2];
        yield return ["意地悪なんだか優しいんだか。", "なんだ", 2140410, (byte)1];
        yield return ["屯所に拘束したものの、邪魔になった。", "ものの", 2029030, (byte)0];
        yield return ["今日はやけに素直だな。", "やけに", 1012770, (byte)0];
        yield return ["深夜、とある民家で起きた話。", "とある", 2129760, (byte)1];
        yield return ["俺にとっちゃ大事な話なんだ。", "にとっちゃ", 1009600, (byte)1];
        yield return ["その犬が聖なる教会に出入りしている。", "聖なる", 2084380, (byte)0];
        yield return ["それで驚いた。そんで、いつの間にか眠ってて。", "そんで", 2202230, (byte)0];
        yield return ["なんだか悪いことしちゃったな。", "なんだか", 1188350, (byte)1];
        yield return ["母と同時に叫んだ。", "同時に", 1452510, (byte)0];
        yield return ["水を一気に飲んだ。", "一気に", 1161730, (byte)0];
        yield return ["普通に考えれば無理だ。", "普通に", 2847506, (byte)0];
        yield return ["さすがに言い過ぎた。", "さすがに", 2140120, (byte)1];
        yield return ["なにか聞いてる？", "なにか", 1188270, (byte)1];
        yield return ["特になにも起きない。", "なにも", 1188490, (byte)1];
        yield return ["何度も言わせるな。", "何度も", 1189200, (byte)0];
        yield return ["どうも怪しい。", "どうも", 1009000, (byte)0];
        yield return ["もしも私が負けたら。", "もしも", 1612050, (byte)1];
        yield return ["冗談にすぎない。", "にすぎない", 1009730, (byte)1];
        yield return ["狐だの犬だのが犯人だ。", "だの", 1632100, (byte)0];
        yield return ["笑い方がわざとらしかった。", "わざとらしかった", 2010050, (byte)1];
        yield return ["この、しがない泥棒が必ずや。", "しがない", 2008310, (byte)0];
        yield return ["わざとらしく呆れてみせる。", "わざとらしく", 2010050, (byte)1];
        yield return ["そんなに慌てなくても大丈夫だよ。", "そんなに", 2008740, (byte)0];
        yield return ["ホントにありがとう。", "ホントに", 1611580, (byte)4];
        yield return ["四年前に死んだ父。", "前", 1392580, (byte)0];
        yield return ["仕事に行く前に電話した。", "前", 1392580, (byte)0];
        yield return ["何時間も前に付着したものだ。", "前", 1392580, (byte)0];
        yield return ["人が扉の前にいた。", "前", 1392580, (byte)0];
        yield return ["鏡を前にして笑った。", "前", 1392580, (byte)0];
        yield return ["彼は前藩主の子だ。", "前", 1392570, (byte)0];
        yield return ["確かにそういう事もある。", "事", 1313580, (byte)0];
        yield return ["恋愛事は苦手だ。", "事", 2613010, (byte)0];
        yield return ["裁判長は弁護側の異議を認めた。", "認めた", 1467530, (byte)0];
        yield return ["誰か二人を止めてください！", "止めてください", 1310670, (byte)0];
        yield return ["喧嘩を止めなきゃ。", "止めなきゃ", 1310670, (byte)0];
        yield return ["兄さんは誰にも止められない。", "止められない", 1310670, (byte)0];
        yield return ["誰も俺を止めない。", "止めない", 1310670, (byte)0];
        yield return ["もう野球は止めた方がいい。", "止めた", 1310680, (byte)0];
        yield return ["鈴羽は動きを止めた。", "止めた", 1310670, (byte)0];
        yield return ["警戒しない方がおかしい。", "方", 1516930, (byte)0];
        yield return ["見るなという方が無理だ。", "方", 1516930, (byte)0];
        yield return ["挨拶をする方がいるから、また後で。", "方", 1516925, (byte)0];
        yield return ["どちらかと言えば好きな方だ。", "方", 1516930, (byte)0];
        yield return ["鈴木という方をご存知ですか。", "方", 1516925, (byte)0];
        yield return ["本当にお優しい方ですね。", "方", 1516925, (byte)0];
        yield return ["隊士さん方と一緒に行く。", "方", 2253290, (byte)0];
        yield return ["彼は監察方の隊士だ。", "方", 1516925, (byte)0];
        yield return ["部屋中の壁を調べた。", "中", 2083570, (byte)0];
        yield return ["噂が学校中に広まった。", "中", 2083570, (byte)0];
        yield return ["今は仕事中なのに。", "中", 1620400, (byte)0];
        yield return ["皆が困惑している中、竜司が声をあげた。", "中", 1423310, (byte)0];
        yield return ["ドアがロープで固定されてて中に入れない。", "中", 1423310, (byte)0];
        yield return ["益荒男募るってもんじゃねえのかよ", "募る", 1514800, (byte)0];  // 名詞+る re-cut feeds the blob retokeniser
        yield return ["それっぽくいってみようや", "それっぽく", 2104990, (byte)0];    // そ+れ re-cut + blob retokenise
        yield return ["働かせておいて、私の分がないって？", "ない", 1529520, (byte)1]; // が+ない regroup, not 我鳴る
        yield return ["そうかいそうかい。", "かい", 2017770, (byte)0];              // かいそうか re-cut, not 階層化
        yield return ["ここまで完璧に互いの手を読みあっていた彼らだが", "あっていた", 1284430, (byte)1]; // renyokei+あって → 合う
        yield return ["夢や望みあっても叶わない", "あって", 1296400, (byte)2];       // Xあっても idiom stays ある
        yield return ["努力の実りあって合格した", "あって", 1296400, (byte)2];       // deverbal-noun あって idiom stays ある
        yield return ["呼んでいいっすけど", "っす", 2269410, (byte)0];              // っす copula before けど
        yield return ["だってお前山に行ったら", "お前", 1002290, (byte)0];          // rebound お前 resolves
        yield return ["この前山に入ったら", "この前", 2216900, (byte)0];            // rebound この前 resolves

        // --- misparse batch: てる-contraction / demonstrative / 度に ---
        yield return ["見られてるって思うと", "見られてる", 1259290, (byte)0];
        yield return ["上での合意は取れてるって", "取れてる", 1326990, (byte)0];
        yield return ["ねぇ、もうやめてよ、ああいうのは", "ああいう", 2085090, (byte)1];
        yield return ["行う度に失われていく", "度に", 1007270, (byte)0];

        // なんなん: colloquial "what the hell?" exp (2871194), not 喃々 "chatteringly" (2840433)
        yield return ["この絵はなんなんだろうな。", "なんなん", 2871194, (byte)1];

        // キス (kiss, 1041030 vs-noun) not 記す/きす "to write down" (1223140) — suru-noun identity beats homograph
        yield return ["キスさせてくれ", "キスさせてくれ", 1041030, (byte)0];
        yield return ["そのき、キスしてほしいです", "キスして", 1041030, (byte)0];

        // クズ (katakana) → 屑 scum (1246510), not 葛 arrowroot (1208770) — full original context
        yield return ["英雄になった、クズみたいな人間だって", "クズ", 1246510, (byte)2];
        // もんか after a predicate → rhetorical particle (2130440), not 門下 disciple — both Sudachi shapes
        yield return ["そんなことあるもんか", "もんか", 2130440, (byte)1];
        yield return ["踊らされるもんか", "もんか", 2130440, (byte)1];

        // verb-mora theft fused with って → reformed verb + って
        yield return ["頑張れって言ってくれましたが", "頑張れ", 1217700, (byte)0];
        yield return ["だ、だからダルマザメだってば", "ってば", 2130420, (byte)1];
        // 連用形 noun + orphaned past → reformed compound verb
        yield return ["なんて言い出したんだ", "言い出した", 1264080, (byte)0];
        // hiragana ある → 有る/在る "to be" (1296400), not the katakana numeral アル (二, 2728160)
        yield return ["掃討する必要があるってことだな", "ある", 1296400, (byte)2];
        // pre-Sudachi forced-split boundary fixes
        yield return ["こいつってば、本当に", "こいつ", 1579070, (byte)1];
        yield return ["景気づけよ", "景気づけ", 2010780, (byte)1];
        yield return ["汚れてなんかいないって", "いない", 1577980, (byte)1];
        yield return ["繋がりってのがどれだけ", "繋がり", 1251870, (byte)0];
        yield return ["見て見ぬフリをするつもりもない", "見て見ぬフリ", 1715760, (byte)0];
        yield return ["わけにはいかないっていうだけだろ", "わけにはいかない", 2057580, (byte)3];

        // --- misparse batch: user_dic ---
        yield return ["錬金術師してたのに", "錬金術師", 1948900, (byte)0];
        yield return ["......ッ!?おっさん......!?", "おっさん", 1001350, (byte)0];
        // カティア recovered via the もし-katakana boundary + JMnedict lookup (no per-name user_dic entry)
        yield return ["もしカティアを保護していなかったら", "カティア", 5022018, (byte)0];

        // quotative って stealing a kanji compound noun's tail mora: 必|要っ|て → 必要 (1487660) + って
        yield return ["強引な態度も必要ってことか", "必要", 1487660, (byte)0];
        // Sentence-final 来い is the interjection 来い (2742070 "come!"), not the 来る verb imperative.
        yield return ["今すぐ我々とともに来い", "来い", 2742070, (byte)0];
        // つい is the common adverb つい (1008030 "just now"), not the kana reading of 終/遂 (2720360),
        // whose jiten boost must not transfer to its minor kana form.
        yield return ["ついあれこれ見ているうちに夢中になってしまって", "つい", 1008030, (byte)0];
        // 奢りじゃ悪い: じゃ (では contraction) is the dedicated じゃ copula (2851029), not the plain だ (2089020).
        yield return ["全部あんたの奢りじゃ悪いだろ", "じゃ", 2851029, (byte)0];
        // 奢り is the noun 2060630 "treat"; user_dic deliberately has no おごり verb row (it would
        // hijack this noun), only the other 奢る conjugation surfaces.
        yield return ["全部あんたの奢りじゃ悪いだろ", "奢り", 2060630, (byte)0];
        // 事実+上達 must stay Sudachi's cut — the X|Y達 rebind is for single-char fragments (部|下達) only.
        yield return ["剣術は事実上達していた", "上達していた", 1353850, (byte)0];

        // Kana なくなる is 無くなる "to cease" (1529550, kana RI 2), never 亡くなる "to die" (1518540, kanji-spelled).
        yield return ["呼吸が出来なくなった。", "なくなった", 1529550, (byte)2];

        // 〜てこなくなった resolves to the base verb via the tekuru chain, never to こない (2869408, "this kind of").
        yield return ["二人の唇からは互いの名と喘ぎしか出てこなくなった。", "出てこなく", 1338240, (byte)0];

        // Fullwidth-Latin loanword ＤＡＴＡ resolves whole to データ (1081190) via its normalized form;
        // the resegmentation must not shred it into Ｄ + ＡＴＡ.
        yield return ["ＤＡＴＡ１を再生する。", "ＤＡＴＡ", 1081190, (byte)0];

        // うっす is the colloquial greeting (おいっす family), not 臼/薄 reached through the
        // Sudachi-normalised うす dictionary form
        yield return ["「うっす！」", "うっす", 2262630, (byte)1];

        // Potential of 思い出す stays the verb, not the noun 思い出 + せる
        yield return ["胸に走る激痛も思い出せる。", "思い出せる", 1309260, (byte)0];
        // Completion-auxiliary compound resolves to the JMDict entry
        yield return ["彼は逃げ切った。", "逃げ切った", 1850600, (byte)0];
        // Katakana spelling of a conjugated i-adjective resolves via hiragana deconjugation
        yield return ["なんか、それって、オカシクナイ？", "オカシクナイ", 1190860, (byte)3];

        // Colloquial-contraction homographs: the casual-writing reading beats the literal one
        yield return ["「合い言葉は、カミモホトケモテンシモナシ」", "ナシ", 1529560, (byte)1]; // 無し, not 梨
        yield return ["「記憶ナシ男で頼む」", "ナシ", 1529560, (byte)1];
        yield return ["他にも、定番のカンパンなども見つけた。", "カンパン", 1209690, (byte)1]; // 乾パン, not 肝斑
        yield return ["女生徒はそのまま仁王立ちし、そう力説した。", "し", 1157170, (byte)1]; // する, not 詩
        yield return ["天井が落ちきった。", "きった", 1384830, (byte)0]; // 切る completion aux, not 来る
        yield return ["「少し時間をくれ…」", "くれ", 1269130, (byte)1]; // くれる imperative, not 暮れ
        yield return ["「なんかあるんだろーな。いいぜ、気にすんな」", "だろー", 1928670, (byte)0]; // だろう, not たる
        yield return ["「つーのは冗談で、松下五段が肉うどんの肉をくれるそうだ」", "つー", 1922760, (byte)1]; // という
        yield return ["ガルデモのメンバーならば、あるいはと思ったが、当たりだったのか！？", "ならば", 1009470, (byte)1];
        yield return ["ゆに「ねえ、それよりメガネー。ぼくのメガネー」", "ねえ", 2029080, (byte)2]; // hey, not dialectal ない
        yield return ["「ありゃ？　どこいった？」", "いった", 1578850, (byte)0]; // 行く after a place word
        yield return ["「時間が経てば治るのよ。ようは死なないの」", "ようは", 1914670, (byte)1]; // 要は, not 様+は
        yield return ["その方々は貴族の出だ", "方々", 1584100, (byte)0]; // demonstrative + 方々 = かたがた (Sudachi reads it ホウボウ)
        yield return ["何かって思った", "か", 2028970, (byte)0]; // 何+か+って, not 何+かつて
        yield return ["弱いからだを鍛える", "からだ", 1409140, (byte)6]; // body noun before を, not から+だ

        // Homograph wrong-reading: context selects the reading (kanji is shared)
        yield return ["どれだけ時間が経っただろう、１分ぐらいか。", "１分", 1166290, (byte)0]; // いっぷん, not いちぶ
        yield return ["「後もう少しで…って、クソ坊主、どうした！？」", "後", 1269320, (byte)0]; // あと, not ご
        yield return ["「だから、消えた。次の生を迎えるために」", "生", 2088240, (byte)0]; // せい, not なま
        yield return ["俺は二度、素振りをした後、バッターボックスに入る。", "素振り", 1749550, (byte)0]; // すぶり, not そぶり
        yield return ["毎朝バットで素振りをする。", "素振り", 1749550, (byte)0]; // すぶり: bat in the window
        yield return ["全身で納得のいってない素振りを見せ、", "素振り", 1397260, (byte)0]; // そぶり: no swing context
        yield return ["それにどこか俺を避けるような素振りをする環。", "素振り", 1397260, (byte)0]; // そぶり
        yield return ["黛「日本国憲法第２７条１項：すべて国民は、勤労の権利を有し、義務を負う」", "項", 1282980, (byte)0]; // こう, not うなじ
        yield return ["内海は弾かれたように立ち上がると、部屋を飛び出す。", "弾かれた", 1419360, (byte)0]; // はじく, not ひく
        yield return ["「何体目だよ…くっそ…」", "体", 1409150, (byte)0]; // counter たい, not からだ
        yield return ["浴槽の縁に腰掛け、その水面をボーっと眺める。", "縁", 1177500, (byte)0]; // ふち, not えん
        yield return ["「ま、真面目に授業受け続けたら、天使の思惑通り消えちまうんだけどな」", "通り", 1432930, (byte)0]; // どおり suffix
        yield return ["寒気を覚える。", "寒気", 1210410, (byte)0]; // さむけ, not かんき

        // Verb/adjective surfaces matched to standalone-noun/連体詞 homographs
        yield return ["意識が飛んだ。", "飛んだ", 1429700, (byte)0]; // 飛ぶ past, not とんだ 連体詞
        yield return ["「うわっ、痛ぇぇぇーーー！！」", "痛", 1432680, (byte)0]; // clipped 痛い, not -algia
        yield return ["「暗っ！」", "暗っ", 1154330, (byte)0]; // clipped 暗い keeps its っ now
        yield return ["皿をその横に置き、てきぱきと野菜を並べた。", "置き", 1421850, (byte)0]; // 置く 連用形, not おき interval
        yield return ["強がってみせる。", "強がって", 1928800, (byte)0]; // 強がる
        yield return ["「先に行け！」", "行け", 1578850, (byte)0]; // 行く imperative, not 行ける
        yield return ["それなら、前を向いて進むのが正しいはずだ。", "向いて", 1277080, (byte)0]; // 向く, not 向かう via its 向う spelling
        yield return ["彼女の方を向いて笑った", "向いて", 1277080, (byte)0]; // same theft without a whitelisted direction word
        yield return ["俺は立華宛の手紙を思い出す。", "宛", 1448820, (byte)1]; // 宛て suffix
        yield return ["「やべぇ！　後ろからも来やがるぜ！！」", "来", 1547720, (byte)0]; // 来る stem before やがる

        // Shouted stretches resolve to their base word, not phonetic-coincidence homographs
        yield return ["「そして、俺を許してくれええぇぇーーーー！！」", "くれえ", 1269130, (byte)1]; // くれる, not くらい
        yield return ["「ここは俺に任せて、日向、お前は先に行けぇーー！！」", "行けー", 1578850, (byte)0]; // 行く imperative
        yield return ["「せんぱーーーい！」", "せんぱい", 1388410, (byte)1]; // 先輩
        yield return ["「嘘つけぇー！　言うまで脇をこしょこしょするぞー！」", "嘘つけー", 1984790, (byte)0]; // the 嘘つけ interjection

        // Adversarial counterparts of the homograph pins: the other reading must survive
        yield return ["強がりを言うな。", "強がり", 1236110, (byte)0]; // the noun 強がり "bluff", not 強い via the がる chain
        yield return ["強がりながら笑った。", "強がりながら", 1236070, (byte)0]; // verbal use merges and keeps the がる chain

        // Fossilised adverbial compounds and literary function words
        yield return ["ゆえに馬鹿げている、度し難い", "ゆえに", 1267130, (byte)1];      // 故に, not 故+に
        yield return ["奴らは、自国の化外をとうに滅ぼしているのだから", "とうに", 1633370, (byte)1]; // 疾うに, not 塔+に
        yield return ["「否定は出来ぬね。そも東征に参加するという時点で、身の安全も何もない」", "そも", 2836401, (byte)1];
        // 将に is まさに's rarely-used kanji spelling; before は the analysis is 将+に+は
        yield return ["これもまた、将には必要な資質なれば", "将", 1956440, (byte)0];
        // Coordination of single-kanji virtue nouns (仁も義も…) defeats Sudachi's name reading
        yield return ["自己愛に酔った者ども、仁も義も礼も智も、信も忠も孝悌もない。", "智", 2081550, (byte)1];
        yield return ["礼と智を尊ぶ。", "智", 2081550, (byte)1]; // と-coordination, same frame
        yield return ["仁や智を重んじる。", "智", 2081550, (byte)1]; // や-coordination, same frame
        yield return ["太郎と智が来た。", "智", 5509444, (byte)0]; // full-name partner keeps the name reading
        // ばっか after a te-form is the ばかり contraction, not 馬鹿 or the 麦価 reading collision
        yield return ["てめぇら女子が昨日の練習で凡ミスしてばっかだったからだよっ！", "ばっか", 2857403, (byte)0];
        yield return ["遊んでばっかいないで勉強しなさい。", "ばっか", 2857403, (byte)0];
        yield return ["あんたはばっかじゃないの。", "ばっか", 1601260, (byte)4]; // predicative stays 馬鹿
        yield return ["コンサートでピアノが弾かれた。", "弾かれた", 1419370, (byte)0]; // music keeps ひく
        yield return ["「俺のバンドでいくらでも弾かせてやるぞっ…て」", "弾かせてやる", 1419370, (byte)0]; // causative = play
        yield return ["ピアノはもう弾かない。", "弾かない", 1419370, (byte)0]; // negative = play
        yield return ["自力で飛んだ。", "飛んだ", 1429700, (byte)0]; // 飛ぶ past after で
        yield return ["麻雀に負けて札を渡した。", "札", 1298960, (byte)0]; // banknote: no card verb

        // 話 after an ordinal/numeral is the episode counter, not はなし
        yield return ["聞き耳ラジオ、第二話", "話", 2100460, (byte)0];
        yield return ["１０度って言われた", "度", 1445160, (byte)0];
        yield return ["小さな石を拾った", "石", 1382440, (byte)0];
        // Bare す stem before explanatory ん is contracted する; the lexical 済んだ/澄んだ stay themselves
        yield return ["なんでロボット相手に八つ当たりなんかすんだよ！", "す", 1157170, (byte)1];
        yield return ["もう済んだことだ", "済んだ", 1295070, (byte)0];
        yield return ["空気が澄んだ朝", "澄んだ", 1373680, (byte)0];
        // Bare-りゃ contracted conditionals on single-mora stems (みりゃ = 見れば, すりゃ = すれば)
        yield return ["見りゃわかるだろ", "見りゃ", 1259290, (byte)0];
        yield return ["そんなことすりゃ怒られる", "すりゃ", 1157170, (byte)1];
        yield return ["安くうりゃ売れる", "うりゃ", 1473950, (byte)1];
        // Attested mimetic adverbs in the Xと+verb frame survive the SFX gate: katakana spellings
        // of hiragana-listed entries attest via the script fold, and an adverbial sense counts
        // even when the entry lists a noun POS first
        yield return ["ルーシィは玄関までスタスタと出迎えに行った。", "スタスタ", 1006090, (byte)0];
        yield return ["ぽつぽつと店頭に明かりを灯す", "ぽつぽつ", 1012010, (byte)1];
        yield return ["からからと笑う", "からから", 1003000, (byte)0];
        yield return ["ぽんぽんと飛び出る", "ぽんぽん", 2849068, (byte)0];
        // OOV katakana boundaries: attested tail word survives the blob; prefix re-cuts keep
        // attested remainders
        yield return ["彼のガゾルニアレベルは高い", "レベル", 1145910, (byte)0];
        yield return ["おバカメーターが振り切れた", "メーター", 1132530, (byte)0];
        // Contracted ある before explanatory ん (あんだ = あるんだ, never 安打)
        yield return ["可愛いとこあんだな", "あ", 1296400, (byte)2];
        yield return ["そんなことあんの？", "あん", 1296400, (byte)2];
        yield return ["日本国内の話", "国内", 1286930, (byte)0];
        // ど+えれえ deconjugates through the slang ee-form to どえらい (kana form)
        yield return ["うむ何しろどえれえ大仕事だ", "どえれえ", 1623940, (byte)1];
        // に越したことはない matches through its slang ねえ tail
        yield return ["用心するに越したことはねえからな", "越したことはねえ", 2195810, (byte)3];
        yield return ["その間抜け面さ", "間抜け面", 1715260, (byte)0];
        yield return ["鼻持ちならねえ", "鼻持ちならねえ", 1626080, (byte)0];
        // Particle-cluster expressions attested for the full surface match whole
        yield return ["ひと足先に参るぞ", "ひと足先に", 1164420, (byte)4];
        yield return ["時には胸が痛みます", "時には", 1315860, (byte)0];
        yield return ["俺の素晴らしさを天下に称えるためだとしたら、百八ごときじゃ足りんだろう。", "としたら", 2100750, (byte)0];
        // Emphatic small-vowel insertion resolves to たっぷり, never the cross-script タプル
        yield return ["お楽しみはたぁっぷり時間をかけて行こう。", "たぁっぷり", 1007240, (byte)0];
        yield return ["「確か百八発鳴らすんだよな。じゃあ百八って何の数字よ？」", "じゃあ", 1005900, (byte)0];
        // Stem+ん is the negative ぬ: 足りん folds into 足りる
        yield return ["俺の素晴らしさを天下に称えるためだとしたら、百八ごときじゃ足りんだろう。", "足りん", 1404740, (byte)0];
        // Contracted conditional てりゃあ (ていれば) keeps the verb chain on 相手にする — never テリア
        yield return ["今まで田舎のシケた術屋を相手にしてりゃあよかったから、何とか隠し通せていただけで……",
            "相手にしてりゃあ", 2572400, (byte)0];
        yield return ["見てりゃもろバレっていうか", "見てりゃ", 1259290, (byte)0];
        yield return ["見てりゃもろバレっていうか", "もろバレ", 2670820, (byte)1];
        yield return ["鼓膜やばい", "やばい", 1012840, (byte)0];
        // やべえ resolves to its own colloquial entry (and the following よ must survive)
        yield return ["やべえよ母ちゃん", "やべえ", 2827244, (byte)1];
        // Exact-surface expression entry beats the deconjugated する analysis
        yield return ["もっとも僕からしてみれば、それはそれでイイんだけどね。", "してみれば", 2407670, (byte)1];
        yield return ["もっとも僕からしてみれば、それはそれでイイんだけどね。", "イイ", 2820690, (byte)0];
        yield return ["言い訳をするな。", "言い訳", 1587030, (byte)0];
        // 弾き語り is its own lexeme — the flick-reading gate must not touch it
        yield return ["彼は弾き語りが得意だ。", "弾き語り", 1801680, (byte)0];

        // という-contraction family resolves to its own entry (っつう 2798260 / っちゅう 2757620),
        // never 行く/釣る/買う/つて; the fishing verb keeps 釣る behind を
        yield return ["いくら僕でも、そんな芸当できないっつーの", "っつー", 2798260, (byte)0];
        yield return ["つっても、力仕事は勘弁な", "つって", 2798260, (byte)1];
        yield return ["つーかこれ、クラウドっつっても、かなり限定的", "っつって", 2798260, (byte)1];
        yield return ["ロボットが反乱を起こしたっちゅうわけじゃ", "っちゅう", 2757620, (byte)0];
        // Contraction slang resolves to the standard lexeme
        yield return ["ケガさせられちゃたまんないって思うだろ", "たまんない", 1211340, (byte)1];
        yield return ["クリスがいるかもしんねえよな", "かもしんねえ", 1002970, (byte)1];
        yield return ["実家が力仕事の連中ばっかだったから", "ばっか", 2857403, (byte)0];

        // Numeral+分/日/月 before a temporal anchor takes the duration reading; without the
        // anchor (or across punctuation) the idiom/fraction homograph survives
        yield return ["十分後にまた来てください。", "十分", 1335070, (byte)1];
        yield return ["五分待ってくれ。", "五分", 2039350, (byte)1];
        yield return ["三分待ったら教えて。", "三分", 1814040, (byte)1];
        yield return ["あれから一月経った。", "一月", 1162130, (byte)0];
        yield return ["三十日間の猶予がある。", "三十日", 1300670, (byte)1];
        yield return ["何分後に着くの?", "何分", 1189320, (byte)0];
        yield return ["十分に注意してください。", "十分", 1335080, (byte)0];

        // 弾く outside a music window is はじく in every conjugation, not just the passive
        yield return ["この装甲は銃弾を弾く。", "弾く", 1419360, (byte)0];

        yield return ["三時に集合だ。", "三時", 1300520, (byte)1];
        yield return ["損失を被った投資家。", "被った", 1484340, (byte)0];
        yield return ["科学技術の粋を集めた工場。", "粋を集めた", 2836958, (byte)0];
        yield return ["粋な計らいだ。", "粋な", 1372410, (byte)0];

        // Fraction frames resolve to the 分の一 suffix (2269760), never the N-minutes homograph;
        // attested whole-fraction entries and plain durations are unaffected
        yield return ["クリスの七分の一。", "分の一", 2269760, (byte)0];
        yield return ["看板の４分の１の欠片だけなのだ。", "分の１", 2269760, (byte)1];
        yield return ["全体の三分の一を占める。", "三分の一", 1949730, (byte)0];
        yield return ["収入の十分の一を貯金する。", "十分の一", 1335100, (byte)0];
        yield return ["４分後に着く。", "４分", 2863218, (byte)0];
        // Hours of the clock merge under the hour entry with the clock reading (四時=よじ,
        // 九時=くじ); the four-seasons and ふたとき homographs never survive a numeral context
        yield return ["そして、昼の十二時十分前に、株を買った。", "十二時", 1334960, (byte)1];
        yield return ["そして、午後四時四十七分だ。", "四時", 1307230, (byte)1];
        yield return ["そして、午後四時四十七分だ。", "分", 1502840, (byte)0];
        yield return ["九時に寝るつもりだ。", "九時", 2845349, (byte)1];
        yield return ["一時的な処置だ。", "一時的な", 1162980, (byte)0];

        // Geminate suffixes っぱなし/っぷり/っぽい reassemble their stems (Sudachi bleeds the っ:
        // 流|しっ|ぱなし, 上|が|りっぱ|な|し); 立派/ちっぽけ/やっぱなし adversarials stay intact
        yield return ["「ラジオ流しっぱなしで寝てんなよ」", "っぱなし", 1008020, (byte)1];
        yield return ["不動産は上がりっぱなしだったのだ。", "っぱなし", 1008020, (byte)1];
        yield return ["彼女の気力の失いっぷりはかなり激しいみたいだ。", "っぷり", 2202980, (byte)0];
        yield return ["ざまあみやがれ山犬野郎", "ざまあみやがれ", 2868161, (byte)1];
        yield return ["「そりゃいいこった」", "こった", 2106260, (byte)0];
        yield return ["ミッチーのあまりの脳天気っぷりに面食らった。", "脳天気", 2027320, (byte)2];
        // Kana-row-noun swallow repairs: the reassembled verb chain and the っこない expression
        // must land on their own entries, not the row nouns ガ行/ハ行 or the っこ suffix.
        yield return ["母が行かせまいとして玄関で引き止めた。", "行かせまい", 1578850, (byte)0];
        yield return ["どう考えても聖域には行けっこない", "っこない", 2145640, (byte)0];
        yield return ["そんなの出来っこないよ", "出来っこない", 2063900, (byte)0];
        // 金のこと boundary: お金 keeps its own entry (not the 金ノコ hacksaw abbreviation)
        yield return ["ううん、お金のことじゃない。", "お金", 1001820, (byte)0];
        // なんだ+あれ: the pronoun survives (誰's だあれ kana form must not claim the span)
        yield return ["なんだあれ", "あれ", 1000580, (byte)2];
        yield return ["どうにか立とうと苦心する", "立とう", 1597040, (byte)0];
        // Explanatory なんです after nominal content resolves to its own entry; left unmerged, the
        // compound matcher absorbs なん leftward through a kana reading (三男, 西南). The pronoun
        // POS keeps interrogatives out: これは何ですか keeps 何.
        yield return ["「これが居酒屋さんなんですね」", "なんです", 2683060, (byte)0];
        yield return ["「これが居酒屋さんなんですね」", "さん", 1005340, (byte)0];
        yield return ["「俺のせいなんですかっ！？」", "せい", 1610040, (byte)1];
        yield return ["仕事にも学校にも行かず、家で引きこもっている人のことなんですけどね", "なんです", 2683060, (byte)0];
        yield return ["好きなんです", "なんです", 2683060, (byte)0];
        yield return ["これは何ですか", "何", 1577100, (byte)0];
        // Dialect/slur family lands on the dialect entries, not the homograph shards
        // (ちょっ interjection, 唸る, じゃう, 所為).
        yield return ["着る物や履く物まで決められちょった。", "ちょった", 2869627, (byte)0];
        yield return ["居場所がのうなったらしい。", "のうなった", 2793080, (byte)1];
        yield return ["期限ちょうどの日じゃった", "じゃった", 2850797, (byte)0];
        yield return ["もう勘弁してくだせえ", "くだせえ", 1184270, (byte)1];
        yield return ["「読んでみればわかるっすよ。」", "っす", 2269410, (byte)0];
        yield return ["人に預けっぱなしですましている", "すましている", 1295030, (byte)2];
        yield return ["「まったく、恥ずかしいったらありゃしない」", "ったらありゃしない", 2229510, (byte)0];
        yield return ["「どうしたんだい」", "だい", 2097680, (byte)0];
        yield return ["出ベソに", "出ベソ", 1340770, (byte)0];
        yield return ["お父上", "父上", 1497670, (byte)0];
        yield return ["父上様", "様", 1545790, (byte)0];
        yield return ["お母上", "母上", 1515110, (byte)0];
        yield return ["母上様", "母上", 1515110, (byte)0];
        yield return ["お姉上", "姉上", 1307670, (byte)0];
        // 病は気から is an expression entry, so the からって token splits and the proverb forms
        yield return ["病は気からってね", "病は気から", 2152850, (byte)0];
        yield return ["正体がわかって", "わかって", 1606560, (byte)4];
        yield return ["絵本手に取ってね", "手に取って", 1895840, (byte)0];
        // 打ち下ろし in prose is the deverbal 打ち下ろす, not the golf downhill-hole noun
        yield return ["逆に言えば、動体に打ち下ろしを決める術理は存在しない。", "打ち下ろし", 1408600, (byte)0];
        // Verb-lead noun merges require a non-archaic entry: した+もの stays compositional (the
        // only entry for the fused surface is the fully-archaic 下物)
        yield return ["紫織の攻撃力も充分すぎるほど常人離れしたものだ。", "した", 1157170, (byte)1];
        yield return ["紫織の攻撃力も充分すぎるほど常人離れしたものだ。", "もの", 1502390, (byte)1];
        // A Suffix tag anchored on a shredded adjective tail (チッチャ|い) is not a nominal host:
        // 車 reclassifies and reaches its standalone noun, not the bound -しゃ suffix
        yield return ["こんなとこチッチャい車が走るからいけねえんだ", "車", 1323080, (byte)0];
        // ばり is a bound suffix: with no nominal host to bind to, 張り is the noun はり (tension),
        // and Sudachi's バリ reading must not carry the suffix entry in on reading match.
        yield return ["そして張りのある声", "張り", 1427760, (byte)0];
        yield return ["声に張りがある", "張り", 1427760, (byte)0];
        yield return ["漱石張りの文体だ", "張り", 1983280, (byte)0];
        // ばり binds through a closing quote to its host
        yield return ["「漱石」張りの文体", "張り", 1983280, (byte)0];
        // Lexical-lead OOV compound verbs decompose instead of dropping (the lead is a prefix,
        // not a renyoukei stem), which covers every inflection of the compound.
        yield return ["だが薄ら笑う冷泉の神経が異様に太い", "笑う", 1351360, (byte)0];
        yield return ["黄泉木「ブッ壊れてる」", "壊れてる", 1199900, (byte)0];
        // なんです matched before the tail fuses, so every tail is covered by the one rule:
        // 〜なんですから is なんです + から, not 何 + ですから.
        yield return ["「ガルデモはあの４人だからこその調和なんですから」", "なんです", 2683060, (byte)0];
        // 〜たいって was resolving the stolen い as 言う (1587040)
        yield return ["あなたのこともっと知りたいって思って。", "知りたい", 1420470, (byte)0];
        yield return ["あなたのこともっと知りたいって思って。", "って", 2086960, (byte)0];
        // A Suffix-tagged surface that is not itself an attested word but deconjugates to an
        // attested verb is a conjugated verb (貼り → 貼る), not the ばり suffix its normalised
        // form folds to.
        yield return ["「お前はレッテル貼りの達人だろ」", "貼り", 1427900, (byte)1];
        yield return ["フライヤー貼りを再開させる", "貼り", 1427900, (byte)1];
        // === Misparses batch 2026-08-13: lexicalized adverb, expression re-fusions, clipped
        // adjectives, rare-idiom exclusion, place-name recut ===
        yield return ["影が徐々に近づいてくる。", "徐々に", 1595480, (byte)0];
        yield return ["頼んだぜワン公", "ワン公", 2582030, (byte)0];
        yield return ["足短っ", "短っ", 1418620, (byte)0];
        // katakana sokuon variant of the clipped adjective
        yield return ["高ッ、この店", "高っ", 1283190, (byte)0];
        // だあれ (誰) survives after an ん-final nominal; only なんだ/何だ hosts split
        yield return ["このお姉さんだあれ？", "だあれ", 1416830, (byte)2];
        // Noun + なんですか interrogative: 名前 hosts keep 何 (carved out of the なんです merge)
        yield return ["お名前なんですか？", "なん", 2846738, (byte)1];
        // A question tail makes both readings available, so the merge needs positive evidence for
        // the explanatory sense: a bare noun host has none and keeps 何 (no per-noun carve-out).
        yield return ["趣味なんですか？", "なん", 2846738, (byte)1];
        yield return ["理由なんですか？", "なん", 2846738, (byte)1];
        // A na-adjective host supplies it (好き何ですか is not a reading), as does a genitive の.
        yield return ["好きなんですか？", "なんです", 2683060, (byte)0];
        yield return ["「俺のせいなんですかっ！？」", "なんです", 2683060, (byte)0];
        // なん retagged Prefix must not be absorbed leftward through the kana key (せい+なん = 西南)
        yield return ["「俺のせいなんですかっ！？」", "俺", 1576870, (byte)0];
        // quote-verb bypass is POS-gated: a noun starting with 言 doesn't reopen the theft
        yield return ["意味がわかって言葉を失った", "わかって", 1606560, (byte)4];
        yield return ["寒っ", "寒っ", 1210360, (byte)0];
        yield return ["見るも無残な子グリフォン", "見るも無残", 2871068, (byte)0];
        yield return ["「この男を知っているか？」", "男", 1419990, (byte)0];
        yield return ["各養護院に引き取られることになっている。", "養護", 1605847, (byte)0];
        yield return ["話にならん", "話にならん", 2223720, (byte)0];
        yield return ["田中さんじゃった", "じゃった", 2850797, (byte)0];
        yield return ["もうのうなった", "のうなった", 2793080, (byte)1];
        yield return ["見るも無残だった", "見るも無残", 2871068, (byte)0];
        yield return ["俺の皮肉っぽい言い方に、むっとしたのがわかった。", "っぽい", 2083720, (byte)0];
        yield return ["立派な人になりたい。", "立派な", 1551790, (byte)0];
        yield return ["ちっぽけな家に住んでいる。", "ちっぽけな", 1007570, (byte)1];
        yield return ["やっぱなしだな。", "やっぱ", 2772780, (byte)0];

        // Quotative-って mora theft: stolen morae reattach to reform the word (温室育ち, 勉強,
        // 打ち上げ, はず); genuine te-forms and auxiliary fusions stay intact
        yield return ["俺は温室育ちってわけだ。", "温室育ち", 1781110, (byte)0];
        yield return ["「勉強って数学だろ？」", "勉強", 1512670, (byte)0];
        yield return ["ロケットの打ち上げっていうイベントだ。", "打ち上げ", 1408690, (byte)0];
        yield return ["はずって……。これでよく引率が務まるなあ。", "はず", 1476430, (byte)2];
        yield return ["１０度？１０度って。", "度", 1445160, (byte)0];
        yield return ["「じゃあってなによ、じゃあって」", "じゃあ", 1005900, (byte)0];
        // Clause-initial ですが/ですけど are the polite conjunctions; Sudachi cuts です|が.
        yield return ["「ですが、私は、アトレは、お兄様のお役に立つことが私の生き甲斐なので。」", "ですが", 2850805, (byte)0];
        yield return ["ですけど、それは無理です。", "ですけど", 2871534, (byte)0];
        yield return ["と言ってくれた。", "言ってくれた", 1587040, (byte)0];
        yield return ["花が散っていた。", "散っていた", 1303490, (byte)0];
        yield return ["食べちゃってごめん。", "食べちゃって", 1358280, (byte)0];
        yield return ["手を取って歩いた。", "手を取って", 2402970, (byte)0];

        // って-final auxiliary before a quote-taking verb stays quotative (大袈裟だ+って+言いたい,
        // never the 大袈裟だった-style fold); だって "even/because" survives everywhere else
        yield return ["「要は大袈裟だって言いたいんだよ」", "大袈裟", 1588890, (byte)1];
        // 〜だって before 言いたい is copula だ + quotative って (2086960), not the concessive conjunction.
        yield return ["「要は大袈裟だって言いたいんだよ」", "って", 2086960, (byte)0];
        yield return ["静かだって聞いた。", "静か", 1381820, (byte)0];
        yield return ["だって嫌だもん。", "だって", 2643970, (byte)0];
        yield return ["本だってさ。", "だって", 2643970, (byte)0];
        // The っつー contraction family steals morae like って; the stem reattaches
        yield return ["びびりすぎっつーか、逆効果っつーか", "びびりすぎ", 2096500, (byte)1];
        yield return ["びびりすぎっつーか、逆効果っつーか", "逆効果", 1227020, (byte)0];

        // Katakana-run repair: shredded OOV compounds re-merge or drop; attested compounds and
        // injected-name-adjacent tokens are untouched
        yield return ["[name]フラウ[line]“リア充マジ爆発すべき”", "リア充", 2625510, (byte)0];
        yield return ["システムエラーが発生した。", "システムエラー", 2300460, (byte)0];
        yield return ["ロケットエンジンの点火実験だ。", "ロケットエンジン", 2828078, (byte)0];
        yield return ["テレビカメラが並んでいる。", "テレビカメラ", 1927120, (byte)0];
        yield return ["コーヒーメーカーを買った。", "コーヒーメーカー", 2152950, (byte)0];

        yield return ["彼女はピアノを弾いた", "弾いた", 1419370, (byte)0]; // piano context keeps ひく

        // Demonstrative-adverb + する past before a noun is the adnominal (そうした/こうした/ああした
        // "such"), not the した+もの archaic compound. Adversarial: そうしたら/そうしたの stay verbal.
        yield return ["これはそうしたものに耐性がない", "そうした", 2008650, (byte)1];
        yield return ["こうした問題が起きる", "こうした", 2008030, (byte)2];
        yield return ["そうしたら困る", "そうしたら", 2084700, (byte)0];
        // 共 (とも) + に is the adverb 共に "together"
        yield return ["爾子が共におらぬので寂しい", "共に", 1234260, (byte)0];
        // 来 + classical adnominal たる before a noun is 来たる "coming/next"
        yield return ["来たる東征に先駆けて", "来たる", 1591270, (byte)1];
        // ほくそ笑む: Sudachi lacks the compound and shreds it; the verb reassembles whole
        yield return ["こういうのをほくそ笑むってんだろう", "ほくそ笑む", 2065260, (byte)0];
        // Classical polite negative ませぬ deconjugates like ません → する, not the noun 揣摩
        yield return ["否定はしませぬ", "しませぬ", 1157170, (byte)1];
        // Polite かもしれません is its own expression (1002975); the plain かもしれない (1002970) still combines
        yield return ["同じなのかもしれませんしね", "かもしれません", 1002975, (byte)1];
        // 死合 has its own entry since the 2026-08 JMdict update; the whole compound wins
        yield return ["竜胆はこの死合の果てに", "死合", 2872098, (byte)0];
        // 直+copula に is 直に じかに (1430690), not 直(ちょく)+に
        yield return ["その熱量を直に感じ取ってみる", "直に", 1430690, (byte)0];
        // bare 有り得 at a clause end is its own entry (2560320), not 有り得る
        yield return ["終了することも充分有り得", "有り得", 2560320, (byte)0];
        // 飛ばし after 首 is the verb 飛ばす (1485230), not the securities-fraud noun (1637130)
        yield return ["首飛ばしの颶風", "飛ばし", 1485230, (byte)0];
        // 段飛ばし (2746000): the numeral must release 段 to the compound, not swallow it (三段|飛ばし)
        yield return ["三段飛ばしで登る", "段飛ばし", 2746000, (byte)0];
        // 羽馬(surname)+車 re-cut to 羽 + 馬車 (1471780)
        yield return ["羽馬車が降りるのを見た", "馬車", 1471780, (byte)0];
        // ケダ(surname)+モノ作り re-cut to ケダモノ (獣, 1335590) + 作り
        yield return ["こんなケダモノ作りやがった", "ケダモノ", 1335590, (byte)5];
        // 虚+けど+も re-cut to 虚け (うつけ, 2674470) + ども
        yield return ["舐めるなよこの虚けども", "虚け", 2674470, (byte)1];
        // Kana そうか is the expression "I see" (2093030), not the secondary そうか reading of
        // 草花 (1401940) or any other kanji noun that merely shares that on-reading
        yield return ["「…そうか毒だったのか」", "そうか", 2093030, (byte)0];
        yield return ["そうか用がなければ行くがいい", "そうか", 2093030, (byte)0];
        yield return ["あいつそうかあいつがおれを尾けて", "そうか", 2093030, (byte)0];

        // Bare 忍 is the shinobi entry 忍び (1467400 RI2), never the fern しのぶ (2179930): Sudachi
        // must lemmatise the isolated kanji and drops it in the 人名 bucket reading シノブ, which
        // then vouches for whichever homograph happens to share that name reading
        yield return ["忍の頭領でござる", "忍", 1467400, (byte)2];
        yield return ["「ちょっと山猫回しをば忍の心理誘導術なんでありますが、」", "忍", 1467400, (byte)2];
        yield return ["「…鬼というよりは忍だな」", "忍", 1467400, (byte)2];
        // An honorific still hands 忍 to the JMnedict name entry
        yield return ["忍さんがそんなリクエストをなさったのも納得だ", "忍", 5584588, (byte)0];

        // ませ/ません/ました attach to a verb 連用形, so the polite forms of ござる stay that verb
        // (1270350) — the bare masu-stem entry ござい (2870810) cannot carry a verbal inflection
        yield return ["まさか、滅相も御座いません", "御座いません", 1270350, (byte)0];
        yield return ["なにも、何も御座いません、王よ", "御座いません", 1270350, (byte)0];
        yield return ["面目次第もございません", "ございません", 1270350, (byte)3];
        yield return ["ありがとう、ございました", "ございました", 1270350, (byte)3];

        // A colloquial small-vowel stretch keeps the token off its own surface, so the entry is only
        // reachable through Sudachi's kanji normalised form and lands on the 一寸 form instead of ちょっと
        yield return ["ちょっとぉ、聞いてる?", "ちょっと", 1163940, (byte)2];
        yield return ["そんなぁ", "そんな", 1007130, (byte)0];
        // Attested small-vowel surfaces are lexical and must survive the collapse
        yield return ["すげぇ、こんなの初めて見た", "すげぇ", 2722660, (byte)1];

        // A kana surface reaching its entry through Sudachi's kanji NormalizedForm enumerates only the
        // kanji form, so the ReadingIndex must be remapped to the entry's kana form (此処 → ここ)
        yield return ["こっ", "こっ", 1288810, (byte)5];

        // Katakana ン between two nouns is the colloquial の particle (2139720), not the katakana-written
        // n-pref ン "some" (2759530) whose script-exact form otherwise evicts every hiragana-only entry
        yield return ["「部屋ン中で、いったい何が…。！」", "ン", 2139720, (byte)0];
        yield return ["「とりあえず、ざっと家ン中みさしてもらっていいか？」", "ン", 2139720, (byte)0];

        // Sentence-final 出来た is the past of 出来る, not the exp/adj-f idiom 出来た "of fine character"
        // (2870991) whose secondary int sense would otherwise trigger the interjection override
        yield return ["今の姿だからこそ出来た", "出来た", 1340450, (byte)0];
        yield return ["ようやく完成品が出来た", "出来た", 1340450, (byte)0];

        // 来た/きた is the past of 来る, not the pure int 2871870 "it's here!; finally!" — a tense-marked
        // form is a proposition, so an interjection with no frequency evidence must not claim it
        yield return ["その夜は、予感もなしに、突然来た。", "来た", 1547720, (byte)0];
        yield return ["うちに初めて来た白乃は、当時の私の腰ほどの背丈だった。", "来た", 1547720, (byte)0];
        yield return ["「あ、カナ子来た」", "来た", 1547720, (byte)0];
        yield return ["と数メートル手前から手を振ってあいさつすると、「やーっときた」", "きた", 1547720, (byte)2];

        // ご split off a ご+noun compound by resegmentation is the honorific prefix 御 (1270190),
        // never the numeral 五 (1268060): a prefix-tagged token must not be re-resolved as a verb stem
        yield return ["…ご都合のつく日ですか？", "ご", 1270190, (byte)1];
        yield return ["『男性のみのご利用は、ご遠慮させていただいております』", "ご", 1270190, (byte)1];
        yield return ["といってもあなた様ならすでにご承知なのでしょうけど。", "ご", 1270190, (byte)1];

        // A noun-tagged 回し right after a bare 連用形 (V1+V2) or inside an unknown compound (逆回し) is
        // 回す's stem (1199350), not the sumo belt 回し (1199340), which still wins as a free noun.
        yield return ["わしを呼び回しに来る前に、お前さんが血止めをしておいたかね", "回し", 1199350, (byte)0];
        yield return ["ちょうど逆回しみたいな感じで俺たちは戻ってきた。", "回し", 1199350, (byte)0];
        yield return ["力士が回しを締め直した。", "回し", 1199340, (byte)0];

        yield return ["「じゃあ、次はウチの番ってことでいいよね」", "番", 2022640, (byte)0]; // ばん "turn", not 番う
        yield return ["断線した部分がショートして火災の原因になったり", "ショートして", 1062300, (byte)0]; // short circuit, not 証として
        yield return ["校庭に結構人が居るし", "結構", 1254760, (byte)0];
        yield return ["平素より当薬局をご利用いただき", "薬局", 1538200, (byte)0];
        yield return ["よーしちびっこども", "ちびっこ", 2095120, (byte)3];
        yield return ["とんでもなく盛り上がっております", "とんでもなく", 1008790, (byte)2];
        yield return ["これは心ばかりだが…", "心ばかり", 1793680, (byte)0];
        // 張り: noun "tension" without a noun host, 張る's stem before ます, suffix after a noun
        yield return ["張りのある、見るからにおいしそうな雅の胸。", "張り", 1427760, (byte)0];
        yield return ["護を心配しているらしく、声に少し張りがない。", "張り", 1427760, (byte)0];
        yield return ["「…次は結界張りますよ」", "張ります", 1427900, (byte)0];
        yield return ["壁一面が鏡張りの部屋だった。", "張り", 1983280, (byte)0];
        yield return ["「どういう意地の張り方なの、それは？」", "方", 1516925, (byte)0]; // かた after a verb stem, not ほう
        // Kana うら in a noun slot is 裏, not the archaic pronoun
        yield return ["そして、舞台のうらでは、駅長さんと荷物係さんたちが待っていました。", "うら", 1550190, (byte)1];
        // あいた before a noun/まま is 開く's past; standalone it is "ouch"
        yield return ["キキは大きな声をはりあげて、あいたままだった列車の扉から飛びだしました。", "あいた", 1586270, (byte)3];
        yield return ["「あいたっ！」", "あいた", 2857418, (byte)2];
        // Bare や: Sudachi's 形状詞 is kana 嫌 (やだ), its 助動詞 the Kansai copula
        yield return ["「やだな、仕返しなんてしないよ。」", "や", 1587610, (byte)3];
        yield return ["連絡先を聞きにきたんやけど、本人が学校におった", "や", 2028960, (byte)0];
        // Hiragana つば follows katakana ツバ: 鍔 near 帽子, 唾 otherwise
        yield return ["彼女は帽子のつばを持ち上げた。", "つば", 1433790, (byte)2];
        yield return ["ごくりと、つばを飲み込む。", "つば", 1408410, (byte)1];
        // The user-dic やしない must not turn バレる's stem into a place name
        yield return ["授業中なら教師が見回りでもしない限りは、そうバレやしない穴場だ。", "バレ", 1010350, (byte)1];
        // Kana さらう: 攫う by default, 浚う with a dredging object, 復習う when going over memory/information
        yield return ["猫をさらうよお！", "さらう", 1593870, (byte)3];
        yield return ["子供がさらわれた。", "さらわれた", 1593870, (byte)3];
        yield return ["彼女は話題をさらった。", "さらった", 1593870, (byte)3];
        yield return ["川底をさらう作業。", "さらう", 1593865, (byte)2];
        yield return ["その前に、今まで手に入れた情報をさらっておこう。", "さらっておこう", 1500810, (byte)2];

        // ヤード after a numeral is the unit; elsewhere the working-area entry
        yield return ["百ヤード先にある。", "ヤード", 1136260, (byte)1];
        yield return ["５０ヤード走った", "ヤード", 1136260, (byte)1];
        yield return ["ヤードで待ってる。", "ヤード", 2873071, (byte)0];

        yield return ["で…でもさこれは決まりなんだよ。", "でも", 1008460, (byte)0];

        // Godan 癒り (なおり) is 治る, never the ichidan archaic 癒る (いる)
        yield return ["こんどこそは、癒りきるまで、充分に療養せい。", "癒り", 1599400, (byte)0];

        // Sudachi lemmatises these passives as their own verb; they stay whole and reach the godan base
        yield return ["ふたりで電車に揺られ、隣町までやってくる。", "揺られ", 1584980, (byte)0];
        yield return ["どれぐらい電車に揺られていただろうか。", "揺られていた", 1584980, (byte)0];
        yield return ["まゆりは魅入られたように、ゆっくりと右手を空へと伸ばした。", "魅入られた", 1846980, (byte)0];
        yield return ["以前からオレたちの間じゃ脱出計画が練られていたんだ。", "練られていた", 1559140, (byte)0];
        yield return ["盗られたものを一々云え。", "盗られた", 1922860, (byte)0];

        // な-adjectives whose entry is also a する-verb must not lose their entry to the verb-class check
        yield return ["適任ではないとの判断に至るに十分な材料だ", "十分な", 1335080, (byte)0];
        yield return ["一、二年だけでも相当な人数だからさ", "相当な", 1401240, (byte)0];
        yield return ["「無理なこと言うなよっ！」", "無理な", 1530970, (byte)0];
        yield return ["「暇な奴は手伝ってくれ」", "暇な", 1577280, (byte)0];
        yield return ["服装も性別もてんでバラバラなチームが頭を下げ合う。", "バラバラな", 1010320, (byte)1];
        yield return ["紅莉栖と、こんな密接な関係になることもなかった。", "密接な", 1528290, (byte)0];
        yield return ["「…贅沢すぎるだろ」", "贅沢すぎる", 1573150, (byte)0];
        yield return ["「確認すりゃいいってもんじゃねぇだろ…」", "確認す", 1205900, (byte)0];

        // ら抜き and colloquial imperatives of ichidan verbs read as godan imperatives; that is no class evidence
        yield return ["「お昼ご飯はお粥しか食べれなくなってもいいんならね」", "食べれなく", 1358280, (byte)0];
        yield return ["「もう起きれ！」", "起きれ", 1223640, (byte)0];
        // Yodan 候う inflects like godan, so godan evidence keeps it
        yield return ["寒厨何の珍味も無之候えども、せめてはトチメンボーでもと只今より心掛居候。", "候え", 2870777, (byte)3];

        // Colloquial volitional and stretched imperative keep their verb
        yield return ["「今度みっちり教えてあげるからさ、頑張ろ」", "頑張ろ", 1217700, (byte)0];
        yield return ["「朋也くん、帰ろ」", "帰ろ", 1221270, (byte)0];
        yield return ["「わーわー！　やめろー！」", "やめろー", 1310680, (byte)3];
        yield return ["「くわーっ、相変わらず混んでやがんな…」", "やがん", 1012740, (byte)0];

        yield return ["「すいませんっ…勘弁してくださいっ…」", "すいません", 1985560, (byte)0];
        yield return ["「おはようございますっ。昨日はすいませんでしたっ」", "すいません", 1985560, (byte)0];
        // A renyokei noun before って is not the imperative of a godan す verb (待ち合わす)
        yield return ["もしかして待ち合わせって女の子じゃあ", "待ち合わせ", 1410510, (byte)0];
        // Imperative 来い keeps quotative って separate and stays the verb 来る (くる), not 来る (きたる)
        yield return ["「いいから来いって」", "来い", 1547720, (byte)0];
        // Kanji prefix + inflected verb is the prefixed verb (相 + 次い → 相次ぐ), not surname 相次 + stray い
        yield return ["母も姉もめっきり仕事が減り、予約の取り消しも相次いだ。", "相次いだ", 1400980, (byte)0];
        yield return ["戦闘で死亡するもの、伝染病で亡くなるもの、疲労で脱落したもの、自らの意思で脱走したものなどが相次いだのだ。", "相次いだ", 1400980, (byte)0];
        // Standalone じゃが is the archaic conjunction (like だが), not the potato abbreviation
        yield return ["じゃが、気をつけるのじゃぞ。", "じゃが", 2856812, (byte)0];
        yield return ["「蒸留窯と錬金窯がポーション精製に必須な理由じゃが────」", "じゃが", 2856812, (byte)0];
        yield return ["じゃが、その答えは君が、まだ世界を全く知らないから。", "じゃが", 2856812, (byte)0];
        yield return ["じゃが光の神官達が使うものとは違うわい。", "じゃが", 2856812, (byte)0];
        // Pronoun オラ is 俺 (おら), not the Spanish greeting hola
        yield return ["オラの人生、最悪の日。", "オラ", 2080360, (byte)3];
        yield return ["オラたちは…", "オラ", 2080360, (byte)3];
        yield return ["オラドラゴンボール…", "オラ", 2080360, (byte)3];
        yield return ["「オラを種馬として使うなら億はくだらねぇよ？」", "オラ", 2080360, (byte)3];

        // Quotative re-cut しな|いっ|て → しない keeps the する lemma, so the kana reading of 市内 never wins
        yield return ["俺は彼女にしかプレゼントしないって心に決めてるから。", "しない", 1157170, (byte)1];
        yield return ["退屈しないって、こういうこと。", "しない", 1157170, (byte)1];
        yield return ["「なのに返事をしないって、絶対に変だろうが」", "しない", 1157170, (byte)1];
        // Nはないって is は + ない, not archaic はなる (離る)
        yield return ["俺を突き放すために、あんなこと言ってるのか、ホントに自分に非はないって、思ってるのか。", "ない", 1529520, (byte)1];
        // A collocating noun picks the kana verb homograph: 手/首をふる 振る, 風がふく 吹く, 下をむく 向く, 電話をかける 掛ける
        yield return ["あした大川の橋の上で手をふります。", "ふります", 1361330, (byte)1];
        yield return ["キキは首をふると、紙切れを中にしまい、上からそっと手でおさえました。", "ふる", 1361330, (byte)1];
        yield return ["手をふって笑いあいながらいいました。", "ふって", 1361330, (byte)1];
        yield return ["「この一年、風がふく日に鈴の音がきこえると、あなたを思い出していたのよ」", "ふく", 1370760, (byte)1];
        yield return ["お客さんたちは、そういわれると、さわいだらわるいような気がして、そっと下をむきました", "むきました", 1277080, (byte)1];
        yield return ["あぁ、やっとメアリが電話かけてくれた", "かけてくれた", 1207610, (byte)2];
        // Kana いける read by Sudachi as 行く's potential is 行ける "to be good", not 生ける; its imperative stays 行く
        yield return ["意外といけます。", "いけます", 1631370, (byte)1];
        yield return ["いけそうな気がしてきた。", "いけそう", 1631370, (byte)1];
        yield return ["早く学校へいけよ。", "いけよ", 1578850, (byte)0];
        yield return ["いけ、ブリガロン。", "いけ", 1578850, (byte)0];
        // Kana ふう after a predicate is 風 "manner", never 封
        yield return ["だが美九は、そんな琴里と士道の様子に気づくふうもなく、話を続けた。", "ふう", 1499730, (byte)1];
        // Clause-initial フウ before a pause is the sigh, not the sweetgum tree
        yield return ["フウ、よかった。", "フウ", 2828104, (byte)0];
        // Kana へんな is 変な; the negating へん follows a verb stem
        yield return ["じつはだんだんこの日が近づくにつれ、キキは、うれしいのにこわいという、へんな気持がしているのです。", "へんな", 1510640, (byte)2];
        // Kana おごる is 奢る "to treat", not 驕る
        yield return ["今度、ラーメンおごるよ。", "おごる", 1565940, (byte)1];
        yield return ["何かおごってあげよう。", "おごってあげよう", 1565940, (byte)1];
        // Kana ほこり is 埃 "dust"; 誇り is written in kanji
        yield return ["たたけば、ほこりが出るからだよ。", "ほこり", 1565750, (byte)1];
        yield return ["服についたほこりを払いながら、十兵衛が独りごちる。", "ほこり", 1565750, (byte)1];
        // 一分一秒 is いっぷん "one minute", not いちぶん "duty"
        yield return ["「とにかく一分一秒でも時間を稼いどいて！」", "一分", 1166290, (byte)1];
        // の割に / 割には is the expression 割に, not the noun 割 + に
        yield return ["男の割に手際がいいじゃないか。", "割に", 1606930, (byte)0];
        yield return ["経済的な事情からだろう、ホテルの規模の割には従業員の数は圧倒的に少ない。", "割に", 1606930, (byte)0];
        // After a verb stem 尽くし is the auxiliary 尽くす, not the noun suffix "all sorts of"
        yield return ["つけていたエネルギーをすべて燃やし尽くし、トラッシュしてしまうワザ。", "尽くし", 1370090, (byte)0];
        // Sudachi's expression 付いている must give its 付く back to a noun+付く verb
        yield return ["突然何をと思ったが、私の先程の発言に紐付いていることは分かった。", "紐付いている", 2849136, (byte)1];
        // A bare kanji in a name is not an i-adjective stem (孝|宏, not 宏い)
        yield return ["「わたしに孝宏って弟なんかいない！」", "孝宏", 5271840, (byte)0];
        // Emphatic stretching and a doubled first mora keep the underlying word (パワーアップ, ぐんと)
        yield return ["HPがググンと150までパワーアーップ!!", "パワーアーップ", 1103000, (byte)0];
        yield return ["HPがググンと150までパワーアーップ!!", "ググンと", 1631860, (byte)1];
        // Words written partly in kana (交ぜ書き) resolve to their kanji entry
        yield return ["むかい風ですか。", "むかい風", 1604770, (byte)1];
        yield return ["あの腹まきはどうしたのさ。", "腹まき", 1501150, (byte)0];
        // Hokkaido/Tohoku dialect あずましい (吾妻しい) and the arbour あずまや (東屋), not 東 + 敷く / や
        yield return ["あずましくねえべさ", "あずましくねえ", 2107400, (byte)1];
        yield return ["あずまや近くの一画。", "あずまや", 1447570, (byte)4];
        yield return ["おや、まあ、あさってなの、まだまだ先のことかと思ってたけど", "あさって", 1584640, (byte)1];
        yield return ["「信用して」と彼は言った。", "と", 1008490, (byte)0];
        yield return ["僕たちは放課後よくチェスをやった。", "やった", 1012980, (byte)2];
        yield return ["やった！2回続けて勝った。", "やった", 2016840, (byte)0];
        yield return ["彼女はその仕事を完全にやった。", "やった", 1012980, (byte)2];
        yield return ["こっちに来い！", "来い", 1547720, (byte)0];
        yield return ["来い！", "来い", 2742070, (byte)0];
        yield return ["あの赤い布は茶道具です。", "あの", 1000420, (byte)1];
        yield return ["あの、私、残念ですが失礼します。", "あの", 1000430, (byte)0];
        yield return ["何時ですか。", "何時", 1188770, (byte)0];
        yield return ["明日は何時に起きますか。", "何時", 1188770, (byte)0];
        yield return ["何時になったら帰れるの。", "何時", 1188760, (byte)0];
        yield return ["彼は金を払った。", "金", 1242590, (byte)0];
        yield return ["陸路ではそこへ行けない。", "行けない", 1578850, (byte)0];
        yield return ["来年君は何歳になりますか。", "君", 1247250, (byte)0];
        yield return ["田中君は上手にピアノを弾く。", "君", 1247260, (byte)0];
        yield return ["列車が私たちの側を通り過ぎた。", "側", 1403830, (byte)0];
        yield return ["反対側に渡った。", "反対側", 1480720, (byte)0];
        yield return ["彼女はピアノをひいた。", "ひいた", 1419370, (byte)1];
        yield return ["冗談はやめよう。", "やめよう", 1310680, (byte)3];
        yield return ["こんなん無理だ", "こんなん", 2839525, (byte)0];
        yield return ["素直になれない", "なれない", 1375610, (byte)2];
        yield return ["それは使えってこと", "使え", 1305990, (byte)0];
        yield return ["初めて来た方はこちら", "方", 1516925, (byte)0];
        yield return ["一緒にいこうよ", "いこう", 1578850, (byte)2];
        yield return ["〈身体強化〉", "身体", 2830705, (byte)0];
        yield return ["環境になれた", "なれた", 1212670, (byte)2];
        yield return ["やれって言われた", "やれ", 1012980, (byte)2];
        yield return ["俺がやるから、あんたはひっこんでろ。", "やる", 1012980, (byte)2];
        yield return ["なにやってるの。", "やってる", 1012980, (byte)2];
        yield return ["こんなもんでいいだろ。", "もん", 1502390, (byte)2];
        yield return ["俺もガキの頃よく回したもんだ。", "もん", 1502390, (byte)2];
        yield return ["突然呼び出してすみません。", "すみません", 1295060, (byte)1];
        yield return ["わずかに口を開きかけた時。", "かけた", 1207610, (byte)2];
        yield return ["会いたくて会いたくてたまらなかった。", "たまらなかった", 1211340, (byte)1];
        yield return ["なんてかいてあるの。", "かいてある", 1343950, (byte)1];
        yield return ["クスリが一番きくわ。", "きく", 1591100, (byte)2];
        yield return ["窓を締めきっていた。", "きっていた", 1384830, (byte)1];
        yield return ["そんな言葉をつかえるのに。", "つかえる", 1607180, (byte)2];
        yield return ["これ以上をかわすことなど出来ない。", "かわす", 1984880, (byte)2];
        yield return ["いや、そうじゃあまたあとでね。", "あと", 1269320, (byte)1];
        yield return ["寮に帰るたびに僕への伝言が増えた。", "たび", 1445150, (byte)1];
        yield return ["朝食をとりながら訊いてくる。", "とりながら", 2021030, (byte)1];
        yield return ["政近は髪をすくって耳に掛けた。", "すくって", 1226200, (byte)2];
        yield return ["二人ともヤメてよ。", "ヤメて", 1310680, (byte)3];
        yield return ["ええやん。", "やん", 2529530, (byte)0];
        yield return ["ちょっとのぞかせてもらうだけでいい。", "のぞかせてもらう", 1470840, (byte)4];
        yield return ["モデルをより高性能なものに変更したりする。", "より", 1013190, (byte)0];
        yield return ["どういう意味なんだ。", "なんだ", 2140410, (byte)1];
        yield return ["へえ、そうなんだ。", "なんだ", 2140410, (byte)1];
        yield return ["おまえはどうなんだ？", "なんだ", 2140410, (byte)1];
        yield return ["一体なんだ？", "なんだ", 2119750, (byte)1];
        yield return ["今度はなんだ？", "なんだ", 2119750, (byte)1];
        yield return ["なんだ！", "なんだ", 2119750, (byte)1];
        yield return ["どうすんだ？", "す", 1157170, (byte)1];
        yield return ["何すんだっ！", "す", 1157170, (byte)1];
        yield return ["用がすんだのなら帰れ。", "すんだ", 1295070, (byte)2];
        yield return ["大事にならずにすんだ。", "すんだ", 1295070, (byte)2];
        yield return ["お手柔らかに頼むアル。", "アル", 2835284, (byte)0];
        yield return ["それ以上近づくなアル！", "アル", 2835284, (byte)0];
        yield return ["だったらさぁ、食いながら帰ろうぜ。", "さぁ", 2029120, (byte)0];
        yield return ["夕飯サービスするからさあ。", "さあ", 2029120, (byte)0];
        yield return ["さぁ、行きましょう。", "さぁ", 1005110, (byte)2];
        yield return ["頼まれました。さあ、どうぞ。", "さあ", 1005110, (byte)0];
        yield return ["貴女のおかげで助かりました。", "貴女", 1223615, (byte)1];
        yield return ["それは貴女の意思ですか？", "貴女", 1223615, (byte)1];
        yield return ["また来るよ、じーさん。", "じーさん", 2231000, (byte)2];
        yield return ["カッセルじーさんの家に行こう。", "じーさん", 2231000, (byte)2];
        yield return ["おう、ねーちゃん、どこに行きたいんだい？", "ねーちゃん", 2190820, (byte)1];
        yield return ["ハイ、わかりました。", "ハイ", 1010080, (byte)0];
        yield return ["ハイ！", "ハイ", 1010080, (byte)0];
        yield return ["ハイ、どうぞ。", "ハイ", 1010080, (byte)0];
        yield return ["今日はちょっとハイな気分だ。", "ハイな", 1094900, (byte)0];
        yield return ["たしかガマの油売りというやつだ。", "ガマ", 1572180, (byte)10];
        yield return ["動物が居るオリの所へ行ってみよう。", "オリ", 1568410, (byte)1];
        yield return ["なんかヘンなニオイがする。", "ヘンな", 1510640, (byte)3];
        yield return ["ヘンな目で見られる。", "ヘンな", 1510640, (byte)3];
        yield return ["吉野さん家の牛丼が食べたい。", "家", 2858378, (byte)0];
        yield return ["お前ん家って金持ちだろ。", "家", 2858378, (byte)0];
        yield return ["早く家に帰りたい。", "家", 1191730, (byte)0];
        yield return ["ところで、キミは何でこんなところにいるんだ？", "キミ", 1247250, (byte)3];
        yield return ["闇に光る、金の瞳。", "金", 1242600, (byte)0];
        yield return ["美しい金の髪が揺れていた。", "金", 1242600, (byte)0];
        yield return ["金の問題で揉めている。", "金", 1242590, (byte)0];
        yield return ["あのような男が、なぜここに？", "あの", 1000420, (byte)1];
        yield return ["私もあのくらいできるよ。", "あの", 1000420, (byte)1];
        yield return ["あのまま海の底に沈んでいたら危なかった。", "あの", 1000420, (byte)1];
        yield return ["あのふざけた映像は何だ？", "あの", 1000420, (byte)1];
        yield return ["あのムカつくロボットを倒そう。", "あの", 1000420, (byte)1];
        yield return ["壁の陰に、あの男の人がいた。", "あの", 1000420, (byte)1];
        yield return ["あの、違うんです。", "あの", 1000430, (byte)0];
        yield return ["じゃあ、右の方のうさぎを捕まえるんですか？", "方", 1516930, (byte)0];
        yield return ["じゃあ、森の方か？", "方", 1516930, (byte)0];
        yield return ["ライは声がした方へ振り返った。", "方", 1516930, (byte)0];
        yield return ["細かい事は気にしない方が身の為だ。", "方", 1516930, (byte)0];
        yield return ["その方が早い。", "方", 1516930, (byte)0];
        yield return ["この方を紹介することができてうれしい。", "方", 1516925, (byte)0];
        yield return ["あなたはその方を知っていますか？", "方", 1516925, (byte)0];
        yield return ["貴女のような方が必要です。", "方", 1516925, (byte)0];
        yield return ["ファンの方もいるんです。", "方", 1516925, (byte)0];
        yield return ["あまりに奇想天外すぎて理解できない。", "あまりに", 1543890, (byte)1];
        yield return ["その差はあまりに大きい。", "あまりに", 1543890, (byte)1];
        yield return ["鎖はあまりにも細く、少年の力で切れた。", "あまりにも", 1543895, (byte)1];
        yield return ["恐怖のあまりに声も出ない。", "あまり", 1584930, (byte)3];
        yield return ["えーと、ハワイ旅行とか？", "えーと", 1001150, (byte)1];
        yield return ["えっと、その、さっきの話ですけど。", "えっと", 1001150, (byte)0];
        yield return ["さては逢い引きか？", "さては", 2008290, (byte)0];
        yield return ["この際、由羅さんにやらせてあげれば？", "この際", 1725370, (byte)0];
        yield return ["別にそんなこと考えたりしてませんから。", "してません", 1157170, (byte)1];
        yield return ["まだ何も食べてませんよ。", "食べてません", 1358280, (byte)0];
        yield return ["そんな話は聞いてません。", "聞いてません", 1591110, (byte)0];
        yield return ["いやだって、お前だって", "いや", 2857380, (byte)1];
        yield return ["クラウスさんって本当に強いの？", "さん", 1005340, (byte)0];
        yield return ["あらあら、大変", "あらあら", 2216220, (byte)0];
        yield return ["子供を可愛がった", "可愛がった", 1190730, (byte)0];
        yield return ["欲しがったおもちゃ", "欲しがった", 1611550, (byte)0];
        yield return ["話した方が早い", "方", 1516930, (byte)0];
        yield return ["「赤」や「青」を使う", "や", 2028960, (byte)0];
        yield return ["先生に𠮟られた", "叱られた", 1319580, (byte)0];
        yield return ["びくっとして顔を上げた", "して", 1157170, (byte)1];
        yield return ["身体が勝手に動く", "身体", 1409140, (byte)1];
        yield return ["もうやめてください", "やめてください", 1310680, (byte)3];
        yield return ["学校をやめる", "やめる", 1318950, (byte)3];
        yield return ["あれから２年たっても変わらない", "たって", 1251100, (byte)1];
        yield return ["〆切は明日だ", "〆切", 1594590, (byte)3];
        yield return ["金属的な音がした", "的", 1437260, (byte)0];
        yield return ["彼女が出むかえてくれた", "出むかえてくれた", 1338720, (byte)0];
        yield return ["急にその言葉が流れこんできた", "流れこんできた", 1552150, (byte)0];
        yield return ["思いがけない言葉だった", "思いがけない", 1610630, (byte)0];
        yield return ["現代において重要だ", "において", 1009550, (byte)2];
        yield return ["町には2万人がいる", "万", 1584460, (byte)0];
        yield return ["電車が駅についた。", "ついた", 1422970, (byte)1];
        yield return ["彼は要職についた。", "ついた", 1331530, (byte)2];
        yield return ["指についた血を拭いた。", "ついた", 1495740, (byte)2];
        yield return ["靴をはいて出かけた。", "はいて", 1607260, (byte)5];
        yield return ["彼は疑問を抱いた。", "抱いた", 1584090, (byte)0];
        yield return ["僕は彼女を幸せにすると言った。", "言った", 1587040, (byte)0];
        yield return ["この法律案が通らなかった場合において、おまえはどういう責任をとるのだ。", "において", 1009550, (byte)2];
        // A polite chain passes through the 連用形 but is not one, so the noun-adjacent infinitive penalty must not hand います to 忌む's short causative
        yield return ["「顧問、いますよね？」", "います", 1577980, (byte)1];
        // Colloquial いんだ is いいんだ, not the past of 忌む
        yield return ["「まあ、いんだけどさ。」", "い", 2820690, (byte)0];
        // と目する "regard as" stays the verb
        yield return ["彼を天才と目している。", "目している", 2017960, (byte)0];
        // ばっか after a predicate is colloquial ばかり, not 幕下
        yield return ["買ったばっかのスカートが台無しだよ！", "ばっか", 2857403, (byte)0];
        yield return ["ライブが終わったばっかで、気い抜けてるんかなあ。", "ばっか", 2857403, (byte)0];
        // かってに is 勝手に, never かつて
        yield return ["かってに入るな。", "かって", 1346190, (byte)1];
        // Colloquial って for っと after a mimetic (キューってなる = キューっとなる)
        yield return ["律くんを独占したくて悶々としたり、会えないと恋しくて胸がキューってなったり」", "キューって", 1003480, (byte)2];
        // Emphatic っ/ー respellings resolve to the plain entry
        yield return ["ぬっくぬくのコート!", "ぬっくぬく", 1599970, (byte)2];
        yield return ["「あたしの名前、ほんっとーうに、忘れちゃった？」", "ほんっとーうに", 1611580, (byte)2];
        yield return ["「昔っからうっとーしいヤツだったよなお前。", "うっとーしい", 1568430, (byte)1];
        // Shredded or respelled ざまあみろ
        yield return ["修行者B: 温家の屑め、ざまあみろってんだ!", "ざまあみろ", 2420000, (byte)2];
        yield return ["正直『ざまーみろ』って思ってる。", "ざまーみろ", 2420000, (byte)6];
        // Interjection やだ + ね, not 矢種
        yield return ["やだね年をとると悪知恵が働くようになって", "やだ", 2710010, (byte)0];
        // を + あされば is 漁る
        yield return ["目を皿のようにして女性誌やネットの情報をあされば、『気持ちよければ自然に声が出る』という意見がある一方で", "あされば", 1232970, (byte)1];
        // Noun + いなさそう is いる, not 去なす
        yield return ["彼氏いなさそうでうれしくなっちゃうよね。", "いなさそう", 1577980, (byte)1];
        // か|らっす is から + っす
        yield return ["「それはやっぱり、このバンドが素晴らしいからっす」", "っす", 2269410, (byte)0];
        yield return ["捜査に対するワシの意見だ。", "ワシ", 2015370, (byte)3];
        yield return ["ワシやタカなどの大きな鳥が飛んでいる。", "ワシ", 1562630, (byte)2];
        yield return ["ホラ、早く行くぞ。", "ホラ", 1011710, (byte)0];
        yield return ["ホラばかり吹く男だ。", "ホラ", 1805460, (byte)2];
        yield return ["ナイフが刺さっていたハズ。", "ハズ", 1476430, (byte)2];
        yield return ["これで勝てるハズ。", "ハズ", 1476430, (byte)2];
        yield return ["ハズかしい理想を語るな。", "ハズかしい", 1421630, (byte)6];
        yield return ["ハズかしくなるような理想だ。", "ハズかしく", 1421630, (byte)6];
        yield return ["莫大なカネを貸し付けた。", "カネ", 1242590, (byte)1];
        yield return ["教会のカネが鳴る。", "カネ", 1352030, (byte)1];
        yield return ["ヤツめ、逃げたな。", "ヤツめ", 2424410, (byte)1];
        yield return ["可愛いやつめ。", "やつめ", 2424410, (byte)1];
        yield return ["カネ儲けのためには何でもする。", "カネ儲け", 1243240, (byte)2];
        yield return ["いかにもカネ持ちだ。", "カネ持ち", 1242970, (byte)3];
        yield return ["やらせはせんぞ！", "せん", 2844926, (byte)0];
        yield return ["心配せんでも大丈夫だ。", "せん", 2844926, (byte)0];
        yield return ["無駄にはせんよ。", "せん", 2844926, (byte)0];
        yield return ["俺にくれよ。", "くれ", 1269130, (byte)1];
        yield return ["また電話くれよ。", "くれ", 1269130, (byte)1];
        yield return ["私のかわいい花嫁サン、こっちを向いて。", "サン", 1005340, (byte)0];
        yield return ["相変わらず物騒なお侍サンですねえ。", "サン", 1005340, (byte)0];
        yield return ["警察に報告したほうがいいのかな。", "かな", 1002940, (byte)0];
        yield return ["そんなことあるわけない。", "ある", 1296400, (byte)2];
        yield return ["方法はあるはずです。", "ある", 1296400, (byte)2];
        yield return ["ある男が事件を起こした。", "ある", 1586840, (byte)2];
        yield return ["ある場所へ向かったんだ。", "ある", 1586840, (byte)2];
        yield return ["いったいダレがやったんだ。", "ダレ", 1416830, (byte)1];
        yield return ["ムカシの写真かな。", "ムカシ", 1382370, (byte)1];
        yield return ["ちょっとゴカイしてるよ。", "ゴカイ", 1271310, (byte)1];
        yield return ["なんだそのタイドは。", "タイド", 1410780, (byte)1];
        yield return ["変なカンジだな。", "カンジ", 1212250, (byte)1];
        yield return ["お前は学生なんだろ？", "なん", 2425930, (byte)0];
        yield return ["馬鹿なんじゃないか。", "なん", 2425930, (byte)0];
        yield return ["一般人は知らねーはずなんだろ？", "なん", 2425930, (byte)0];
        yield return ["言うべきなんじゃないか。", "なん", 2425930, (byte)0];
        yield return ["これは誰なんだろう。", "なん", 2425930, (byte)0];
        yield return ["俺のせいなんでしょ。", "なん", 2425930, (byte)0];
        yield return ["そうなんじゃない？", "なん", 2425930, (byte)0];
        yield return ["お前もやる気なんやろ。", "なん", 2425930, (byte)0];
        yield return ["ここ、本当に東京都なんですか？", "なんです", 2683060, (byte)0];
        yield return ["あなたは何者なんですか？", "なんです", 2683060, (byte)0];
        yield return ["この人は誰なんですか？", "なんです", 2683060, (byte)0];
        yield return ["この人は天使なんでしょうか。", "なんでしょう", 2683060, (byte)0];
        yield return ["それはなんでしょう。", "なん", 2846738, (byte)1];
        yield return ["はい、なんでしょう。", "なん", 2846738, (byte)1];
        yield return ["なんだろう、これは。", "なん", 2846738, (byte)1];
        yield return ["これはなんですか？", "なん", 2846738, (byte)1];
        yield return ["名前なんだろう。", "なん", 2846738, (byte)1];
        yield return ["八雲さんはまだなんですよ。", "なんです", 2683060, (byte)0];
        yield return ["え、なんですって？", "なん", 2846738, (byte)1];
        yield return ["私は昔からこうなんです。", "なんです", 2683060, (byte)0];
        yield return ["私はあたしにとって命の恩人なんです。", "なんです", 2683060, (byte)0];
        yield return ["これなんですけど、どうしますか。", "なんです", 2683060, (byte)0];
        yield return ["凍えてしまいそうなんでしょう？", "なんでしょう", 2683060, (byte)0];
        yield return ["妹ってあんな感じなんだろうな。", "なん", 2425930, (byte)0];
        yield return ["それは当然のことなんだろう。", "なん", 2425930, (byte)0];
        yield return ["マニアにゃ堪らない一本だ。", "にゃ", 2264280, (byte)0];
        yield return ["おまえにゃ関係ねえだろ。", "にゃ", 2264280, (byte)0];
        yield return ["この性悪女め。", "め", 2089650, (byte)1];
        yield return ["ダルめ、許さん。", "め", 2089650, (byte)1];
        yield return ["て、てんめ〜っ！", "てんめ", 2076920, (byte)1];
        yield return ["ミシェルの先導のもと、上っていきました。", "もと", 2004390, (byte)2];
        yield return ["ここから私のもとから立ち去れ！", "もと", 2004390, (byte)2];
        yield return ["この鉄輪のもととなったのが物語だ。", "もと", 1260670, (byte)5];
        yield return ["判断するのは失敗のもとよ。", "もと", 1260670, (byte)5];
        yield return ["口は災いのもと、よ。", "もと", 1260670, (byte)5];
        yield return ["私はもと来た方へ急いだ。", "もと", 2219590, (byte)3];
        yield return ["経験値がなさ過ぎる。", "なさ", 1529520, (byte)1];
        yield return ["生活感のなさも同じだ。", "なさ", 1529520, (byte)1];
        yield return ["私はいたたまれなくなり、その場から離れた。", "いたたまれなく", 2015440, (byte)2];
        yield return ["ワシはどうにもいたたまれず、ロビーへやって来た。", "いたたまれず", 2015440, (byte)2];
        yield return ["この状況がいたたまれなさすぎる。", "いたたまれなさすぎる", 2015440, (byte)2];
        yield return ["物分かりいーじゃねーか。", "いー", 2820690, (byte)0];
        yield return ["なんでもいー。", "いー", 2820690, (byte)0];
        yield return ["黒くてカッコいーと思うんだよ。", "カッコいー", 1577490, (byte)5];
        yield return ["いー加減にしろ。", "いー加減", 1277440, (byte)0];
        yield return ["俺はうんざりしつつも、語り始めた。", "つつ", 1008120, (byte)0];
        yield return ["俺はそうつぶやきつつ、紅茶を飲んだ。", "つつ", 1008120, (byte)0];
        yield return ["部屋から見つかったんすよ！", "す", 2269410, (byte)1];
        yield return ["なんスか？", "ス", 2269410, (byte)1];
        yield return ["暇を持て余しておったんじゃが。", "じゃ", 2851029, (byte)0];
        yield return ["由羅さんちの方かな。", "ち", 2858378, (byte)1];
        yield return ["小さい頃、婆さんちに帰ると母がいた。", "ち", 2858378, (byte)1];
        yield return ["あいつんちのヒューマノイドだよ。", "んち", 2220300, (byte)2];
        yield return ["ムシした方がいーんじゃねーか！？", "ムシ", 1530020, (byte)1];
        yield return ["三名の客が来た。", "名", 2153790, (byte)0];
        yield return ["女性に名を尋ねる。", "名", 1531330, (byte)0];
        yield return ["死体が二体あった。", "体", 1409150, (byte)0];
        yield return ["体が重い。", "体", 1409140, (byte)0];
        yield return ["三話で終わる。", "話", 2100460, (byte)0];
        yield return ["百二十二歳の老人。", "歳", 1294940, (byte)0];
        yield return ["何本ある？", "何", 2846738, (byte)0];
        yield return ["何冊も読んだ。", "何", 2846738, (byte)0];
        yield return ["肋骨の何本かは折れた。", "何", 2846738, (byte)0];
        yield return ["何枚か撮った。", "何", 2846738, (byte)0];
        yield return ["何話してるの？", "何", 1577100, (byte)0];
        yield return ["二十人が集まった。", "二十", 1462000, (byte)1];
        yield return ["彼は二十だ。", "二十", 1600790, (byte)3];
        yield return ["数人の男がいた。", "数人", 1373090, (byte)0];
        yield return ["六月三十日に来た。", "三十日", 1300670, (byte)1];
        yield return ["八時五分に出た。", "五分", 2039350, (byte)1];
        yield return ["五分だけ待って。", "五分", 2039350, (byte)1];
        yield return ["カナンと五分に闘う。", "五分", 1268590, (byte)0];
        yield return ["三分で終わる。", "三分", 1814040, (byte)1];
        yield return ["あと二分だ。", "二分", 2219180, (byte)1];
        yield return ["国を二分した戦い。", "二分", 1463100, (byte)0];
        yield return ["この感情はきっと二分化される。", "二分", 1463100, (byte)0];
        yield return ["人家七千軒の宿駅である。", "軒", 2078590, (byte)0];
        yield return ["１９人目じゃない。", "目", 1604890, (byte)0];
        yield return ["一分でも早く。", "一分", 1166290, (byte)1];
        yield return ["武士の一分。", "一分", 1166270, (byte)0];
        yield return ["あと十分で着く。", "十分", 1335070, (byte)1];
        yield return ["もう十分だ。", "十分", 1335080, (byte)0];
        yield return ["一二名の隊長。", "一二", 1334890, (byte)2];
        yield return ["一二の三で跳べ。", "一二", 1727710, (byte)0];
        yield return ["一一時方向。", "一一", 1334470, (byte)2];
        yield return ["五十五分だ。", "五", 1268060, (byte)0];
        yield return ["ま、いいか。", "ま", 1012050, (byte)3];
        yield return ["まァ、いいか。", "まぁ", 1012050, (byte)2];
        // ハズい is はずい, not 筈
        yield return ["「…って、こういう言い方するとハズいけど」", "ハズい", 2092890, (byte)3];
        // Katakana honorifics after names and kinship words
        yield return ["「ほら、悠人、叶子おばあタンにご挨拶しなさい」", "タン", 2201000, (byte)0];
        yield return ["「おバアちゃん、ちいチャン自動車に乗りたいイ」", "チャン", 1007660, (byte)0];
        // モロ before a content word is the adverb もろ
        yield return ["「でも、妥協した瞬間にもうモロ好みの人が現れたってなると、悔しくない？」", "モロ", 2701220, (byte)1];
        // であります is its own polite expression
        yield return ["明日もまた、ことみにとって幸せな日でありますように", "であります", 2255600, (byte)0];
        yield return ["まったくやってられないよ", "やってられない", 2831142, (byte)0];
        // こった after an adjective is ことだ
        yield return ["そいつは殊勝なこったな…", "こった", 2106260, (byte)0];
        yield return ["ご苦労なこった。", "こった", 2106260, (byte)0];
        // A te-iru negative after a noun subject is 付く, not the "unlucky" expression
        yield return ["おまえ、上着に足跡ついてない", "ついてない", 1495740, (byte)2];
        // 次第に not after a noun or verb stem is the adverb, not 次第 + に
        yield return ["次第に暗くなってきた。", "次第に", 1316690, (byte)0];
        yield return ["空は次第に暗くなった。", "次第に", 1316690, (byte)0];
        yield return ["結果は準備次第にかかっている。", "次第", 1316680, (byte)0];
        // 諦めて is 諦める, not 馬手 (めて)
        yield return ["「間に合いそうになかったから、最初の授業諦めてゆっくり来た」", "諦めて", 1436730, (byte)0];
        // Katakana スカスカ is the mimetic, not a スカ fragment
        yield return ["妙にスカスカした気持ちになる。", "スカスカ", 2254740, (byte)0];
        // おくれ after a te-form or を is the request お呉れ, not 遅れ
        yield return ["待っておくれよ！", "おくれ", 2868242, (byte)1];
        yield return ["メニューは、言わないでおくれよ。", "おくれ", 2868242, (byte)1];
        yield return ["お兄ちゃんって言ってみておくれ。", "おくれ", 2868242, (byte)1];
        yield return ["「中に入っておくれ。」", "おくれ", 2868242, (byte)1];
        yield return ["読んでおくれ。", "おくれ", 2868242, (byte)1];
        yield return ["何も知らずに　おぬしを送りだしてしまった　　おろかな　わしを許しておくれ。", "おくれ", 2868242, (byte)1];
        yield return ["やめておくれ。", "おくれ", 2868242, (byte)1];
        yield return ["「小刀をおくれ」", "おくれ", 2868242, (byte)1];
        yield return ["水をおくれよ。", "おくれ", 2868242, (byte)1];
        yield return ["あぁ、気にしないでおくれ。", "おくれ", 2868242, (byte)1];
        yield return ["待っておくれってば。", "おくれ", 2868242, (byte)1];
        yield return ["見ておくれやす。", "おくれやす", 2868242, (byte)1];
        yield return ["さあさあ、急いでおくれ。", "おくれ", 2868242, (byte)1];
        yield return ["「頑張っておくれ、キャピュレット嬢。」", "おくれ", 2868242, (byte)1];
        yield return ["いわせておくれ。", "おくれ", 2868242, (byte)1];
        // Kana おっ- of 居る is humble おる, never 置く
        yield return ["そんなにもかがやいておった。", "おった", 1577985, (byte)1];
        yield return ["エリザのそうしきにも出ずに閉じこもってしまいおった。", "おった", 1577985, (byte)1];
        // te-form + くるって is 来る + quotative って, not 狂う
        yield return ["自分で弁当作ってくるって感じか？", "って", 2086960, (byte)0];
        // まい after a v5r expression (ではある)
        yield return ["泥棒にあったのではあるまいし。", "ではあるまい", 2098240, (byte)0];
        // Fused verb + Kansai で keeps its verb
        yield return ["そんなもん、ここにあるで。", "あるで", 1296400, (byte)2];
        // あるく after a te-form is 歩く, not a subsidiary ある
        yield return ["彼は町を出てあるく。", "あるく", 1514320, (byte)2];
        // おくれ elsewhere stays 遅れ / 遅れる
        yield return ["周回おくれ。", "おくれ", 1422020, (byte)2];
        yield return ["それは流行おくれ。", "おくれ", 1422020, (byte)2];
        yield return ["少しおくれを取った。", "おくれ", 1422020, (byte)2];
        yield return ["寝坊しておくれた。", "おくれた", 1589040, (byte)2];
        // Kana おくれる/おくる inflections never reach 置く through a dead-end stem
        yield return ["仕事がおくれている。", "おくれている", 1589040, (byte)2];
        yield return ["約束の時間におくれちゃうわ。", "おくれちゃう", 1589040, (byte)2];
        yield return ["荷物をおくっている。", "おくっている", 1402730, (byte)1];
        // 何やら|か|し is 何 + やらかす
        yield return ["あわあわ、めぐみんったら一体、何やらかしたの？", "やらかした", 2009980, (byte)1];
        yield return ["なにやらかしたの？", "やらかした", 2009980, (byte)1];
        yield return ["お前、また何やらかしてんの？", "やらかしてん", 2009980, (byte)1];
        // Kana でる with no nasal or g-row stem before it is 出る, not the contracted 〜でる
        yield return ["扉を開けてでてきたのは彼だった", "でてきた", 1338240, (byte)1];
        yield return ["よだれがでそうだ", "でそう", 1338240, (byte)1];
        // 探し with no noun before it is the verb stem; after a noun it is the suffix
        yield return ["急ぎの用事なら探しにいったらどうだい", "探し", 1593670, (byte)0];
        yield return ["鈴羽の父親捜しは進展したのだろうか", "捜し", 2873300, (byte)1];
        yield return ["それもアリかも。", "アリ", 2150170, (byte)2];
        yield return ["このアリの勤勉さを学べ。", "アリ", 1225940, (byte)2];
        yield return ["反応ありですね。", "あり", 2150170, (byte)2];
        yield return ["こんなにもアリがいるじゃない。", "アリ", 1225940, (byte)2];
        yield return ["どうやら月派のようだ。", "月", 1255430, (byte)0];
        yield return ["土を作り、作物を植える。", "土", 1445270, (byte)0];
        yield return ["日時は１１日（土）だ。", "土", 2248580, (byte)0];
        yield return ["空ちゃんが来た。", "空", 5233732, (byte)0];
        yield return ["空が青い。", "空", 1245290, (byte)0];
        yield return ["寛ちゃん、おはよう。", "寛", 5188691, (byte)0];
        yield return ["船底のハッチは開かれた。", "ハッチ", 1095980, (byte)0];
        yield return ["春亮はふっと遠い目になった。", "ふっと", 1632500, (byte)0];
        yield return ["怪異は場所とセットなのです。", "セット", 1074600, (byte)0];
        yield return ["おはよー。", "おはよー", 1612820, (byte)3];
        yield return ["くそー、負けた。", "くそー", 2834429, (byte)2];
        yield return ["これといって怪しい所はない。", "これといって", 2176380, (byte)2];
        yield return ["ボクはこーゆーのが好き。", "こーゆー", 1004320, (byte)3];
        yield return ["こんなショーマンは他にいない。", "他", 1203260, (byte)0];
        yield return ["そんなことは他の者に頼め。", "他", 1203260, (byte)0];
        yield return ["他クラスの生徒が来た。", "他", 1949190, (byte)0];
        yield return ["奇病で他６人が軽傷を負った。", "他", 1203260, (byte)0];
        yield return ["九頭龍めがぁ。", "め", 2089650, (byte)1];
        yield return ["十神めもったいつけやがる。", "め", 2089650, (byte)1];
        yield return ["清河八郎めの宿所に入った。", "め", 2089650, (byte)1];
        yield return ["三人めの敵だ。", "め", 1604890, (byte)0];
        yield return ["この唐変木めですわ。", "め", 2089650, (byte)1];
        yield return ["この破れめから光が差す。", "破れめ", 1607020, (byte)1];
        yield return ["縫いめがほつれた。", "縫いめ", 1599960, (byte)0];
        yield return ["ゲームかってもらった。", "かってもらった", 1473740, (byte)1];
        yield return ["オートだかってに進んでいくから。", "かってに", 1346200, (byte)1];
        yield return ["電話をくれた方が来ました。", "方", 1516925, (byte)0];
        yield return ["担当した方がお見えです。", "方", 1516925, (byte)0];
        yield return ["亡くなった方が書いたものだ。", "方", 1516925, (byte)0];
        yield return ["言ってくれた方が楽だ。", "方", 1516930, (byte)0];
        yield return ["それを優に超えてるだろう。", "優に", 1539060, (byte)0];
        yield return ["運転の得意な方を捜しています。", "方", 1516925, (byte)0];
        yield return ["それは得意な方だ。", "方", 1516930, (byte)0];
        yield return ["苦手という方が正しく思える。", "方", 1516930, (byte)0];
        yield return ["あいや、違うんです。", "いや", 2857380, (byte)1];
        yield return ["桐生様という方がロビーでお待ちです。", "方", 1516925, (byte)0];
        yield return ["この猿めああもう我慢できん。", "め", 2089650, (byte)1];
        yield return ["それ、俺スか？", "ス", 2269410, (byte)1];
        yield return ["執念ぶけえこった。", "こった", 2106260, (byte)0];
        yield return ["病院なんかいてもなんにもならないもん。", "もん", 2780660, (byte)1];
        yield return ["ああ見えていい人だ。", "ああ", 2085080, (byte)0];
        yield return ["ああ、やっぱり。", "ああ", 1565440, (byte)7];
        yield return ["大丈夫かね？", "かね", 2085890, (byte)0];
        yield return ["どうですかね", "かね", 2085890, (byte)0];
        yield return ["そう言うかね？", "かね", 2085890, (byte)0];
        yield return ["お金がかかるんですかねぇ", "かねぇ", 2085890, (byte)0];
        yield return ["なんだかね、疲れたよ", "なんだか", 1188350, (byte)1];
        yield return ["「いいや、違う」", "いいや", 2857379, (byte)0];
        yield return ["もうどのくらいたったかのう", "たった", 1251100, (byte)1];
        yield return ["え？\n（男性）ああ！\n恋人さんですか", "ああ", 1565440, (byte)7];
        yield return ["なんか\nおう\nたまに", "おう", 2711110, (byte)1];
        yield return ["うわ 何これ", "うわ", 2061250, (byte)0];
        yield return ["何だ？ あいつは\nああ 今日も やっている", "ああ", 1565440, (byte)7];
        yield return ["昨日……ああ。あれね", "ああ", 1565440, (byte)7];
        yield return ["そうか… おお！\n大丈夫か", "おお", 2711110, (byte)0];
        yield return ["食べて…ああいうのが好き", "ああいう", 2085090, (byte)1];
        yield return ["ありがとぉ。", "ありがとぉ", 1586820, (byte)3];
        yield return ["三人とも優秀だ。", "とも", 1578040, (byte)1];
        yield return ["全員とも優秀だ。", "とも", 1578040, (byte)1];
        yield return ["せずともよい。", "とも", 1632180, (byte)0];
        yield return ["そのうち２人が来た。", "うち", 1457730, (byte)6];
        yield return ["避ける間もなく倒れた。", "間", 1215240, (byte)0];
        yield return ["フェミニストなんで。", "なんで", 2827864, (byte)1];
        yield return ["週末なんで、混むよ。", "なんで", 2827864, (byte)1];
        yield return ["仕事中みたいなんでほっておく。", "なんで", 2827864, (byte)1];
        yield return ["お前なんで？", "なんで", 1611020, (byte)1];
        yield return ["そもそもなんで、あなたが。", "なんで", 1611020, (byte)1];
        yield return ["何年かかってでもやる。", "かかって", 1207590, (byte)4];
        yield return ["静かにしな。", "し", 1157170, (byte)1];
        yield return ["(馬締) あっ 西岡さん。", "あっ", 2394370, null];
        yield return ["｟えっ 何？｠", "えっ", 2194050, null];
        yield return ["ああ それと 明日は休みだ。", "それと", 2396190, (byte)1];
    }

    public static IEnumerable<object[]> FormSelectionShouldNotMatchCases()
    {
        // Loanword fragments must not attest through a kana reading of a kanji word (安否 あんぶ, 兵務 へいむ)
        yield return ["「このアンブロシアはこちらの世界の人間にあわせて調整はされているけれど」", "アンブ"];
        yield return ["「エルフヘイムの住人がそう言うのであれば」", "ヘイム"];
        // Fragment-only kana forms: laughs (禹歩 うほ), the playful おっはよー (尾 お)
        yield return ["「うほー、肉うめー！」", "うほー"];
        yield return ["「おっはよー、雷火、國崎、マリアっち」", "お"];
        // A hiragana compound tail before って is no mimetic (言いがかり, ですか), so カリッと/すかっと must not appear
        yield return ["つまり言いがかりってことだ", "かりって"];
        yield return ["千円 増えてるじゃないですかって突っ込むとこ", "すかって"];
        // Lookups fold っ, so からっ|すか must not rejoin as カラス科
        yield return ["窓からっすかっ", "からっすか"];

        // Kana surface ざと should not match kanji 里 — ざと is not a valid standalone reading
        yield return ["次第に周りからざわざと声が聞こえてくる。", "ざと"];

        // あん in moans/exclamations should not match 案 (1154770)
        yield return ["んぅっ、あん、あぁっ", "あん"];
        yield return ["ミレーニアさんあんやだぁふぐぐぐぐぐ…。", "あん"];

        // Fullwidth-Latin ＭＡＯ must not match the kanji word 苧 "ramie" through its reading まお.
        yield return ["ＭＡＯ阻害剤について", "ＭＡＯ"];

        // Positive 資格がある must not match as a combined compound at all (no JMDict entry exists).
        yield return ["お前はまだ継承者としての資格がある", "資格がある"];

        // いるか (dolphin) should not appear when か is embedded question particle
        yield return ["どうしてこんな所にいるかというと、それはまあ、ちょっとした話…。", "いるか"];

        // うん+ま (filler speech) must not merge into ウンマ (JMnedict organization)
        yield return ["「うんま、気にしなさんな」", "うんま"];
        yield return ["「ああ、うんまあそんな所だな。」", "うんま"];
        // katakana exclamations must not resolve to 遺影 through the いえい reading key
        yield return ["「なんちゃってイエーイ」", "イエーイ"];
        yield return ["レイの体が上下に赤く弾けて消えて、「イエイ！」", "イエイ"];
        // hiragana onomatopoeia must not match the name ヒューン or mutate into 庇陰
        yield return ["どひゅーんと、私を置き去りにして雪さんはヴァレリア様と共にこの場から逃れた。", "ひゅーん"];

        // 挿入る must not fuse into a single verb token (挿入 is a する-verb, る is no conjugation)
        yield return ["彼女の中に挿入る", "挿入る"];

        // The stem of 揺られる must never surface as the noun 揺 (ゆり)
        yield return ["電車に揺られて、目的地の駅に着く。", "揺"];

        // Rare words must not swallow a particle (の|はそう|いう) or an honorific (南|さん as 南する)
        yield return ["「消えるってのはそういうことか」", "はそう"];
        yield return ["ないって、じゃあ幸せなことが南さんにはないってこと？", "南さん"];
        // Single kanji that only ever resolve as misparses: 癒 as archaic 癒る, 離 as the I Ching trigram
        yield return ["「お母上、すぐに癒者がきます。」", "癒"];
        yield return ["離せっちゅうとんのがわからへんのか！", "離"];
        // げっ inside あげっから is the verb stem, not the interjection
        yield return ["しょうがねー、券あげっからさ。", "げっ"];
    }

    [Theory]
    [MemberData(nameof(FormSelectionCases))]
    public async Task FormSelectionTest(string input, string expectedOriginalText, int expectedWordId, byte expectedReadingIndex)
    {
        var results = await Parse(input);

        var match = results.FirstOrDefault(w => w.OriginalText == expectedOriginalText);
        match.Should().NotBeNull($"expected token '{expectedOriginalText}' in parse results for '{input}'");
        match!.WordId.Should().Be(expectedWordId, $"WordId for '{expectedOriginalText}'");
        match.ReadingIndex.Should().Be(expectedReadingIndex, $"ReadingIndex for '{expectedOriginalText}'");
    }

    [Theory]
    [MemberData(nameof(FormSelectionShouldNotMatchCases))]
    public async Task FormSelectionShouldNotMatchTest(string input, string tokenText)
    {
        var results = await Parse(input);

        var match = results.FirstOrDefault(w => w.OriginalText == tokenText);
        match.Should().BeNull($"token '{tokenText}' should not match any word in '{input}'");
    }

    [Theory]
    [InlineData("ひなたさんは何が気に食わないのか。", "ひなた")]
    [InlineData("美雨さんは何が気に食わないのか。", "美雨")]
    public async Task DeckNameResolvesToFormMatchingSurface(string input, string name)
    {
        var contextFactory = GetContextFactory();
        var entries = new List<DeckDictionaryEntry> { new() { Surface = name, EntryType = DeckDictionaryEntryType.Name } };
        var deck = await Jiten.Parser.Parser.ParseTextToDeck(contextFactory, input, predictDifficulty: false,
                                                             dictionaryEntries: entries);

        var match = deck.DeckWords.FirstOrDefault(w => w.OriginalText == name);
        match.Should().NotBeNull($"deck name '{name}' should resolve to a word");

        await using var context = await contextFactory.CreateDbContextAsync();
        var formText = await context.WordForms
                                    .Where(f => f.WordId == match!.WordId && f.ReadingIndex == match.ReadingIndex)
                                    .Select(f => f.Text)
                                    .FirstOrDefaultAsync();
        formText.Should().Be(name, $"ReadingIndex {match!.ReadingIndex} of word {match.WordId} should be the '{name}' form");
    }

    [Theory]
    [InlineData(new[] { "寄河景", "寄河", "景" }, new[] { "寄河", "景" })]
    [InlineData(new[] { "寄河景" }, new string[0])]
    [InlineData(new[] { "寄河景", "寄河" }, new string[0])]
    public async Task UnknownFullNameCountsAsItsListedParts(string[] surfaces, string[] expectedNames)
    {
        var contextFactory = GetContextFactory();
        var entries = surfaces.Select(s => new DeckDictionaryEntry { Surface = s, EntryType = DeckDictionaryEntryType.Name }).ToList();
        var deck = await Jiten.Parser.Parser.ParseTextToDeck(contextFactory, "寄河景がそう言った瞬間から、僕の余生が始まる。",
                                                             predictDifficulty: false, dictionaryEntries: entries);

        deck.DeckWords.Where(w => w.OriginalText is "寄河景" or "寄河" or "景")
            .Select(w => w.OriginalText)
            .Should().BeEquivalentTo(expectedNames);
        deck.DeckWords.Where(w => w.OriginalText is "寄河" or "景")
            .SelectMany(w => w.PartsOfSpeech)
            .Should().NotContain(p => p != PartOfSpeech.Name && p != PartOfSpeech.Unknown);
    }

    [Fact]
    public async Task DiscoveredNameIsCutTheSameWayInALaterPartialParse()
    {
        var contextFactory = GetContextFactory();
        static bool IsPiece(DeckWord w) => w.OriginalText is "霞" or "空";

        var filler = LongerThanTheModelMinimum();

        var discovered = new HashSet<string>();
        var fullText = filler
            + "霞空さんが来た。霞空様も頷いた。霞空嬢の声が響いた。霞空達は静かに立ち上がった。"
            + string.Concat(Enumerable.Repeat("霞空は笑った。霞空さんが頷いた。", 4));
        var full = await Jiten.Parser.Parser.ParseTextToDeck(contextFactory, fullText,
                                                             predictDifficulty: false, discoveredNames: discovered);
        discovered.Should().Contain("霞空");
        full.DeckWords.Any(IsPiece).Should().BeFalse("the name recurs enough to be discovered");
        full.DeckWords.Should().Contain(w => w.OriginalText == "さん", "honorific suffix must remain intact");
        full.DeckWords.Should().Contain(w => w.OriginalText == "様", "kanji honorific suffix must remain intact");
        full.DeckWords.Should().Contain(w => w.OriginalText == "達", "plural suffix must remain intact");

        var coinedDiscovered = new HashSet<string>();
        var coinedText = filler + string.Concat(Enumerable.Repeat("新しい機兵を修理した。あの機兵は壊れた。旧式の機兵を分解した。", 4));
        await Jiten.Parser.Parser.ParseTextToDeck(contextFactory, coinedText,
                                                  predictDifficulty: false, discoveredNames: coinedDiscovered);
        coinedDiscovered.Should().NotContain("機兵", "a coined non-name object term must not be discovered as a name");

        const string newSubdeck = "霞空は笑った。";
        var alone = await Jiten.Parser.Parser.ParseTextToDeck(contextFactory, newSubdeck, predictDifficulty: false);
        alone.DeckWords.Any(IsPiece).Should().BeTrue("one occurrence is below the discovery threshold");

        var entries = new List<DeckDictionaryEntry> { new() { Surface = "霞空", EntryType = DeckDictionaryEntryType.DiscoveredName } };
        var withParentEntries = await Jiten.Parser.Parser.ParseTextToDeck(contextFactory, newSubdeck, predictDifficulty: false,
                                                                          dictionaryEntries: entries);
        withParentEntries.DeckWords.Any(IsPiece).Should().BeFalse("the parent deck already knows the name");
    }

    private static string LongerThanTheModelMinimum()
    {
        const string sentence = "静かな朝の風が窓から吹き込み、机の上の古い時計がゆっくりと時を刻んでいた。";
        return string.Concat(Enumerable.Repeat(sentence, Jiten.Parser.NameDiscovery.NameDiscoveryRuntime.MinMlDiscoveryChars / sentence.Length + 1));
    }

    [Fact]
    public async Task ShortTextDiscoversOnlyNamesThatTakeAnHonorific()
    {
        var contextFactory = GetContextFactory();

        var withHonorific = new HashSet<string>();
        var deck = await Jiten.Parser.Parser.ParseTextToDeck(contextFactory, "霞空さんが来た。霞空さんは笑った。霞空は頷いた。",
                                                             predictDifficulty: false, discoveredNames: withHonorific);
        withHonorific.Should().Contain("霞空");
        deck.DeckWords.Should().NotContain(w => w.OriginalText == "霞" || w.OriginalText == "空");
        deck.DeckWords.Should().Contain(w => w.OriginalText == "さん");

        var withoutHonorific = new HashSet<string>();
        await Jiten.Parser.Parser.ParseTextToDeck(contextFactory, string.Concat(Enumerable.Repeat("霞空は笑った。", 6)),
                                                  predictDifficulty: false, discoveredNames: withoutHonorific);
        withoutHonorific.Should().BeEmpty("a span never seen with an honorific may be a coined term");
    }

    [Fact]
    public async Task StoredCommonWordNameKeepsItsLiteralUses()
    {
        var contextFactory = GetContextFactory();
        var entries = new List<DeckDictionaryEntry> { new() { Surface = "ミルク", EntryType = DeckDictionaryEntryType.DiscoveredName } };

        var deck = await Jiten.Parser.Parser.ParseTextToDeck(contextFactory, "ミルクは思わず声を上げた。彼は温かいミルクを飲んだ。",
                                                             predictDifficulty: false, dictionaryEntries: entries);

        deck.DeckWords.Should().Contain(w => w.OriginalText == "ミルク"
                                             && w.PartsOfSpeech.Any(p => p != PartOfSpeech.Name && p != PartOfSpeech.Unknown),
                                        "the milk someone drinks is still the word");
    }
}
