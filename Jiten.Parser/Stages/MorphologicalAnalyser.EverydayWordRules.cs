using Jiten.Core;
using Jiten.Core.Data;

namespace Jiten.Parser;

public partial class MorphologicalAnalyser
{
    private const int WellThenWordId = 2862112;
    private const int NaaniWordId = 2825972;
    private const int WakaruWordId = 1606560;

    private static readonly ContextCond NotInLineWithPredicate =
        new(PosAnyOf: [PartOfSpeech.Verb, PartOfSpeech.IAdjective, PartOfSpeech.Auxiliary], Negate: true);
    private static readonly ContextCond SentenceGoesOn =
        new(TextAnyOf: ["。", "！", "？", "!", "?", "…", "‥", "〜", "～", "ー", "」", "』", "あ", "ああ", "か", "と"], Negate: true);
    private static readonly ContextCond AskedOrShouted = new(TextAnyOf: ["？", "！", "?", "!"]);
    private static readonly TokenPattern KanaKanji =
        new(TextAnyOf: ["かんじ", "かんじー"], Pos: [PartOfSpeech.Noun, PartOfSpeech.CommonNoun]);
    private static readonly TokenTemplate KatakanaDesu =
        new("", DictForm: "です", NormalizedForm: "です", Pos: PartOfSpeech.Auxiliary, Pin: 1628500, PinReadingIndex: 0);
    private static readonly TokenTemplate KanjiCharacters = new("", Pin: 1213170, PinReadingIndex: 1);
    private static readonly TokenPattern[][] NandeeShapes =
    [
        [new(Text: "なん"), new(TextAnyOf: ["でぇ", "でえ"])],
        [new(Text: "なん"), new(Text: "で"), new(TextAnyOf: ["え", "ぇ"])],
    ];
    private static readonly TokenTemplate NandeeWhy =
        new("なんでぇ", DictForm: "なんで", NormalizedForm: "なんで", Pos: PartOfSpeech.Adverb, Reading: "ナンデエ", Pin: 1611020, PinReadingIndex: 1, Fresh: true);
    private static readonly TokenTemplate NandeeWhatTheHeck =
        new("なんでぇ", DictForm: "なんだ", NormalizedForm: "なんだ", Pos: PartOfSpeech.Interjection, Reading: "ナンデエ", Pin: 2119750, PinReadingIndex: 1, Fresh: true);

    private static IEnumerable<RewriteRule> EverydayWordRules() =>
    [
        JoinPair("sateto", "さて", "と", PartOfSpeech.Expression, "サテト", WellThenWordId, 0,
            next: new ContextCond(TextStartsWithAnyOf: ["言", "いう", "いっ", "思", "考え"], Negate: true)),

        new RewriteRule("naani", RewritePhase.Context, [new TokenPattern(Text: "なぁに")],
            [new TokenTemplate("", DictForm: "なあに", NormalizedForm: "なあに", Pin: NaaniWordId, PinReadingIndex: 0)]),

        new RewriteRule("jaa-sa", RewritePhase.Early,
            [new TokenPattern(Text: "じゃ"), new TokenPattern(Text: "あさ", Pos: [PartOfSpeech.Noun, PartOfSpeech.CommonNoun])],
            [Part("じゃあ", "じゃあ", PartOfSpeech.Conjunction, "ジャア", 1005900, 0), Part("さ", "さ", PartOfSpeech.Particle, "サ", 2029120, 0)],
            Next: new ContextCond(TextAnyOf: ["に", "は", "から", "まで", "が", "も", "の", "ご飯", "ごはん"], Negate: true)),

        new RewriteRule("nyaa-ni-wa", RewritePhase.Context,
            [new TokenPattern(Text: "にゃあ", Pos: [PartOfSpeech.Particle])],
            [NiWaContraction with { PinReadingIndex = 1 }],
            Prev: new ContextCond(PosAnyOf: [PartOfSpeech.Noun, PartOfSpeech.CommonNoun, PartOfSpeech.Pronoun, PartOfSpeech.Name, PartOfSpeech.Suffix, PartOfSpeech.NaAdjective]),
            Next: SentenceGoesOn),
        new RewriteRule("nyaa-ni-wa-nanka", RewritePhase.Context,
            [new TokenPattern(Text: "にゃあ", Pos: [PartOfSpeech.Particle])],
            [NiWaContraction with { PinReadingIndex = 1 }],
            Prev: new ContextCond(TextAnyOf: ["なんか", "だけ", "まで", "から"]), Next: SentenceGoesOn),

        new RewriteRule("waka-n-ne", RewritePhase.Early,
            [new TokenPattern(Text: "わか", Pos: [PartOfSpeech.PrenounAdjectival]), new TokenPattern(Text: "ん"), new TokenPattern(Text: "ね")],
            [new TokenTemplate("わかんね", DictForm: "わかる", NormalizedForm: "分かる", Pos: PartOfSpeech.Verb, Reading: "ワカンネ",
                Pin: WakaruWordId, PinReadingIndex: 4, HardPin: true, RecoverConjugations: true, ConjugationSurface: "わかんねえ", Fresh: true)]),
        new RewriteRule("waka-n-wakaru", RewritePhase.Early,
            [new TokenPattern(Text: "わか", Pos: [PartOfSpeech.PrenounAdjectival]), new TokenPattern(Text: "ん")],
            [new TokenTemplate("わかん", DictForm: "わかる", NormalizedForm: "分かる", Pos: PartOfSpeech.Verb, Reading: "ワカン",
                Pin: WakaruWordId, PinReadingIndex: 4, HardPin: true, Fresh: true)]),

        new RewriteRule("kamo-after-negative", RewritePhase.Early,
            [new TokenPattern(Text: "か", Pos: [PartOfSpeech.Particle]), new TokenPattern(Text: "も", Pos: [PartOfSpeech.Particle])],
            [Part("かも", "かも", PartOfSpeech.Particle, "カモ")],
            Prev: new ContextCond(TextAnyOf: ["ない"]), Next: new ContextCond(TextStartsWithAnyOf: ["しれ"])),

        .. AboutThisMuch("こん", 2148580, 4),
        .. AboutThisMuch("どん", 1009250, 3),
        JoinPair("kon-dake", "こん", "だけ", PartOfSpeech.Adverb, "コンダケ", 2839513, 0),
        new RewriteRule("an-kurai", RewritePhase.Context, [new TokenPattern(Text: "あん")],
            [new TokenTemplate("", DictForm: "あの", NormalizedForm: "あの", Pos: PartOfSpeech.PrenounAdjectival, Pin: 1000420, PinReadingIndex: 2)],
            Next: new ContextCond(TextAnyOf: ["くらい", "ぐらい", "くれえ", "ぐれえ"])),

        .. NandeeShapes.SelectMany((shape, k) => new[]
        {
            new RewriteRule($"nandee-why-{k}", RewritePhase.Early, shape, [NandeeWhy], Next: AskedOrShouted),
            new RewriteRule($"nandee-what-{k}", RewritePhase.Early, shape, [NandeeWhatTheHeck], Prev: AtBoundary),
        }),

        new RewriteRule("ni-chigai-nai", RewritePhase.Early,
            [new TokenPattern(Text: "にちがい")],
            [Part("に", "に", PartOfSpeech.Particle, "ニ"), Part("ちがい", "ちがい", PartOfSpeech.Noun, "チガイ")]),

        new RewriteRule("shigoto-in-pieces", RewritePhase.Early,
            [new TokenPattern(Text: "し", Pos: [PartOfSpeech.Conjunction]), new TokenPattern(Text: "ごと", Pos: [PartOfSpeech.Suffix])],
            [Part("しごと", "しごと", PartOfSpeech.Noun, "シゴト", 1304970, 1)],
            Prev: NotInLineWithPredicate),

        new RewriteRule("desu-katakana", RewritePhase.Context, [new TokenPattern(Text: "デス")], [KatakanaDesu],
            Prev: MidClause, Next: AtBoundary),

        new RewriteRule("kanji-characters-studied", RewritePhase.Context, [KanaKanji], [KanjiCharacters], Prev: AtBoundary,
            Window: new WindowCond(1, 2, TextAnyOf: ["へんかん", "れんしゅう", "べんきょう", "ドリル", "ひらがな", "カタカナ"])),
        new RewriteRule("kanji-characters-written", RewritePhase.Context, [KanaKanji], [KanjiCharacters], Prev: AtBoundary,
            Window: new WindowCond(1, 2, DictFormAnyOf:
                ["書く", "かく", "書ける", "かける", "読む", "よむ", "読める", "よめる", "覚える", "おぼえる",
                    "へんかんする", "れんしゅうする", "べんきょうする", "へんかん", "勉強する", "練習する", "変換する"])),
        new RewriteRule("kanji-feeling", RewritePhase.Context, [KanaKanji],
            [new TokenTemplate("", DictForm: "かんじ", NormalizedForm: "感じ", Pin: 1212250, PinReadingIndex: 1)]),
    ];

    private static IEnumerable<RewriteRule> AboutThisMuch(string head, int wordId, byte readingIndex) =>
        new[] { "くらい", "ぐらい", "くれえ", "くれぇ", "ぐれえ", "ぐれぇ" }.Select(tail =>
            JoinPair($"{head}-{tail}", head, tail, PartOfSpeech.Noun, JapaneseTextHelper.HiraganaToKatakana(head + tail), wordId, readingIndex));
}
