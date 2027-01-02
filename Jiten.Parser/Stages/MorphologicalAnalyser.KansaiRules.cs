using Jiten.Core.Data;

namespace Jiten.Parser;

public partial class MorphologicalAnalyser
{
    private const int AkanWordId = 1000230;

    private static readonly PartOfSpeech[] NegatingHenLookalikes =
        [PartOfSpeech.Noun, PartOfSpeech.CommonNoun, PartOfSpeech.Suffix, PartOfSpeech.Interjection, PartOfSpeech.NaAdjective, PartOfSpeech.Name];

    private static readonly TokenTemplate NenEmphasis =
        new("ねん", DictForm: "ねん", NormalizedForm: "ねん", Pos: PartOfSpeech.Particle,
            PosSection: PartOfSpeechSection.SentenceEndingParticle, Reading: "ネン", Pin: 2719560, Fresh: true);
    private static readonly TokenTemplate YanEmphasis =
        new("やん", DictForm: "やん", NormalizedForm: "やん", Pos: PartOfSpeech.Particle,
            PosSection: PartOfSpeechSection.SentenceEndingParticle, Reading: "ヤン", Pin: 2529530, Fresh: true);
    private static readonly TokenTemplate NegatingHen =
        new("へん", DictForm: "へん", NormalizedForm: "へん", Pos: PartOfSpeech.Auxiliary, Reading: "ヘン", Fresh: true);
    private static readonly TokenTemplate Akan =
        new("あかん", DictForm: "あかん", NormalizedForm: "あかん", Pos: PartOfSpeech.Expression, Reading: "アカン", Pin: AkanWordId, PinReadingIndex: 1, Fresh: true);
    private static readonly TokenTemplate Yanka =
        new("やんか", DictForm: "やんか", NormalizedForm: "やんか", Pos: PartOfSpeech.Particle, Reading: "ヤンカ", Pin: 2524260, Fresh: true);
    /// <summary>After these やん belongs to やんす, the verb やる or いやんなる (でやんす, やんない, やんなっちゃう).</summary>
    private static readonly ContextCond YanGoesOn =
        new(TextAnyOf: ["す", "すか", "し", "した", "っす", "だ", "ない", "なく", "なきゃ", "なくて", "の", "のか", "ねん", "なっ", "なる", "なった", "なっちゃう", "なっちゃっ", "なっちまう", "で", "でー", "でる", "でない"]);
    private static readonly ContextCond AfterTe = new(TextEndsWithAnyOf: ["て", "で"]);

    private static TokenTemplate Piece(string text, PartOfSpeech pos, string reading) =>
        new(text, DictForm: text, NormalizedForm: text, Pos: pos, Reading: reading, Fresh: true);

    private static IEnumerable<RewriteRule> KansaiRules() =>
    [
        .. AkanInPieces(),

        new RewriteRule("akan-no-good", RewritePhase.Context,
            [new TokenPattern(TextAnyOf: ["あかん", "あかんかった"])],
            [new TokenTemplate("", DictForm: "あかん", NormalizedForm: "あかん", Pos: PartOfSpeech.Expression, Pin: AkanWordId, PinReadingIndex: 1)],
            Window: new WindowCond(-2, -2, TextAnyOf: ["目", "らち", "埒", "ドア", "戸", "窓", "鍵", "蓋", "穴", "口"], Negate: true)),
        new RewriteRule("shi-na-akan", RewritePhase.Late,
            [new TokenPattern(TextAnyOf: ["し", "せ"])],
            [new TokenTemplate("", DictForm: "する", NormalizedForm: "為る", Pos: PartOfSpeech.Verb, Pin: 1157170, PinReadingIndex: 1, Fresh: true)],
            Next: new ContextCond(TextAnyOf: ["な"]), Window: new WindowCond(2, 2, TextAnyOf: ["あかん"])),

        new RewriteRule("yara-na-akan", RewritePhase.Late,
            [new TokenPattern(Text: "やら")],
            [new TokenTemplate("", DictForm: "やる", NormalizedForm: "やる", Pos: PartOfSpeech.Verb, Pin: 1012980, PinReadingIndex: 1, Fresh: true)],
            Next: new ContextCond(TextAnyOf: ["な"]), Window: new WindowCond(2, 2, TextAnyOf: ["あかん"])),
        TeFormBeforeHen("言うて", "言う"),
        TeFormBeforeHen("して", "する"),
        TeFormBeforeHen("決まって", "決まる"),
        TeFormBeforeHen("加えて", "加える"),
        TeFormBeforeHen("気に入って", "気に入る"),
        new RewriteRule("hen-alone", RewritePhase.Context,
            [new TokenPattern(Text: "へん", Pos: [PartOfSpeech.Auxiliary])], [new TokenTemplate("", Pin: 2222870)]),
        new RewriteRule("ee-toko-ya", RewritePhase.Early,
            [new TokenPattern(Text: "ええと"), new TokenPattern(Text: "こや")],
            [Piece("ええ", PartOfSpeech.IAdjective, "エエ") with { Pin = 1001140 }, Piece("とこ", PartOfSpeech.Noun, "トコ"), Piece("や", PartOfSpeech.Auxiliary, "ヤ")]),
        new RewriteRule("ee-toko", RewritePhase.Early,
            [new TokenPattern(Text: "ええと"), new TokenPattern(Text: "こ")],
            [Piece("ええ", PartOfSpeech.IAdjective, "エエ") with { Pin = 1001140 }, Piece("とこ", PartOfSpeech.Noun, "トコ")]),

        new RewriteRule("yanka-in-pieces", RewritePhase.Early,
            [new TokenPattern(Text: "や", Pos: [PartOfSpeech.Auxiliary, PartOfSpeech.Particle]), new TokenPattern(Text: "ん", Pos: [PartOfSpeech.Particle, PartOfSpeech.Auxiliary]), new TokenPattern(Text: "か")],
            [Yanka]),
        new RewriteRule("yan-ka", RewritePhase.Early,
            [new TokenPattern(Text: "やん"), new TokenPattern(Text: "か")], [Yanka]),
        new RewriteRule("yan-not-verb", RewritePhase.Early,
            [new TokenPattern(Text: "やん", Pos: [PartOfSpeech.Verb])], [YanEmphasis with { Text = "" }],
            Prev: new ContextCond(PosAnyOf: [PartOfSpeech.Verb, PartOfSpeech.IAdjective, PartOfSpeech.Auxiliary]),
            Next: YanGoesOn with { Negate = true }),
        new RewriteRule("yan-in-pieces", RewritePhase.Early,
            [new TokenPattern(Text: "や", Pos: [PartOfSpeech.Auxiliary, PartOfSpeech.Particle]), new TokenPattern(Text: "ん", Pos: [PartOfSpeech.Particle, PartOfSpeech.Auxiliary])],
            [YanEmphasis], Next: YanGoesOn with { Negate = true }),
        new RewriteRule("yan-na-in-pieces", RewritePhase.Early,
            [new TokenPattern(Text: "や", Pos: [PartOfSpeech.Auxiliary, PartOfSpeech.Particle]), new TokenPattern(Text: "んな")],
            [YanEmphasis, Piece("な", PartOfSpeech.Particle, "ナ")],
            Next: new ContextCond(TextStartsWithAnyOf: ["っちゃ", "っちま", "った", "さい", "る", "に"], Negate: true)),

        new RewriteRule("hen-nen-not-chronicle", RewritePhase.Early,
            [new TokenPattern(Text: "へんねん")], [NegatingHen, NenEmphasis], Prev: AfterTe),
        new RewriteRule("te-hen-negative", RewritePhase.Early,
            [new TokenPattern(Text: "へん", Pos: NegatingHenLookalikes)], [NegatingHen with { Text = "" }],
            Prev: AfterTe, Next: new ContextCond(TextAnyOf: ["な", "に", "だ", "です"], Negate: true)),
        new RewriteRule("te-hen-negative-na", RewritePhase.Early,
            [new TokenPattern(Text: "へんな")], [NegatingHen, Piece("な", PartOfSpeech.Particle, "ナ")],
            Prev: AfterTe, Next: new ContextCond(ClauseEnd: true)),

        new RewriteRule("te-n-nen-not-nature", RewritePhase.Early,
            [new TokenPattern(Text: "てんねん", Pos: [PartOfSpeech.Noun, PartOfSpeech.CommonNoun])],
            [Piece("てん", PartOfSpeech.Auxiliary, "テン"), NenEmphasis],
            Prev: new ContextCond(PosAnyOf: [PartOfSpeech.Verb, PartOfSpeech.Auxiliary]),
            Window: new WindowCond(-1, -1, TextEndsWithAnyOf: ["ちゅー", "ちゅう"], Negate: true)),
        new RewriteRule("ya-nen-not-year", RewritePhase.Early,
            [new TokenPattern(Text: "ねん", Pos: [PartOfSpeech.Noun, PartOfSpeech.CommonNoun])], [NenEmphasis with { Text = "" }],
            Prev: new ContextCond(TextEndsWithAnyOf: ["や", "ん", "い", "る", "う", "た"])),
        new RewriteRule("yane-n-not-roof", RewritePhase.Early,
            [new TokenPattern(Text: "やね"), new TokenPattern(Text: "ん")],
            [Piece("や", PartOfSpeech.Auxiliary, "ヤ"), NenEmphasis]),
        new RewriteRule("ne-nde", RewritePhase.Early,
            [new TokenPattern(Text: "ね"), new TokenPattern(Text: "んで")], [NenEmphasis, Piece("で", PartOfSpeech.Particle, "デ")]),
        new RewriteRule("ne-nte", RewritePhase.Early,
            [new TokenPattern(Text: "ね"), new TokenPattern(Text: "んて")], [NenEmphasis, Piece("て", PartOfSpeech.Particle, "テ")]),
        new RewriteRule("sun-ne-n", RewritePhase.Early,
            [new TokenPattern(Text: "すん"), new TokenPattern(Text: "ね"), new TokenPattern(Text: "ん")],
            [new TokenTemplate("すん", DictForm: "する", NormalizedForm: "為る", Pos: PartOfSpeech.Verb, Reading: "スン"), NenEmphasis]),
        new RewriteRule("chuu-nen-not-middle-age", RewritePhase.Early,
            [new TokenPattern(Text: "ちゅうねん")],
            [new TokenTemplate("ちゅう", DictForm: "ちゅう", NormalizedForm: "ちゅう", Pos: PartOfSpeech.Expression, Reading: "チュウ", Pin: 2757620, PinReadingIndex: 1, Fresh: true), NenEmphasis],
            Prev: new ContextCond(PosAnyOf: [PartOfSpeech.Verb, PartOfSpeech.IAdjective, PartOfSpeech.Auxiliary, PartOfSpeech.Expression, PartOfSpeech.Particle])),
        new RewriteRule("on-nen-not-grudge", RewritePhase.Early,
            [new TokenPattern(Text: "おん", Pos: [PartOfSpeech.Prefix]), new TokenPattern(Text: "ねん")],
            [new TokenTemplate("おん", DictForm: "おる", NormalizedForm: "居る", Pos: PartOfSpeech.Verb, Reading: "オン", Pin: 1577985, PinReadingIndex: 1, Fresh: true), NenEmphasis]),

        new RewriteRule("hayo-sentence-start", RewritePhase.Early,
            [new TokenPattern(Text: "は"), new TokenPattern(Text: "よ")], [Hayo], Prev: new ContextCond(ClauseBoundary: true)),
        new RewriteRule("hayo-before-verb", RewritePhase.Early,
            [new TokenPattern(Text: "は"), new TokenPattern(Text: "よ")], [Hayo],
            Next: new ContextCond(TextAnyOf: ["来い", "行か", "行こ", "行こう", "行け", "行", "せえ", "帰ろ", "帰れ", "寝ろ", "出ろ", "言え", "言わ"])),
        new RewriteRule("ikana-must-go", RewritePhase.Early,
            [new TokenPattern(Text: "行", Pos: [PartOfSpeech.Noun, PartOfSpeech.CommonNoun]), new TokenPattern(Text: "か"), new TokenPattern(Text: "な")],
            [new TokenTemplate("行か", DictForm: "行く", NormalizedForm: "行く", Pos: PartOfSpeech.Verb, Reading: "イカ", Pin: 1578850, PinReadingIndex: 0, Fresh: true),
             Piece("な", PartOfSpeech.Particle, "ナ")]),
        new RewriteRule("kate-even", RewritePhase.Early,
            [new TokenPattern(Text: "か"), new TokenPattern(Text: "て")],
            [new TokenTemplate("かて", DictForm: "かて", NormalizedForm: "かて", Pos: PartOfSpeech.Particle, Reading: "カテ", Pin: 2575950, Fresh: true)],
            Prev: new ContextCond(PosAnyOf: [PartOfSpeech.Noun, PartOfSpeech.CommonNoun, PartOfSpeech.Pronoun, PartOfSpeech.Name, PartOfSpeech.Suffix]),
            Window: new WindowCond(-1, -1, TextAnyOf: ["何", "なん", "なに", "せや"], Negate: true)),

        new RewriteRule("yattara-if-it-is", RewritePhase.Context,
            [new TokenPattern(Text: "やったら", DictFormAnyOf: ["や", "だ"])], [new TokenTemplate("", Pin: 2719550)],
            Next: new ContextCond(TextStartsWithAnyOf: ["いい", "良い", "よい", "ええ"], Negate: true)),
        new RewriteRule("n-yattara-if-it-is", RewritePhase.Context,
            [new TokenPattern(Text: "やったら")], [new TokenTemplate("", Pin: 2719550)],
            Prev: new ContextCond(TextAnyOf: ["ん", "なん", "の"])),
        new RewriteRule("seya-past-or-guess", RewritePhase.Context,
            [new TokenPattern(TextAnyOf: ["せやった", "せやろ"])], [new TokenTemplate("", Pos: PartOfSpeech.Expression, Pin: 2771180)]),
        new RewriteRule("seyaro-in-pieces", RewritePhase.Late,
            [new TokenPattern(Text: "せ"), new TokenPattern(Text: "やろ")],
            [new TokenTemplate("せやろ", DictForm: "せや", NormalizedForm: "せや", Pos: PartOfSpeech.Expression, Reading: "セヤロ", Pin: 2771180, Fresh: true)]),
    ];

    private static readonly TokenTemplate Hayo =
        new("はよ", DictForm: "はよ", NormalizedForm: "早よ", Pos: PartOfSpeech.Adverb, Reading: "ハヨ", Pin: 2222810, PinReadingIndex: 2, Fresh: true);

    /// <summary>Sudachi files these te-forms as an adverb, conjunction or expression, which へん cannot join.</summary>
    private static RewriteRule TeFormBeforeHen(string teForm, string verb) =>
        new($"te-form-before-hen-{teForm}", RewritePhase.Early,
            [new TokenPattern(Text: teForm, NotPos: [PartOfSpeech.Verb])],
            [new TokenTemplate("", DictForm: verb, NormalizedForm: verb, Pos: PartOfSpeech.Verb, Fresh: true)],
            Next: new ContextCond(TextStartsWithAnyOf: ["へん"], PosAnyOf: [.. NegatingHenLookalikes, PartOfSpeech.Auxiliary]));

    /// <summary>あかん cut across its neighbours (なあ|かん, じゃあ|かんな, あ|かんし).</summary>
    private static IEnumerable<RewriteRule> AkanInPieces()
    {
        (string Cut, TokenTemplate[] Kept)[] heads =
        [
            ("なあ", [Piece("な", PartOfSpeech.Particle, "ナ")]), ("じゃあ", [Piece("じゃ", PartOfSpeech.Particle, "ジャ")]),
            ("ちゃあ", [Piece("ちゃ", PartOfSpeech.Particle, "チャ")]), ("もうあ", [Piece("もう", PartOfSpeech.Adverb, "モウ")]), ("あ", [])
        ];
        (string Cut, TokenTemplate[] Kept)[] tails =
        [
            ("かん", []), ("かんし", [Piece("し", PartOfSpeech.Particle, "シ")]), ("かんて", [Piece("て", PartOfSpeech.Particle, "テ")]),
            ("かんな", [Piece("な", PartOfSpeech.Particle, "ナ")]), ("かんなー", [Piece("なー", PartOfSpeech.Particle, "ナー")]), ("かんねん", [NenEmphasis])
        ];

        foreach (var (head, before) in heads)
        foreach (var (tail, after) in tails)
            yield return new RewriteRule($"akan-{head}-{tail}", RewritePhase.Early,
                [new TokenPattern(Text: head), new TokenPattern(Text: tail)], [.. before, Akan, .. after]);
    }
}
