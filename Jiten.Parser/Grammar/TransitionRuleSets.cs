namespace Jiten.Parser.Grammar;

internal static class TransitionRuleSets
{
    internal static readonly HashSet<string> VerbOnlyAuxDictForms =
    [
        "られる", "れる", "せる", "させる",
        "たい", "たがる",
        "ます"
    ];

    internal static readonly HashSet<string> VerbOrAdjAuxDictForms = ["た", "ぬ"];

    internal static readonly HashSet<string> CommonParticles =
    [
        "が", "を", "に", "で", "へ", "は", "の", "も", "や",
        "から", "まで", "より", "だけ", "しか", "ばかり", "など", "さえ"
    ];

    internal static readonly HashSet<string> CaseMarkingParticles = ["が", "を", "に", "で", "へ"];

    // Never sentence-initial; で is left out because conjunctive で can open a sentence.
    internal static readonly HashSet<string> StrictCaseMarkingParticles = ["が", "を", "へ"];

    internal static readonly HashSet<string> CopulaForms = ["だ", "です", "である"];

    internal static readonly HashSet<string> ExplanatoryNForms = ["ん", "んだ", "んです", "んじゃ", "んで"];

    internal static readonly HashSet<string> ConditionalParticles = ["と", "なら"];

    /// <summary>Voiced allomorphs of the te-form contractions; they only attach to a nasal or g-row stem (読ん|でる, 泳い|じゃう).</summary>
    internal static readonly HashSet<string> VoicedTeContractions = ["でる", "でく", "どく", "じゃう", "じまう"];

    internal static readonly HashSet<string> TeFormAuxiliaries =
    [
        "いる", "ある", "しまう", "おく", "みる", "くる", "いく",
        "もらう", "あげる", "くれる"
    ];

    internal static readonly HashSet<string> Interjections =
    [
        "ああ", "ええ", "まあ", "ほら", "よう", "そうそう"
    ];

    internal static readonly HashSet<string> SuruForms =
    [
        "する", "した", "して", "し", "される", "させる"
    ];

    // Volitional とする "try to" forces the volitional reading (走り出そうと = 走り出す, not 走り出る + そう).
    internal static readonly HashSet<string> VolitionalToVerbForms =
    [
        "とする", "として", "とした", "としている", "としていた", "とすれば", "としたら", "と思う", "と思った"
    ];

    /// <summary>Dialect and noise tokens Sudachi also tags sentence-ending (ばい, じょ, べ) stay out: mid-sentence they are word shards.</summary>
    internal static readonly HashSet<string> StandardSentenceEndingParticles =
    [
        "よ", "ね", "わ", "な", "か", "の", "さ", "や", "かな", "かね", "かしら", "じゃん", "もん", "っけ", "とも", "ねん", "やん"
    ];

    internal static readonly HashSet<string> HonorificSuffixes =
    [
        "さん", "くん", "ちゃん", "様", "殿", "氏"
    ];

    /// <summary>Words that take a sentence particle as they are; joined to it they only look like another word (せいか 成果, ほうか 放火, さんか 参加).</summary>
    internal static readonly HashSet<string> ParticleHosts =
    [
        "わけ", "ワケ", "せい", "セイ", "ため", "タメ", "ほう", "はず", "ハズ", "さん", "くん"
    ];

    internal static readonly HashSet<string> HonorificRegisterTags = ["pol", "hon", "fam"];

    internal static readonly HashSet<string> NounSuffixes =
    [
        "的", "性", "化", "中", "用", "式", "風"
    ];

    // A nearby resolved contextWordId boosts the target verb over its homophones.
    private const int FuruWaveVerb = 1361330;   // 振る
    private const int FukuBlowVerb = 1370760;   // 吹く
    private const int FukuWipeVerb = 1357240;   // 拭く
    private const int MukuFaceVerb = 1277080;   // 向く
    private const int KakeruHangVerb = 1207610; // 掛ける

    /// <summary>A noun up to three tokens back picks the kana verb homograph (手をふる 振る); 振る's bonus must clear 降る's +100 jiten priority.</summary>
    internal static readonly Dictionary<int, (int TargetWordId, int Bonus)[]> NounVerbCollocations = new()
    {
        { 1172400, [(1444150, 30)] }, // 嘘 → 吐く (to tell a lie), not 点く/付く
        { 1597190, [(1444150, 30)] }, // ため息 → 吐く (to sigh), not 付く
        { 1371260, [(1229610, 30)] }, // 水 → 汲む (to draw water), not 組む
        { 1327190, [(FuruWaveVerb, 150), (FukuWipeVerb, 30)] }, // 手をふる waves, 手をふく wipes
        { 1592270, [(FuruWaveVerb, 150)] }, // 首をふる
        { 1358800, [(FuruWaveVerb, 150)] }, // 尻尾をふる
        { 1220240, [(FuruWaveVerb, 150)] }, // 旗をふる
        { 1562850, [(FuruWaveVerb, 150)] }, // 腕をふる
        { 1582310, [(FuruWaveVerb, 150)] }, // 頭をふる
        { 1499720, [(FukuBlowVerb, 30)] }, // 風がふく
        { 1276630, [(FukuBlowVerb, 30)] }, // 口笛をふく
        { 1404390, [(FukuBlowVerb, 30)] }, // 息をふく
        { 1213060, [(FukuWipeVerb, 30)] }, // 汗をふく
        { 1555930, [(FukuWipeVerb, 30)] }, // 涙をふく
        { 1217730, [(FukuWipeVerb, 30)] }, // 顔をふく
        { 1184140, [(MukuFaceVerb, 30)] }, // 下をむく
        { 1352130, [(MukuFaceVerb, 30)] }, // 上をむく
        { 1387210, [(MukuFaceVerb, 30)] }, // 前をむく
        { 1180570, [(MukuFaceVerb, 30)] }, // 横をむく
        { 1269410, [(MukuFaceVerb, 30)] }, // 後ろをむく
        { 1204110, [(MukuFaceVerb, 30)] }, // そっぽをむく
        { 1443840, [(KakeruHangVerb, 40)] }, // 電話をかける
        { 1380440, [(KakeruHangVerb, 40)] }, // 声をかける
        { 1532800, [(KakeruHangVerb, 40)] }, // 迷惑をかける
        { 1360930, [(KakeruHangVerb, 40)] }, // 心配をかける
        { 1260490, [(KakeruHangVerb, 40)] }, // 鍵をかける
        { 1577670, [(KakeruHangVerb, 40)] }, // 眼鏡をかける
    };

    // A next-token surface in NextAnchors boosts the target wordId over a higher-priority homograph.
    internal static readonly Dictionary<int, (string[] NextAnchors, int Bonus)> ForwardAnchorBoosts = new()
    {
        // 一分前 / 一分一秒 = いっぷん "one minute", not the news-ranked いちぶ "one tenth" (1166270).
        { 1166290, (["前", "後", "ぐらい", "くらい", "ほど", "経つ", "経った", "経って", "一秒"], 60) },
    };

    /// <summary>Mined from spellings that name the verb without context (弾いた for ひいた): after this noun and particle, a pick of RivalVerb yields to the target.</summary>
    internal static readonly Dictionary<(int Noun, string Particle, int RivalVerb), (int TargetWordId, int Bonus)> MinedNounVerbCollocations =
        LoadMinedCollocations();

    /// <summary>は and も hide the case of the noun they mark, so the mined rows file them under は.</summary>
    internal static string? CollocationParticle(string text) => text switch
    {
        "を" or "に" or "が" or "で" or "と" or "は" or "へ" or "から" or "まで" => text,
        "も" => "は",
        _ => null
    };

    private static Dictionary<(int Noun, string Particle, int RivalVerb), (int TargetWordId, int Bonus)> LoadMinedCollocations()
    {
        const string fileName = "noun_verb_collocations.tsv";
        string[] candidates =
        [
            Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "resources", fileName),
            Path.Combine("Shared", "resources", fileName),
            Path.Combine("..", "Shared", "resources", fileName)
        ];

        var rows = new Dictionary<(int, string, int), (int, int)>();
        var path = candidates.FirstOrDefault(File.Exists);
        if (path == null)
            return rows;

        foreach (var line in File.ReadLines(path))
        {
            if (line.Length == 0 || line[0] == '#')
                continue;

            var fields = line.Split('\t');
            if (fields.Length >= 5 && int.TryParse(fields[0], out int noun) && int.TryParse(fields[2], out int rival)
                && int.TryParse(fields[3], out int target) && int.TryParse(fields[4], out int bonus))
                rows[(noun, fields[1], rival)] = (target, bonus);
        }

        return rows;
    }

    // Pass-2 prefilter keeps a confident token rescorable when an anchor could flip its homograph.
    internal static readonly HashSet<string> ForwardAnchorSurfaces =
        ForwardAnchorBoosts.Values.SelectMany(a => a.NextAnchors).ToHashSet();

    // A nominal previous token boosts the target wordId over a higher-priority homograph of the surface.
    internal static readonly Dictionary<int, (string Surface, int Bonus)> PrevNominalBoosts = new()
    {
        // NといいNといい "both N and N" follows a nominal; the wish 〜といい (2872982) follows a predicate.
        { 2844736, ("といい", 40) },
    };

    internal static readonly HashSet<string> PrevNominalBoostSurfaces =
        PrevNominalBoosts.Values.Select(v => v.Surface).ToHashSet();

    internal static readonly ScoringRule[] SoftRules =
    [
        new("noun-particle-synergy",
            [ScoringCondition.CandidateIsNounLike],
            [ScoringCondition.NextIsCommonParticle],
            40),

        new("noun-copula-synergy",
            [ScoringCondition.CandidateIsNounLike, ScoringCondition.CandidateIsNotHonorific, ScoringCondition.CandidateIsNotName],
            [ScoringCondition.NextIsCopula],
            65),

        new("na-adj-connector-synergy",
            [ScoringCondition.CandidateIsNaAdj],
            [ScoringCondition.NextIsNaConnector],
            30),

        // Must outweigh noun-particle-synergy (+40) from the same に (露になった = あらわ, not dew).
        new("na-adj-ni-adverbial-synergy",
            [ScoringCondition.CandidateIsNaAdj],
            [ScoringCondition.NextIsNiParticle],
            65),

        new("adverb-verb-synergy",
            [ScoringCondition.CandidateIsAdverb],
            [ScoringCondition.NextIsVerbOrIAdj],
            20),

        new("verb-aux-synergy",
            [ScoringCondition.CandidateIsAuxiliary],
            [ScoringCondition.PrevIsVerbOrIAdj],
            20),

        new("aux-copula-synergy",
            [ScoringCondition.CandidateIsAuxiliary],
            [ScoringCondition.NextIsCopula],
            65),

        new("single-kana-penalty-left",
            [ScoringCondition.CandidateIsSingleKanaNonParticle],
            [ScoringCondition.PrevIsSingleKanaNonParticle],
            -40),

        new("single-kana-penalty-right",
            [ScoringCondition.CandidateIsSingleKanaNonParticle],
            [ScoringCondition.NextIsSingleKanaNonParticle],
            -40),

        new("particle-particle-penalty-left",
            [ScoringCondition.CandidateIsParticle, ScoringCondition.CandidateIsNotNounLike],
            [ScoringCondition.PrevIsParticle],
            -20),

        new("particle-particle-penalty-right",
            [ScoringCondition.CandidateIsParticle, ScoringCondition.CandidateIsNotNounLike],
            [ScoringCondition.NextIsParticle],
            -20),

        new("no-da-synergy",
            [ScoringCondition.CandidateIsNoParticle],
            [ScoringCondition.PrevIsVerbAuxOrIAdj, ScoringCondition.NextIsCopula],
            25),

        new("predicate-explanatory-n-synergy",
            [ScoringCondition.CandidateIsPredicateHost],
            [ScoringCondition.NextIsExplanatoryN],
            25),

        // Must outbid a top-priority noun homograph plus its ruby prior (第二話: counter わ beats はなし).
        new("numeral-counter-cohesion",
            [ScoringCondition.CandidateIsCounter],
            [ScoringCondition.PrevIsNumeral],
            60),

        new("orphan-counter-penalty",
            [ScoringCondition.CandidateIsCounter, ScoringCondition.CandidateIsNotNounLike],
            [ScoringCondition.PrevIsNotNumericLike],
            -30),

        new("kanji-compound-break-penalty-left",
            [ScoringCondition.CandidateIsSingleKanji],
            [ScoringCondition.PrevIsSingleKanji],
            -30),

        new("kanji-compound-break-penalty-right",
            [ScoringCondition.CandidateIsSingleKanji],
            [ScoringCondition.NextIsSingleKanji],
            -30),

        new("conjunctive-particle-verb-link",
            [ScoringCondition.CandidateIsPredicateHost],
            [ScoringCondition.NextIsConditionalParticle],
            20),

        new("adv-to-to-synergy",
            [ScoringCondition.CandidateIsAdvTo],
            [ScoringCondition.NextIsToParticle],
            25),

        new("verb-te-form-aux-synergy",
            [ScoringCondition.CandidateIsVerb],
            [ScoringCondition.NextIsTeFormAux],
            25),

        new("noun-no-noun-synergy",
            [ScoringCondition.CandidateIsNounLike],
            [ScoringCondition.PrevIsNoParticle],
            20),

        // A 連用形 never follows genitive の (子供たちの群れ is the noun); real noun+verb compounds are fused upstream.
        new("genitive-infinitive-penalty",
            [ScoringCondition.CandidateIsVerb, ScoringCondition.CandidateIsInfinitiveOrImperative],
            [ScoringCondition.PrevIsNoParticle],
            -60),

        new("noun-adjacent-infinitive-penalty",
            [ScoringCondition.CandidateIsVerb, ScoringCondition.CandidateIsInfinitiveOrImperative],
            [ScoringCondition.PrevIsNounLike],
            -70),

        new("na-adj-no-connector-penalty",
            [ScoringCondition.CandidateIsNaAdj, ScoringCondition.CandidateIsNotAdverb],
            [ScoringCondition.NextIsNotNaAdjConnector],
            -20),

        new("verb-ba-form-conditional-synergy",
            [ScoringCondition.CandidateIsPredicateHost],
            [ScoringCondition.NextIsBaParticle],
            20),

        new("prenominal-adj-noun-synergy",
            [ScoringCondition.CandidateIsPrenounAdjectival],
            [ScoringCondition.NextIsNounLike],
            30),

        new("prenominal-adj-not-noun-penalty",
            [ScoringCondition.CandidateIsPrenounAdjectival],
            [ScoringCondition.NextIsNotNounLike],
            -200),

        new("conjunction-at-boundary-synergy",
            [ScoringCondition.CandidateIsConjunction],
            [ScoringCondition.IsSentenceInitial],
            15),

        new("interjection-at-boundary-synergy",
            [ScoringCondition.CandidateIsInterjection],
            [ScoringCondition.IsSentenceInitial],
            15),

        new("interjection-after-predicate-penalty",
            [ScoringCondition.CandidateIsInterjection],
            [ScoringCondition.PrevIsVerbAuxOrIAdj],
            -120),

        new("noun-suru-synergy",
            [ScoringCondition.CandidateIsSuruNoun],
            [ScoringCondition.NextIsSuru],
            25),

        new("verb-after-case-particle-synergy",
            [ScoringCondition.CandidateIsVerb],
            [ScoringCondition.PrevIsCaseParticle],
            35),

        new("noun-after-case-particle-demotion",
            [ScoringCondition.CandidateIsNounLike, ScoringCondition.CandidateIsNotAdverb],
            [ScoringCondition.PrevIsCaseParticle],
            -25),

        new("name-honorific-synergy",
            [ScoringCondition.CandidateIsName],
            [ScoringCondition.NextIsHonorific],
            20),

        new("verb-sentence-final-synergy",
            [ScoringCondition.CandidateIsPredicateHost],
            [ScoringCondition.IsSentenceFinal],
            10),

        new("adverb-before-noun-penalty",
            [ScoringCondition.CandidateIsAdverb, ScoringCondition.CandidateIsNotNounLike],
            [ScoringCondition.NextIsNounLike],
            -15),

        new("interjection-adverb-noun-exempt",
            [ScoringCondition.CandidateIsInterjection],
            [ScoringCondition.NextIsNounLike],
            15),

        new("suffix-after-noun-synergy",
            [ScoringCondition.CandidateIsNounSuffix],
            [ScoringCondition.PrevIsNounLike],
            15),

        new("honorific-after-name-synergy",
            [ScoringCondition.CandidateIsHonorific],
            [ScoringCondition.PrevIsName],
            30),

        new("noun-after-aux-penalty",
            [ScoringCondition.CandidateIsNounLike],
            [ScoringCondition.PrevIsAuxiliary],
            -45),

        new("particle-after-noun-synergy",
            [ScoringCondition.CandidateIsParticle, ScoringCondition.CandidateIsNotNounLike],
            [ScoringCondition.PrevIsNounLike],
            20),

        new("adverb-na-adj-synergy",
            [ScoringCondition.CandidateIsAdverb],
            [ScoringCondition.NextIsNaAdj],
            20),

        new("verb-after-quotation-to-synergy",
            [ScoringCondition.CandidateIsVerb],
            [ScoringCondition.PrevIsToParticle],
            20),

        new("volitional-to-suru-synergy",
            [ScoringCondition.CandidateIsVerb, ScoringCondition.CandidateHasVolitionalChain],
            [ScoringCondition.NextIsVolitionalToVerb],
            40),

        // Must outweigh aux-copula-synergy plus the case-particle bonus (よだれが|でそう|だ is 出る).
        new("voiced-te-contraction-without-host-penalty",
            [ScoringCondition.CandidateIsAuxiliary, ScoringCondition.CandidateIsVoicedTeContraction],
            [ScoringCondition.PrevLacksVoicingHost],
            -150),

        // Must outweigh the exact-surface lead of the suffix entry over the verb stem (用事なら|探し|に is 探す).
        new("deverbal-suffix-without-host-penalty",
            [ScoringCondition.CandidateIsDeverbalBoundSuffix],
            [ScoringCondition.PrevIsNotNominalHost],
            -300),
    ];

    internal static readonly TransitionRule[] HardRules =
    [
        new(
            Id: "leading-aux-strip",
            WhenToken: [MatchCondition.IsSentenceInitial, MatchCondition.IsVerbAttachingAux],
            ValidIf: [],
            OnViolation: ViolationAction.RemoveCurrent),

        new(
            Id: "aux-must-follow-verb",
            WhenToken: [MatchCondition.IsVerbOnlyAux],
            ValidIf: [MatchCondition.PrevIsVerbOrAux],
            OnViolation: ViolationAction.MergeWithPrevious),

        new(
            Id: "verb-or-adj-aux-must-follow-content",
            WhenToken: [MatchCondition.IsVerbOrAdjAux],
            ValidIf: [MatchCondition.PrevIsVerbAuxIAdjOrSfp],
            OnViolation: ViolationAction.MergeWithPrevious),

        new(
            Id: "counter-must-follow-numberlike",
            WhenToken: [MatchCondition.IsCounter],
            ValidIf: [MatchCondition.PrevExists, MatchCondition.PrevIsNumericOrNoun],
            OnViolation: ViolationAction.ReclassifyCurrentAsNoun),

        // Unpunctuated speech runs utterances together (んだ|よ|俺): a standard SFP that cannot merge is real and stays.
        new(
            Id: "sfp-run-on",
            WhenToken: [MatchCondition.IsSentenceEndingParticle, MatchCondition.IsStandardSfp, MatchCondition.NextIsContentWord, MatchCondition.NextIsNotQuotative],
            ValidIf: [MatchCondition.PrevIsSfpValidHost],
            OnViolation: ViolationAction.MergeWithPreviousOrKeep),

        // Plain predicates host an SFP in unpunctuated speech (欲しいな); ぞ/ぜ never merge (出るぞ無名！).
        new(
            Id: "sfp-must-be-near-clause-end",
            WhenToken: [MatchCondition.IsSentenceEndingParticle, MatchCondition.IsNotEmphaticSfp, MatchCondition.NextIsContentWord, MatchCondition.NextIsNotQuotative],
            ValidIf: [MatchCondition.PrevIsSfpValidHost],
            OnViolation: ViolationAction.MergeWithPrevious),

        new(
            Id: "prefix-at-sentence-end",
            WhenToken: [MatchCondition.IsPrefix, MatchCondition.IsSentenceFinal],
            ValidIf: [],
            OnViolation: ViolationAction.ReclassifyCurrentAsNoun),

        new(
            Id: "prefix-before-particle",
            WhenToken: [MatchCondition.IsPrefix, MatchCondition.NextIsParticle],
            ValidIf: [],
            OnViolation: ViolationAction.ReclassifyCurrentAsNoun),

        new(
            Id: "suffix-must-follow-content",
            WhenToken: [MatchCondition.IsSuffix, MatchCondition.IsSentenceInitial],
            ValidIf: [],
            OnViolation: ViolationAction.ReclassifyCurrentAsNoun),

        // A following content word makes it a valid fragment start (がいないと).
        new(
            Id: "particle-at-sentence-start",
            WhenToken: [MatchCondition.IsSentenceInitial, MatchCondition.IsStrictCaseMarkingParticle],
            ValidIf: [MatchCondition.NextIsContentWord],
            OnViolation: ViolationAction.RemoveCurrent),
    ];
}
