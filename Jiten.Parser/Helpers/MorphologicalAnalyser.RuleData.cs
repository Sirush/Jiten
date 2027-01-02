using Jiten.Core.Data;

namespace Jiten.Parser;

public partial class MorphologicalAnalyser
{
    /// <summary>Checked before SpecialCases2, so a triple wins over its leading pair (なん|で|も over なん+で).</summary>
    private static readonly HashSet<(string, string, string, PartOfSpeech?)> SpecialCases3 =
    [
        ("な", "の", "で", PartOfSpeech.Expression),
        ("それ", "で", "も", PartOfSpeech.Conjunction),
        ("なく", "なっ", "た", PartOfSpeech.Verb),
        ("さ", "せ", "て", PartOfSpeech.Verb),
        ("ほう", "が", "いい", PartOfSpeech.Expression),
        ("に", "とっ", "て", PartOfSpeech.Expression),
        ("に", "つい", "て", PartOfSpeech.Expression),
        ("か", "の", "ように", PartOfSpeech.Expression),
        ("それ", "よ", "か", PartOfSpeech.Expression),
        ("に", "劣ら", "ず", PartOfSpeech.Expression),
        ("しょう", "が", "ねぇ", PartOfSpeech.IAdjective),
        ("しょう", "が", "ねー", PartOfSpeech.IAdjective),
        ("いけす", "か", "ねぇ", PartOfSpeech.IAdjective),
        ("いけす", "か", "ねー", PartOfSpeech.IAdjective),
        ("たら", "し", "たら", PartOfSpeech.Verb),
        ("どう", "あって", "も", PartOfSpeech.Expression),
        ("なん", "で", "も", PartOfSpeech.Expression),
        ("なん", "と", "か", PartOfSpeech.Expression),
        ("何", "だ", "って", PartOfSpeech.Expression),
        ("だ", "から", "って", PartOfSpeech.Conjunction),
        // Checked before SpecialCases2's じゃ+ない so the か is absorbed into じゃないか 2819990.
        ("じゃ", "ない", "か", PartOfSpeech.Expression),
    ];

    private static readonly HashSet<string> AuxiliaryVerbs =
    [
        "続ける",
        "始める",
        "終わる",
        "終える",
        "出す",
        "かける",
        "いたす",
        "いただく",
        "頂く",
        "する",
        "回る",
    ];

    private static readonly HashSet<string> TeFormSubsidiaryVerbs =
    [
        "あげる", "上げる",
        "くれる", "呉れる",
        "もらう", "貰う",
        "やる",
        // 差し上げる is absent: the honorific benefactive is a content verb kept as its own token (判じて + 差し上げる).
        "くださる", "下さる",
        "おく", "置く",
        "みる", "見る",
    ];

    // Aux for verb + て/で + aux merges; each needs deconjugator rules so the merged token keeps its conjugation info.
    private static readonly HashSet<string> TeFormAuxChainVerbs =
    [
        "いる", "居る",
        "ある", "有る",
        "おく", "置く",
        "しまう", "仕舞う",
        "いく", "行く",
        "くる", "来る",
        "みる", "見る",
    ];

    /// <summary>A deconjugation only proves a subsidiary verb when it ends on that verb's own class; おくれ reaches おく via a dead-end stem.</summary>
    private static readonly Dictionary<string, string[]> SubsidiaryVerbClasses = new()
    {
        ["あげる"] = ["v1"], ["上げる"] = ["v1"],
        ["くれる"] = ["v1", "v1-s"], ["呉れる"] = ["v1", "v1-s"],
        ["もらう"] = ["v5u"], ["貰う"] = ["v5u"],
        ["やる"] = ["v5r"],
        ["くださる"] = ["v5aru"], ["下さる"] = ["v5aru"],
        ["おく"] = ["v5k"], ["置く"] = ["v5k"],
        ["みる"] = ["v1"], ["見る"] = ["v1"],
        ["いる"] = ["v1"], ["居る"] = ["v1"],
        ["ある"] = ["v5r-i", "v5r"], ["有る"] = ["v5r-i", "v5r"],
        ["しまう"] = ["v5u"], ["仕舞う"] = ["v5u"],
        ["いく"] = ["v5k-s", "v5k"], ["行く"] = ["v5k-s", "v5k"],
        ["くる"] = ["vk"], ["来る"] = ["vk"],
    };

    private static bool EndsOnSubsidiaryVerbClass(DeconjugationForm form) =>
        form.Tags.Length > 0 && SubsidiaryVerbClasses.TryGetValue(form.Text, out var classes)
                             && Array.IndexOf(classes, form.Tags[^1]) >= 0;

    private static readonly Dictionary<string, string> AuxiliaryVerbStems = new()
                                                                            {
                                                                                { "続ける", "続け" }, { "始める", "始め" }, { "終わる", "終わ" },
                                                                                { "終える", "終え" }, { "出す", "出" }, { "かける", "かけ" },
                                                                                { "回る", "回" }, { "合う", "合" }, { "放つ", "放" },
                                                                            };

    private static readonly HashSet<string> CompoundVerbSplitSuffixes = [..AuxiliaryVerbs, "合う", "放つ"];

    private static readonly HashSet<(string, string, PartOfSpeech?)> SpecialCases2 =
    [
        ("じゃ", "ない", PartOfSpeech.Expression),
        ("とんでも", "なく", PartOfSpeech.IAdjective), // adverbial とんでもない; Sudachi splits off the adverb とんでも
        ("とんでも", "なかっ", PartOfSpeech.IAdjective),
        ("本当", "に", PartOfSpeech.Adverb), // 本当に 1611580; Sudachi sometimes splits it
        ("ホント", "に", PartOfSpeech.Adverb),
        ("ほんと", "に", PartOfSpeech.Adverb),
        ("そんな", "に", PartOfSpeech.Adverb),
        ("こんな", "に", PartOfSpeech.Adverb),
        ("あんな", "に", PartOfSpeech.Adverb),
        ("どんな", "に", PartOfSpeech.Adverb),
        ("同時", "に", PartOfSpeech.Adverb),
        ("一気", "に", PartOfSpeech.Adverb),
        ("普通", "に", PartOfSpeech.Adverb),
        ("フツー", "に", PartOfSpeech.Adverb),
        ("実際", "に", PartOfSpeech.Adverb),
        ("不意", "に", PartOfSpeech.Adverb),
        ("非常", "に", PartOfSpeech.Adverb),
        ("一斉", "に", PartOfSpeech.Adverb),
        ("咄嗟", "に", PartOfSpeech.Adverb),
        ("とっさ", "に", PartOfSpeech.Adverb),
        ("即座", "に", PartOfSpeech.Adverb),
        ("一向", "に", PartOfSpeech.Adverb),
        ("未だ", "に", PartOfSpeech.Adverb),
        ("瞬く間", "に", PartOfSpeech.Adverb),
        ("あっという間", "に", PartOfSpeech.Adverb),
        ("さすが", "に", PartOfSpeech.Adverb),
        ("流石", "に", PartOfSpeech.Adverb),
        ("なに", "も", PartOfSpeech.Adverb),
        ("何度", "も", PartOfSpeech.Adverb),
        ("一度", "も", PartOfSpeech.Adverb),
        ("１度", "も", PartOfSpeech.Adverb),
        ("もし", "も", PartOfSpeech.Adverb),
        ("今に", "も", PartOfSpeech.Adverb),
        ("なんと", "も", PartOfSpeech.Adverb),
        ("何度", "か", PartOfSpeech.Adverb),
        ("少し", "ずつ", PartOfSpeech.Adverb),
        ("わざと", "らしく", PartOfSpeech.IAdjective),
        ("わざと", "らしかった", PartOfSpeech.IAdjective),
        ("に", "過ぎない", PartOfSpeech.Expression),
        ("に", "すぎない", PartOfSpeech.Expression),
        ("に", "過ぎなかった", PartOfSpeech.Expression),
        ("に", "すぎなかった", PartOfSpeech.Expression),
        ("ため", "に", PartOfSpeech.Conjunction), // ために 1157150
        ("だ", "ろう", PartOfSpeech.Auxiliary), // Sudachi shreds そりゃそうだろう into …だ|ろう(蝋)
        ("す", "べき", PartOfSpeech.Expression), // classical す + べき → すべき 1006200 (とすべき戦術)
        ("なさ", "すぎる", PartOfSpeech.Verb), // なさ[ない]+すぎる → ない via さすぎる excess deconj
        ("なさ", "すぎ", PartOfSpeech.Verb),
        ("近", "すぎ", PartOfSpeech.Verb), // adjective stem + すぎ → 近い via excess deconj
        ("近", "すぎる", PartOfSpeech.Verb),
        ("だ", "けど", PartOfSpeech.Conjunction),
        ("だ", "が", PartOfSpeech.Conjunction),
        ("で", "さえ", PartOfSpeech.Expression),
        ("で", "すら", PartOfSpeech.Expression),
        ("と", "いう", PartOfSpeech.Expression),
        ("と", "して", PartOfSpeech.Expression),
        ("と", "か", PartOfSpeech.Conjunction),
        ("だ", "から", PartOfSpeech.Conjunction),
        ("から", "して", PartOfSpeech.Expression),
        ("これ", "まで", PartOfSpeech.Expression),
        ("これ", "から", PartOfSpeech.Expression),
        ("それ", "ほど", PartOfSpeech.Adverb),
        ("どころ", "か", PartOfSpeech.Particle),
        ("お前", "さん", PartOfSpeech.Pronoun),
        ("そこら", "へん", PartOfSpeech.Noun),
        ("ここら", "へん", PartOfSpeech.Noun),
        ("どこら", "へん", PartOfSpeech.Noun),
        ("どこ", "ぞ", PartOfSpeech.Adverb),
        ("どの", "くらい", PartOfSpeech.Adverb),
        ("どの", "ぐらい", PartOfSpeech.Adverb),
        ("わり", "に", PartOfSpeech.Adverb),
        ("それ", "も", PartOfSpeech.Conjunction),
        ("それ", "だけ", PartOfSpeech.Noun),
        ("くせ", "に", PartOfSpeech.Conjunction),
        ("なの", "に", PartOfSpeech.Conjunction),
        ("なの", "で", PartOfSpeech.Conjunction),
        ("の", "で", PartOfSpeech.Particle),
        ("誰", "も", PartOfSpeech.Expression),
        ("誰", "か", PartOfSpeech.Expression),
        ("すぐ", "に", PartOfSpeech.Adverb),
        ("たしか", "に", PartOfSpeech.Adverb),
        ("確か", "に", PartOfSpeech.Adverb), // 確かに 1205770
        ("直", "に", PartOfSpeech.Adverb), // 直に 1430690 (じかに); the bare 直 otherwise reads ちょく
        ("ゆえ", "に", PartOfSpeech.Conjunction), // 故に 1267130
        ("故", "に", PartOfSpeech.Conjunction),
        ("とう", "に", PartOfSpeech.Adverb), // 疾うに 1633370; the bare とう otherwise strands on 塔
        ("そ", "も", PartOfSpeech.Conjunction), // そも 2836401; Sudachi emits archaic pronoun そ + も
        ("どう", "こう", PartOfSpeech.Adverb), // どうこう 2670710
        ("何で", "も", PartOfSpeech.Adverb), // 何でも 1611030
        ("ただ", "今", PartOfSpeech.Adverb),
        ("ところ", "で", PartOfSpeech.Conjunction),
        ("度", "に", PartOfSpeech.Expression),
        ("なん", "か", PartOfSpeech.Particle),
        ("なん", "て", PartOfSpeech.Particle),
        ("だっ", "た", PartOfSpeech.Expression),
        ("だっ", "たら", PartOfSpeech.Conjunction),
        ("よう", "に", PartOfSpeech.Expression),
        ("ん", "です", PartOfSpeech.Expression),
        ("ん", "だ", PartOfSpeech.Expression),
        ("です", "か", PartOfSpeech.Expression),
        ("し", "て", PartOfSpeech.Verb),
        ("し", "ちゃ", PartOfSpeech.Verb),
        ("何", "の", PartOfSpeech.Pronoun),
        ("カッコ", "いい", PartOfSpeech.IAdjective),
        ("ドキッ", "と", PartOfSpeech.Adverb),
        ("ドキっ", "と", PartOfSpeech.Adverb),
        ("チラッ", "と", PartOfSpeech.Adverb),
        ("チラっ", "と", PartOfSpeech.Adverb),
        ("ニッ", "と", PartOfSpeech.Adverb),
        ("にっ", "と", PartOfSpeech.Adverb),
        ("か", "な", PartOfSpeech.Particle),
        ("わ", "い", PartOfSpeech.Particle),
        ("だ", "い", PartOfSpeech.Particle), // familiar question marker だい (思っただけだい！)
        ("よう", "です", PartOfSpeech.Expression),
        ("何も", "かも", PartOfSpeech.Expression),
        ("何と", "も", PartOfSpeech.Adverb),
        ("何と", "なく", PartOfSpeech.Adverb),
        ("中途", "半端", PartOfSpeech.Noun),
        ("常", "に", PartOfSpeech.Adverb),
        ("なくて", "も", PartOfSpeech.Expression),
        ("なんに", "も", PartOfSpeech.Adverb),
        ("なし", "で", PartOfSpeech.Expression),
        ("なん", "で", PartOfSpeech.Adverb),
        ("お", "疲れ", PartOfSpeech.Expression),
        ("に", "とって", PartOfSpeech.Expression),
        ("に", "ついて", PartOfSpeech.Expression),
        ("だ", "って", PartOfSpeech.Conjunction),
        ("だ", "ってぇ", PartOfSpeech.Conjunction),
        ("っていう", "か", PartOfSpeech.Expression),
        ("だ", "っけ", PartOfSpeech.Expression),
        ("どこ", "か", PartOfSpeech.Pronoun),
        ("急", "に", PartOfSpeech.Adverb),
        ("と", "ても", PartOfSpeech.Adverb),
        ("で", "も", PartOfSpeech.Conjunction),
        ("として", "も", PartOfSpeech.Expression),
        ("多", "き", PartOfSpeech.IAdjective),
        ("ぶっ", "た", PartOfSpeech.Suffix),
        ("に", "よる", PartOfSpeech.Expression),
        ("に", "より", PartOfSpeech.Expression),
        ("とっく", "に", PartOfSpeech.Adverb),
        ("おい", "で", PartOfSpeech.Expression),
        ("どうして", "も", PartOfSpeech.Adverb),
        ("か", "も", PartOfSpeech.Particle),
        ("かも", "しれない", PartOfSpeech.Expression),
        ("何に", "も", PartOfSpeech.Adverb),
        ("ま", "だ", PartOfSpeech.Adverb),
        ("いっしょ", "に", PartOfSpeech.Adverb),
        ("その", "時", PartOfSpeech.Expression),
        ("そう", "いえば", PartOfSpeech.Expression),
        ("出来", "なさそう", PartOfSpeech.Verb),
        ("それ", "相応", PartOfSpeech.NaAdjective),
        ("当", "たった", PartOfSpeech.Verb),
        ("こそ", "あれ", PartOfSpeech.Conjunction),
        ("こう", "やって", PartOfSpeech.Conjunction),
        ("そう", "やって", PartOfSpeech.Conjunction),
        ("って", "ば", PartOfSpeech.Particle),
        ("かく", "も", PartOfSpeech.NominalAdjective),
        ("よう", "さん", PartOfSpeech.NominalAdjective),
        ("と", "する", PartOfSpeech.Expression),
        ("しきり", "と", PartOfSpeech.Adverb),
        ("しきり", "に", PartOfSpeech.Adverb),
        ("ない", "ない", PartOfSpeech.IAdjective),
        ("ビクと", "も", PartOfSpeech.Adverb),
        ("びくと", "も", PartOfSpeech.Adverb),
        ("要する", "に", PartOfSpeech.Expression),
        ("この", "前", PartOfSpeech.Adverb),
        ("ならび", "に", PartOfSpeech.Conjunction),
        ("残虐", "非道", PartOfSpeech.NaAdjective),
        ("一緒", "に", PartOfSpeech.Adverb),
        ("別", "に", PartOfSpeech.Adverb),
        ("先", "に", PartOfSpeech.Adverb),
        ("仮", "に", PartOfSpeech.Adverb),
        ("滅多", "に", PartOfSpeech.Adverb),
        ("何", "で", PartOfSpeech.Adverb),
        ("何", "か", PartOfSpeech.Pronoun),
        ("何", "も", PartOfSpeech.Pronoun),
        ("実", "は", PartOfSpeech.Expression),
        ("後", "で", PartOfSpeech.Expression),
        ("元", "は", PartOfSpeech.Expression),
        ("当", "の", PartOfSpeech.NominalAdjective),
        ("真", "の", PartOfSpeech.NominalAdjective),
        ("大", "の", PartOfSpeech.NominalAdjective),
        ("例", "の", PartOfSpeech.Adverb),
        ("か", "い", PartOfSpeech.Particle),
        ("露", "にして", PartOfSpeech.Expression),
        ("なれ", "ど", PartOfSpeech.Conjunction),
        ("ここ", "ぞ", PartOfSpeech.Expression),
        ("並び", "に", PartOfSpeech.Conjunction),
        ("真っ先", "に", PartOfSpeech.Adverb),
        ("です", "から", PartOfSpeech.Conjunction),
        ("つ", "か", PartOfSpeech.Conjunction),
        ("それ", "じゃ", PartOfSpeech.Conjunction),
        ("を", "以って", PartOfSpeech.Expression),
        ("に", "つれ", PartOfSpeech.Conjunction),
        ("いつまで", "も", PartOfSpeech.Adverb),
        ("だから", "こそ", PartOfSpeech.Expression),
        ("では", "あるまい", PartOfSpeech.Expression),
        ("に", "於いて", PartOfSpeech.Expression),
        // user_dic にせよ only wins the lattice after なる; after other verbs Sudachi cuts に+せよ(為る命令形) (成就するにせよ).
        ("に", "せよ", PartOfSpeech.Expression),
        // Sudachi splits colloquial どっか/どっから as どっ(代名詞)+particle
        ("どっ", "か", PartOfSpeech.Adverb),
        ("どっ", "から", PartOfSpeech.Adverb),
        // Matches in CombineFinal after CombineTte builds ちゃってぇ; the lookup's small-kana strip resolves なんちゃって.
        ("なん", "ちゃってぇ", PartOfSpeech.Expression),
        ("ばかり", "に", PartOfSpeech.Expression), // ばかりに 1010250
        ("それ", "では", PartOfSpeech.Conjunction), // それでは 1406050
        ("に", "対して", PartOfSpeech.Expression), // に対して 1009800
        ("いい", "ぞ", PartOfSpeech.Interjection),
        ("に", "よって", PartOfSpeech.Expression)
    ];

    private static readonly string _stopToken = "|";
    private static readonly string _batchDelimiter = "|||";

    // Private-use char tagging a line-final ）; preprocessing erases line structure, so the tag carries it to the sentence splitter.
    private const char LineEndParenMark = '\uE000';

    private static readonly HashSet<string> NCompoundSuffixes =
        ["だ", "です", "じゃ", "なら", "ても", "でも", "だろ", "だろう", "だって", "だけど", "だけ", "だが", "だし", "だから"];

    private static readonly HashSet<string> DaCompoundSuffixes =
        ["が", "けど", "けれど", "けれども", "から", "し", "って", "の"];

    private static readonly HashSet<string> VerbIndicatingAuxiliaries =
        ["られる", "れる", "せる", "させる"];

    private const string GodanVerbEndingKana = "るすつくぐむぶぬう";

    private static readonly string[] GodanVerbEndings = [.. GodanVerbEndingKana.Select(c => c.ToString())];

    internal static readonly HashSet<char> GodanVolitionalOKana =
        ['お', 'こ', 'ご', 'そ', 'ぞ', 'と', 'ど', 'の', 'ほ', 'ぼ', 'ぽ', 'も', 'よ', 'ろ'];
}
