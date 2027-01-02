/// Tests taken from https://github.com/tshatrov/ichiran/blob/master/tests.lisp

using Jiten.Core;
using Jiten.Core.Data;
using Jiten.Parser;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.Extensions.Configuration;

namespace Jiten.Tests;

using Xunit;
using FluentAssertions;

public class MorphologicalAnalyserTests
{
    private static IDbContextFactory<JitenDbContext>? _contextFactory;

    private async Task<IEnumerable<string>> Parse(string text)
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

        var result = await Jiten.Parser.Parser.ParseText(_contextFactory, text);
        return result.Select(w => w.OriginalText);
    }


    public static IEnumerable<object[]> SegmentationCases()
    {
        // Compound particles / expressions that Sudachi splits — complete sentences as provided
        yield return ["私が油断したばかりに......", new[] { "私", "が", "油断した", "ばかりに" }];
        // 元も子もない (adj-i idiom) in its 〜なくなる inchoative form — Sudachi splits 元|も|子|も|なくなる
        yield return ["それじゃ元も子もなくなるぞ", new[] { "それじゃ", "元も子もなくなる", "ぞ" }];
        yield return ["......なかなか威勢のいいお仲間じゃないか", new[] { "なかなか", "威勢のいい", "お", "仲間", "じゃないか" }];
        yield return ["しかし、それでは――", new[] { "しかし", "それでは" }];
        // たか mis-tokenised as 鷹/高 — should be past た + question か
        yield return ["......言い過ぎたか?", new[] { "言い過ぎた", "か" }];
        // こんな 連体詞 cut as こん|なの (こん mismatched to 紺) — should be こんな + の
        yield return ["こんなの、取っておく価値あるのか?", new[] { "こんな", "の", "取っておく", "価値", "ある", "の", "か" }];
        // katakana name mora stolen by a following particle: カティア|と cut as カティ|アと (アと=後 あと)
        yield return ["必ず、カティアとファム姉を助け出そう。",
            new[] { "必ず", "カティア", "と", "ファム", "姉", "を", "助け出そう" }];

        yield return ["ご注文はうさぎですか", new[] { "ご注文", "は", "うさぎ", "ですか" }];
        yield return ["しませんか", new[] { "しません", "か" }];
        yield return ["ドンマイ", new[] { "ドンマイ" }];
        yield return ["みんな土足でおいで", new[] { "みんな", "土足で", "おいで" }];
        yield return ["おもわぬオチ提供中", new[] { "おもわぬ", "オチ", "提供", "中" }];
        yield return ["わたし", new[] { "わたし" }];
        yield return ["お姉ちゃんにまかせて地球まるごと", new[] { "お姉ちゃん", "に", "まかせて", "地球", "まるごと" }];
        yield return ["名人になってるはず", new[] { "名人", "に", "なってる", "はず" }];
        yield return ["いいとこ", new[] { "いいとこ" }];
        yield return ["はしゃいじゃう", new[] { "はしゃいじゃう" }];
        yield return ["分かっちゃうのよ", new[] { "分かっちゃう", "の", "よ" }];
        yield return ["懐かしく新しいまだそしてまた", new[] { "懐かしく", "新しい", "まだ", "そして", "また" }];
        yield return ["あたりまえみたいに思い出いっぱい", new[] { "あたりまえ", "みたい", "に", "思い出", "いっぱい" }];
        yield return ["何でもない日々とっておきのメモリアル", new[] { "何でもない", "日々", "とっておき", "の", "メモリアル" }];
        yield return ["しつれいしなければならないんです", new[] { "しつれいしなければ", "ならない", "んです" }];
        yield return ["だけど気付けば馴染んじゃってる", new[] { "だけど", "気付けば", "馴染んじゃってる" }];
        yield return ["飲んで笑っちゃえば", new[] { "飲んで", "笑っちゃえば" }];
        yield return ["なんで", new[] { "なんで" }];
        yield return ["遠慮しないでね", new[] { "遠慮しないで", "ね" }];
        yield return ["出かけるまえに", new[] { "出かける", "まえに" }];
        yield return ["感じたいでしょ", new[] { "感じたい", "でしょ" }];
        yield return ["まじで", new[] { "まじ", "で" }];
        yield return ["その山を越えたとき", new[] { "その", "山", "を", "越えた", "とき" }];
        yield return ["遊びたいのに", new[] { "遊びたい", "のに" }];
        yield return ["しながき", new[] { "しながき" }];
        yield return ["楽しさ求めて", new[] { "楽しさ", "求めて" }];
        yield return ["日常のなかにも", new[] { "日常", "の", "なかにも" }];
        yield return ["ほんとは好きなんだと", new[] { "ほんと", "は", "好き", "なんだと" }];
        yield return ["内緒なの", new[] { "内緒", "なの" }];
        yield return ["魚が好きじゃない", new[] { "魚", "が", "好き", "じゃない" }];
        yield return ["物語になってく", new[] { "物語", "に", "なってく" }];
        yield return ["書いてきてくださった", new[] { "書いてきてくださった" }];
        yield return ["今日は何の日", new[] { "今日", "は", "何の", "日" }];
        yield return ["何から話そうか", new[] { "何", "から", "話そう", "か" }];
        yield return ["進化してく友情", new[] { "進化してく", "友情" }];
        yield return ["私に任せてくれ", new[] { "私", "に", "任せてくれ" }];
        yield return ["時までに帰ってくると約束してくれるのなら外出してよろしい", new[] { "時", "まで", "に", "帰ってくる", "と", "約束してくれる", "の", "なら", "外出して", "よろしい" }];
        yield return ["雨が降りそうな気がします", new[] { "雨が降りそう", "な", "気がします" }];
        yield return ["新しそうだ", new[] { "新しそう", "だ" }];
        yield return ["本を読んだりテレビを見たりします", new[] { "本", "を", "読んだり", "テレビ", "を", "見たり", "します" }];
        yield return ["今日母はたぶんうちにいるでしょう", new[] { "今日", "母", "は", "たぶん", "うち", "に", "いる", "でしょう" }];
        yield return ["赤かったろうです", new[] { "赤かったろう", "です" }];
        yield return ["そう呼んでくれていい", new[] { "そう", "呼んでくれて", "いい" }];
        yield return ["払わなくてもいい", new[] { "払わなくて", "も", "いい" }];
        yield return ["体に悪いと知りながらタバコをやめることはできない", new[] { "体に悪い", "と", "知りながら", "タバコをやめる", "こと", "は", "できない" }];
        yield return ["いつもどうり", new[] { "いつもどうり" }];
        yield return ["微笑みはまぶしすぎる", new[] { "微笑み", "は", "まぶしすぎる" }];
        yield return ["うかつすぎる", new[] { "うかつすぎる" }];
        yield return ["優しすぎそのうえカッコいいの", new[] { "優しすぎ", "そのうえ", "カッコいい", "の" }];
        yield return ["内心ドキッとした", new[] { "内心", "ドキッと", "した" }];
        yield return ["ドキっとしたからって", new[] { "ドキっと", "した", "からって" }];
        yield return ["実はさっきチラッと見えたんだけど", new[] { "実は", "さっき", "チラッと", "見えた", "んだ", "けど" }];
        yield return ["この本は複雑すぎるから", new[] { "この", "本", "は", "複雑", "すぎる", "から" }];
        yield return ["かわいいです", new[] { "かわいい", "です" }];
        yield return ["なんだから", new[] { "なん", "だから" }];
        yield return ["名付けたい", new[] { "名付けたい" }];
        yield return ["切なくなってしまう", new[] { "切なく", "なってしまう" }];
        yield return ["誰かいなくなった", new[] { "誰か", "いなくなった" }];
        yield return ["思い出すな", new[] { "思い出す", "な" }];
        yield return ["かなって思ったら", new[] { "かな", "って", "思ったら" }];
        yield return ["出世を望んでいたって言っていた", new[] { "出世", "を", "望んでいた", "って", "言っていた" }];
        yield return ["考えるってこれ以上", new[] { "考える", "って", "これ以上" }];
        yield return ["法律にかなっているさま", new[] { "法律", "に", "かなっている", "さま" }];
        yield return ["こんなもんでいいかな", new[] { "こんな", "もん", "で", "いい", "かな" }];
        yield return ["怖かねえ", new[] { "怖", "か", "ねえ" }];
        yield return ["というかね、私は", new[] { "という", "か", "ね", "私", "は" }];
        yield return ["俺はこれからどうする", new[] { "俺", "は", "これから", "どう", "する" }];
        yield return ["顔どころか名前も知らない", new[] { "顔", "どころか", "名前", "も", "知らない" }];
        yield return ["風はそれほど冷たくない", new[] { "風", "は", "それほど", "冷たくない" }];
        yield return ["それでお前さんはどうする", new[] { "それで", "お前さん", "は", "どう", "する" }];
        yield return ["まあ、いいや", new[] { "まあ", "いい", "や" }];
        yield return ["もういいや", new[] { "もう", "いい", "や" }];
        yield return ["どこぞの惑星", new[] { "どこぞ", "の", "惑星" }];
        yield return ["そこらへんに座って", new[] { "そこらへん", "に", "座って" }];
        yield return ["実験を行なうにあたって", new[] { "実験", "を", "行なう", "にあたって" }];
        yield return ["雨が頭にあたりはじめた", new[] { "雨", "が", "頭", "に", "あたり", "はじめた" }];
        yield return ["江戸三大道場", new[] { "江戸", "三大", "道場" }];
        yield return ["何やらせてやろうか", new[] { "何", "やらせてやろう", "か" }];
        yield return ["その少女は元よりそこにいた", new[] { "その", "少女", "は", "元より", "そこ", "に", "いた" }];
        yield return ["足の元より離れる", new[] { "足", "の", "元", "より", "離れる" }];
        yield return ["またまた遅刻した", new[] { "またまた", "遅刻した" }];
        yield return ["彼のわりにいいセンスだ", new[] { "彼", "の", "わりに", "いい", "センス", "だ" }];
        yield return ["ことすら難しい", new[] { "こと", "すら", "難しい" }];
        yield return ["投下しました", new[] { "投下しました" }];
        yield return ["そんなのでいいと思ってるの", new[] { "そんな", "ので", "いい", "と", "思ってる", "の" }];
        yield return ["だけが墓参りしてた", new[] { "だけ", "が", "墓参り", "してた" }];
        yield return ["はいいんだけどな", new[] { "は", "いい", "んだ", "けど", "な" }];
        yield return ["反論は認めません", new[] { "反論", "は", "認めません" }];
        yield return ["見たような気がする", new[] { "見た", "ような気がする" }];
        yield return ["幽霊を見たような顔つきをしていた", new[] { "幽霊", "を", "見た", "ような", "顔つき", "を", "していた" }];
        // Sudachi tags 素 a suffix and hands 振り to the user-dic 振りをする; 素振り is the noun
        yield return ["嫌がるような素振りをする。", new[] { "嫌がる", "ような", "素振り", "を", "する" }];
        yield return ["元気になる", new[] { "元気", "に", "なる" }];
        yield return ["半端なかった", new[] { "半端なかった" }];
        yield return ["一人ですね", new[] { "一人", "です", "ね" }];
        yield return ["行事がある", new[] { "行事", "が", "ある" }];
        yield return ["当てられたものになる", new[] { "当てられた", "ものになる" }];
        yield return ["ことができず", new[] { "ことができず" }];
        yield return ["一生一度だけの忘られぬ約束", new[] { "一生", "一度だけ", "の", "忘られぬ", "約束" }];
        yield return ["やらずにこの路線でよかったのに", new[] { "やらずに", "この", "路線", "で", "よかった", "のに" }];
        yield return ["歌ってしまいそう", new[] { "歌ってしまいそう" }];
        yield return ["しまいそう", new[] { "しまいそう" }];
        yield return ["何ですか", new[] { "何", "ですか" }];
        yield return ["浮かれたいから", new[] { "浮かれたい", "から" }];
        yield return ["なくなっちゃう", new[] { "なくなっちゃう" }];
        yield return ["になりそうだけど", new[] { "に", "なりそう", "だけど" }];
        yield return ["これは辛い選択になりそうだな", new[] { "これ", "は", "辛い", "選択", "に", "なりそう", "だ", "な" }];
        yield return ["はっきりしそうだな", new[] { "はっきり", "しそう", "だ", "な" }];
        yield return ["泣きそうなんだけど", new[] { "泣きそう", "なんだ", "けど" }];
        yield return ["これですね", new[] { "これ", "です", "ね" }];
        yield return ["忘れなく", new[] { "忘れなく" }];
        yield return ["じゃないですか", new[] { "じゃない", "ですか" }];
        yield return ["純粋さ健気さ", new[] { "純粋さ", "健気さ" }];
        yield return ["着てたからね", new[] { "着てた", "から", "ね" }];
        yield return ["仕出かすからだと思います", new[] { "仕出かす", "から", "だ", "と", "思います" }];
        yield return ["ここ……からだよね？", new[] { "ここ", "から", "だよね" }];
        yield return ["みんながした", new[] { "みんな", "が", "した" }];
        yield return ["ほうが速いと", new[] { "ほう", "が", "速い", "と" }];
        yield return ["注意してください", new[] { "注意してください" }];
        yield return ["昨日といいどうしてこう", new[] { "昨日", "といい", "どうして", "こう" }];
        yield return ["いっぱいきそう", new[] { "いっぱい", "きそう" }];
        yield return ["仲良しになったら", new[] { "仲良し", "に", "なったら" }];
        yield return ["全くといっていい", new[] { "全く", "と", "いって", "いい" }];
        yield return ["発狂しそうなんだ", new[] { "発狂しそう", "なんだ" }];
        yield return ["引き上げられた", new[] { "引き上げられた" }];
        yield return ["をつかむため", new[] { "を", "つかむ", "ため" }];
        yield return ["ときが自分", new[] { "とき", "が", "自分" }];
        yield return ["もうこころ", new[] { "もう", "こころ" }];
        yield return ["届けしたら", new[] { "届け", "したら" }];
        yield return ["届出さなかったの", new[] { "届", "出さなかった", "の" }];
        yield return ["お答えする", new[] { "お", "答え", "する" }];
        yield return ["お答えしましょう", new[] { "お", "答え", "しましょう" }];
        yield return ["おまえら低いんだよ", new[] { "おまえら", "低い", "んだ", "よ" }];
        yield return ["すべてがかかっていると思いながら", new[] { "すべて", "が", "かかっている", "と", "思いながら" }];
        yield return ["がいないとこの", new[] { "が", "いない", "と", "この" }];
        yield return ["エロいと思っちゃう", new[] { "エロい", "と", "思っちゃう" }];
        yield return ["変わり映えしない", new[] { "変わり映え", "しない" }];
        yield return ["あなたがいなきゃこんな計画思いつかなかった", new[] { "あなた", "が", "いなきゃ", "こんな", "計画", "思いつかなかった" }];
        yield return ["見たかったです", new[] { "見たかった", "です" }];
        yield return ["出来て楽しかったな", new[] { "出来て", "楽しかった", "な" }];
        yield return ["つかってください", new[] { "つかってください" }];
        yield return ["誰もが思ってた", new[] { "誰も", "が", "思ってた" }];
        yield return ["参考にしたらしい", new[] { "参考にした", "らしい" }];
        yield return ["狙いやすそうで", new[] { "狙い", "やすそう", "で" }];
        yield return ["予定はございませんので", new[] { "予定", "は", "ございません", "ので" }];
        yield return ["犬はトラックにはねられた", new[] { "犬", "は", "トラック", "に", "はねられた" }];
        yield return ["仕事してください", new[] { "仕事してください" }];
        yield return ["おいかけっこしましょ", new[] { "おいかけっこ", "しましょ" }];
        yield return ["イラストカードが付きます", new[] { "イラスト", "カード", "が", "付きます" }];
        yield return ["じゃないかしら", new[] { "じゃない", "かしら" }];
        yield return ["いつか本当に", new[] { "いつか", "本当に" }];
        yield return ["言い方もします", new[] { "言い方", "も", "します" }];
        yield return ["何でこれ", new[] { "何で", "これ" }];
        yield return ["こういう物語ができるんだ", new[] { "こういう", "物語", "が", "できる", "んだ" }];
        yield return ["といったところでしょうか", new[] { "といった", "ところ", "でしょうか" }];
        yield return ["広めたいと思っている", new[] { "広めたい", "と", "思っている" }];
        yield return ["やらしいです", new[] { "やらしい", "です" }];
        yield return ["荒いとこもある", new[] { "荒い", "とこ", "も", "ある" }];
        yield return ["あったかいとこ行こう", new[] { "あったかい", "とこ", "行こう" }];
        yield return ["ぶっちゃけ話", new[] { "ぶっちゃけ", "話" }];
        yield return ["いけないわー", new[] { "いけない", "わ" }];
        yield return ["社長としてやっていけないわ", new[] { "社長", "として", "やっていけない", "わ" }];
        yield return ["よくわかんないけど", new[] { "よく", "わかんない", "けど" }];
        yield return ["ほうがいいんじゃないの", new[] { "ほうがいい", "ん", "じゃない", "の" }];
        yield return ["こんなんじゃ", new[] { "こんなん", "じゃ" }];
        yield return ["増やしたほうがいいな", new[] { "増やした", "ほうがいい", "な" }];
        yield return ["屈しやすいものだ", new[] { "屈し", "やすい", "もの", "だ" }];
        yield return ["目をもっている", new[] { "目", "を", "もっている" }];
        yield return ["これが君のなすべきものだ", new[] { "これ", "が", "君", "の", "なすべき", "もの", "だ" }];
        yield return ["泥棒をつかまえた", new[] { "泥棒", "を", "つかまえた" }];
        yield return ["金もないし友達もいません", new[] { "金", "も", "ない", "し", "友達", "も", "いません" }];
        yield return ["出来たからほら見てよ", new[] { "出来た", "から", "ほら", "見て", "よ" }];
        yield return ["眠いからもう寝るね", new[] { "眠い", "から", "もう", "寝る", "ね" }];
        yield return ["見本通りに", new[] { "見本", "通り", "に" }];
        yield return ["不適応", new[] { "不", "適応" }];
        yield return ["良いそうです", new[] { "良いそう", "です" }];
        yield return ["むらむらとわいた", new[] { "むらむら", "と", "わいた" }];
        yield return ["否定しちゃいけない", new[] { "否定しちゃ", "いけない" }];
        yield return ["観たいです", new[] { "観たい", "です" }];
        yield return ["あんたはわからん", new[] { "あんた", "は", "わからん" }];
        yield return ["見られたくないとこ", new[] { "見られたくない", "とこ" }];
        yield return ["三十八", new[] { "三十", "八" }];
        yield return ["五十七歳", new[] { "五十", "七", "歳" }];
        yield return ["六十一歳", new[] { "六十", "一", "歳" }];
        yield return ["九十九人", new[] { "九十", "九", "人" }];
        yield return ["三千万", new[] { "三千", "万" }];
        yield return ["百二十三", new[] { "百", "二十", "三" }];
        yield return ["四百五十六", new[] { "四百", "五十", "六" }];
        yield return ["エロそうだヤバそうだ", new[] { "エロそう", "だ", "ヤバそう", "だ" }];
        yield return ["睡眠を十分にとってください", new[] { "睡眠", "を", "十分", "にとって", "ください" }];
        yield return ["そうなんだけど", new[] { "そう", "なんだ", "けど" }];
        yield return ["進んでない", new[] { "進んでない" }];
        yield return ["一回だけであとは言わない", new[] { "一回", "だけ", "で", "あと", "は", "言わない" }];
        yield return ["ご親切に恐縮しております", new[] { "ご親切に", "恐縮しております" }];
        yield return ["官吏となっておる者がある", new[] { "官吏", "と", "なっておる", "者", "が", "ある" }];
        yield return ["間違えておられたようですね", new[] { "間違えて", "おられた", "ようです", "ね" }];
        yield return ["人気のせいな", new[] { "人気", "の", "せい", "な" }];
        yield return ["コレはアレ", new[] { "コレ", "は", "アレ" }];
        yield return ["上に文字があったり", new[] { "上", "に", "文字", "が", "あったり" }];
        yield return ["言っただろ", new[] { "言った", "だろ" }];
        // yield return ["嵐が起ころうとしている", new[] { "嵐", "が", "起ころうとしている" }];
        yield return ["知らないでしょう", new[] { "知らない", "でしょう" }];
        yield return ["読まないでしょう", new[] { "読まない", "でしょう" }];
        yield return ["来ないでしょう", new[] { "来ない", "でしょう" }];
        yield return ["何もかもがめんどい", new[] { "何もかも", "が", "めんどい" }];
        yield return ["なにもかもがめんどい", new[] { "なにもかも", "が", "めんどい" }];
        yield return ["あいつ規制されりゃいいのに", new[] { "あいつ", "規制されりゃ", "いい", "のに" }];
        yield return ["塗ってみようと思って", new[] { "塗ってみよう", "と", "思って" }];
        yield return ["肩を並べられなかった", new[] { "肩を並べられなかった" }];
        yield return ["じゃなくて良かった", new[] { "じゃなくて", "良かった" }];
        yield return ["申し訳なさそう", new[] { "申し訳なさそう" }];
        yield return ["決まってたし", new[] { "決まってた", "し" }];
        yield return ["決まっている", new[] { "決まっている" }];
        yield return ["恐れ入りました", new[] { "恐れ入りました" }];
        yield return ["はうまい", new[] { "は", "うまい" }];
        yield return ["弾け飛びました", new[] { "弾け飛びました" }];
        yield return ["ぶっこんでいるようで", new[] { "ぶっこんでいる", "よう", "で" }];
        yield return ["であるようだ", new[] { "である", "ようだ" }];
        yield return ["なかったようで安心した", new[] { "なかった", "よう", "で", "安心した" }];
        yield return ["食べようか", new[] { "食べよう", "か" }];
        yield return ["じゃないけど下手に", new[] { "じゃない", "けど", "下手", "に" }];
        yield return ["的にそうではない", new[] { "的", "に", "そう", "ではない" }];
        yield return ["恋の終わりではなく", new[] { "恋", "の", "終わり", "ではなく" }];
        yield return ["問題ではなかった", new[] { "問題", "ではなかった" }];
        yield return ["入り込めなかった", new[] { "入り込めなかった" }];
        yield return ["がいまいちなんだよ", new[] { "が", "いまいち", "なんだ", "よ" }];
        yield return ["脱がしにかかってる", new[] { "脱がし", "に", "かかってる" }];
        yield return ["必死になってる", new[] { "必死になってる" }];
        yield return ["臆病風に吹かれていた", new[] { "臆病風に吹かれていた" }];
        yield return ["安心させた", new[] { "安心させた" }];
        yield return ["人が好きそうだ", new[] { "人", "が", "好きそう", "だ" }];
        yield return ["もっていこうとする", new[] { "もっていこう", "とする" }];
        yield return ["増やして", new[] { "増やして" }];
        yield return ["ぜいたくで", new[] { "ぜいたく", "で" }];
        yield return ["したくらいで", new[] { "した", "くらい", "で" }];
        // TODO: Sudachi greedily absorbs も into もう — needs resegmentation or user_dic fix
        // yield return ["でもうまく人", new[] { "でも", "うまく", "人" }];
        yield return ["好き嫌いもしないように", new[] { "好き嫌い", "も", "しない", "ように" }];
        yield return ["のどこが思える", new[] { "の", "どこ", "が", "思える" }];
        yield return ["調子にのらないほうが", new[] { "調子にのらない", "ほう", "が" }];
        yield return ["こなさそう", new[] { "こなさそう" }];
        yield return ["伸びてこなさそう", new[] { "伸びてこなさそう" }];
        yield return ["出来なさそう", new[] { "出来なさそう" }];
        yield return ["食べなさそう", new[] { "食べなさそう" }];
        yield return ["手にとって", new[] { "手にとって" }];
        yield return ["早く杯を手にしてほしいのだがな", new[] { "早く", "杯", "を", "手にして", "ほしい", "の", "だが", "な" }];
        yield return ["私にとっては少しおかしいです", new[] { "私", "にとって", "は", "少し", "おかしい", "です" }];
        yield return ["パーティーは", new[] { "パーティー", "は" }];
        yield return ["彼以上のばかはいない", new[] { "彼", "以上", "の", "ばか", "は", "いない" }];
        yield return ["君がいないと淋しい", new[] { "君", "が", "いない", "と", "淋しい" }];
        yield return ["思いきって", new[] { "思いきって" }];
        yield return ["思いきっている", new[] { "思いきっている" }];
        // 信じ/疲れ split by Sudachi as stem + きっ; the kana 連用形 te-stem of the compound verb's
        // 切る must not be re-cut into a quotative って (信じき|って) — 信じ切る/疲れ切る are JMDict entries.
        yield return ["信じきっている", new[] { "信じきっている" }];
        yield return ["疲れきっている", new[] { "疲れきっている" }];
        yield return ["大事になります", new[] { "大事", "に", "なります" }];
        yield return ["元気にします", new[] { "元気", "に", "します" }];
        yield return ["ご迷惑おかけしてすみません", new[] { "ご迷惑", "おかけして", "すみません" }];
        yield return ["不便をおかけすることを謝ります", new[] { "不便", "を", "おかけする", "こと", "を", "謝ります" }];
        yield return ["お手数おかけし申し訳ないが", new[] { "お手数", "おかけし", "申し訳ない", "が" }];
        yield return ["私はあなたにお手数をおかけました", new[] { "私", "は", "あなた", "に", "お手数", "を", "お", "かけました" }];
        yield return ["ここにおかけなさい", new[] { "ここ", "に", "お", "かけなさい" }];
        yield return ["弾き出されてる", new[] { "弾き出されてる" }];
        yield return ["ぶっちゃけ", new[] { "ぶっちゃけ" }];
        yield return ["賢人たち", new[] { "賢人", "たち" }];
        yield return ["差ついた", new[] { "差", "ついた" }];
        yield return ["ですら", new[] { "ですら" }];
        yield return ["でさえ", new[] { "でさえ" }];
        yield return ["みごとにやってのける", new[] { "みごと", "に", "やってのける" }];
        yield return ["いる", new[] { "いる" }];
        yield return ["お下がり", new[] { "お下がり" }];
        yield return ["みんなにうらやましがられている", new[] { "みんな", "に", "うらやましがられている" }];
        yield return ["悪がられて", new[] { "悪がられて" }];
        yield return ["期待されがちなので男女", new[] { "期待され", "がち", "なので", "男女" }];
        yield return ["とぎれがちに話す", new[] { "とぎれがち", "に", "話す" }];
        yield return ["さほど", new[] { "さほど" }];
        yield return ["大きさほどもある", new[] { "大きさ", "ほど", "も", "ある" }];
        yield return ["しかいない", new[] { "しか", "いない" }];
        yield return ["掴めていない", new[] { "掴めていない" }];
        yield return ["振り回されたいな", new[] { "振り回されたい", "な" }];
        yield return ["さぼっている", new[] { "さぼっている" }];
        yield return ["のままで来る", new[] { "の", "まま", "で", "来る" }];
        yield return ["彼はどなりすぎて声をからした", new[] { "彼", "は", "どなりすぎて", "声", "を", "からした" }];
        yield return ["そうしたいからしただけだ", new[] { "そうしたい", "から", "した", "だけ", "だ" }];
        yield return ["推し続けている", new[] { "推し", "続けている" }];
        yield return ["少し直せたら", new[] { "少し", "直せたら" }];
        yield return ["良いほう", new[] { "良い", "ほう" }];
        yield return ["いいえ", new[] { "いいえ" }];
        yield return ["割り当てられた", new[] { "割り当てられた" }];
        yield return ["綺麗だけど近よりがたいよね", new[] { "綺麗", "だけど", "近より", "がたい", "よね" }];
        yield return ["そうなんじゃない", new[] { "そう", "なん", "じゃない" }];
        yield return ["なんというかすみません", new[] { "なんというか", "すみません" }];
        // TODO: めんどくそがる (colloquial めんどくさがる) not in JMDict
        // yield return ["めんどくそがる", new[] { "めんどくそがる" }];
        yield return ["がなんで終わった", new[] { "が", "なんで", "終わった" }];
        yield return
        [
            "てか最近ファン層は円盤すら買わないからそいつらから金とるってのは無謀",
            new[] { "てか", "最近", "ファン層", "は", "円盤", "すら", "買わない", "から", "そいつら", "から", "金", "とる", "ってのは", "無謀" }
        ];
        // Quotative って where Sudachi strands the preceding verb's final mora onto an OOV って-blob
        // (なる→な+るって) or an interjection (従→従+えっ+て): the verb must be rescued whole and って
        // kept as a particle, never dropped as an unresolvable blob.
        // yield return ["貴方たちって民主主義を否定する", new[] { "貴方たち", "って", "民主主義", "を", "否定する" }];
        yield return ["展開されているっていうのは", new[] { "展開されている", "っていう", "の", "は" }];
        yield return ["ようにしてあるっていうだけでも", new[] { "ようにしてある", "っていう", "だけ", "でも" }];
        yield return ["お嫁さんになるって約束した", new[] { "お嫁さん", "に", "なる", "って", "約束した" }];
        yield return ["癇に障るってのはわかる", new[] { "癇に障る", "ってのは", "わかる" }];
        yield return ["指示に従えってことか", new[] { "指示", "に", "従え", "って", "こと", "か" }];
        yield return ["殴り合えってわけだな", new[] { "殴り合え", "って", "わけ", "だ", "な" }];
        yield return ["寄ってくるっていう話", new[] { "寄ってくる", "っていう", "話" }];
        // Godan verbs whose final mora Sudachi strands onto the って thief (mis-tagged
        // interjection/adverb/auxiliary): the verb must be reconstituted, not dropped.
        yield return ["読むって約束した", new[] { "読む", "って", "約束した" }];
        yield return ["泳ぐって言うの", new[] { "泳ぐ", "って", "言う", "の" }];
        yield return ["話すってことか", new[] { "話す", "って", "こと", "か" }];
        // って before a sentence-ending particle is the quotative, not a te-form (待つって blob).
        yield return ["待つってさ", new[] { "待つ", "って", "さ" }];
        yield return ["やめるってね", new[] { "やめる", "って", "ね" }];
        // って + kana いう fuses into the relativiser っていう (= という), like ってのは.
        yield return ["行くっていう話", new[] { "行く", "っていう", "話" }];
        // Quotative って Sudachi glues onto a volitional predicate before いう must split back out and
        // cluster っていう (しようって|いう → しよう|っていう, 来ようって|いう → 来よう|っていう). A te-form って
        // (黙って) must NOT.
        yield return ["何をしようっていうんだ", new[] { "何", "を", "しよう", "っていう", "んだ" }];
        yield return ["来ようっていう話", new[] { "来よう", "っていう", "話" }];
        yield return ["黙っていう", new[] { "黙って", "いう" }];
        // 遠 is a Sudachi suffix, so after なければ the lattice split 遠出 → 遠[suffix]|出はな[OOV]; a
        // 遠出 user-dict entry keeps it whole (guards the user_dic.dic regen).
        yield return ["事態がなければ遠出はないって話だ", new[] { "事態", "が", "なければ", "遠出", "は", "ない", "って", "話", "だ" }];
        // Compound noun whose final kanji Sudachi steals into a verb te-form before って
        // (自意識 → 自|意|識っ[識る]): de-verbed so the compound matcher reforms 自意識 and っていう clusters.
        yield return ["自意識っていうのがない", new[] { "自意識", "っていう", "の", "が", "ない" }];
        yield return ["認識っていう", new[] { "認識", "っていう" }];
        // Sudachi mis-tags a compound noun's leading bare kanji as an adjective stem and steals って's っ
        // into the final kanji's verb te-form (若造 → 若[若い]|造っ[造る]): de-verbed so 若造 reforms + って splits.
        yield return ["まだまだ若造ってことか", new[] { "まだまだ", "若造", "って", "こと", "か" }];
        // Katakana noun whose tail mora(s) a quotative って steals: サナダムシ→サナダ|ムシっ[ムシる]|て,
        // エリア→エリ|アっての[idiom あっての]. Reattach the katakana word and split って back out.
        yield return ["サナダムシって食べれるの", new[] { "サナダムシ", "って", "食べれる", "の" }];
        yield return ["天使エリアってのが", new[] { "天使", "エリア", "って", "の", "が" }];
        // って stealing the な of interrogative なに(何): ってな|に (fused) and って|な|に (split) → って|なに.
        yield return ["天使エリアってなに", new[] { "天使", "エリア", "って", "なに" }];
        yield return ["これってなに", new[] { "これ", "って", "なに" }];
        // だって mis-split by Sudachi as だっ(verb だつ)+て after a noun must rebuild the particle,
        // never steal the copula だ into a fake verb (将校だ → 将校 + past).
        yield return ["政治将校だっている", new[] { "政治将校", "だって", "いる" }];
        // Sudachi fuses a compound's final kanji with って into a homograph verb te-form, stealing the
        // boundary (結|果って[=果て]→結果, 偶|然って[=然て]→偶然): re-tag the lead kanji as a noun so the
        // compound matcher reforms it and って splits back out.
        yield return ["結果ってわけか", new[] { "結果", "って", "わけ", "か" }];
        yield return ["こんな偶然ってあるの", new[] { "こんな", "偶然", "って", "ある", "の" }];
        // Quotative って steals the final う mora off a kana interjection (ありがと|うっ|て): reattach the
        // う and split って back out.
        yield return ["ありがとうって言われた", new[] { "ありがとう", "って", "言われた" }];
        // Question か + quotative って that Sudachi fuses into the adverb かつて after a predicate
        // (じゃない+か+って): split back out so って separates and the か rejoins じゃない as じゃないか.
        // A genuine かつて ("formerly") is left whole.
        yield return ["じゃないかって思った", new[] { "じゃないか", "って", "思った" }];
        yield return ["かつて栄えた街並み", new[] { "かつて", "栄えた", "街並み" }];
        // Quotative って steals the 連用形 く of an i-adjective (Sudachi reads it as the verb 来る):
        // すご|くっ[くる]|て → すごく + って, 早[Adverb]|くっ|て → 早く + って. A genuine 来る te-form never
        // follows a bare i-adj stem, and 送る (おくって) keeps its hiragana お head out.
        yield return ["すごくってさ", new[] { "すごく", "って", "さ" }];
        yield return ["嬉しくってさ", new[] { "嬉しく", "って", "さ" }];
        // Quotative って steals the tail mora of a noun/nominalised word into an OOV homograph token:
        // 寒|さって[さて]→寒さ, 婆|さ|んって[んて]→婆さん, 繋|がりっ[Adverb]→繋がり. The mora reattaches via a
        // JMDict lookup, so genuine te-forms (黙って) and the copula だって are left whole.
        yield return ["繋がりってのが", new[] { "繋がり", "って", "の", "が" }];
        yield return ["婆さんってどういうことよ", new[] { "婆さん", "って", "どういう", "こと", "よ" }];
        // The same lookup reattach reforms お〜さん honorific compounds the lookback also covers:
        // お|じい|さ|んって → おじいさん, お|ばあ|さ|んって → おばあさん.
        yield return ["おじいさんって言った", new[] { "おじいさん", "って", "言った" }];
        yield return ["おばあさんって呼んだ", new[] { "おばあさん", "って", "呼んだ" }];
        // A trailing particle makes Sudachi split んって as んっ[Interjection]|て, which the verb-shape gate
        // skips — the dedicated んっ handler reattaches ん so the same words still reform: 婆さん, おじいさん.
        yield return ["婆さんってね", new[] { "婆さん", "って", "ね" }];
        yield return ["おじいさんってね", new[] { "おじいさん", "って", "ね" }];
        // ゆに is a name before くん; neither kana may be dropped as a stutter.
        yield return ["ゆにくんって", new[] { "ゆに", "くん", "って" }];
        // After a te-form, the いたって homograph is いた(past of いる) + quotative って, not the adverb
        // いたって ("extremely"); the adverb (no preceding て-form) is left whole.
        yield return ["待っていたっていうのに", new[] { "待っていた", "っていう", "のに" }];
        yield return ["いたって元気です", new[] { "いたって", "元気", "です" }];
        // Particle/suffix whose tail って Sudachi fuses into an OOV homograph: あんた|達って[達て]→達,
        // と|かっ[買う]|て from とか+って→か. Gated tightly: にて, the adverb たって, and 飼って/勝手 are safe.
        yield return ["あんた達ってさ", new[] { "あんた", "達", "って", "さ" }];
        yield return ["りんごとかっていう話", new[] { "りんご", "とか", "っていう", "話" }];
        // 〜って negative controls: the と-gated か split must not touch 飼ってる/勝手に, and にて stays literary.
        yield return ["ペットを飼ってるんだ", new[] { "ペット", "を", "飼ってる", "んだ" }];
        yield return ["勝手に決めるな", new[] { "勝手に", "決める", "な" }];
        yield return ["会議室にて行う", new[] { "会議室", "にて", "行う" }];
        // Broadened EndsWithTsu lets genuine fused って-adverbs into the reattach block; the JMDict lookup
        // gate finds no stolen-mora reform, so they stay whole even mid-sentence after a content word.
        yield return ["彼はかえって怒った", new[] { "彼", "は", "かえって", "怒った" }];
        yield return ["今ではかつての面影もない", new[] { "今", "では", "かつて", "の", "面影", "も", "ない" }];
        yield return ["とろいな", new[] { "とろい", "な" }];
        yield return ["なんでもかんでも", new[] { "なんでもかんでも" }];
        yield return ["しないかい", new[] { "しない", "かい" }];
        // yield return
        // [
        //     "参拝しちゃいかんという人がいます",
        //     new[] { "参拝しちゃ", "いかん", "という", "人", "が", "います" }
        // ];
        // yield return ["人をひやかしちゃいやよ", new[] { "人", "を", "ひやかしちゃ", "いや", "よ" }];
        yield return ["しちゃいたい", new[] { "しちゃいたい" }];
        yield return ["けがなどをしないように", new[] { "けが", "など", "を", "しない", "ように" }];
        // 買い支える is not in JMDict, so it splits to noun 買い支え + たい
        yield return ["買い支えたいと思う", new[] { "買い支え", "たい", "と", "思う" }];
        yield return ["おじゃましています", new[] { "おじゃましています" }];
        yield return ["とかいらんから", new[] { "とか", "いらん", "から" }];
        yield return ["ということだろうけど", new[] { "という", "こと", "だろう", "けど" }];
        yield return ["のはわからなくもない", new[] { "の", "は", "わからなく", "も", "ない" }];
        yield return ["変わっていくだろう", new[] { "変わっていく", "だろう" }];
        yield return ["見せなきゃいけなくなって", new[] { "見せなきゃ", "いけなく", "なって" }];
        yield return ["私じゃなくなるような瞬間があって", new[] { "私", "じゃ", "なくなる", "ような", "瞬間", "が", "あって" }];
        yield return ["効いててかなりぬくい", new[] { "効いてて", "かなり", "ぬくい" }];
        yield return ["撮影してていつもは", new[] { "撮影してて", "いつも", "は" }];
        yield return ["むしろいないほうが珍しい", new[] { "むしろ", "いない", "ほう", "が", "珍しい" }];
        yield return ["旅行にいきたい", new[] { "旅行", "に", "いきたい" }];
        yield return ["見ててこんな話あったっけ", new[] { "見てて", "こんな", "話", "あった", "っけ" }];
        yield return ["いじめとかある", new[] { "いじめ", "とか", "ある" }];
        yield return ["となったらしい", new[] { "となった", "らしい" }];
        yield return ["基地外が必死過ぎ", new[] { "基地外", "が", "必死", "過ぎ" }];
        yield return ["調整のせいとか", new[] { "調整", "の", "せい", "とか" }];
        yield return ["はっしていない", new[] { "はっしていない" }];
        yield return ["無理さえしなければ", new[] { "無理", "さえ", "しなければ" }];
        yield return ["ところで", new[] { "ところで" }];
        yield return ["外に出て", new[] { "外", "に", "出て" }];
        yield return ["大人しそうな顔", new[] { "大人しそう", "な", "顔" }];
        yield return ["おとなしそうなようすにだまされた", new[] { "おとなしそう", "な", "ようす", "に", "だまされた" }];
        yield return ["勝手に入る", new[] { "勝手に", "入る" }];
        yield return ["後継ぎする", new[] { "後継ぎ", "する" }];
        yield return ["なすまん", new[] { "な", "すまん" }];
        yield return ["強いんだね", new[] { "強い", "んだ", "ね" }];
        yield return ["次がある", new[] { "次", "が", "ある" }];
        yield return ["のせいですね", new[] { "の", "せい", "です", "ね" }];
        yield return ["それただの怪しい人ですし", new[] { "それ", "ただ", "の", "怪しい", "人", "です", "し" }];
        yield return ["ごときが知る", new[] { "ごとき", "が", "知る" }];
        yield return ["山にはさまれて", new[] { "山", "に", "はさまれて" }];
        // TODO: Too specific - Sudachi misparsing とかすんで as とか + すんで
        // yield return ["物がぼんやりとかすんで見える", new[] { "物", "が", "ぼんやり", "と", "かすんで", "見える" }];
        yield return ["どなた様でございましょうか", new[] { "どなた", "様", "でございましょう", "か" }];
        yield return ["読んでくださりありがとうございました", new[] { "読んでくださり", "ありがとうございました" }];
        yield return ["ふざけんな", new[] { "ふざけんな" }];
        yield return ["観終わってた", new[] { "観", "終わってた" }];
        yield return ["意味深終わり", new[] { "意味深", "終わり" }];
        yield return ["今日とて居残りです", new[] { "今日", "とて", "居残り", "です" }];
        yield return ["堪能させていただきます", new[] { "堪能させて", "いただきます" }];
        yield return ["わからんからそう思った", new[] { "わからん", "から", "そう", "思った" }];
        yield return ["うちからそうなっても", new[] { "うち", "から", "そう", "なって", "も" }];
        yield return ["上映会やな", new[] { "上映", "会", "や", "な" }];
        yield return ["以上書いてください", new[] { "以上", "書いてください" }];
        yield return ["してしまったのがいまだに忘れられないし", new[] { "してしまった", "の", "が", "いまだに", "忘れられない", "し" }];
        yield return ["彼ははんぱじゃなく", new[] { "彼", "は", "はんぱじゃなく" }];
        yield return ["許さないじゃなくてさ", new[] { "許さない", "じゃなくて", "さ" }];
        yield return ["じゃなかったです", new[] { "じゃなかった", "です" }];
        yield return ["彼女は苦しげにうめいて横たわった", new[] { "彼女", "は", "苦しげ", "に", "うめいて", "横たわった" }];
        yield return ["こんな幼げな少女", new[] { "こんな", "幼げ", "な", "少女" }];
        yield return ["寂しげな表情", new[] { "寂しげな", "表情" }];
        yield return ["嬉しげに笑う", new[] { "嬉しげ", "に", "笑う" }];
        yield return ["嬉しさで胸が熱くなる", new[] { "嬉しさ", "で", "胸が熱くなる" }];
        yield return ["わたしにはちょっとわかりかねますので", new[] { "わたし", "には", "ちょっと", "わかりかねます", "ので" }];
        yield return ["腕をつかまれて路地", new[] { "腕", "を", "つかまれて", "路地" }];
        yield return ["別にマイナスにならん", new[] { "別に", "マイナス", "に", "ならん" }];
        yield return ["遊びばかりはだめだよ", new[] { "遊び", "ばかり", "は", "だめ", "だ", "よ" }];
        yield return ["最中でも", new[] { "最中", "でも" }];
        yield return ["小動物好き物好き", new[] { "小動物", "好き", "物好き" }];
        yield return ["知れないですか", new[] { "知れない", "ですか" }];
        yield return ["かも知れないですね", new[] { "かも知れない", "です", "ね" }];
        yield return ["匙ですくう", new[] { "匙", "で", "すくう" }];
        yield return ["デカかったクドくない", new[] { "デカかった", "クドくない" }];
        yield return ["決めたらしい教われたらしい", new[] { "決めた", "らしい", "教われた", "らしい" }];
        yield return ["臆病なくせにとてもよい仲間だった", new[] { "臆病な", "くせに", "とても", "よい", "仲間", "だった" }];
        yield return ["あのねあのさ", new[] { "あのね", "あのさ" }];
        yield return ["これまでになかったような名優", new[] { "これまで", "に", "なかった", "ような", "名優" }];
        yield return ["確かめてちゃんと", new[] { "確かめて", "ちゃんと" }];
        yield return ["ことにしましょうってなった", new[] { "ことにしましょう", "って", "なった" }];
        yield return ["見てござる", new[] { "見て", "ござる" }];
        yield return ["彼がいうことはわけがわからない", new[] { "彼", "が", "いう", "こと", "は", "わけがわからない" }];
        yield return ["わけのわからないことをくどくど言う", new[] { "わけのわからない", "こと", "を", "くどくど", "言う" }];
        yield return ["ごくまれに", new[] { "ごくまれ", "に" }];
        yield return ["癒やされたかった", new[] { "癒やされたかった" }];
        yield return ["７時には帰ってきなさい", new[] { "７時", "には", "帰ってきなさい" }];
        yield return ["人はいますか", new[] { "人", "は", "います", "か" }];
        yield return ["トマトづくし", new[] { "トマト", "づくし" }];
        yield return ["見えざる関係性", new[] { "見えざる", "関係性" }];
        yield return ["だめだったら", new[] { "だめ", "だったら" }];
        yield return ["万事不都合の無いようにはからってくれ", new[] { "万事", "不都合", "の", "無い", "ように", "はからってくれ" }];
        yield return ["ではみなさん", new[] { "では", "みなさん" }];
        // TODO: Too specific - Sudachi misparsing とはがね as とは + が + ね
        // yield return ["鉄とはがね", new[] { "鉄", "と", "はがね" }];
        yield return ["抹茶とは", new[] { "抹茶", "とは" }];
        yield return ["当たりとはずれ", new[] { "当たり", "と", "はずれ" }];
        yield return ["工夫がされる", new[] { "工夫", "が", "される" }];
        yield return ["うまいことしたね", new[] { "うまいこと", "した", "ね" }];
        yield return
        [
// １４ is OOV, not in JMDict - only 人 counter is matched
            "ことしは新成人１４人のうち８人が避難先などから村の村民会館に集まりました",
            new[] { "ことし", "は", "新成人", "人", "の", "うち", "８人", "が", "避難先", "など", "から", "村", "の", "村民", "会館", "に", "集まりました" }
        ];
        yield return ["鬱が悪化する", new[] { "鬱", "が", "悪化する" }];
        yield return ["一部が手に入ればことし１年の願いがかなうとされています", new[] { "一部", "が", "手に入れば", "ことし", "１年", "の", "願い", "が", "かなう", "とされています" }];
        yield return ["汗を流しました", new[] { "汗を流しました" }];
        yield return ["気がついてる", new[] { "気がついてる" }];
        yield return ["ガスがついている", new[] { "ガス", "が", "ついている" }];
        yield return ["再開通", new[] { "再", "開通" }];
        yield return ["謝罪はあったにせよ", new[] { "謝罪", "は", "あった", "にせよ" }];
        yield return ["うそではないにしろ", new[] { "うそ", "ではない", "にしろ" }];
        yield return ["再生しているのではないかという兆候もある", new[] { "再生している", "の", "ではないか", "という", "兆候", "も", "ある" }];
        yield return ["会長になるのではないかという呼び声も高い", new[] { "会長", "に", "なる", "の", "ではないか", "という", "呼び声", "も", "高い" }];
        yield return ["普段着てる服", new[] { "普段", "着てる", "服" }];
        yield return ["エレガントなお洋服", new[] { "エレガントな", "お", "洋服" }];
        yield return ["老いてなお元気なこと", new[] { "老いて", "なお", "元気な", "こと" }];
        yield return ["何も口にせぬ", new[] { "何も", "口にせぬ" }];
        yield return ["切ねぇ", new[] { "切ねぇ" }];
        yield return ["何故人気がある", new[] { "何故", "人気がある" }];
        yield return ["バラしちゃってる", new[] { "バラしちゃってる" }];
        yield return ["気を使わせている", new[] { "気を使わせている" }];
        // TODO: 一段上 is a valid expression, needs better context-aware handling
        // yield return ["一段上がる", new[] { "一段", "上がる" }];
        yield return ["一段落ちる", new[] { "一段", "落ちる" }];
        yield return ["恐怖ですくむ", new[] { "恐怖", "で", "すくむ" }];
        yield return ["全員がたちすくみました", new[] { "全員", "が", "たちすくみました" }];
        yield return ["雪がないため", new[] { "雪", "が", "ない", "ため" }];
        yield return ["雪がなく", new[] { "雪", "が", "なく" }];
        yield return ["零れ落ちてる", new[] { "零れ落ちてる" }];
        // the なる negative fold now reaches the idiom entry (使い物にならない 1894370)
        yield return ["使い物にならんだろ", new[] { "使い物にならん", "だろ" }];
        yield return ["私とならんで走った", new[] { "私", "と", "ならんで", "走った" }];
        yield return ["のうえに", new[] { "の", "うえ", "に" }];
        yield return ["皇位についたが", new[] { "皇位", "に", "ついた", "が" }];
        yield return ["疱瘡がついたか", new[] { "疱瘡", "が", "ついた", "か" }];
        yield return ["折りたたみ式ついたて", new[] { "折りたたみ式", "ついたて" }];
        yield return ["いろいろな部分をもんだりこすったりすること", new[] { "いろいろな", "部分", "を", "もんだり", "こすったり", "する", "こと" }];
        yield return ["たまにはいいもんだよ", new[] { "たまに", "は", "いい", "もん", "だ", "よ" }];
        yield return ["歩みをはやめるのだった", new[] { "歩み", "を", "はやめる", "の", "だった" }];
        yield return ["たばこはやめると誓います", new[] { "たばこ", "は", "やめる", "と", "誓います" }];
        yield return
        [
            "私個人の生活についてとやかくうるさくいうのはやめてください",
            new[] { "私", "個人", "の", "生活", "について", "とやかく", "うるさく", "いう", "の", "は", "やめてください" }
        ];
        yield return ["こもりがちな人", new[] { "こもり", "がちな", "人" }];
        yield return ["長くはかからないでしょう", new[] { "長く", "は", "かからない", "でしょう" }];
        yield return ["人はいないでしょうね", new[] { "人", "は", "いない", "でしょう", "ね" }];
        yield return ["人はいないですね", new[] { "人", "は", "いない", "です", "ね" }];
        yield return ["猛者どもの集い", new[] { "猛者", "ども", "の", "集い" }];
        yield return ["うまいかまずいか", new[] { "うまい", "か", "まずい", "か" }];
        yield return ["守衛にとがめられた", new[] { "守衛", "に", "とがめられた" }];
        yield return ["問い合わせがたくさん", new[] { "問い合わせ", "が", "たくさん" }];
        yield return ["楽しみがたくさん", new[] { "楽しみ", "が", "たくさん" }];
        yield return ["ふくろうは", new[] { "ふくろう", "は" }];
        yield return ["筋をもんでくれ", new[] { "筋", "を", "もんでくれ" }];
        yield return ["いわきからさいたままで", new[] { "いわき", "から", "さいたま", "まで" }];
        yield return ["新型コロナウイルス", new[] { "新型コロナウイルス" }];
        yield return ["新型コロナウィルス", new[] { "新型コロナウィルス" }];
        yield return ["映画を見るとか食事をするとか", new[] { "映画", "を", "見る", "とか", "食事", "を", "する", "とか" }];
        yield return ["さもうれしそうに笑う", new[] { "さも", "うれしそう", "に", "笑う" }];
        yield return ["出しなに客が来る", new[] { "出しな", "に", "客", "が", "来る" }];
        yield return ["出しながら飛んで", new[] { "出しながら", "飛んで" }];
        yield return ["正直言いたい", new[] { "正直", "言いたい" }];
        yield return ["おとめにふさわしい振る舞い", new[] { "おとめ", "に", "ふさわしい", "振る舞い" }];
        yield return ["気がないのよ", new[] { "気がない", "の", "よ" }];
        yield return ["口論のあげくに殴り合いになった", new[] { "口論", "の", "あげく", "に", "殴り合い", "に", "なった" }];
        yield return ["お手数おかけします", new[] { "お手数", "おかけします" }];
        yield return ["３０分後におかけ直しください", new[] { "３０分", "後", "に", "お", "かけ直し", "ください" }];
        yield return ["わかりきった", new[] { "わかりきった" }];
        yield return ["最良の方法は何だと思いますか", new[] { "最良", "の", "方法", "は", "何", "だ", "と", "思います", "か" }];
        yield return ["どうせいやがらせでする", new[] { "どうせ", "いやがらせ", "で", "する" }];
        yield return ["芝居もどきのせりふを言う", new[] { "芝居", "もどき", "の", "せりふ", "を", "言う" }];
        yield return ["がんもどきという食品", new[] { "がんもどき", "という", "食品" }];
        yield return ["落ちこぼれている", new[] { "落ちこぼれている" }];
        yield return ["忙しくてろくに更新もできず", new[] { "忙しくて", "ろくに", "更新", "も", "できず" }];
        yield return ["だまってろって", new[] { "だまってろ", "って" }];
        yield return ["しっぽく蕎麦", new[] { "しっぽく", "蕎麦" }];
        // TODO: Too specific - Sudachi misparsing はしっぽ as 端っぽ (edge/tip)
        // yield return ["猫はしっぽをぴんと立てて歩いた", new[] { "猫", "は", "しっぽ", "を", "ぴんと", "立てて", "歩いた" }];
        yield return ["やる気はない", new[] { "やる気", "は", "ない" }];
        yield return ["あけましておめでとうございます", new[] { "あけましておめでとうございます" }];
        yield return ["おれたちは行くのにおまえたちは行かぬ", new[] { "おれたち", "は", "行く", "のに", "おまえたち", "は", "行かぬ" }];
        yield return ["よろしくおねがいします", new[] { "よろしくおねがいします" }];
        yield return ["気を遣ってくれてるのかと思ってました", new[] { "気を遣ってくれてる", "の", "か", "と", "思ってました" }];
        yield return ["太陽をかたどったしるし", new[] { "太陽", "を", "かたどった", "しるし" }];
        yield return ["間違えていらっしゃるのかしら", new[] { "間違えて", "いらっしゃる", "の", "かしら" }];
        yield return ["ヤツはいそうにないな", new[] { "ヤツ", "は", "いそう", "に", "ない", "な" }];
        yield return ["確認をとっています", new[] { "確認", "を", "とっています" }];
        // １０万人 splits as １０万 + 人 (not in JMDict as compound); 存在せず combines
        yield return
        [
            "人口１０万人以上の都市の中で唯一旅客を扱う鉄道駅が存在せず",
            new[] { "人口", "１０万", "人", "以上", "の", "都市", "の", "中", "で", "唯一", "旅客", "を", "扱う", "鉄道駅", "が", "存在せず" }
        ];
        yield return ["だしはおいしい", new[] { "だし", "は", "おいしい" }];
        yield return ["だして", new[] { "だして" }];
        yield return ["だしといて", new[] { "だしといて" }];
        yield return ["見てあの平民の娘泣きだしましたわ", new[] { "見て", "あの", "平民", "の", "娘", "泣きだしました", "わ" }];
        yield return ["割り切れたら", new[] { "割り切れたら" }];
        yield return ["あり得なかったり", new[] { "あり得なかったり" }];
        yield return ["代わり映え", new[] { "代わり映え" }];
        yield return ["器用なのですぐ上達しますよ", new[] { "器用", "なので", "すぐ", "上達します", "よ" }];
        yield return ["おにいちゃん", new[] { "おにいちゃん" }];
        yield return ["動画につまってる", new[] { "動画", "に", "つまってる" }];
        yield return ["出来そう", new[] { "出来そう" }];
        yield return ["その上着貸してください", new[] { "その", "上着", "貸してください" }];
        yield return ["幸多き", new[] { "幸", "多き" }];
        // Sudachi splits noun + classical き adjective (気 | 高き); the compound is attested only under its modern い lemma
        yield return ["気高き魂を持つ者", new[] { "気高き", "魂", "を", "持つ", "者" }];
        yield return ["名高き騎士", new[] { "名高き", "騎士" }];
        yield return ["きっと気に入っていつかまた来てくれるよ", new[] { "きっと", "気に入って", "いつか", "また", "来てくれる", "よ" }];
        yield return ["私がいそうな場所知ってたんだから", new[] { "私", "が", "いそう", "な", "場所", "知ってた", "んだ", "から" }];
        yield return ["うまくハメられた", new[] { "うまく", "ハメられた" }];
        yield return ["してるとこだから", new[] { "してる", "とこ", "だから" }];
        yield return ["下記のとおりです", new[] { "下記", "の", "とおり", "です" }];
        yield return ["すぐに終わってしまった", new[] { "すぐに", "終わってしまった" }];
        yield return ["間違いない", new[] { "間違いない" }];
        yield return ["として", new[] { "として" }];
        yield return ["自分でも信じられないような気分だった", new[] { "自分でも", "信じられない", "ような", "気分", "だった" }];
        yield return ["必要な", new[] { "必要な" }];
        yield return ["大切な", new[] { "大切な" }];
        yield return ["飽き始める", new[] { "飽き", "始める" }];
        yield return ["聞き回っていた", new[] { "聞き", "回っていた" }];
        yield return ["教えてあげましょう", new[] { "教えてあげましょう" }];
        yield return ["でもなければ難しいだろう無ければ飽きを自覚しにくい", new[] { "でもなければ", "難しい", "だろう", "無ければ", "飽き", "を", "自覚", "しにくい" }];
        yield return ["引っ張り上げて貰って", new[] { "引っ張り上げて貰って" }];
        yield return ["信じて貰えなかった", new[] { "信じて貰えなかった" }];
        // Classical ワ行 て-form (連用形-一般 + て) must not merge with preceding verb
        yield return ["繕って貰いて", new[] { "繕って", "貰いて" }];
        yield return ["生きて行けばいい", new[] { "生きて行けば", "いい" }];
        yield return ["持てそうだ", new[] { "持てそう", "だ" }];
        yield return ["引けなくなってしまって", new[] { "引けなく", "なってしまって" }];
        // 〜てこなくなった: なく is the negative of the bound auxiliary こ (来る), not part of a free-standing なくなった
        yield return ["おかげで姉は家に男を連れてこなくなった。",
            new[] { "おかげで", "姉", "は", "家", "に", "男", "を", "連れてこなく", "なった" }];
        yield return ["ますます部屋から出てこなくなった",
            new[] { "ますます", "部屋", "から", "出てこなく", "なった" }];
        yield return ["部屋から出ていかなくなった。", new[] { "部屋", "から", "出ていかなく", "なった" }];
        yield return ["ぶつけるべき", new[] { "ぶつける", "べき" }];
        yield return ["助けてもらえる", new[] { "助けてもらえる" }];
        yield return ["近づいて来ている", new[] { "近づいて来ている" }];
        yield return ["教えてくれるだろうけれど", new[] { "教えてくれる", "だろう", "けれど" }];
        yield return ["通用しない果てしない遠慮しない", new[] { "通用", "しない", "果てしない", "遠慮", "しない" }];
        yield return ["痛み出したり", new[] { "痛み", "出したり" }];
        yield return ["急にこれを食べさせられちゃったって言われてもちょっと困るなあ", new[] { "急に", "これ", "を", "食べさせられちゃった", "って", "言われて", "も", "ちょっと", "困る", "なあ" }];
        // 指弾 is a vs (suru-verb) so 指弾する is correctly combined
        yield return ["俺は奴の民主主義ぶった欺瞞を指弾する", new[] { "俺", "は", "奴", "の", "民主主義", "ぶった", "欺瞞", "を", "指弾する" }];
        yield return ["俺はどこか背徳的な昂揚感", new[] { "俺", "は", "どこか", "背徳的な", "昂揚感" }];
        // め derogatory suffix is filtered — only the noun remains
        yield return ["欠陥品め", new[] { "欠陥品", "め" }]; // め = derogatory suffix 奴
        // め kept as part of an adjectival compound (大きめ = "on the large side")
        yield return ["大きめの箱を買った", new[] { "大きめ", "の", "箱", "を", "買った" }];
        yield return ["小さめの服", new[] { "小さめ", "の", "服" }];
        // 奴め recognized as a single compound entry in JMDict (not split)
        yield return ["この奴め", new[] { "この", "奴め" }];
        yield return ["本人たちは面白いと思ったのかもしれない", new[] { "本人", "たち", "は", "面白い", "と", "思った", "の", "かもしれない" }];
        yield return ["わかりかねさせられない", new[] { "わかりかねさせられない" }];
        yield return ["読み切れなかった", new[] { "読み切れなかった" }];
        yield return ["話し合っている", new[] { "話し合っている" }];
        // ん negative contraction tests
        yield return ["知らんだ", new[] { "知らん", "だ" }];
        yield return ["わからんよ", new[] { "わからん", "よ" }];
        yield return ["言わんでくれ", new[] { "言わんでくれ" }];
        // Past tense んだ tests (む/ぬ/ぶ/ぐ verbs)
        yield return ["睨んだが", new[] { "睨んだ", "が" }];
        yield return ["読んだけど", new[] { "読んだ", "けど" }];
        yield return ["飲んだから", new[] { "飲んだ", "から" }];
        yield return ["遊んだし", new[] { "遊んだ", "し" }];
        // Only clause-initial ですが is the conjunction; after a noun it stays copula + particle.
        yield return ["ですが、私は行く。", new[] { "ですが", "私", "は", "行く" }];
        yield return ["学生ですが、", new[] { "学生", "です", "が" }];
        yield return ["客を待ってるんだけど", new[] { "客", "を", "待ってる", "んだ", "けど" }];
        yield return ["学生さんだって", new[] { "学生", "さん", "だって" }];
        yield return ["ちょっと休憩ーなんて言って", new[] { "ちょっと", "休憩", "なんて", "言って" }];
        yield return ["なんて女だって思われる", new[] { "なんて", "女", "だって", "思われる" }];
        yield return ["絶対に戻らなきゃいけない", new[] { "絶対に", "戻らなきゃ", "いけない" }];
        yield return ["とてもいい品が買えました", new[] { "とても", "いい", "品", "が", "買えました" }];
        // JMDict compound noun tests (Mode B refactor)
        // Single JMDict entries - should remain as one token
        yield return ["人種差別", new[] { "人種差別" }];
        yield return ["総合病院", new[] { "総合病院" }];
        yield return ["ソビエト連邦", new[] { "ソビエト連邦" }];
        yield return ["胚性幹細胞", new[] { "胚性幹細胞" }];
        yield return ["国際連合", new[] { "国際連合" }];
        yield return ["高等学校", new[] { "高等学校" }];
        yield return ["原子力発電所", new[] { "原子力発電所" }];
        yield return ["環境問題", new[] { "環境問題" }];
        // Long compound chains - should split into JMDict-valid components
        yield return ["人種差別撤廃宣言", new[] { "人種差別", "撤廃", "宣言" }];
        yield return ["ソビエト連邦人民代議員大会", new[] { "ソビエト連邦", "人民", "代議員", "大会" }];
        yield return ["西横浜国際総合病院", new[] { "西横浜", "国際", "総合病院" }];
        // Proper nouns with particles - should not over-combine across particles
        yield return ["人道の港", new[] { "人道", "の", "港" }];
        // JMnedict celebrity names - keep as single token (in JMnedict)
        yield return ["加藤紀子", new[] { "加藤紀子" }];
        yield return ["わかってねえじゃねえか", new[] { "わかってねえ", "じゃねえ", "か" }];
        // Colloquial ねえ negative after te/de-form — Sudachi splits ねえ into ね+え or tags as noun (姉)
        yield return ["入ってねえのに", new[] { "入ってねえ", "のに" }];
        yield return ["飲んでねえのに", new[] { "飲んでねえ", "のに" }];
        yield return ["入ってねえだろ", new[] { "入ってねえ", "だろ" }];
        yield return ["知ってねえの", new[] { "知ってねえ", "の" }];
        // Slang negatives where verb stem ends in え — ええ user_dic entry must not absorb the え
        yield return ["食えねえんだよ", new[] { "食えねえ", "んだ", "よ" }];
        yield return ["見えねえよ", new[] { "見えねえ", "よ" }];
        yield return ["やれねえじゃん", new[] { "やれねえ", "じゃん" }];
        // ええ as standalone Kansai interjection before a slang negative verb
        yield return ["ええ、知らねえよ", new[] { "ええ", "知らねえ", "よ" }];
        yield return ["なんにもしたくないときもある", new[] { "なんにも", "したくない", "とき", "も", "ある" }];
        yield return ["いやあんま外出ないから", new[] { "いや", "あんま", "外", "出ない", "から" }];
        yield return ["外出ない", new[] { "外", "出ない" }];
        yield return ["家出なかった", new[] { "家", "出なかった" }];
        yield return ["普通は驚いたり恐がったり無視したりするものなのに", new[] { "普通", "は", "驚いたり", "恐がったり", "無視したり", "する", "もの", "なのに" }];
        // Vowel elongation tests - verb + う elongation
        // Pattern 1: Token ending in るう misparsed as adjective ウ音便 (e.g., かるう → 軽い)
        yield return ["ぶつかるう", new[] { "ぶつかる" }];  // う is gated (meaningless elongation)
        yield return ["とまるう", new[] { "とまる" }];
        // Pattern 2: Standalone るう token misparsed as name
        yield return ["わかるう", new[] { "わかる" }];
        yield return ["やるう", new[] { "やる" }];
        yield return ["あたるう", new[] { "あたる" }];
        yield return ["はしるう", new[] { "はしる" }];
        // Vowel elongation tests - verb past tense + あ elongation
        // Pattern 3: Token + たあ misparsed as particle と
        yield return ["おきたあ", new[] { "おきた", "あ" }];  // おき + たあ → おきた + あ (past of 起きる)
        yield return ["でたあ", new[] { "でた", "あ" }];  // で + たあ → でた + あ (past of 出る)
        yield return ["ねたあ", new[] { "ねた", "あ" }];  // ね + たあ → ねた + あ (past of 寝る)
        // Pattern 4: Token ending in た + ああ where token is misparsed as non-verb
        yield return ["いきたああ", new[] { "いきた" }];  // ああ is gated (archaic kanji 嗚呼, meaningless elongation)
        // Vowel elongation tests - verb + ー (long vowel mark)
        // Pattern 5: Verb + separate ー token (handled by RepairLongVowelTokens in Parser)
        yield return ["ぶつかるー", new[] { "ぶつかるー" }];
        yield return ["わかるー", new[] { "わかるー" }];
        // Emphatic っ tests - sokuon at clause boundaries causing misparses
        // っ is filtered as SupplementarySymbol, so it won't appear in output
        yield return ["止まらないっ", new[] { "止まらない" }];  // Sudachi misparsed as 止まら + な + いっ (行く)
        yield return ["これでどうですかっ", new[] { "これ", "で", "どう", "ですか" }];  // Sudachi misparsed で + すかっ
        yield return ["だめっ", new[] { "だめ" }];  // Simple case - っ should be separated
        yield return ["行くっ", new[] { "行く" }];  // Verb + emphatic っ
        yield return ["止まらないっ！", new[] { "止まらない" }];  // With punctuation
        yield return ["だめっ、それは違う", new[] { "だめ", "それ", "は", "違う" }];  // Mid-sentence emphatic っ
        // Kanji + emphatic っ — 理解 (rikai) not 理解る (wakaru). Trailing emphatic ぁっ is normalised away (しました).
        yield return ["理解っ、しましたぁっ！", new[] { "理解", "しました" }];
        yield return ["ごめんなさいっごめんなさいっ次は我慢する", new[] { "ごめんなさい", "ごめんなさい", "次", "は", "我慢する" }];  // Emphatic っ before voiced kana (ご) and kanji (次)
        yield return ["するからっ", new[] { "する", "から" }];  // Emphatic っ at EOS after particle
        yield return ["我慢っ、する", new[] { "我慢", "する" }];  // Emphatic っ before punctuation (existing behavior)
        // Ellipsis between a word and a trailing emphatic っ (了解……っ): the ellipsis hides the っ from
        // EmphaticTsuRegex, so without normalisation Sudachi mis-splits 了解 into 了(name)+解っ(分かる).
        yield return ["りょ、了解……っ", new[] { "了解" }];
        yield return ["しょうがないな", new[] { "しょうがない", "な" }];
        yield return ["この手紙を書いた", new[] { "この", "手紙", "を", "書いた" }];
        // Emphatic ぶっち → ぶち normalisation (colloquial gemination)
        yield return ["ぶっち切れてる", new[] { "ぶち切れてる" }];  // ぶっち切れる → ぶち切れる (to become enraged)
        // 少女の手 misparse fix - Sudachi was parsing as 少 (prefix) + 女の手 (expression)
        yield return ["少女の手によって", new[] { "少女", "の", "手", "によって" }];
        yield return ["各党幹部による応援演説", new[] { "各", "党幹部", "による", "応援演説" }];
        // 手を抜く compound expression - Sudachi classifies 手 as suffix, but should match exp entry
        yield return ["手を抜いているんですか", new[] { "手を抜いている", "んです", "か" }];
        yield return ["水魔法", new[] { "水", "魔法" }];
        // ておく (te-form + おく subsidiary verb) should combine, not match おいた (mischief)
        yield return ["それはまだ秘密にしておいたほうが", new[] { "それ", "は", "まだ", "秘密", "に", "しておいた", "ほう", "が" }];
        yield return ["姉さんの所にちゃんと届けておいたから", new[] { "姉さん", "の", "所", "に", "ちゃんと", "届けておいた", "から" }];
        yield return ["いっぱいおいたしてるもの", new[] { "いっぱい", "おいたしてる", "もの" }];
        yield return ["全てをやる", new[] { "全て", "を", "やる" }];
        // おい (interjection) + まだ (adverb) - user_dic low-cost entries prevent お+いまだ misparse
        yield return ["おいまだかよ", new[] { "おい", "まだ", "か", "よ" }];
        // てやれ (imperative of auxiliary やる) - Sudachi tags やれ as interjection, should combine with て-form
        yield return ["なら逃がしてやれ監禁する理由などないのだから", new[] { "なら", "逃がしてやれ", "監禁する", "理由", "など", "ない", "の", "だから" }];
        yield return ["続きがある", new[] { "続き", "が", "ある" }];
        // Long vowel mark (ー) tests
        // Trailing ー after hiragana/kanji: lattice-level lookup finds the word without ー,
        // original surface preserved (ー included in output)
        yield return ["あなたー", new[] { "あなたー" }];
        yield return ["おまえー", new[] { "おまえー" }];
        yield return ["わたしー", new[] { "わたしー" }];
        yield return ["ばかー", new[] { "ばかー" }];
        yield return ["うそー", new[] { "うそー" }];
        yield return ["すごいー", new[] { "すごいー" }];
        // Multi-word sentence: あなたー must not merge with following words (no たーそこ tokens)
        yield return ["あなたーそこにいるの", new[] { "あなたー", "そこ", "に", "いる", "の" }];
        // Must not regress: these are valid JMDict entries with ー — ー is part of the word
        yield return ["すげー", new[] { "すげー" }];
        yield return ["やべー", new[] { "やべー" }];
        yield return ["うるせー", new[] { "うるせー" }];
        yield return ["かわいー", new[] { "かわいー" }];
        yield return ["コーヒー", new[] { "コーヒー" }];
        // Bar run normalisation: multiple ー collapse to single ー, surface preserved
        yield return ["あなたーー", new[] { "あなたー" }];
        // Kanji + ー: lattice finds 休憩 without ー, surface preserved
        yield return ["休憩ー", new[] { "休憩ー" }];
        yield return ["この辺りで物々交換しておかないとな", new[] { "この辺り","で","物々交換","しておかない","と","な" }];
        yield return ["その案件について", new[] { "その","案件","について" }];
        // 板につく (idiomatic compound) — に+つい+て should NOT merge into particle について
        yield return ["板について", new[] { "板について" }];
        yield return ["喜んだだろうね", new[] { "喜んだ","だろう","ね" }];
        // Comma (、) is kept inline for Sudachi context — そこまで splits into そこ+まで in broader context
        yield return ["そこまで、それは違う", new[] { "そこ","まで","それ","は","違う" }];
        // ホント + katakana noun: Sudachi merges adjacent katakana, PreprocessText splits them
        yield return ["ホントバカだな", new[] { "ホント","バカ","だ","な" }];
        yield return ["ホントダメだな", new[] { "ホント","ダメ","だ","な" }];
        // Conjugated compound expressions via CombineCompounds
        yield return ["らちが明かん", new[] { "らちが明かん" }];
        yield return ["ことなきを得た", new[] { "ことなきを得た" }];
        yield return ["恩着せがましくて", new[] { "恩着せがましく", "て" }];
        // なん + だろ should not be greedily merged into なんだろ after na-adjective
        yield return ["おんなじなんだろ", new[] { "おんなじ", "なん", "だろ" }];
        // Tilde as vowel elongation — adj-i stems resolved to dictionary form
        yield return ["ヤバ～", new[] { "ヤバい" }];  // ～ (fullwidth tilde) normalised to ー, then adj-i stem resolved
        yield return ["スゴ〜", new[] { "スゴい" }];  // 〜 (wave dash) same treatment
        yield return ["ヤバー", new[] { "ヤバい" }];  // Direct ー also resolved for short katakana adj-i stems
        // Non-adj tilde — just dropped as emphasis, stem matched normally
        yield return ["バカ～", new[] { "バカ" }];
        // て particle + んだ should NOT merge into てんだ (転舵) — ん is contracted いる
        yield return ["怒られてんだよ", new[] { "怒られて", "んだ", "よ" }];
        // はやる split: は (topic particle) + やる, not 流行る — preserved when preceded by が
        yield return ["僕はやることをやるだけだ", new[] { "僕", "は", "やる", "こと", "を", "やる", "だけ", "だ" }];
        // Copula である (past) + かのように (expression "as if")
        yield return ["自分の運命であったかのように", new[] { "自分", "の", "運命", "であった", "かのように" }];
        // Interjection うわっ with katakana ッ should not be split by emphatic っ handling
        yield return ["うわッ人呼んでる", new[] { "うわッ", "人", "呼んでる" }];
        // ておく contraction + と particle: Sudachi misparsing とくと as adverb 篤と
        yield return ["よく見とくといいよ", new[] { "よく", "見とく", "と", "いい", "よ" }];
        yield return ["食べとくといいよ", new[] { "食べとく", "と", "いい", "よ" }];
        // ておく contraction + よう: Sudachi misparsing とくよう as na-adj 徳用
        yield return ["片づけとくように言ってたんだけど", new[] { "片づけ", "とく", "ように言ってた", "んだ", "けど" }];
        // だな misparsed as 棚 (shelf) — should split into だ + な (copula + filler particle)
        yield return ["だな気をつけねーと", new[] { "だ", "な", "気をつけねー", "と" }];
        yield return ["集まってもらったのはだな新生の結成式を執り行うためだ", new[] { "集まってもらった", "の", "は", "だ", "な", "新生", "の", "結成", "式", "を", "執り行う", "ため", "だ" }];
        // 来イ (katakana imperative) normalised to 来い
        yield return ["ダッタラオマエガ来イ", new[] { "ダッタラ", "オマエ", "ガ", "来い" }];
        // N日間 split into N日 + 間 (not numeral + 日間 "daytime")
        yield return ["三日間だけだが", new[] { "三日", "間", "だけ", "だが" }];
        yield return ["何日間もずっと", new[] { "何日", "間", "も", "ずっと" }];
        yield return ["約五日間", new[] { "約", "五日", "間" }];
        yield return ["四日間に", new[] { "四日", "間", "に" }];

        // Vowel elongation ー after る-verbs — Sudachi splits as prefix + る(OOV) + ー
        // RepairVowelElongation merges back into verb and drops ー
        yield return ["手伝って来るー", new[] { "手伝って", "来るー" }];
        yield return ["ダンジョンに潜るー", new[] { "ダンジョン", "に", "潜るー" }];
        yield return ["ここにおるー", new[] { "ここ", "に", "おるー" }];
        yield return ["きっと写るーっ", new[] { "きっと", "写る" }];
        // 何本 split into 何 + 本 (counter) — Sudachi treats as surname ナニモト or single noun ナンボン
        yield return ["なら光これは何本", new[] { "なら", "光", "これ", "は", "何", "本" }];
        yield return ["何本ぐらいにしようかな", new[] { "何", "本", "ぐらい", "に", "しよう", "かな" }];
        yield return ["何本オレンジジュースを飲むかってこと", new[] { "何", "本", "オレンジジュース", "を", "飲む", "か", "って", "こと" }];
        // 玩具店 — suffix 店 combines with 玩具 after user dic reading fix (オモチャ)
        yield return ["玩具店に行った", new[] { "玩具店", "に", "行った" }];
        // でも fusion: copula で(助動詞) + も merged into でも by ProcessSpecialCases
        yield return ["元気でもないし", new[] { "元気", "でもない", "し" }];
        yield return ["からでも尊大な態度", new[] { "から", "でも", "尊大な", "態度" }];
        // でも fusion must NOT merge verb te-form で + も
        yield return ["選んでも一緒よ", new[] { "選んで", "も", "一緒", "よ" }];
        // ごとし (如く) should NOT be merged into preceding verb by CombineAuxiliary
        yield return ["気附かぬ如くゆっくり", new[] { "気附かぬ", "如く", "ゆっくり" }];
        // Standalone ぬ at sentence start is stripped (leading auxiliary without a preceding verb)
        yield return ["ぬ如く", new[] { "如く" }];
        // Adjective stem + ぶり suffix recombined (Sudachi splits 久しぶり after よっ interjection)
        yield return ["よっ久しぶり", new[] { "よっ", "久しぶり" }];
        // おつもり → お (prefix) + つもり (intention), not おつもり (last drink of sake, 2850128)
        yield return ["するおつもりですか", new[] { "する", "お", "つもり", "ですか" }];
        yield return ["庇護するおつもりでいる", new[] { "庇護する", "お", "つもり", "で", "いる" }];
        yield return ["どうするおつもりです", new[] { "どう", "する", "お", "つもり", "です" }];
        // 首落とさねえ — Sudachi greedily matches 首落(ち) as compound noun, breaking 落とさねえ
        yield return ["首落とさねえ", new[] { "首", "落とさねえ" }];
        // Quotative って + explanatory んだ — don't merge adjective + って when followed by んだ
        yield return ["悪いってんだ", new[] { "悪い", "って", "んだ" }];
        yield return ["俺のどこが悪いってんだ", new[] { "俺", "の", "どこ", "が", "悪い", "って", "んだ" }];
        yield return ["どうしろってんだ", new[] { "どう", "しろ", "って", "んだ" }];
        // Trailing 」 causes Sudachi to tokenize んだ as 感動詞, must not merge って+んだ→ってんだ
        yield return ["この森になんの用があるってんだ」", new[] { "この", "森", "に", "なん", "の", "用がある", "って", "んだ" }];
        // やつら should not be split into や + つら
        yield return ["やつらの思うつぼだ", new[] { "やつら", "の", "思うつぼ", "だ" }];
        yield return ["やつらに見つかるな", new[] { "やつら", "に", "見つかる", "な" }];
        // Kana compound nouns — adjective stem + suffix/noun should recombine
        yield return ["あのでかぶつを倒すぞ", new[] { "あの", "でかぶつ", "を", "倒す", "ぞ" }];
        yield return ["あのながものは邪魔だ", new[] { "あの", "ながもの", "は", "邪魔", "だ" }];
        yield return ["やすものを買った", new[] { "やすもの", "を", "買った" }];
        // Compound verb ～ねば (negative conditional) — mixed kanji/hiragana dict form must resolve
        yield return ["選びださねば", new[] { "選びださねば" }];
        // Colloquial っしょ (contraction of でしょう) — split from preceding word
        yield return ["さすがにサボりすぎっしょー", new[] { "さすがに", "サボりすぎ", "っしょ" }];
        yield return ["マジっしょ", new[] { "マジ", "っしょ" }];
        // いっしょ (一緒) must NOT be affected by っしょ splitting
        yield return ["いっしょに遊ぼう", new[] { "いっしょに", "遊ぼう" }];
        // Repeated verb phrases — CombineVerbDependant must not merge identical tokens
        yield return ["ししてないしてない", new[] { "してない", "してない" }];
        yield return ["えーと言う声", new[] { "えー", "と", "言う", "声" }];
        yield return ["まだ寝てません", new[] { "まだ", "寝てません" }];
        // RepairOrphanedAuxiliary — Sudachi merges noun+verb into compound noun, orphaning the conjugation
        yield return ["足蹴られた", new[] { "足", "蹴られた" }];  // 足蹴(noun) + られた(aux) → 足 + 蹴られた(passive past)
        yield return ["肉食う", new[] { "肉", "食う" }];  // 肉食(noun) + う(filler) → 肉 + 食う(verb)
        // こと + って must not merge — ことる (Kotor, place name) is not a verb
        yield return ["自分のことって自分では分からない", new[] { "自分", "の", "こと", "って", "自分", "では", "分からない" }];

        // となり with trailing comma — Sudachi splits と+なり before comma; CombineToNaru should re-merge
        yield return ["体験はトラウマとなり、大変だった", new[] { "体験", "は", "トラウマ", "となり", "大変", "だった" }];

        // ごめんなさいね — Sudachi fuses interjection+particle; repair stage should split
        yield return ["ごめんなさいね？", new[] { "ごめんなさい", "ね" }];
        // Multi-char trailing particles fused onto interjections — repair must prefer the longer match
        yield return ["ごめんなさいよね", new[] { "ごめんなさい", "よね" }];
        yield return ["ごめんなさいなあ", new[] { "ごめんなさい", "なあ" }];
        yield return ["ごめんなさいのよ", new[] { "ごめんなさい", "の","よ" }];
        yield return ["ありがとうよね", new[] { "ありがとう", "よね" }];

        // Trailing-particle fallback over-split prevention:
        // から/けれど/のに at clause end must remain single tokens, not split into character pairs.
        yield return ["聞こえてるから", new[] { "聞こえてる", "から" }];
        yield return ["したいけれど", new[] { "したい", "けれど" }];
        yield return ["見えないのに", new[] { "見えない", "のに" }];
        yield return ["できないから", new[] { "できない", "から" }];
        yield return ["そういえばここって", new[] { "そういえば", "ここ", "って" }];
        // Single-kana Symbol tokens (stutters) must be filtered — ゆ before … tagged as 記号 by Sudachi
        yield return ["ゆ……夢は", new[] { "夢", "は" }];
        // チックショー: colloquial geminated form of ちくしょう — Sudachi splits into チック(suffix)+ショー
        // but user_dic overrides to produce a single 感動詞 token
        yield return ["チックショー", new[] { "チックショー" }];
        // A short piece of an unknown katakana word needs a common word that lists that katakana spelling (ルー|デウス fails);
        // ダサ has none, so the slang compound stays whole and unresolved
        yield return ["ダサキモ", Array.Empty<string>()];
        yield return ["百合豚ダサキモ眼鏡", new[] { "百合", "豚", "眼鏡" }];
        // として/からして/クセして compound particle combination
        yield return ["護衛として彼女に付き従う", new[] { "護衛", "として", "彼女", "に", "付き従う" }];
        yield return ["憮然として言う", new[] { "憮然", "として", "言う" }];
        yield return ["好みからして", new[] { "好み", "からして" }];
        yield return ["クセして", new[] { "クセして" }];
        // しようとして: Sudachi splits し(conjunction)+ようとして(expression) → must recombine
        yield return ["しようとして", new[] { "しようとして" }];
        // Kansai-ben negative せん: suru-noun + せん should combine
        yield return ["卑下せんでもいい", new[] { "卑下せん", "でも", "いい" }];
        // いかんせん must stay as a single token (如何せん), not split into いかん + せん
        yield return ["いかんせん、距離が離れすぎている", new[] { "いかんせん", "距離", "が", "離れすぎている" }];

        yield return ["ないなかった", new[] { "ない", "なかった" }];
        yield return ["箱庭の外に行き場なんてないなかったんだ", new[] { "箱庭", "の", "外", "に", "行き場", "なんて", "ない", "なかった", "んだ" }];

        // は+ね should separate as topic particle + emphatic particle, not merge into はね (feather)
        yield return ["僕はねこう見えても式部卿なんだよ", new[] { "僕", "は", "ね", "こう見えても", "式部", "卿", "なんだ", "よ" }];
        yield return ["俺はね同じ気持ちなのにそれを伝えないなんて", new[] { "俺", "は", "ね", "同じ", "気持ち", "なのに", "それ", "を", "伝えない", "なんて" }];
        yield return ["私はねここに存在していることが酷く恥ずかしい", new[] { "私", "は", "ね", "ここ", "に", "存在している", "こと", "が", "酷く", "恥ずかしい" }];
        yield return ["南アルプス市", new[] { "南アルプス", "市" }];
        yield return ["よかったなラムシャーリー様までもうすぐだ", new[] { "よかった", "な", "ラム", "シャーリー", "様", "まで", "もうすぐ", "だ" }];
        yield return ["それはたまたまで", new[] { "それ", "は", "たまたま", "で" }];
        yield return ["生年未公開", new[] { "生年", "未公開" }];
        yield return ["ポチろうとした瞬間に鼻血が出てな", new[] { "ポチろう", "と", "した", "瞬間", "に", "鼻血が出て", "な" }];

        // 朝+verb should not combine into 朝見 (ちょうけん) via false compound deconjugation
        yield return ["朝見る", new[] { "朝", "見る" }];
        yield return ["今朝見たときよりも、炎が小さくなっている。", new[] { "今朝", "見た", "とき", "より", "も", "炎", "が", "小さく", "なっている" }];

        // Compound expression with conjugated final verb: お目にかかれる (potential of お目にかかる)
        yield return ["お目にかかれるとは思ってもみませんでした", new[] { "お目にかかれる", "とは", "思って", "も", "みませんでした" }];

        // 少し must not be split into 少 + し after なら (Sudachi user_dic fix)
        yield return ["それにキャンプなら少しは", new[] { "それ", "に", "キャンプ", "なら", "少し", "は" }];

        // Expressive internal ー in hiragana tokens should be stripped (なーい → ない)
        yield return ["じゃなーい", new[] { "じゃない" }];
        yield return ["聞こえなーい", new[] { "聞こえ", "ない" }];
        yield return ["作ってなーい", new[] { "作ってない" }];

        // Trailing ー must be preserved — colloquial forms (すげー, うるせー) are valid words
        yield return ["すげー", new[] { "すげー" }];
        yield return ["うるせー", new[] { "うるせー" }];

        // おーい is a real JMDict entry (interjection), ー must not be stripped
        yield return ["おーい", new[] { "おーい" }];

        // Verb 連用形 + 合い compounds: should stay combined when compound verb exists in JMDict
        yield return ["殺し合い", new[] { "殺し合い" }];
        yield return ["掴み合い", new[] { "掴み合い" }];
        yield return ["じゃれ合い", new[] { "じゃれ合い" }];
        yield return ["引っ張り合い", new[] { "引っ張り合い" }];

        // Expression tokens must not be resegmented — 気がついて is 気がつく in te-form
        yield return ["気がついてしまう", new[] { "気がついて", "しまう" }];

        // もの + たち must not be merged into 物断ち (abstinence)
        yield return ["生き延びたものたちへの糧となる", new[] { "生き延びた", "もの", "たち", "へ", "の", "糧", "となる" }];

        // Verb-like suffix かねる must merge with its conjugations, not stay as orphaned 鐘 (bell)
        yield return ["壊してしまいかねない", new[] { "壊してしまい", "かねない" }];
        yield return ["決めかねている", new[] { "決め", "かねている" }];
        yield return ["耐えかねて", new[] { "耐えかねて" }];

        // Colloquial てらん (contraction of ていられ) — repair stage merges らん+ない, deconjugator handles n-slang
        yield return ["やってらんないだろ", new[] { "やってらんない", "だろ" }];
        yield return ["やってらんねえ", new[] { "やってらんねえ" }];
        yield return ["負けてらんねぇぞー", new[] { "負けてらんねぇ", "ぞ" }];
        yield return ["飲んでらんねえ", new[] { "飲んでらんねえ" }];

        // Unknown compound split via resegmentation — single kanji + suffix
        yield return ["春擬き", new[] { "春", "擬き" }];

        // とぼける / ねぼける mis-segmented by Sudachi (と/ね split as particles)
        yield return ["惚とぼけている様子は無かったし", new[] { "惚とぼけている", "様子", "は", "無かった", "し" }];
        yield return ["素でとぼけた行動をとる", new[] { "素で", "とぼけた", "行動をとる" }];
        yield return ["この期に及んでとぼける俺である", new[] { "この期に及んで", "とぼける", "俺", "である" }];
        yield return ["何ねぼけてんのよ", new[] { "何", "ねぼけてん", "の", "よ" }];
        yield return ["何ねぼけた事言ってんだ", new[] { "何", "ねぼけた", "事", "言って", "んだ" }];
        // 言っ directly after the numeric-like 何 must stay a te-form: 言っ is 言う's 促音便 stem,
        // not a counter shred to re-cut as 言+って.
        yield return ["いいって、何言ってんだ？", new[] { "いい", "って", "何", "言って", "んだ" }];
        // Bare す before explanatory ん is contracted する — never a slurred-negative merge (すん)
        yield return ["どうすんだ？", new[] { "どう", "す", "んだ" }];
        yield return ["大事にならずにすんだ。", new[] { "大事", "に", "ならずに", "すんだ" }];
        yield return ["なんでロボット相手に八つ当たりなんかすんだよ！", new[] { "なんで", "ロボット", "相手", "に", "八つ当たり", "なんか", "す", "んだ", "よ" }];
        // Bare-りゃ contracted conditionals survive on single-mora stems, including kana-written
        // 売りゃ (the bare-りゃ deconjugation rule)
        yield return ["見りゃわかるだろ", new[] { "見りゃ", "わかる", "だろ" }];
        yield return ["そんなことすりゃ怒られる", new[] { "そんな", "こと", "すりゃ", "怒られる" }];
        yield return ["安くうりゃ売れる", new[] { "安く", "うりゃ", "売れる" }];
        // A counter kanji standing alone after a numeral is the word itself + quotative って
        yield return ["１０度って言われた", new[] { "度", "って", "言われた" }];
        yield return ["１０回って言われた", new[] { "回", "って", "言われた" }];
        // Attested mimetic adverbs in the Xと+verb frame survive the SFX gate; the unattested
        yield return ["ぽつぽつと店頭に明かりを灯す", new[] { "ぽつぽつ", "と", "店頭", "に", "明かり", "を", "灯す" }];
        yield return ["からからと笑う", new[] { "からから", "と", "笑う" }];
        yield return ["ふるふると震える", new[] { "ふるふる", "と", "震える" }];
        // The OOV name's trailing small vowel is its identity — it never resolves through the
        // stripped form (and drops here)
        yield return ["ルーシィは玄関までスタスタと出迎えに行った。", new[] { "は", "玄関", "まで", "スタスタ", "と", "出迎え", "に", "行った" }];
        // An OOV katakana blob must not swallow an attested tail word (レベル splits off, the
        // unattested name head drops)
        yield return ["彼のガゾルニアレベルは高い", new[] { "彼", "の", "レベル", "は", "高い" }];
        yield return ["ガゾルニアレベル", new[] { "レベル" }];
        // A prefix boundary re-cut must leave an attested remainder: the blob falls to
        // resegmentation (バカ+メーター), never おバ[小母] + unattested junk
        yield return ["おバカメーターが振り切れた", new[] { "お", "バカ", "メーター", "が", "振り切れた" }];
        // Two genuine long loanwords meeting resolve as the attested compound, not shred material
        yield return ["システムエラーが発生", new[] { "システムエラー", "が", "発生" }];
        // A two-piece run of coincidentally-attested halves is an OOV name: merge whole and drop
        yield return ["――大国スティオードの王都。", new[] { "大国", "の", "王都" }];

        // 第一次/一次/第二次/二次 — ordinal counters should not be split
        yield return ["第一次魔王討伐", new[] { "第一次", "魔王", "討伐" }];
        yield return ["立つ鳥の声一次の日の朝まだき", new[] { "立つ鳥", "の", "声", "一次", "の", "日", "の", "朝まだき" }];
        yield return ["余のせいで第二次神魔大戦まであるんだけどーっ", new[] { "余", "のせいで", "第二次", "神", "魔", "大戦", "まで", "ある", "んだ", "けど" }];
        yield return ["しかも何で二次性徴の部分", new[] { "しかも", "何で", "二次", "性徴", "の", "部分"}];
        yield return ["足元気をつけろ！", new[] { "足元", "気をつけろ" }];

        // Katakana interjection + ッ should not fuse with following word
        yield return ["フンッバカバカしい先に帰るぞ", new[] { "フンッ", "バカバカしい", "先に", "帰る", "ぞ" }];

        // たわけ should split into た+わけ after verb contexts, not match 戯け
        yield return ["術があるったわけではない", new[] { "術", "が", "あるった", "わけではない" }];
        // どうしてた = どう + してた (してた contraction); the old segmentation dropped the past た.
        yield return ["どうしてたわけ", new[] { "どう", "してた", "わけ" }];
        yield return ["チクッたわけじゃない", new[] { "チクッ", "わけじゃない" }];

        // Legitimate たわけ (戯け) should be preserved
        yield return ["この大たわけがっ", new[] { "この", "大", "たわけ", "が" }];

        // === Gemination (っ) should not be split from compounds ===
        yield return ["辺りは真っ暗", new[] { "辺り", "は", "真っ暗" }];
        yield return ["手を突っ込んで", new[] { "手", "を", "突っ込んで" }];
        yield return ["炬燵に顔を突っ込んでみたら", new[] { "炬燵", "に", "顔", "を", "突っ込んでみたら" }];
        yield return ["すぐに奥へ引っ込むけど、", new[] { "すぐに", "奥", "へ", "引っ込む", "けど" }];
        yield return ["黒沢は俺や金田の腕を引っ張って寄せてくる。", new[] { "黒沢", "は", "俺", "や", "金田", "の", "腕", "を", "引っ張って", "寄せてくる" }];
        yield return ["話題を引っ張る。", new[] { "話題", "を", "引っ張る" }];
        yield return ["ローブが木の枝に引っ掛かるのにもうんざりとした様子だった。", new[] { "ローブ", "が", "木", "の", "枝", "に", "引っ掛かる", "のに", "も", "うんざり", "と", "した", "様子", "だった" }];
        yield return ["と素っ頓狂な", new[] { "と", "素っ頓狂な" }];
        yield return ["膨れっ面", new[] { "膨れっ面" }];
        yield return ["でぶっ倒れてる", new[] { "で", "ぶっ倒れてる" }];
        yield return ["でぶっ飛ばす", new[] { "で", "ぶっ飛ばす" }];

        // === Long vowel ー at end of sentence — original surface preserved ===
        yield return ["よそってあげるー", new[] { "よそってあげるー" }];
        yield return ["出てくれるー", new[] { "出てくれるー" }];
        yield return ["思われてるー", new[] { "思われてるー" }];

        // === Sudachi mis-segmentation ===
        yield return ["恋ってすごいですねー", new[] { "恋", "って", "すごい", "です", "ね" }];
        yield return ["恋って何色ですか？", new[] { "恋", "って", "何色", "ですか" }];

        // === Colloquial ゆう for いう (normalized, then combined by pipeline) ===
        yield return ["どーゆうこと", new[] { "どーいう", "こと" }];
        yield return ["どうゆうこと", new[] { "どういう", "こと" }];
        yield return ["そーゆうことは", new[] { "そーいう", "こと", "は" }];

        // === Colloquial conjugations ===
        yield return ["出てこん", new[] { "出てこん" }];
        yield return ["入っとらん", new[] { "入っとらん" }];
        yield return ["殺ス", new[] { "殺ス" }];

        // === すっごく/すっごい — original surface preserved via sokuon-skip ===
        yield return ["舐められてるのもすっごく", new[] { "舐められてる", "の", "も", "すっごく" }];
        yield return ["足、すっごい熱いから", new[] { "足", "すっごい", "熱い", "から" }];

        // === Expressions that should be single words ===
        yield return ["ビクともしません", new[] { "ビクともしません" }];
        yield return ["びくともしません", new[] { "びくともしません" }];
        yield return ["ビクともしねぇ", new[] { "ビクともしねぇ" }];
        yield return ["ビクともせん", new[] { "ビクともせん" }];
        yield return ["ゲームってのはいつもそういう性質のもの。", new[] { "ゲーム", "ってのは", "いつも", "そういう", "性質", "の", "もの" }];

        // === 母性的 is JMDict 2870498 (adj-na, "motherly") — keep as single token ===
        yield return ["母性的な", new[] { "母性的な" }];

        // === 要するに should be combined as a single expression ===
        yield return ["要するに負ける要素なんざない訳で", new[] { "要するに", "負ける", "要素", "なんざ", "ない", "訳", "で" }];

        // === 守銭奴 should be a single noun (め is consumed as a suffix) ===
        yield return ["守銭奴め", new[] { "守銭奴", "め" }]; // め = derogatory suffix 奴

        // === この前 should be combined as a single adverb ===
        yield return ["ついこの前えん罪で監禁されたばっかだしな", new[] { "つい", "この前", "えん罪", "で", "監禁された", "ばっか", "だ", "し", "な" }];

        // === 頚木 should be a single word (variant of 頸木/くびき, user_dic normalizes kanji) ===
        yield return ["頚木を超えて", new[] { "頸木", "を", "超えて" }];

        // === 前出すぎ should split as 前 + 出すぎ, not 前出 + すぎ ===
        yield return ["おまえだけ明らかに前出すぎだ", new[] { "おまえ", "だけ", "明らか", "に", "前", "出すぎ", "だ" }];

        // === ふざっけんな — original surface preserved via sokuon-skip ===
        yield return ["ふざっけんな！", new[] { "ふざっけんな" }];

        // === 早くー — original surface preserved ===
        yield return ["ルーデウス早くー！", new[] { "早くー" }];

        // === Unknown katakana words: short accidental pieces stay whole, long or common loanwords split off ===
        yield return ["エリナリーゼが笑う", new[] { "が", "笑う" }];
        yield return ["シュバルトやリンダのような連中", new[] { "や", "リンダ", "の", "ような", "連中" }];
        yield return ["ブラックドラゴンが現れた", new[] { "ブラック", "ドラゴン", "が", "現れた" }];
        yield return ["ボロアパートに来た", new[] { "アパート", "に", "来た" }];
        yield return ["ハッピーバースデーリク", new[] { "ハッピー", "バースデー" }];

        // === A single kanji next to an unknown kanji piece is its by-product ===
        yield return ["腐死の解決策が見つかる", new[] { "の", "解決策", "が", "見つかる" }];

        // === Pending: need user_dic.xml entries (Sudachi splits these incorrectly) ===
        // からかう: Sudachi splits as から(particle) + かう(verb)
        yield return ["俺のことからかうから信用ない", new[] { "俺", "の", "こと", "からかう", "から", "信用", "ない" }];
        // vs-only noun + すべき → 満足 + すべき ("should") — not the bogus short-causative 満足す
        yield return ["満足すべき", new[] { "満足", "すべき" }];
        // 涎たらす: Sudachi splits たらしたら as たら(conditional) + したら
        yield return ["でも、涎たらしたら怒ります", new[] { "でも", "涎", "たらしたら", "怒ります" }];
        // ですー: Sudachi handles via prolonged sound lookup, original surface preserved
        yield return ["困るですー", new[] { "困る", "ですー" }];
        yield return ["一緒に回りたいですー！", new[] { "一緒に", "回りたい", "ですー" }];

        // Shouldn't be split as 死ん-だの
        yield return ["自分が死んだのを誰か", new[] { "自分","が","死んだ","の","を","誰か" }];
        yield return ["いつ死んだの", new[] { "いつ","死んだ","の" }];

        yield return ["共通しているのは、重要なエリア区画のみになるか。",
            new[] { "共通している", "の", "は", "重要な", "エリア", "区画", "のみ", "に", "なる", "か" }];
        yield return ["その様子を眺めながら、今の話について何となく考えを巡らせる。",
            new[] { "その", "様子", "を", "眺めながら", "今", "の", "話", "について", "何となく", "考えを巡らせる" }];
        yield return ["こんな…任務も中途半端なまんま全滅なんて…",
            new[] { "こんな", "任務", "も", "中途半端", "な", "まんま", "全滅", "なんて" }];
        yield return ["人海戦術は常に行っているもの足りないのは量じゃなくて質のほう",
            new[] { "人海戦術", "は", "常に", "行っている", "もの足りない", "の", "は", "量", "じゃなくて", "質", "の", "ほう" }];

        // === Hiragana recombination (RecombineHiraganaTokens) ===
        // Sudachi splits ふんばったり into ふん(interjection) + ばったり(adverb); recombine → 踏ん張る
        yield return ["ふんばったりすると", new[] { "ふんばったり", "する", "と" }];
        // Negative: お(prefix) + かけ(verb) must NOT recombine
        yield return ["私はあなたにお手数をおかけました",
            new[] { "私", "は", "あなた", "に", "お手数", "を", "お", "かけました" }];
        // Negative: いい(adj) + もん(noun) must NOT recombine
        yield return ["たまにはいいもんだよ", new[] { "たまに", "は", "いい", "もん", "だ", "よ" }];
        // Negative: もの(noun) + たち(suffix) must NOT recombine
        yield return ["ものたちへ", new[] { "もの", "たち", "へ" }];

        // === Currently failing — tracked in MISPARSES_TO_FIX.txt ===
        // 張っ付いてん should stay together (currently split as 張+付いてん, loses っ)
        yield return ["耳早いわねえ何なのあんたマジでずっとＢＢＳに張っ付いてんの？",
            new[] { "耳", "早い", "わねえ", "何なの", "あんた", "マジ", "で", "ずっと", "ＢＢＳ", "に", "張っ付いてん", "の" }];
        // 引っ掛かる should stay as one token (currently split as 引+掛かる)
        yield return ["が逆にそこが引っ掛かる、一貫し過ぎてるからな",
            new[] { "が", "逆に", "そこ", "が", "引っ掛かる", "一貫", "し過ぎてる", "から", "な" }];
        // 来なすった — archaic なさる past; compound merge with 来 not handled
        yield return ["ほうどこから来なすった？",
            new[] { "ほう", "どこ", "から", "来なすった" }];
        // ああまた — Sudachi mis-splits as あ+あまた; should be ああ+また
        yield return ["ああまたこれか", new[] { "ああ", "また", "これ", "か" }];  // sentence-initial interjection kept
        // 事を運ぶ idiom — should merge as a single expression
        yield return ["スザンナに見つからないように事を運ばないと",
            new[] { "スザンナ", "に", "見つからない", "ように", "事を運ばない", "と" }];

        // 面の皮 — resegmenter picks 面の as Name instead of 面/の/皮
        yield return ["さすがに分厚すぎるだろ、面の皮",
            new[] { "さすがに", "分厚すぎる", "だろ", "面", "の", "皮" }];
        yield return ["マンセーしすぎ", new[] { "マンセー", "しすぎ" }];
        // ならびに — should be merged as a single conjunction (JMDict 1521550)
        yield return ["リヴァイ班ならびにハンジ班は鎧の巨人をしとめよ",
            new[] { "リヴァイ", "班", "ならびに", "ハンジ", "班", "は", "鎧", "の", "巨人", "を", "しとめよ" }];
        // 本の — Sudachi emits as prenominal 形動 (matching JMDict 1011740 "mere"), should be 本/の
        yield return ["この本の制作に携わってくださった皆様",
            new[] { "この", "本", "の", "制作", "に", "携わってくださった", "皆様" }];
        // 残虐非道 — should merge as a single compound (JMDict 2170720)
        yield return ["連中はまさしく悪魔で残虐非道なヤツらだったよ",
            new[] { "連中", "は", "まさしく", "悪魔", "で", "残虐非道な", "ヤツら", "だった", "よ" }];
        // 意気軒昂 — yojijukugo, should merge as single compound (JMDict 1156440)
        yield return ["彼は意気軒昂な様子だった",
            new[] { "彼", "は", "意気軒昂な", "様子", "だった" }];
        // 中の人 — Sudachi swallows の+人 into a 中の人 expression, breaking 世界中 compound
        yield return ["マーレや世界中の人と話し合って誤解を解けば",
            new[] { "マーレ", "や", "世界中", "の", "人", "と", "話し合って", "誤解", "を", "解けば" }];
        // に劣らず — should merge as compound expression (JMDict 2834137)
        yield return ["私に劣らずなかなか方向音痴のようです",
            new[] { "私", "に劣らず", "なかなか", "方向音痴", "の", "ようです" }];
        // それよか — should merge as single expression (JMDict 2207840)
        yield return ["それよかもっと銃火器の訓練して",
            new[] { "それよか", "もっと", "銃火器", "の", "訓練して" }];
        // 我先に — resegmenter splits 我先 into 我+先 (JMDict 2220580 我先 exists)
        yield return ["我先に逃げるなんてありえないの",
            new[] { "我先に", "逃げる", "なんて", "ありえない", "の" }];
        // まずいわね — Sudachi treats いわね as a person name (固有名詞)
        yield return ["やっぱりまずいわねこのお酒",
            new[] { "やっぱり", "まずい", "わね", "この", "お酒" }];
        // 数えきれない — Sudachi steals 数 into 言葉数 compound, breaking 数えきれない
        yield return ["こっちはそんな言葉数えきれないほど聞いているんだ",
            new[] { "こっち", "は", "そんな", "言葉", "数えきれない", "ほど", "聞いている", "んだ" }];

        // しょうがねぇ colloquial — currently split as しょう+が+ねぇ
        yield return ["ったくしょうがねぇなぁ", new[] { "ったく", "しょうがねぇ", "なぁ" }];
        yield return ["しょうがねぇときってのがあらァ", new[] { "しょうがねぇ", "とき", "って", "の", "が", "ある" }];
        yield return ["金ならあらぁ", new[] { "金", "なら", "ある" }]; // elongated ある behind なら, same rough-speech frame as があらァ
        // 気にしない+って: the fork's can_bow gate dropped the user_dic expression before the quotative
        // って (sokuon っ), letting the にしな surname win (気/にしな/いって). Fork patch re-admits 表現
        // user entries before って/っけ so the idiom segments whole.
        yield return ["気にしないって事", new[] { "気にしない", "って", "事" }];
        // 気にしなさんな (colloquial しなさるな imperative) — same にしな-surname collision; user_dic 表現 entry
        yield return ["気にしなさんなって", new[] { "気にしなさんな", "って" }];
        // でしょう auxiliary segments whole; ファルマ is an OOV name and is dropped (not shredded into ファ+ルマ).
        yield return ["あっ、何でしょうファルマ様",
            new[] { "あっ", "何", "でしょう", "様" }];
        yield return ["……自称、でしょうに",
            new[] { "自称", "でしょう", "に" }];
        // 自称 written in kana — currently じ is dropped entirely, leaving only しょう
        yield return ["じしょう未来人さん",
            new[] { "じしょう", "未来人", "さん" }];
        // 師匠 written in kana — currently ししょう split as し+しょう
        yield return ["おれのししょうがいってた",
            new[] { "おれ", "の", "ししょう", "が", "いってた" }];
        // 亜人 compound — currently split as 亜 + 人たち (prefix not combined)
        yield return ["道具を使う人間や亜人たちが誕生した。",
            new[] { "道具", "を", "使う", "人間", "や", "亜人", "たち", "が", "誕生した" }];
        yield return ["苦痛に悶え苦しむよりは幾分マシだった",
            new[] { "苦痛", "に", "悶え", "苦しむ", "より", "は", "幾分", "マシ", "だった" }];
        // Godan volitional with colloquial ー elongation: 泳ごー should merge to 泳ごう (one token)
        // rather than split as 泳 + ご + ー. RepairVowelElongation pattern.
        yield return ["手治ったら一緒に泳ごーね。",
            new[] { "手", "治ったら", "一緒に", "泳ごう", "ね" }];

        //  太鼓持ち+かい — Sudachi splits as 太鼓持 + ちかい (mis-analysed as 近い adj).
        yield return ["生徒会長の太鼓持ちかい？",
            new[] { "生徒会長", "の", "太鼓持ち", "かい" }];
        // 半人前 — Sudachi glues で onto 人前, producing 半 + 人前で + も.
        yield return ["例え半人前でも俺は魔術師なんだから",
            new[] { "例え", "半人前", "でも", "俺", "は", "魔術師", "なんだ", "から" }];
        // 貴様+に — Sudachi tags 貴 as prefix and glues 様+に → 貴 + 様に.
        yield return ["貴様に用はないアサシン",
            new[] { "貴様", "に", "用", "は", "ない", "アサシン" }];
        // 放っておく — Sudachi pre-glues おけばいい. Should split as 放って + おけば + いい
        // (放っておく is v5k; おけば is its provisional; いい follows as separate adjective).
        yield return ["放っておけばいい。",
            new[] { "放っておけば", "いい" }];
        // なれ (命令/可能 of 成る) mis-tagged as 代名詞 (archaic pronoun 汝 "thou").
        // First case: 冷静になれ forms a valid compound (冷静になる exp, 2557400), so the bare token
        // collapses into the compound; segmentation reflects the compound match.
        yield return ["それで冷静になれって、どんな修行僧よ。",
            new[] { "それで", "冷静になれ","って", "どんな", "修行僧", "よ" }];
        yield return ["誰だって、なろうと思えば、なれんだよ。",
            new[] { "誰", "だって", "なろう", "と", "思えば", "なれ", "んだ", "よ" }];
        yield return ["誰かの特別になんてなれやしない。",
            new[] { "誰か", "の", "特別", "に", "なんて", "なれ", "や", "しない" }];
        yield return ["官の営による一大事業",
            new[] { "官", "の", "営", "による", "一大", "事業" }];
        yield return ["もと御同期の方であるそうで",
            new[] { "もと", "御", "同期", "の", "方", "であるそう", "で" }];
        yield return ["なんでももと同期が相手なら",
            new[] { "なんでも", "もと", "同期", "が", "相手", "なら" }];
        yield return ["眼差し向けるであろう",
            new[] { "眼差し", "向ける", "であろう" }];
        
        yield return ["心あるものが", new[] {"心ある","もの","が" }];
        yield return ["信仰心ある人間", new[] {"信仰心","ある","人間" }];

        // === Volitional + vowel elongation — original surface preserved ===
        yield return ["遊ぼー", new[] { "遊ぼー" }];

        // === Compound verb not in Sudachi ===
        yield return ["節くれだった", new[] { "節くれだった" }];
        yield return ["節くれだっていた", new[] { "節くれだっていた" }];

        // === Onomatopoeia ん-boundary ===
        yield return ["こほんと咳払いした", new[] { "こほん", "と", "咳払いした" }];

        // === Compound particle かい ===
        yield return ["負傷したのかい？", new[] { "負傷した", "の", "かい" }];

        // === Expression 露にする ===
        yield return ["露にして", new[] { "露にして" }];

        // === Sudachi false compound: 今手 is not a name ===
        yield return ["今手に持っている", new[] { "今", "手", "に", "持っている" }];

        // === Sudachi splits 体力 + 力無い: 体力 should stay together ===
        yield return ["体力無さすぎです", new[] { "体力", "無さすぎ", "です" }];

        // === Sudachi splits 創造主 as 創造+主たる ===
        yield return ["創造主たる", new[] { "創造主", "たる" }];

        // === Colloquial どした = どうした ===
        // the だい recut keeps the final い as its own question particle (どうしたん + だい)
        yield return ["どしたんだい", new[] { "どうしたん", "だい" }];
        yield return ["どして俺がいると", new[] { "どうして", "俺", "が", "いる", "と" }];

        // === Yojijukugo 完全無欠 should be 1 word (na-adj + な merges naturally) ===
        yield return ["完全無欠な", new[] { "完全無欠な" }];

        // === 言いすぎた: noun+た should prefer verb form (structural: transition rule drops た after noun) ===
        yield return ["少し言いすぎたようだ許せ", new[] { "少し", "言いすぎた", "ようだ", "許せ" }];

        // === 賽は投げられた is a set phrase (alea iacta est) — merged as expression, か stays separate ===
        yield return ["賽は投げられた…か", new[] { "賽は投げられた", "か" }];

        // === Classical なれど should combine ===
        yield return ["身なれどご助力したい", new[] { "身", "なれど", "ご", "助力したい" }];

        // === 諸君 should be 1 word, not 諸+君たち ===
        yield return ["諸君たち", new[] { "諸君", "たち" }];

        // === 飛び道具 should be 1 word, not 飛び+道具 ===
        yield return ["俺に飛び道具は効かんぞ", new[] { "俺", "に", "飛び道具", "は", "効かん", "ぞ" }];

        // === 目眩まし should be 1 word (noun + 連用形 nominalization), not 目+眩まし ===
        yield return ["目眩ましのせいで", new[] { "目眩まし", "のせいで" }];

        // === ゴブリン should be 1 word, not ゴ+ブ+ン ===
        yield return ["ゴブリンスレイヤー", new[] { "ゴブリン", "スレイヤー" }];

        // === なんてひどい should split as なんて+ひどい, not なん+てひどい ===
        yield return ["なんてひどい…", new[] { "なんて", "ひどい" }];

        // === 槍ぶすま should be 1 word (line of spears) ===
        yield return ["この人数なら槍ぶすまで対応できる", new[] { "この", "人数", "なら", "槍ぶすま", "で", "対応できる" }];

        // === 地母神 should be 1 word, 様 separate ===
        yield return ["地母神様にお供えしたいのです。", new[] { "地母神", "様", "に", "お", "供え", "したい", "の", "です" }];

        // === Stuttering: 3+ identical kana runs should not produce matches ===
        yield return ["ぼぼぼぼぼ", new string[] { }];
        yield return ["そして数秒後、ぼぼぼぼぼぼん", new[] { "そして", "数秒", "後", "ん" }];
        yield return ["ぼっ、ぼぼぼぼぼぼくはぼくは学園都市第六位", new[] { "は", "ぼく", "は", "学園都市", "第六", "位" }];

        // === Stuttering: comma-separated reps (3+ with breaks) ===
        yield return ["ぼ、ぼぼ僕一人で", new[] { "僕", "一人で" }]; // 一人で = JMDict exp 1163700

        // === Stuttering: repeated digraph mora (じょ = 2 kana but 1 mora) ===
        yield return ["じょじょじょ、冗談だよ！", new[] { "冗談", "だ", "よ" }];

        // === Stuttering gate: 2-char repeated kana dropped when next token reading matches ===
        yield return ["恋愛ですかぼぼ、僕は、", new[] { "恋愛", "ですか", "僕", "は" }];

        // === Stuttering gate: single mora stutter before word with matching reading ===
        yield return ["じょ、助教授", new[] { "助教授" }];
        yield return ["じょ、冗談", new[] { "冗談" }];

        // === Medical compound: Sudachi greedily matches 右上 instead of 右 + 上腕骨 ===
        yield return ["右上腕骨不完全骨折", new[] { "右", "上腕骨", "不完全骨折" }];

        // は particle before katakana/hiragana words must not be dropped as stutter
        yield return ["挨拶は、ハードルが", new[] { "挨拶", "は", "ハードル", "が" }];
        yield return ["今は、はっきりと感じる", new[] { "今", "は", "はっきり", "と", "感じる" }];
        // は as genuine stutter should still be dropped
        yield return ["は、はい？", new[] { "はい" }];
        // particle で after an Expression must not be dropped as a stutter just because できる starts with で
        yield return ["自分ひとりでできることと", new[] { "自分ひとり", "で", "できる", "こと", "と" }];
        // A sentence-final word is not a stutter of the next sentence's first word; a detached one still is
        yield return ["普通の呼び鈴だ。「大丈夫だったか」", new[] { "普通", "の", "呼び鈴", "だ", "大丈夫", "だった", "か" }];
        yield return ["至難の業だ。だが必ず見つけてやる。", new[] { "至難の業", "だ", "だが", "必ず", "見つけてやる" }];
        yield return ["末恐ろしい女だな。なんで断言するんだよ。", new[] { "末恐ろしい", "女", "だ", "な", "なんで", "断言する", "んだ", "よ" }];
        yield return ["栗きんとんだ…台所で待つ。", new[] { "栗きんとん", "だ", "台所", "で", "待つ" }];
        yield return ["そうだね。ちょ、ちょっと待って。", new[] { "そうだね", "ちょっと", "待って" }];
        // repeated はい separated by ellipsis should NOT merge into はいはい (crawling)
        yield return ["はい……はい、分かりました。", new[] { "はい", "分かりました" }];
        // はい……おります must not fuse into はいおります (這い降りる)
        yield return ["はい……おります。", new[] { "はい", "おります" }];

        // === 呼ぶ-family: verb stems must not be split by resegmentation ===
        yield return ["呼ばれもしない", new[] { "呼ばれ", "も", "しない" }];
        yield return ["ランスの呼びつけを無視して", new[] { "ランス", "の", "呼びつけ", "を", "無視して" }];
        yield return ["もしもセキュリティを呼ばれでもしたら", new[] { "もしも", "セキュリティ", "を", "呼ばれ", "でも", "したら" }];
        yield return ["何だったら俺を呼びつけでもいいし", new[] { "何", "だったら", "俺", "を", "呼びつけ", "でも", "いい", "し" }];

        // Trailing ellipsis run must not perturb segmentation: a 2+ … run flips Sudachi's lattice so
        // ら attaches forward into an OOV noun らって instead of backward into the たら conditional.
        // Collapsing the run to a single … (preprocess) routes it back to the correct あったら/って path.
        yield return ["もしものことがあったらって……", new[] { "もしものこと", "が", "あったら", "って" }];

        // Long vowel mark inside verb: 呼ーぼう → 呼ぼう (volitional of 呼ぶ)
        yield return ["フィルチを呼ーぼう", new[] { "フィルチ", "を", "呼ぼう" }];

        // 呼ばわる past tense — Sudachi splits 呼+ばった(grasshopper), should be single verb token
        yield return ["彼女は強く戸を敲きつけて更に大きく呼ばった。", new[] { "彼女", "は", "強く", "戸", "を", "敲きつけて", "更に", "大きく", "呼ばった" }];

        // Short katakana words ending in ー must not be absorbed into preceding compound
        yield return ["もう一度レバーを引いてみる。", new[] { "もう一度", "レバー", "を", "引いてみる" }];
        yield return ["もう一度ニャーがいなくなる可能性も", new[] { "もう一度", "ニャー", "が", "いなくなる", "可能性", "も" }];
        yield return ["明後日、もう一度ドリーのところに行って欲しい。", new[] { "明後日", "もう一度", "ドリー", "の", "ところ", "に", "行って", "欲しい" }];
        
        yield return ["誰が", new[] { "誰", "が" }];

        // 上の四人 — amount-combined token (四人) must not let CombineCompounds
        // match 上の人 (boss) via the counter's inherited DictionaryForm
        yield return ["察知した上の四人は", new[] { "察知した", "上", "の", "四人", "は" }];

        // ぶっ壊れる not in JMDict — split into prefix ぶっ + 壊れた
        yield return ["ぶっ壊れた", new[] { "ぶっ", "壊れた" }];

        // でもちょっと — Sudachi splits as で+もちょっ+と (OOV); PreprocessText forces correct boundary
        yield return ["でもちょっとは俺がいなくなって悲しいでしょ？", new[] { "でも", "ちょっと", "は", "俺", "が", "いなくなって", "悲しい", "でしょ" }];

        // お内儀 — Sudachi outputs as one token; no JMDict match; resegmentation picks お内+儀 (wrong)
        yield return ["その方はお館様のお内儀で", new[] { "その", "方", "は", "お館様", "の", "お", "内儀", "で" }];

        // 翌々日朝 — Sudachi splits as 翌々+日朝 (Japan-North Korea); should be 翌々日+朝
        yield return ["新聞等の報道規制は、翌々日朝には解除する。", new[] { "新聞", "等", "の", "報道規制", "は", "翌々日", "朝", "には", "解除する" }];

        // 服着て — Sudachi misclassifies 着 as noun suffix (ギ) after clothing noun; should be verb 着る te-form
        yield return ["あんな服着て歌うの？", new[] { "あんな", "服", "着て", "歌う", "の" }];

        // どうあっても — expression "whatever happens", not adverb どう + te-form of 獰悪 + particle も
        yield return ["どうあっても覆すことはできないのだから", new[] { "どうあっても", "覆す", "こと", "は", "できない", "の", "だから" }];

        // 国際連合教育科学文化機関 — 6-token compound noun (UNESCO), needs >5 token window
        yield return ["国際連合教育科学文化機関", new[] { "国際連合教育科学文化機関" }];

        // 連邦国支部長 — resegmentation should split 支部長 as 支部+長 (branch+chief), not 支+部長
        yield return ["連邦国支部長", new[] { "連邦", "国", "支部長" }];

        // ってば should combine from って+ば into a single particle (WordId 2130420)
        yield return ["……あーあ、馬鹿らしいことで悩んでたわ、私ってば。", new[] { "あーあ", "馬鹿らしい", "こと", "で", "悩んでた", "わ", "私", "ってば" }];

        // こう+ついてってる — adverb こう must not merge with verb ついてってる to form 交通
        yield return ["ミミにいろんな勲章がこうついてってる感覚は…", new[] { "ミミ", "に", "いろんな", "勲章", "が", "こう", "ついてってる", "感覚", "は" }];

        // こと+そうだ — plain noun こと must not combine with そう (hearsay copula, not appearance/seeming)
        yield return ["できることそうだ。", new[] { "できる", "こと", "そう", "だ" }];

        // 元気そう — na-adjective noun must still combine with そう (appearance/seeming)
        yield return ["元気そうだ", new[] { "元気そう", "だ" }];

        // Colloquial ておこう contraction: ためとこう = ためておこう (let's save)
        yield return ["よーしお小遣いためとこう！", new[] { "よーし", "お小遣い", "ためとこう" }];

        // ぶち (adverb intensifier) + verb → compound verb ぶちキレる
        yield return ["ぶちキレてる！", new[] { "ぶちキレてる" }];

        // 誕生日会 (birthday party) should be a single token
        yield return ["まだ？お誕生日会遅れるよ", new[] { "まだ", "お", "誕生日会", "遅れる", "よ" }];

        // すまなかった should not be split by OOV splitter
        yield return ["余計な心配をさせてすまなかった", new[] { "余計な", "心配", "を", "させて", "すまなかった" }];

        // いるか (dolphin) should not form when か is an embedded question particle before というと
        yield return ["どうしてこんな所にいるかというと、それはまあ、ちょっとした話…。", new[] { "どうして", "こんな", "所", "に", "いる", "か", "という", "と", "それ", "は", "まあ", "ちょっと", "した", "話" }];

        // 走り高跳び should be a single token
        yield return ["あなた日が落ちるまでずっと走り高跳びやってたことがあるでしょ", new[] { "あなた", "日", "が", "落ちる", "まで", "ずっと", "走り高跳び", "やってた", "ことがある", "でしょ" }];

        // うちら should not be split into う + ちらと
        yield return ["うちらと同じく認識阻害の魔法で守られてるさかい", new[] { "うちら", "と", "同じく", "認識", "阻害", "の", "魔法", "で", "守られてる", "さかい" }];

        // いけず (na-adj, unkind) should not be parsed as いける negative form
        yield return ["いけずやわ", new[] { "いけず", "や", "わ" }];

        // いい子ぶって should combine when compound exists in JMDict
        yield return ["何今さらいい子ぶってんだよ", new[] { "何", "今さら", "いい子ぶって", "んだ", "よ" }];

        // 私戦(しせん) should split into 私 + 戦いたく when followed by verb continuation
        yield return ["私戦いたくなんてないんです", new[] { "私", "戦いたく", "なんて", "ない", "んです" }];

        // そう + だった should not merge into そうだった (争奪)
        yield return ["そうだったんですか", new[] { "そう", "だった", "んです", "か" }];

        // おおきに (Kansai "thank you") should not be split into お + おきに
        yield return ["煙幕焚いてもろておおきにな", new[] { "煙幕", "焚いてもろて", "おおきに", "な" }];

        // 倒しちゃいます should be a single token (ちゃう contraction of てしまう)
        yield return ["倒しちゃいます", new[] { "倒しちゃいます" }];

        // ではなかろうか should be a single token, not split with なかろうか matching 中廊下
        yield return ["少し飲み過ぎではなかろうか", new[] { "少し", "飲み過ぎ", "ではなかろうか" }];
        yield return ["心配し過ぎだよ", new[] { "心配", "し過ぎ", "だ", "よ" }];
        yield return ["食べ過ぎだよ", new[] { "食べ過ぎ", "だ", "よ" }];
        yield return ["恥ずかしい振る舞いではなかろうか", new[] { "恥ずかしい", "振る舞い", "ではなかろうか" }];

        // 用事 should not be swallowed into 私用 + 事
        yield return ["すみません私用事ができました", new[] { "すみません", "私", "用事", "が", "できました" }];

        // 着なきゃ should be one token (着る + contracted conditional); 本当に is the adverb (1611580)
        yield return ["本当にこれ着なきゃダメ", new[] { "本当に", "これ", "着なきゃ", "ダメ" }];

        // Segmentation cases: mimetic reduplication, boundary repairs, compound joins
        yield return ["ごろごろごろ", new[] { "ごろごろごろ" }];                    // over-repeated mimetic (Sudachi: ごろごろ+ごろ) → one occurrence
        yield return ["ぐるぐるぐる", new[] { "ぐるぐるぐる" }];                    // ...(Sudachi: one ぐるぐるぐる token) → one occurrence
        yield return ["ざわざわざわ", new[] { "ざわざわざわ" }];                    // ...(Sudachi: one ざわざわざわ token) → one occurrence
        yield return ["ゴロゴロゴロと鳴った", new[] { "ゴロゴロゴロ", "と", "鳴った" }]; // katakana run collapses via the kana-normalised lookup
        yield return ["はいはいはい、わかったよ", new[] { "はい", "わかった", "よ" }]; // interjection run is not 這い這い; repeats dedup to one はい
        yield return ["化け物どもめ", new[] { "化け物", "ども", "め" }];            // ど+もめ → ども+め
        yield return ["部下達", new[] { "部下", "達" }];                            // 部+下達 → 部下+達
        yield return ["剣術は事実上達していた", new[] { "剣術", "は", "事実", "上達していた" }]; // multi-char X: no rebind
        yield return ["親米派の政治家", new[] { "親米", "派", "の", "政治家" }];    // real JMDict pro-compound never reaches the 親-split
        yield return ["そうかいそうかい。", new[] { "そう", "かい", "そう", "かい" }]; // かいそうか re-cut segmentation
        yield return ["――やらせないッ", new[] { "やらせない" }];                   // causative-stem noun + ない merge
        yield return ["気が行って", new[] { "気", "が", "行って" }];                // が行 theft prevented
        yield return ["美しくも", new[] { "美しく", "も" }];                        // 〜くも adverbial split
        yield return ["三つ目", new[] { "三つ", "目" }];                            // 三つ目 (three-eyed) → number + ordinal 目
        yield return ["四つ目", new[] { "四つ", "目" }];                            // 四つ目 (four-eyed) → number + ordinal 目
        yield return ["一つ目", new[] { "一つ目" }];                                // kept: ordinal entry "first (in a series)"
        yield return ["二つ目", new[] { "二つ目" }];                                // kept: ordinal entry "second (in a series)"
        yield return ["おまえはやるって", new[] { "おまえ", "は", "やる", "って" }]; // やる kept whole before って
        yield return ["警戒を持ってあたれ", new[] { "警戒", "を", "持って", "あたれ" }]; // あ+たれ → あたれ
        yield return ["あそこってけっこう遠いじゃない", new[] { "あそこ", "って", "けっこう", "遠い", "じゃない" }];
        yield return ["呼んでいいっすか", new[] { "呼んで", "いい", "っす", "か" }]; // っす copula
        yield return ["呼んでいいっすけど", new[] { "呼んで", "いい", "っす", "けど" }]; // っす before a connective
        yield return ["いいっすわ", new[] { "いい", "っす", "わ" }];                // っす before final particle わ
        yield return ["キミらってやっぱり", new[] { "キミら", "って", "やっぱり" }]; // ら+って split
        yield return ["撃ち漏らしを処分する", new[] { "撃ち", "漏らし", "を", "処分する" }]; // V+V compound split
        yield return ["炙り出すために", new[] { "炙り出す", "ために" }];            // ため+に → ために
        yield return ["くそっくそっくそ", new[] { "くそっ", "くそっ", "くそ" }];    // repeated interjection kept

        // 長かった should be one token (長い past), not split from 列長 compound
        yield return ["列長かった？", new[] { "列", "長かった" }];

        // はいてる should be one token (履く progressive), not は particle + 凍てる
        yield return ["でも、きっとパンツはいてる", new[] { "でも", "きっと", "パンツ", "はいてる" }];

        // 第一人者 as single token — user dic entry
        yield return ["第一人者", new[] { "第一人者" }];

        // 突然変異 as single token — user dic entry
        yield return ["突然変異", new[] { "突然変異" }];

        // 丸暗記 as single token — user dic entry
        yield return ["答え丸暗記させればさすがに何とかなるだろ", new[] { "答え", "丸暗記させれば", "さすがに", "何とかなる", "だろ" }];

        // 会話をする — Sudachi fuses 話をする as MWE, breaking 会話
        yield return ["会話をする時間", new[] { "会話", "を", "する", "時間" }];

        // 打たれ強い — compound adjective, should not split into 打たれ + 強さ
        yield return ["打たれ強さ", new[] { "打たれ強さ" }];

        // 全く以って — single expression (全く以て)
        yield return ["全く以って", new[] { "全く以って" }];

        // 逃れ得ぬ — 得る is a suffix meaning "able to", should NOT merge with preceding verb when compound not in JMDict
        yield return ["逃れ得ぬ運命", new[] { "逃れ", "得ぬ", "運命" }];

        // はねつける — Sudachi splits as は+ね+つけ+た; user_dic entry forces single verb token
        yield return ["自国の指導者をからかわれたドイツから厳重な抗議があったが、米国は頑としてはねつけた。",
            new[] { "自国", "の", "指導者", "を", "からかわれた", "ドイツ", "から", "厳重な", "抗議", "が", "あった", "が", "米国", "は", "頑として", "はねつけた" }];

        // おはよ — colloquial おはよう, Sudachi splits as お+は+よ; user_dic entry forces single token
        yield return ["おはよ", new[] { "おはよ" }];

        yield return ["やさぐれた感じを受ける", new[] { "やさぐれた", "感じ", "を", "受ける" }];

        // 言うことを聞く (to obey) — user_dic entry makes Sudachi tokenize as single verb
        yield return ["よく言うことを聞いてるね", new[] { "よく", "言うことを聞いてる", "ね" }];

        // 慈しみ合う not in JMDict — Sudachi compounds it, split stage should decompose into 慈しみ + 合ってる
        yield return ["そのお互いに見つめ合って分かり合って慈しみ合ってるような瞳は",
            new[] { "その", "お互いに", "見つめ合って", "分かり合って", "慈しみ", "合ってる", "ような", "瞳", "は" }];

        // 思い人 + 様 — Sudachi must prefer 思い人 (user_dic) over 思い + 人様
        yield return ["思い人様", new[] { "思い人", "様" }];

        // どこか — Sudachi splits as ど+こか (verb こく irrealis); user_dic forces single token
        yield return ["足音も無くどこかへ消え去った", new[] { "足音", "も", "無く", "どこか", "へ", "消え去った" }];

        // とこ (contraction of ところ) + かも — Sudachi splits as と+こか+も; user_dic とこ forces correct boundary
        yield return ["たしかに男子だけだと入りづらいとこかも。", new[] { "たしかに", "男子", "だけ", "だ", "と", "入り", "づらい", "とこ", "かも" }];

        // またそう — must not merge into name "Matasou"; また (adverb) + そう (adverb) stay separate
        yield return ["またそうすると壊れてしまう。", new[] { "また", "そうする", "と", "壊れてしまう" }];
        yield return ["肉体もまたそうした主の意向に見合った強度を備えていた。", new[] { "肉体", "も", "また", "そうした", "主", "の", "意向", "に", "見合った", "強度", "を", "備えていた" }];

        // 人魚姫 — Sudachi fuses as proper noun (name Marina); must split into 人魚 (mermaid) + 姫 (princess)
        yield return ["おそらく人魚姫だな", new[] { "おそらく", "人魚", "姫", "だ", "な" }];

        // ごうごう (adv-to) — Sudachi tags as 副詞, must not be split into ご+うごう
        yield return ["ごうごうとエレベーターの音が五月蝿い。", new[] { "ごうごう", "と", "エレベーター", "の", "音", "が", "五月蝿い" }];

        // 撃ち放つ — compound verb not in JMDict; must split into 撃ち (撃つ stem) + 放った (放つ past)
        yield return ["銃弾を撃ち放った", new[] { "銃弾", "を", "撃ち", "放った" }];

        // === Quotative って re-cuts (RepairQuotativeTte) ===
        // のかなって — Sudachi cuts の|か|なっ|て; かな is the sentence-final particle, って quotes it
        yield return ["だから、嫌いにならないといけないのかなって……",
            new[] { "だから", "嫌い", "に", "ならない", "と", "いけない", "の", "かな", "って" }];
        // って eats the final mora of katakana words: デー|トっ|て → デート + って
        yield return ["「……デートって雰囲気じゃなかったけど？",
            new[] { "デート", "って", "雰囲気", "じゃなかった", "けど" }];
        yield return ["僕にプレゼントって？", new[] { "僕", "に", "プレゼント", "って" }];
        // fused variant: Sudachi emits ケン|カって (カって = かつて homograph) as a single token
        yield return ["ケンカって？", new[] { "ケンカ", "って" }];
        // prohibitive な quoted by って: 言う|なっ|て → 言う + な + って
        yield return ["誰にも言うなって", new[] { "誰にも", "言う", "な", "って" }];
        // volitional う stolen by うなっ: だろ|うなっ|て → だろう + な + って
        yield return ["何でだろうなって考えて、最近わかったんだ",
            new[] { "何で", "だろう", "な", "って", "考えて", "最近", "わかった", "んだ" }];
        // imperative re-attached to kanji stem: 信|じろっ|て → 信じろ + って
        yield return ["信じろって", new[] { "信じろ", "って" }];
        // volitional re-attached through te-form chain: い|こうっ|て → いこう + って
        yield return ["一緒に生きていこうって決めてたのに",
            new[] { "一緒に", "生きていこう", "って", "決めてた", "のに" }];
        // guards: genuine te-forms of なる/かなう must NOT be re-cut
        yield return ["いつの間にかなっていた", new[] { "いつの間にか", "なっていた" }];
        yield return ["なんとかなって良かった", new[] { "なんとかなって", "良かった" }];
        yield return ["犬がうなっている", new[] { "犬", "が", "うなっている" }];

        // === Counter compounds joined via JMDict lookup (CombineNounCompounds) ===
        yield return ["指一本動かすのさえ", new[] { "指", "一本", "動かす", "の", "さえ" }];
        yield return ["俺は三年生だから", new[] { "俺", "は", "三年生", "だから" }];
        yield return ["ホントに牛一匹倒した", new[] { "ホントに", "牛", "一匹", "倒した" }];
        yield return ["数人が肩を組んだ", new[] { "数人", "が", "肩を組んだ" }];
        // 着[ギ] stays a suffix when the noun compound exists in JMDict; verb reading otherwise
        yield return ["部屋着のまま外に出た", new[] { "部屋着", "の", "まま", "外", "に", "出た" }];
        yield return ["服着て出かけた", new[] { "服", "着て", "出かけた" }];

        // === Doc-level name split rescue: honorific anywhere in the document licenses re-joining ===
        yield return ["七海さんはこちらを見た。と、七海は飲むのをやめて、ムッとした表情になった。",
            new[] { "七海", "さん", "は", "こちら", "を", "見た", "と", "七海", "は", "飲む", "の", "を", "やめて", "ムッと", "した", "表情", "に", "なった" }];
        // without document evidence the bare split must survive (counter reading wins)
        yield return ["と、七海は飲むのをやめて、ムッとした表情になった。",
            new[] { "と", "七", "海", "は", "飲む", "の", "を", "やめて", "ムッと", "した", "表情", "に", "なった" }];
        // pair+honorific confirmation (希里|乃|ちゃん) including 乃-as-particle name tail
        yield return ["希里乃ちゃんが笑った。カァーッ、と赤くなる希里乃は見ていて",
            new[] { "希里乃", "ちゃん", "が", "笑った", "と", "赤く", "なる", "希里乃", "は", "見ていて" }];
        // counter usage of a name-only surface must NOT merge without evidence
        yield return ["二条の光芒が走った。", new[] { "二", "条", "の", "光芒", "が", "走った" }];

        // === Preprocess stutter/elongation collapse must not delete real words ===
        // とっとと is a JMDict adverb — previously deleted whole by StutteringRunRegex
        yield return ["動け、動け、とっとと動け！", new[] { "動け", "動け", "とっとと", "動け" }];
        // た(past) + たたずまい forms a たたた run across the word boundary — must survive
        yield return ["いつものように落ち着いたたたずまいでドアの前に立っていた",
            new[] { "いつものように", "落ち着いた", "たたずまい", "で", "ドア", "の", "前", "に", "立っていた" }];
        // mimetic ーっと adverbs — previously EmphLongVowelSokuonRegex deleted the ーっ
        yield return ["ぼーっとして、泣きそうな顔で", new[] { "ぼーっと", "して", "泣きそう", "な", "顔", "で" }];
        yield return ["ずーっと一緒にいた", new[] { "ずっと", "一緒に", "いた" }];
        yield return ["一緒にやりましょう", new[] { "一緒に", "やりましょう" }];
        yield return ["いるっぽいよ", new[] { "いる", "っぽい", "よ" }];
        yield return ["公園あるっぽいからそこまで歩こ", new[] { "公園", "ある", "っぽい", "から", "そこ", "まで", "歩こ" }];
        yield return ["一日中叱られっぱなしだった", new[] { "一日中", "叱られ", "っぱなし", "だった" }];
        yield return ["そうだよって言われた", new[] { "そう", "だ", "よ", "って", "言われた" }];
        yield return ["来いっつったろ", new[] { "来い", "っつったろ" }];
        yield return ["弟子が２人おってな", new[] { "弟子", "が", "２人", "おって", "な" }];
        yield return ["ぐにゃってなった", new[] { "ぐにゃって", "なった" }];
        yield return ["お前が行くって言ってる", new[] { "お前", "が", "行く", "って", "言ってる" }];
        yield return ["歌って踊ろう", new[] { "歌って", "踊ろう" }];
        yield return ["最後の最後まで立って闘い続ける", new[] { "最後の最後", "まで", "立って", "闘い", "続ける" }];
        yield return ["５時間もかかって考えた", new[] { "時間", "も", "かかって", "考えた" }];
        yield return ["ゆっくりしていってくれ", new[] { "ゆっくり", "していってくれ" }];
        yield return ["さっきって？", new[] { "さっき", "って" }];
        yield return ["やりようがない", new[] { "やりよう", "が", "ない" }];
        // JMdict has no 二〇〇〇; the number is left out rather than read as 二〇〇.
        yield return ["二〇〇〇年前人魔大戦", new[] { "年", "前人", "魔", "大戦" }];
        yield return ["お疲れっす", new[] { "お疲れ", "っす" }];
        yield return ["ないっすよ", new[] { "ない", "っす", "よ" }];
        yield return ["それよりもっともっと", new[] { "それ", "より", "もっと", "もっと" }];
        yield return ["やんなっちゃうわよね", new[] { "やん", "なっちゃう", "わ", "よね" }];
        yield return ["カッコつけるなって", new[] { "カッコつける", "な", "って" }];
        yield return ["そんなことしたって無駄だ", new[] { "そんな", "こと", "したって", "無駄", "だ" }];
        yield return ["どういった内容ですか", new[] { "どう", "いった", "内容", "ですか" }];
        yield return ["剣を振るう", new[] { "剣", "を", "振るう" }];
        yield return ["なんでも持っている", new[] { "なんでも", "持っている" }];
        yield return ["なんとかしてくれ", new[] { "なんとか", "してくれ" }];
        yield return ["怪我はないようで", new[] { "怪我", "は", "ない", "よう", "で" }];
        yield return ["そういって笑った", new[] { "そう", "いって", "笑った" }];
        yield return ["三〇年前", new[] { "三〇", "年", "前" }];
        yield return ["五千円を払った", new[] { "五", "千", "円", "を", "払った" }];
        yield return ["十四日の朝", new[] { "十四日", "の", "朝" }];
        yield return ["優にもペンダントを渡した。", new[] { "優", "に", "も", "ペンダント", "を", "渡した" }];
        yield return ["優に十メートルは離れている。", new[] { "優に", "十", "メートル", "は", "離れている" }];
        yield return ["ありがとぉ。", new[] { "ありがとぉ" }];
        yield return ["この人とも遊んだ。", new[] { "この人", "と", "も", "遊んだ" }];
        yield return ["桃色とも薄紅色ともいうべき。", new[] { "桃色", "と", "も", "薄紅色", "ともいう", "べき" }];
        yield return ["２４時とも呼ぶ。", new[] { "２４時", "と", "も", "呼ぶ" }];
        yield return ["二匹とも元気だ。", new[] { "二", "匹", "とも", "元気", "だ" }];
        yield return ["３人とも来た。", new[] { "３人", "とも", "来た" }];
        yield return ["立ち上がるとともに歩いた。", new[] { "立ち上がる", "とともに", "歩いた" }];
        yield return ["執事というのもおかしな話だ。", new[] { "執事", "という", "の", "も", "おかしな", "話", "だ" }];
        yield return ["というのも、彼は忙しい。", new[] { "というのも", "彼", "は", "忙しい" }];
        yield return ["石柱、そのうちの１本が倒れた。", new[] { "石柱", "その", "うち", "の", "１本", "が", "倒れた" }];
        yield return ["そのうち２人が来た。", new[] { "その", "うち", "２人", "が", "来た" }];
        yield return ["そのうち来ると思うよ。", new[] { "そのうち", "来る", "と", "思う", "よ" }];
        yield return ["避ける間もなく倒れた。", new[] { "避ける", "間", "も", "なく", "倒れた" }];
        yield return ["反論の間もなく出た。", new[] { "反論", "の", "間", "も", "なく", "出た" }];
        yield return ["エアコンから風が吹き出している。", new[] { "エアコン", "から", "風", "が", "吹き出している" }];
        yield return ["から風が吹く。", new[] { "から風", "が", "吹く" }];
        yield return ["脱皮したてのホニャララ。", new[] { "脱皮", "し", "たて", "の", "ホニャララ" }];
        yield return ["今日は無理だしな。", new[] { "今日", "は", "無理", "だ", "し", "な" }];
        yield return ["静かにしな。", new[] { "静かに", "し", "な" }];
        yield return ["寝しなに飲む。", new[] { "寝しな", "に", "飲む" }];
        yield return ["バイブルなんだって言ってた。", new[] { "バイブル", "なんだ", "って", "言ってた" }];
        yield return ["みんなそうなんだって。", new[] { "みんな", "そう", "なんだ", "って" }];
        yield return ["新発売なんだってさ。", new[] { "新発売", "なんだ", "って", "さ" }];
        yield return ["一体なんだってこんなことを。", new[] { "一体", "なんだって", "こんな", "こと", "を" }];
        yield return ["事故がなんだって？", new[] { "事故", "が", "なんだって" }];
        yield return ["勉学ばかりに励んだ。", new[] { "勉学", "ばかり", "に", "励んだ" }];
        yield return ["誰だって驚くはずさ。", new[] { "誰", "だって", "驚く", "はず", "さ" }];
        yield return ["世の中ってやつさ。", new[] { "世の中", "って", "やつ", "さ" }];
        yield return ["こんなもんじゃ足りない。", new[] { "こんな", "もん", "じゃ", "足りない" }];
        yield return ["もんじゃを食べる。", new[] { "もんじゃ", "を", "食べる" }];
        yield return ["飛び込み台にあがる。", new[] { "飛び込み台", "に", "あがる" }];
        yield return ["お前のものなら返す。", new[] { "お前", "の", "もの", "なら", "返す" }];
        yield return ["いつ帰ってもいいように片付ける。", new[] { "いつ", "帰って", "も", "いい", "よう", "に", "片付ける" }];
        yield return ["手がかりはないそうだ。", new[] { "手がかり", "は", "ない", "そう", "だ" }];
        yield return ["今はな……。", new[] { "今", "は", "な" }];
        yield return ["四葉はなにか言いたげだ。", new[] { "四葉", "は", "なに", "か", "言いたげ", "だ" }];
        yield return ["どうしたのかって聞いた。", new[] { "どうしたの", "か", "って", "聞いた" }];
        yield return ["一通りからかって満足した。", new[] { "一通り", "からかって", "満足した" }];
        yield return ["田中なんとかって人。", new[] { "田中", "なんとか", "って", "人" }];
        // doubled interjection with comma is repetition, not a stutter run
        yield return ["ええ、ええ、分かりました", new[] { "ええ", "ええ", "分かりました" }];
        // particle + comma + same-kana word start is not a stutter (今は、はっきり)
        yield return ["今は、はっきりと感じる", new[] { "今", "は", "はっきり", "と", "感じる" }];

        // === Suffix/interjection drop-gate exemptions ===
        // め after a noun is the derogatory suffix 奴, not 目
        yield return ["そうして欲しいがな、畜生め", new[] { "そうして", "欲しい", "が", "な", "畜生", "め" }];
        // sentence-initial ああ is a real interjection
        yield return ["ああもう、全く", new[] { "ああ", "もう", "全く" }];

        // === Compound verbs absent from JMDict decompose into stem + verb instead of dropping ===
        yield return ["苛立つことに驚き戸惑う", new[] { "苛立つ", "こと", "に", "驚き", "戸惑う" }];
        yield return ["剣を心臓に突き刺して縫い止める", new[] { "剣", "を", "心臓", "に", "突き刺して", "縫い止める" }];
        yield return ["挑みかかるような目つき", new[] { "挑みかかる", "ような", "目つき" }];
        yield return ["寝乱れた姿を見ても", new[] { "寝", "乱れた", "姿", "を", "見て", "も" }];
        // renyokei compounds that exist as JMDict nouns stay whole (買い支え)
        yield return ["買い支えたいと思う", new[] { "買い支え", "たい", "と", "思う" }];

        // === 2-token expression whitelist + window-3 cluster/completion merges ===
        yield return ["だが、どちらもまだ本気ではない", new[] { "だが", "どちらも", "まだ", "本気", "ではない" }];
        yield return ["休みたいときはいつでも言ってくださいね", new[] { "休みたい", "とき", "は", "いつでも", "言ってください", "ね" }];
        yield return ["もう、どうして一人で行っちゃうんですか", new[] { "もう", "どうして", "一人で", "行っちゃう", "んです", "か" }];
        yield return ["負ける、ものか", new[] { "負ける", "ものか" }];
        yield return ["そんな奴がいてたまるか", new[] { "そんな", "奴", "が", "いて", "たまるか" }];
        yield return ["吼えたのか、それとも喚いたのか", new[] { "吼えた", "の", "か", "それとも", "喚いた", "の", "か" }];
        yield return ["四肢の先端に至るまで凍りつく", new[] { "四肢", "の", "先端", "に", "至るまで", "凍りつく" }];
        // を-elided idiom (カマをかける); compositional 服(を)着る must stay split (covered above)
        yield return ["カマかけただけなんだけど", new[] { "カマかけた", "だけ", "なんだ", "けど" }];
        // dict-form completion via deconjugation: 取られ → 取られる → 呆気に取られる
        yield return ["さすがのレイスも呆気に取られた", new[] { "さすが", "の", "レイス", "も", "呆気に取られた" }];
        // honorific stays with its name: 様 must not be eaten by ように言う
        yield return ["ヴァレリア様に言わせれば、絶世の美女らしい",
            new[] { "ヴァレリア", "様", "に", "言わせれば", "絶世の美女", "らしい" }];
        // そりゃそうだ + stranded ろう reattaches as the presumptive form
        yield return ["そりゃそうだろう", new[] { "そりゃそうだろう" }];

        // === kana-appropriateness gate: hiragana shards must not merge into reading keys of rare kanji words ===
        // はい+そう must not merge into 配送
        yield return ["「はいそうですか」", new[] { "はい", "そう", "ですか" }];
        yield return ["素直にはいそうですかと告げ口できなくなってしまう",
            new[] { "素直", "に", "はい", "そう", "ですか", "と", "告げ口", "できなく", "なってしまう" }];
        // どう+なん must not merge into 童男
        yield return ["「……詩乃は、どうなんだろう」", new[] { "詩乃", "は", "どう", "なん", "だろう" }];

        // 意地でも merges as a lexicalized adverb; emphatic ぞ survives before a vocative
        yield return ["意地でもここを出るぞ無名！", new[] { "意地でも", "ここ", "を", "出る", "ぞ", "無名" }];

        // === shred join-rescue: dropped kana fragments rejoin their neighbours ===
        yield return ["微笑みあう私たち。", new[] { "微笑み", "あう", "私たち" }];
        yield return ["分かっているくせに、すっとぼける。", new[] { "分かっている", "くせに", "すっとぼける" }];
        yield return ["１つまねたくらいでいい気になるな", new[] { "１つ", "まねた", "くらい", "で", "いい気になる", "な" }];

        // にせよ recombines after any verb, not just なる
        yield return ["あんたの恋の結末がどうなるにせよ――振られるにせよ、成就するにせよ、現状ほど悪くないさ。",
            new[] { "あんた", "の", "恋", "の", "結末", "が", "どう", "なる", "にせよ", "振られる", "にせよ",
                    "成就する", "にせよ", "現状", "ほど", "悪くない", "さ" }];
        // どっ+か/から recombine into the colloquial adverbs
        yield return ["お前こそどっから入った", new[] { "お前", "こそ", "どっから", "入った" }];
        yield return ["どっか言ってちゃえ", new[] { "どっか", "言ってちゃえ" }];
        // か+い must not steal the 居る stem from いない
        yield return ["彼の声が聞こえているのかいないのか。",
            new[] { "彼", "の", "声", "が", "聞こえている", "の", "か", "いない", "の", "か" }];
        // trailing expressive small vowel must not block the lookup
        yield return ["……なんちゃってぇ！", new[] { "なんちゃってぇ" }];

        // === user_dic / preprocess lattice fixes ===
        // すぐそこ (user_dic) must not eat the すぐ of もうすぐ
        yield return ["もうすぐそこまでドアが近づいてきている",
            new[] { "もうすぐ", "そこ", "まで", "ドア", "が", "近づいてきている" }];
        // 小木曽 is a surname; Sudachi split it as 小木+曽って(嘗て)
        yield return ["「…そいや、小木曽って依緒と同じクラスだよな？」",
            new[] { "そい", "や", "小木曽", "って", "依緒", "と", "同じ", "クラス", "だ", "よ", "な" }];
        // 耳にする (user_dic expression) must not eat the onomatopoeia するすると
        yield return ["耳にするすると入り込んで", new[] { "耳", "に", "するする", "と", "入り込んで" }];

        // === batch 3: quotative って guards ===
        // いう/行く te-forms are protected from the mora-theft re-cut (ギシギシい+って before)
        yield return ["なんか結界がギシギシいってますよぅ",
            new[] { "なんか", "結界", "が", "ギシギシ", "いってます", "よぅ" }];
        // たい + なって is quotative な+って, never なる te-form (たくなって would be)
        yield return ["休みが欲しいな火薬のカス取りたいなって思った",
            new[] { "休み", "が", "欲しい", "な", "火薬", "の", "カス", "取りたい", "な", "って", "思った" }];
        // reduplicated interjection quoted by って must not be shredded into やれ+やれって
        yield return ["フン、やれやれ…………ってコラ", new[] { "フン", "やれやれ", "って", "コラ" }];

        // === batch 3: drop-gate rescues ===
        // demonstrative ああ before a verb survives the short-kana gate
        yield return ["何故なら、彼女がああなったのはお前の責任だ。",
            new[] { "何故なら", "彼女", "が", "ああ", "なった", "の", "は", "お前", "の", "責任", "だ" }];
        // prohibitive な after a plain-form verb survives mid-run-on
        yield return ["肘で俺の脇をえぐるなくすぐったいこそばゆい痛いっ！",
            new[] { "肘", "で", "俺", "の", "脇", "を", "えぐる", "な", "くすぐったい", "こそばゆい", "痛い" }];
        // unresolvable noun+する merge decomposes instead of dropping whole
        yield return ["突然大怪我して帰ってきて", new[] { "突然", "大怪我", "して", "帰ってきて" }];
        // script-crossing emphatic small vowel: 黙れェッ shreds to 黙|れ|ェッ without the boundary
        yield return ["黙れェッ！", new[] { "黙れ" }];
        // unresolvable prefixed adjective decomposes instead of dropping whole
        yield return ["薄赤い", new[] { "薄", "赤い" }];
        // classical attributive き fused into the next noun by the lattice
        yield return ["白き尾", new[] { "白き", "尾" }];
        // kanji prefix + classical き-adjective: 故 + 無き → 故無き (故無い, "without a reason")
        yield return ["故無き", new[] { "故無き" }];

        // === batch 3: beam gates ===
        // a pronoun is never the noun stem of a suru-verb compound (私する)
        yield return ["そんな表情、私してない", new[] { "そんな", "表情", "私", "してない" }];
        yield return ["私……私しちゃった", new[] { "私", "私", "しちゃった" }];
        // subsidiary verbs don't attach to adjective くて
        yield return ["頭が良くてやりたい", new[] { "頭が良くて", "やりたい" }];

        // === batch 3: lattice re-cuts ===
        // 私大 (private university) loses to 私+大X when 大X is a real word
        yield return ["私大金持ち", new[] { "私", "大金持ち" }];
        // SpecialCases とか must not steal the か of かぶりを振る
        yield return ["とかぶりを振った", new[] { "と", "かぶりを振った" }];
        // Sudachi's 使いで (usability) must not steal the で of でもない
        yield return ["魔法使いでもない", new[] { "魔法使い", "でもない" }];
        // X史|上 re-cuts to X|史上, and 史上+初 merges into the JMDict entry
        yield return ["人類史上初", new[] { "人類", "史上初" }];
        // The boundary-theft re-cut needs the frequency guard: 国内 far outranks 日本国, so the
        // Sudachi cut stands; 滑走路 holds its own against 路上, so the theft re-cuts.
        yield return ["日本国内の話", new[] { "日本", "国内", "の", "話" }];
        yield return ["飛行機は滑走路上で待機した", new[] { "飛行機", "は", "滑走路", "上", "で", "待機した" }];
        // Bare あ / fused あん before explanatory ん is contracted ある (あんだ = あるんだ) — the
        // attested homographs 安打/餡 must not re-fuse or replace it
        yield return ["可愛いとこあんだな", new[] { "可愛い", "とこ", "あ", "んだ", "な" }];
        yield return ["そんなことあんの？", new[] { "そんな", "こと", "あん", "の" }];
        // Pure SFX line: the attested interjection うっ survives, the unattested ひっく drops
        yield return ["うっ…ひっく…", new[] { "うっ" }];

        // Kanji-verb shred repair: a conjugated verb split as [single kanji noun][kana tail]
        // merges back when the concatenation deconjugates to an attested verb (覚|ませ → 覚ませ,
        // with the quotative って preserved)
        yield return ["眼を覚ませって言われた", new[] { "眼", "を", "覚ませ", "って", "言われた" }];
        yield return ["彼の言葉を信じろ", new[] { "彼", "の", "言葉", "を", "信じろ" }];
        yield return ["また明日会おう", new[] { "また明日", "会おう" }];
        // Copula tails belong to the sentence, not the noun (目+だった must not become 目立った),
        // and a complete dictionary-form verb after a noun is its own word (今+いる)
        yield return ["それは彼の目だった", new[] { "それ", "は", "彼", "の", "目", "だった" }];
        yield return ["彼は今いる", new[] { "彼", "は", "今", "いる" }];

        // === batch 3: whitelist one-liners ===
        yield return ["綺麗さっぱりとした気分で", new[] { "綺麗さっぱり", "と", "した", "気分", "で" }];
        yield return ["持っているとはいえ、獣の速度", new[] { "持っている", "とはいえ", "獣", "の", "速度" }];
        // とはいえ never continues into negation — とは言えない stays compositional
        yield return ["正しいとは言えない", new[] { "正しい", "とは", "言えない" }];
        yield return ["あいよ。", new[] { "あいよ" }];
        yield return ["いいや。", new[] { "いいや" }];
        // いいや is clause-initial only — 天気もいいや is いい + や
        yield return ["天気もいいや", new[] { "天気", "も", "いい", "や" }];
        yield return ["悔やんでも詮無きことです、お嬢様。", new[] { "悔やんで", "も", "詮無き", "こと", "です", "お嬢様" }];
        yield return ["主従の誓いを破りかねなかったことも事実だった。",
            new[] { "主従", "の", "誓い", "を", "破り", "かねなかった", "こと", "も", "事実", "だった" }];
        yield return ["シドには気をつけたまえ。", new[] { "シド", "には", "気をつけ", "たまえ" }];

        // 虫を殺す stays compositional — the "control one's temper" idiom is excluded
        yield return ["大の虫を生かす為に小の虫を殺す。",
            new[] { "大の", "虫", "を", "生かす", "為に", "小", "の", "虫", "を", "殺す" }];
        yield return ["小の虫を殺し得る人物です", new[] { "小", "の", "虫", "を", "殺し", "得る", "人物", "です" }];

        // === batch 4: quotative って / colloquial ねぇ / lexicalized adverbs ===
        // それっ(interjection homograph)+て re-cut as pronoun それ + quotative って
        yield return ["そ、それって国家保安省の――", new[] { "それ", "って", "国家", "保安", "省", "の" }];
        // clause-initial いいか、= Listen! (2555520); 絶対に stays one adverb token
        yield return ["いいか、絶対に無茶はするなよ。",
            new[] { "いいか", "絶対に", "無茶", "は", "する", "な", "よ" }];
        // genuine question いいか never merges
        yield return ["行っていいか分からない", new[] { "行って", "いい", "か", "分からない" }];
        // colloquial negative expression: ろくでもねぇ → ろくでもない (2538840)
        yield return ["......ったく、ろくでもねぇ状況だ", new[] { "ったく", "ろくでもねぇ", "状況", "だ" }];
        // re-cut quotative って before a noun must not re-merge (なくなったって was dropped entirely)
        yield return ["いえ、こちらに向かう途中、連絡が取れなくなったって話です。",
            new[] { "いえ", "こちら", "に", "向かう", "途中", "連絡が取れ", "なくなった", "って", "話", "です" }];
        // しか may open an expression window: しかねぇ/しかない → 2026790
        yield return ["やっぱり、このまま進むしかねぇ......!", new[] { "やっぱり", "このまま", "進む", "しかねぇ" }];
        yield return ["やっぱり、このまま進むしかない", new[] { "やっぱり", "このまま", "進む", "しかない" }];
        // がる never attaches to a pronoun: 何|がっ|て → 何 + が + って
        yield return ["あぁ、何がって......?", new[] { "あぁ", "何", "が", "って" }];
        // 絶対に merges in lattice contexts where Sudachi splits it (consistency with fused form)
        yield return ["今だって、あたしを気遣うなんて、これまでのあんたなら絶対にしなかった",
            new[] { "今", "だって", "あたし", "を", "気遣う", "なんて", "これまで", "の", "あんた", "なら", "絶対に", "しなかった" }];

        // === batch 5: quote-initial interjection / OOV tails / elongation / prefix / name theft ===
        // 信じる split by Sudachi as 信じ+るってことか; OOV-garbage tail re-cut, こと now a grammar token
        yield return ["これが......これが、信じるってことか。",
            new[] { "これ", "が", "これ", "が", "信じる", "って", "こと", "か" }];
        // 山ほど is one lexicalized adverb (Noun+ほど with a JMDict entry)
        yield return ["やることは山ほどある。", new[] { "やる", "こと", "は", "山ほど", "ある" }];
        // interjection えっ must not fuse with the standalone adverb そう
        yield return ["「えっそうだったの？」", new[] { "えっ", "そう", "だった", "の" }];
        // interjection after a speaker tag + opening quote is utterance-initial → ああ kept, not gated
        yield return ["【テオドール】「ああ......」", new[] { "テオドール", "ああ" }];
        // small-vowel elongation れぇぇぇ stripped; れ reattaches to the auxiliary やがる imperative
        yield return ["早く、ここに来やがれぇぇぇっ!", new[] { "早く", "ここ", "に", "来", "やがれ" }];
        // katakana mora stolen by 連体詞 あの recut: カティ+アの → カティア + の
        yield return ["カティアのように振る舞ったら", new[] { "カティア", "の", "ように", "振る舞ったら" }];
        // 総 before a noun is the prefix (そう), recovered after 総本部 splits to 総 + 本部
        yield return ["政治総本部と国家保安省が対立しているといっても",
            new[] { "政治", "総", "本部", "と", "国家", "保安", "省", "が", "対立している", "といっても" }];

        // --- misparse batch: TextProcessing forced-splits ---
        // など + して…: ColloquialDoshiRegex must not fire on the ど of particle など (などして→などうして)
        yield return ["野放しになどしておけるか", new[] { "野放し", "に", "など", "しておける", "か" }];
        // すみ|ませんでした → すみません + でした
        yield return ["す、すみませんでしたッ!", new[] { "すみません", "でした" }];
        // この世+界 → この + 世界
        yield return ["この世界って、地獄よりも酷い場所", new[] { "この", "世界", "って", "地獄", "より", "も", "酷い", "場所" }];
        // 前大(surname Maeo)+戦 → 前 + 大戦
        yield return ["私は前大戦でソ連軍の捕虜", new[] { "私", "は", "前", "大戦", "で", "ソ連軍", "の", "捕虜" }];
        // 広がっ+ただけ phantom けっ verb → 広がった + だけ + って
        yield return ["広がっただけって考えれば", new[] { "広がった", "だけ", "って", "考えれば" }];
        // 計画+通+りって → 計画通り (compound) + っていう
        yield return ["奴らの計画通りっていうことなのかよ", new[] { "奴ら", "の", "計画通り", "っていう", "こと", "な", "の", "か", "よ" }];
        // じゃあ small-あ glued to katakana ア → じゃあ + アヒル
        yield return ["じゃあアヒルさんとかないと", new[] { "じゃあ", "アヒル", "さん", "とか", "ない", "と" }];
        // ははーん (は + はーん=ハーン khan) → ははん interjection
        yield return ["ははーん、わかったぞ。", new[] { "ははん", "わかった", "ぞ" }];
        // すご+いっしょ(一緒) → すごい + っしょ (colloquial でしょ)
        yield return ["すごいっしょ?", new[] { "すごい", "っしょ" }];
        // protect: い-adjective っしょ splits but bare 一緒 (いっしょ) does not
        yield return ["いいっしょ", new[] { "いい", "っしょ" }];
        yield return ["ずっといっしょに遊んだ", new[] { "ずっと", "いっしょに", "遊んだ" }];

        // --- misparse batch: same-script small-vowel elongation on imperatives ---
        yield return ["――今だ、撃てぇっ!", new[] { "今", "だ", "撃て" }];
        yield return ["急げぇぇぇっっ!", new[] { "急げ" }];
        yield return ["突撃にィ、移れぇぇぇ!", new[] { "突撃", "に", "移れ" }];
        yield return ["少しはてめぇの頭で考えやがれぇっ!", new[] { "少し", "は", "てめぇ", "の", "頭", "で", "考え", "やがれ" }];
        yield return ["総員、我に続けぇっ!", new[] { "総員", "我", "に", "続け" }];
        yield return ["貴様なら――行けぇぇェッ!", new[] { "貴様", "なら", "行け" }];
        yield return ["中隊気をつけぇッ!", new[] { "中隊", "気をつけ" }];
        // protect: single small vowel NOT before っ+clause-end is emphatic, kept whole
        yield return ["てめぇの頭", new[] { "てめぇ", "の", "頭" }];
        yield return ["でっけぇ家だな", new[] { "でっけぇ", "家", "だ", "な" }];
        yield return ["腹減って死にそうだ、食べてぇ", new[] { "腹", "減って", "死にそう", "だ", "食べてぇ" }];

        // --- misparse batch: SpecialCases2 / gates / deconjugator ---
        yield return ["ただ今戻りました", new[] { "ただ今", "戻りました" }];
        yield return ["たしかにそうだ", new[] { "たしかに", "そう", "だ" }];
        // 〜たところで (even if / at the point of) merges; locative 静かなところで stays split
        yield return ["逃げ出してきたところで", new[] { "逃げ出してきた", "ところで" }];
        yield return ["静かなところで話そう", new[] { "静かな", "ところ", "で", "話そう" }];
        // 静かね: final ね makes Sudachi mis-split 静か into 静(名詞)+か(終助詞); 形状詞可能 noun + か rejoins
        yield return ["本当に静かね", new[] { "本当に", "静か", "ね" }];
        // だっけ (recollection) pinned to 2131200, not だけ "only"
        yield return ["使ったんだっけ", new[] { "使った", "ん", "だっけ" }];
        // genuine interjection ああ kept (not a stutter shred), だっけ
        yield return ["ん、ああ、あたしは行くよ", new[] { "ん", "ああ", "あたし", "は", "行く", "よ" }];
        // マシだったろ: contracted presumptive (だったろ), not a verb imperative
        yield return ["少しはマシだったろ", new[] { "少し", "は", "マシだったろ" }];

        // --- SpecialCases2 combines: 確かに / どうこう / 何でも / あるある ---
        yield return ["性能は確かにいい", new[] { "性能", "は", "確かに", "いい" }];     // 確か+に → 確かに (kanji)
        yield return ["どうこう言うな", new[] { "どうこう言う", "な" }];                 // Sudachi keeps どうこう言う whole (own entry); the combine is tested by 田中さんがどうこう
        yield return ["田中さんがどうこうっていうの", new[] { "田中", "さん", "が", "どうこう", "っていう", "の" }]; // standalone どうこう
        yield return ["いいや　何でも", new[] { "いいや", "何でも" }];                  // 何で+も → 何でも
        yield return ["あるあるだね", new[] { "あるある", "だ", "ね" }];                // あるある expression, not ある+ある
        // 夢見て + これ: a demonstrative pronoun must not be absorbed as a te-form subsidiary verb…
        yield return ["夢見て……これが本当に正しい", new[] { "夢見て", "これ", "が", "本当に", "正しい" }];
        // …but これ as the ら抜き potential stem of 来る must still attach (これ + ない/なかった)
        yield return ["まさか戻ってこれなかったとは", new[] { "まさか", "戻ってこれ", "なかった", "とは" }];
        yield return ["もう外には出てこれない", new[] { "もう", "外", "には", "出てこれない" }];
        // 前-rebind (kun-reading, non-priority compounds only): お|前山 → お前+山; ゼン-compounds and
        // priority kun-compounds (前髪, 前置き) stay whole
        yield return ["だってお前山に行ったら", new[] { "だって", "お前", "山", "に", "行ったら" }];
        yield return ["この前山に入ったら", new[] { "この前", "山", "に", "入ったら" }];
        yield return ["この前後のことは", new[] { "この", "前後", "の", "こと", "は" }];   // ゼン-compound stays whole
        yield return ["前世の記憶", new[] { "前世", "の", "記憶" }];
        yield return ["この前髪、切ろうかな", new[] { "この", "前髪", "切ろう", "かな" }]; // priority compound keeps 前
        yield return ["この前置きは長いな", new[] { "この", "前置き", "は", "長い", "な" }];
        yield return ["この前掛けを外した", new[] { "この", "前掛け", "を", "外した" }]; // deverbal 前+V-stem compound keeps 前
        // 親-prefix OOV split (親 pro-prefix + ソ Soviet-Union abbreviation); real 親-compounds stay whole
        yield return ["今以上に親ソ傾向が", new[] { "今", "以上", "に", "親", "ソ", "傾向", "が" }];
        yield return ["親友と親指", new[] { "親友", "と", "親指" }];
        // i-adj + quotative って must split (硬いって → 硬い + って), never a bogus adjective "te form"
        yield return ["【アネット】「だから、硬いって……」", new[] { "アネット", "だから", "硬い", "って" }];
        // Xあっての idiom: あって is existential ある, never the reciprocal 合う
        yield return ["命あっての物種だ", new[] { "命あっての物種", "だ" }];
        // OOV blob retokenise: colloquial hiragana runs re-segment instead of dropping whole
        yield return ["益荒男募るってもんじゃねえのかよ", new[] { "益荒男", "募る", "って", "もん", "じゃねえ", "の", "かよ" }];
        yield return ["それっぽくいってみようや", new[] { "それっぽく", "いってみよう", "や" }];
        // ら抜き potential これる attaches whole
        yield return ["もう外には出てこれるよ", new[] { "もう", "外", "には", "出てこれる", "よ" }];
        // 何で+も combine must not touch 何で+もっと
        yield return ["何でもっと早く言わなかったんだよ", new[] { "何で", "もっと", "早く", "言わなかった", "んだ", "よ" }];
        // protect: ろ-presumptive must not steal the ichidan imperative
        yield return ["食べろ", new[] { "食べろ" }];

        // --- misparse batch: verb-mora theft fused with って (頑|張|れって → 頑張れ + って) ---
        yield return ["頑張れって言ってくれましたが", new[] { "頑張れ", "って", "言ってくれました", "が" }];
        // だってば after a nominal → だ + ってば (emphatic), not だって "even" + ば
        yield return ["だ、だからダルマザメだってば", new[] { "だから", "ダルマザメ", "だ", "ってば" }];
        // vs-only noun + すべき → [noun] + すべき (not the bogus short-causative 帰投す)
        yield return ["帰投すべき基地", new[] { "帰投", "すべき", "基地" }];
        // 連用形 noun + orphaned past た → reform the compound verb (言い出し+た → 言い出した)
        yield return ["なんて言い出したんだ", new[] { "なんて", "言い出した", "んだ" }];
        // protect: 連用形 noun + copula だ stays a noun (not reformed to a verb)
        yield return ["それは行いだ", new[] { "それ", "は", "行い", "だ" }];

        // --- misparse batch: pre-Sudachi forced-split boundary fixes for って/ったら mora-theft ---
        yield return ["今のうちにってことなんだろうが", new[] { "今のうち", "に", "って", "こと", "なん", "だろう", "が" }];
        yield return ["こいつってば、本当に", new[] { "こいつ", "ってば", "本当に" }];
        yield return ["繋がりってのがどれだけ", new[] { "繋がり", "って", "の", "が", "どれだけ" }];
        yield return ["お兄ちゃんったらデレデレ", new[] { "お兄ちゃん", "ったら", "デレデレ" }];
        yield return ["汚れてなんかいないって", new[] { "汚れて", "なんか", "いない", "って" }];
        yield return ["景気づけよ", new[] { "景気づけ", "よ" }];
        // protect: にとって not split by にって rule; 景気づけよう (volitional) not split
        yield return ["私にとって大事", new[] { "私", "にとって", "大事" }];
        yield return ["景気づけようぜ", new[] { "景気", "づけよう", "ぜ" }];
        // 見て見ぬフリ kept whole (user_dic) → expression + を + する, not 見る + フリをする
        yield return ["見て見ぬフリをするつもりもない", new[] { "見て見ぬフリ", "を", "する", "つもり", "も", "ない" }];
        // にいる → に + いる (居る), not the name にいる
        yield return ["傍にいるってのに", new[] { "傍", "に", "いる", "って", "のに" }];
        // さっきこの → さっき (adverb) + この, not the name さきこ (Sudachi sokuon-normalizes さっきこ→さきこ)
        yield return ["さっきこの竹刀は新流のものだって言ってましたけど",
            new[] { "さっき", "この", "竹刀", "は", "新", "流", "の", "もの", "だって", "言ってました", "けど" }];
        // particle stacking からは: は must not be dropped as a kana-stutter before 離れ (はなれ, same kana)
        yield return ["どのみち帰投すべき基地からは離れ", new[] { "どのみち", "帰投", "すべき", "基地", "から", "は", "離れ" }];
        // case particle を + quotative って: Sudachi fuses をって into a bogus verb; the boundary keeps こと+を+って
        yield return ["どうしてあんなことをって思って", new[] { "どうして", "あんな", "こと", "を", "って", "思って" }];
        // もん+か (Sudachi-split shape) after a verb → rhetorical もんか particle, not 門下 compound
        yield return ["踊らされるもんか", new[] { "踊らされる", "もんか" }];
        // っていう must not be absorbed left into the 〜ない expression
        yield return ["わけにはいかないっていうだけだろ", new[] { "わけにはいかない", "っていう", "だけ", "だろ" }];

        // --- misparse batch: ている-contraction てる shredded by following って ---
        yield return ["見られてるって思うと", new[] { "見られてる", "って", "思う", "と" }];
        yield return ["上での合意は取れてるって", new[] { "上", "で", "の", "合意", "は", "取れてる", "って" }];
        yield return ["色々考えてるってことだから", new[] { "色々", "考えてる", "って", "こと", "だから" }];
        yield return ["目を付けられてるって", new[] { "目を付けられてる", "って" }];
        yield return ["中隊に留めてるってのは", new[] { "中隊", "に", "留めてる", "ってのは" }];
        // protect: real 照る verb and 〜ってる that is not a て+stolen-る shred
        yield return ["夏の日差しが照る", new[] { "夏", "の", "日差し", "が", "照る" }];
        yield return ["頑張ってるって言われた", new[] { "頑張ってる", "って", "言われた" }];

        // --- misparse batch: demonstrative+いう / それじゃない / 度に ---
        yield return ["ねぇ、もうやめてよ、ああいうのは", new[] { "ねぇ", "もう", "やめて", "よ", "ああいう", "の", "は" }];
        yield return ["それじゃない", new[] { "それ", "じゃない" }];
        yield return ["行う度に失われていく", new[] { "行う", "度に", "失われていく" }];
        // protect: それじゃ conjunction (not before negative), counter 二度に/一度に, kanji ああ言った
        yield return ["それじゃ、行こう", new[] { "それじゃ", "行こう" }];
        yield return ["二度に分けて飲む", new[] { "二度", "に", "分けて", "飲む" }];
        yield return ["一度に全部", new[] { "一度", "に", "全部" }];

        // --- misparse batch: user_dic (錬金術師, ビスワ湖, からかう) ---
        yield return ["錬金術師してたのに", new[] { "錬金術師", "してた", "のに" }];
        yield return ["南はビスワ湖を抱えている", new[] { "南", "は", "ビスワ湖", "を", "抱えている" }];
        yield return ["もう少しからかわせてくれないのかしら", new[] { "もう", "少し", "からかわせてくれない", "の", "かしら" }];
        // もし + katakana name: Sudachi glues もしカ (2133220) and steals the leading mora; the もし-boundary
        // restores the name via lookup (no per-name user_dic entry). Generalises to any name after もし.
        yield return ["もしカティアを保護していなかったら", new[] { "もし", "カティア", "を", "保護していなかったら" }];
        yield return ["もしソフィアが来たら", new[] { "もし", "ソフィア", "が", "来たら" }];
        // protect: もしも/もしか (hiragana-following) must NOT be split by the もし-katakana boundary
        yield return ["もしも世界が終わるなら", new[] { "もしも", "世界", "が", "終わる", "なら" }];
        yield return ["もしかして君は", new[] { "もしかして", "君", "は" }];

        // --- misparse batch: quotative って stealing a kanji compound noun's tail mora ---
        // 必|要っ[要る]|て → 必要 + って (and 重要/主要); the WordReattachRunLength lookup reforms the noun.
        yield return ["強引な態度も必要ってことか", new[] { "強引な", "態度", "も", "必要", "って", "こと", "か" }];
        yield return ["それは重要って話だ", new[] { "それ", "は", "重要", "って", "話", "だ" }];
        // protect: genuine kanji te-form verbs must NOT reform a noun (prev+stripped is not a JMDict word)
        yield return ["家に帰ってきた", new[] { "家", "に", "帰ってきた" }];
        yield return ["資料を要ってない", new[] { "資料", "を", "要ってない" }];
        // どうして (lexicalised adverb 如何して) directly before past た is the してた (している) contraction,
        // not the "why" adverb — re-cut どうして → どう + してた.
        yield return ["お兄ちゃんはどうしてたの", new[] { "お兄ちゃん", "は", "どう", "してた", "の" }];
        // V-連用形 + も + する emphatic negative: after the opening 「, Sudachi lexicalises も+し as the
        // adverb もし (若し) (without the quote it splits も+し and the かすりもしない idiom resolves);
        // re-cut もし → も (particle) + し (する). ませんでした stays a separate polite-negative suffix token.
        yield return ["「かすりもしませんでした」", new[] { "かすり", "も", "し", "ませんでした" }];
        // After 「 Sudachi fuses ひとつだけ into one OOV that only matches the place-name 一ッ岳;
        // an all-hiragana name-only token is resegmented into the common-word run 一つ + だけ.
        yield return ["「ひとつだけ…」", new[] { "ひとつ", "だけ" }];
        // Sudachi strands 続ける's final る onto an OOV blob るってことだろ; the verb is reformed and the
        // blob split — だろ must be a known grammar token or the trailing ろ aborts the whole split.
        yield return ["続けるってことだろ", new[] { "続ける", "って", "こと", "だろ" }];
        // Same stranding with the conditional なれば tail: the ば-final copula must be a known grammar
        // token or the reattachment aborts and the whole blob drops (any verb, not just 出る).
        yield return ["見るってなれば", new[] { "見る", "って", "なれば" }];
        yield return ["出るってなれば", new[] { "出る", "って", "なれば" }];
        // Sudachi shreds ざま|あみ(編む)|やがれ; the whole surface is its own expression entry
        // ("serves you right!"), unreachable via compound matching (only the imperative is attested).
        yield return ["ざまあみやがれ", new[] { "ざまあみやがれ" }];
        // An OOV X返る intensifier compound (Sudachi norm のさばり返る) has no JMDict entry and dropped
        // whole; split into head verb + 返る, folding the following て into 返って (not a quotative って).
        yield return ["のさばりかえっている", new[] { "のさばり", "かえっている" }];
        // Sudachi's kana-row nouns (ガ行, ハ行) swallow a hiragana particle before 行〜; the
        // pre-tokenisation boundary keeps particle + verb apart, and the causative +
        // negative-volitional chain (行かせまい) reassembles from the 行|か|せまい shreds.
        yield return ["母が行かせまいとして玄関で引き止めた。", new[] { "母", "が", "行かせまい", "として", "玄関", "で", "引き止めた" }];
        // The が行 fusion is context-dependent — after a name Sudachi really does emit ガ行,
        // so this shape (not the 母 one) is what the boundary has to hold.
        yield return ["近くにいたなら、例え妹の穂香が行かせまいとしても",
            new[] { "近く", "に", "いた", "なら", "例え", "妹", "の", "穂香", "が", "行かせまい", "としても" }];
        yield return ["Ｊｒ．何だあれは", new[] { "何", "だ", "あれ", "は" }];
        yield return ["だが薄ら笑って見せた", new[] { "だが", "薄ら", "笑って", "見せた" }];
        yield return ["薄ら笑った顔", new[] { "薄ら", "笑った", "顔" }];
        yield return ["黄泉木「ブッ壊れてる」", new[] { "黄泉", "木", "ブッ", "壊れてる" }];
        yield return ["せっかく岩沢さんが作った歌なんですから", new[] { "せっかく", "岩沢", "さん", "が", "作った", "歌", "なんです", "から" }];
        // Desiderative たい keeps its い before a quotative って (Sudachi gives it to 言って);
        // adjective tails and kana 鯛 take the same cut, so the split is safe.
        yield return ["あなたのこともっと知りたいって思って。", new[] { "あなた", "の", "こと", "もっと", "知りたい", "って", "思って" }];
        yield return ["会いたいって言ってた", new[] { "会いたい", "って", "言ってた" }];
        yield return ["知りたいっていうから", new[] { "知りたい", "っていう", "から" }];
        yield return ["重たいって", new[] { "重たい", "って" }];
        yield return ["鯛って魚は美味しい", new[] { "鯛", "って", "魚", "は", "美味しい" }];
        // The もどす lookbehind covers every stem-final mora that fronts it, not just り/れ/び/き/ち
        yield return ["押しもどしてくれ", new[] { "押しもどしてくれ" }];
        yield return ["差しもどしておく", new[] { "差しもどしておく" }];
        // …while particles keep the colloquial どうして expansion
        yield return ["でもどして", new[] { "でも", "どうして" }];
        yield return ["どう考えても聖域には行けっこない", new[] { "どう考えても", "聖域", "には", "行け", "っこない" }];
        // 金のこ (hacksaw abbr) must not eat the start of 金のこと; the boundary is gated on the
        // full のこと tail so 金のこで切る keeps the tool entry.
        yield return ["ううん、お金のことじゃない。", new[] { "ううん", "お金", "の", "こと", "じゃない" }];
        // 誰's だあれ kana form must not eat the copula of a preceding なんだ/何だ.
        yield return ["なんだあれ", new[] { "なんだ", "あれ" }];
        // The volitional 立とう has no lattice support (Sudachi cuts 立|とうと, reaching the rare
        // adverb とうと); the recut restores volitional + quotative と.
        yield return ["どうにか立とうと苦心する", new[] { "どうにか", "立とう", "と", "苦心する" }];
        // Explanatory なんです stays one unit after nominal content (noun, suffix, na-adjective);
        // the interrogative これ/何 shapes are Pronoun POS and keep 何+ですか.
        yield return ["「これが居酒屋さんなんですね」", new[] { "これ", "が", "居酒屋", "さん", "なんです", "ね" }];
        yield return ["「俺のせいなんですかっ！？」", new[] { "俺", "の", "せい", "なんです", "か" }];
        yield return ["好きなんです", new[] { "好き", "なんです" }];
        yield return ["これは何ですか", new[] { "これ", "は", "何", "ですか" }];
        // Dialect/slur family: ちょる (=ておる) after verbs, Kansai のうなる after a subject
        // particle (possessive 彼の+うなった stays 唸る), past copula じゃった after nominal content
        // (飲んじゃった keeps the じゃう contraction), slurred 下さい, ん-negative idiom folding, and
        // the っす copula after a dictionary-form verb.
        yield return ["着る物や履く物まで決められちょった。", new[] { "着る物", "や", "履く", "物", "まで", "決められ", "ちょった" }];
        yield return ["居場所がのうなったらしい。", new[] { "居場所", "が", "のうなった", "らしい" }];
        yield return ["彼のうなった声が聞こえた", new[] { "彼", "の", "うなった", "声", "が", "聞こえた" }];
        yield return ["期限ちょうどの日じゃった", new[] { "期限", "ちょうど", "の", "日", "じゃった" }];
        yield return ["宿題を忘れて飲んじゃった", new[] { "宿題", "を", "忘れて", "飲んじゃった" }];
        yield return ["もう勘弁してくだせえ", new[] { "もう", "勘弁して", "くだせえ" }];
        yield return ["この結核というやつは一筋縄ではいかん", new[] { "この", "結核", "という", "やつ", "は", "一筋縄ではいかん" }];
        yield return ["「読んでみればわかるっすよ。」", new[] { "読んでみれば", "わかる", "っす", "よ" }];
        // です must not steal the す of a following 済まして; ったらありゃしない keeps the preceding
        // i-adjective whole; だい survives after the explanatory ん; kinship+上 honorifics re-cut
        // around the 父上 unit; the mixed-script 出ベソ re-fuses onto its uk entry.
        yield return ["人に預けっぱなしですましている", new[] { "人", "に", "預け", "っぱなし", "で", "すましている" }];
        yield return ["「まったく、恥ずかしいったらありゃしない」", new[] { "まったく", "恥ずかしい", "ったらありゃしない" }];
        yield return ["買いに行ったら売り切れだった", new[] { "買い", "に", "行ったら", "売り切れ", "だった" }];
        yield return ["「どうしたんだい」", new[] { "どうしたん", "だい" }];
        yield return ["出ベソに", new[] { "出ベソ", "に" }];
        yield return ["お父上", new[] { "お", "父上" }];
        yield return ["父上様", new[] { "父上", "様" }];
        // An honorific prefix must not eat the head of the compound under it (お母 and 母上 are both
        // attested; 上 belongs to the longer one), and the kinship recut is not 父-only.
        yield return ["お母上", new[] { "お", "母上" }];
        yield return ["お姉上", new[] { "お", "姉上" }];
        yield return ["母上様", new[] { "母上", "様" }];
        yield return ["姉上様", new[] { "姉上", "様" }];
        // …while a three-token span that IS a word keeps the prefix merge.
        yield return ["お子様", new[] { "お子様" }];
        // からって is one Sudachi token; it only splits when the span it ends is an expression entry.
        yield return ["病は気からってね", new[] { "病は気から", "って", "ね" }];
        yield return ["疲れているからって", new[] { "疲れている", "からって" }];
        yield return ["ドキっとしたからって", new[] { "ドキっと", "した", "からって" }];
        // A te-stem whose surface+て deconjugates to its own dictionary form is a genuine
        // te-form, never quotative-って theft (わか = 和歌 must not steal the stem), and an OOV
        // compound verb whose deconjugated base is attested is not "unresolvable".
        yield return ["正体がわかって", new[] { "正体", "が", "わかって" }];
        yield return ["絵本手に取ってね", new[] { "絵本", "手に取って", "ね" }];
        yield return ["剣を打ち下ろした", new[] { "剣", "を", "打ち下ろした" }];
        yield return ["チッチャい犬がいる", new[] { "チッチャい", "犬", "が", "いる" }];
        // clipped exclamatory adjectives keep their っ and land on the adjective
        yield return ["足短っ", new[] { "足", "短っ" }];
        yield return ["高っ、この店", new[] { "高っ", "この", "店" }];
        yield return ["高ッ、この店", new[] { "高っ", "この", "店" }];
        yield return ["このお姉さんだあれ？", new[] { "この", "お姉さん", "だあれ" }];
        yield return ["お名前なんですか？", new[] { "お名前", "なん", "ですか" }];
        // The question tail, not a list of hosts, decides: a bare noun keeps 何, a na-adjective or
        // a genitive-の host gets the explanatory なんです.
        yield return ["趣味なんですか？", new[] { "趣味", "なん", "ですか" }];
        yield return ["理由なんですか？", new[] { "理由", "なん", "ですか" }];
        yield return ["好きなんですか？", new[] { "好き", "なんです", "か" }];
        yield return ["意味がわかって言葉を失った", new[] { "意味", "が", "わかって", "言葉を失った" }];
        yield return ["助けてもらって感謝している", new[] { "助けてもらって", "感謝している" }];
        yield return ["「この男を知っているか？」", new[] { "この", "男", "を", "知っている", "か" }];
        // Boundary/guard counter-examples: boundaries stay safe before
        // other 行-words and the hacksaw keeps its entry outside the のこと frame; the どし
        // lookbehind covers sibling もどす compounds; ん-negative folds reach なる idioms;
        // suffix-hosted じゃった and the negated のうなる gate both fire; the clipped-adjective
        // vocative gate leaves attested compounds whole.
        yield return ["彼が行方をくらました", new[] { "彼", "が", "行方をくらました" }];
        yield return ["金のこで枝を切った", new[] { "金のこ", "で", "枝", "を", "切った" }];
        yield return ["竜王をたおしその手からひかりの玉を取りもどしてくれ！",
            new[] { "竜王", "を", "たおし", "その手", "から", "ひかり", "の", "玉", "を", "取りもどしてくれ" }];
        yield return ["犯人を引きもどして尋問した", new[] { "犯人", "を", "引きもどして", "尋問した" }];
        yield return ["だが薄ら笑う冷泉の神経が異様に太いことだけは確かだろう。",
            new[] { "だが", "薄ら", "笑う", "冷泉", "の", "神経", "が", "異様", "に", "太い", "こと", "だけ", "は", "確か", "だろう" }];
        yield return ["「じゃあ、そのメンチカツを２つもらっていいですか」",
            new[] { "じゃあ", "その", "メンチカツ", "を", "２つ", "もらって", "いい", "ですか" }];
        yield return ["病は気からってね", new[] { "病は気から", "って", "ね" }];
        yield return ["話にならん", new[] { "話にならん" }];
        yield return ["田中さんじゃった", new[] { "田中", "さん", "じゃった" }];
        yield return ["もうのうなった", new[] { "もう", "のうなった" }];
        yield return ["見るも無残だった", new[] { "見るも無残", "だった" }];
        yield return ["これはなんですか", new[] { "これ", "は", "なん", "ですか" }];
        yield return ["ゆに「ちょっと子どもっぽいと思うでありますっ。黄泉木隊長っ」",
            new[] { "に", "ちょっと", "子どもっぽい", "と", "思う", "であります", "黄泉", "木", "隊長" }];
        // A na-adjective predicate + だって before a quote verb (言う/思う/聞く/考える/感じる) is
        // copula だ + quotative って — "even exaggerated" is not a reading, so the split is unambiguous.
        yield return ["大袈裟だって言いたい", new[] { "大袈裟", "だ", "って", "言いたい" }];
        yield return ["大袈裟だって聞いた", new[] { "大袈裟", "だ", "って", "聞いた" }];
        // …but a noun/pronoun + だって is the "even/too" particle far too often to split (子供だって =
        // "even children", 俺だって = "I too"), so those keep だって whole even before a quote verb.
        yield return ["子供だって思ってる", new[] { "子供", "だって", "思ってる" }];
        yield return ["俺だって思うことがある", new[] { "俺", "だって", "思う", "ことがある" }];
        yield return ["子供だって知ってる", new[] { "子供", "だって", "知ってる" }];
        // Slang ねえ (= ない) shredded by a following quotative って — reclaim ねえ, hand て back as って.
        yield return ["堪らねえって", new[] { "堪らねえ", "って" }];

        // SFX/onomatopoeia fragments: an isolated kana burst (quote/exclamation-bounded, sokuon-clipped)
        // or the quotative-mimetic frame X！と / X、と is phonetic material — a content-noun homograph
        // match (ぱん→パン, とう→塔, ぼん→盆) is dropped rather than emitted as vocabulary.
        yield return ["ぱぁん！", new string[] { }];
        yield return ["「ぶほっ！」", new string[] { }];
        yield return ["「とうっ！」", new string[] { }];
        // An in-surface sokuon the entry does not spell is the same phonetic evidence: ズクッ can
        // only reach the owl 木菟 (ズク) by ignoring its ッ, while おっさん spells its ッ and stays.
        yield return ["ズクッ、ズクッ、ズクッ、ズクッ。", new string[] { }];
        yield return ["おっさんが来た。", new[] { "おっさん", "が", "来た" }];
        // Expressive deformation of credible vocabulary still attests the word: emphatic
        // gemination (バカッ, ほんっと), trailing stretch (そっかー, だってぇ), internal chōonpu
        // on an interjection (おーっと). Function words are never internally stretched, so the
        // わい noise pair behind わーいわーい stays out.
        yield return ["悟「バカッ！　バカッ！」", new[] { "悟", "バカッ", "バカッ" }];
        yield return ["「ほんっと、ちゃんとしてくれよな…」", new[] { "ほんっと", "ちゃんと", "してくれ", "よ", "な" }];
        yield return ["そっかー、そろそろかー。", new[] { "そっかー", "そろそろ", "か" }];
        yield return ["こころ「だってぇ！」", new[] { "こころ", "だってぇ" }];
        yield return ["「おーっと、いいところに来た」", new[] { "おーっと", "いいところ", "に", "来た" }];
        // A symbol in the gap separates utterance elements: no blob spans the comma, so the real
        // って survives while the mutated fragment beside it still falls.
        yield return ["「って、くっさ！」", new[] { "って" }];
        yield return ["わーいわーい、と喜んだ。", new[] { "と", "喜んだ" }];
        // Small-vowel collapse before っと fires only when the small repeats the mora's vowel
        // (すぅっと→すっと); a different-row small is a digraph spelling its own mora — ふぁっと
        // is its own mimetic, not ふっと.
        yield return ["ふぁっと風が吹いた", new[] { "ふぁっと", "風", "が", "吹いた" }];
        // A single-kanji orphan after a two-kanji token is a boundary-theft shred when the
        // orphan is unattested alone and the shifted cut restores two attested words (敵陣|営
        // → 敵+陣営); attested orphans (東京|都) keep Sudachi's cut.
        yield return ["敵陣営に大きな変化がありました", new[] { "敵", "陣営", "に", "大きな", "変化", "が", "ありました" }];
        yield return ["東京都に住んでいる。", new[] { "東京都", "に", "住んでいる" }];
        // ん-slurred passive/potential (られん = られぬ) combines with the preceding renyoukei
        // exactly like られない does.
        yield return ["しかし、どうしても認められん。", new[] { "しかし", "どうしても", "認められん" }];
        yield return ["この味は忘れられんな。", new[] { "この", "味", "は", "忘れられん", "な" }];
        // A タリ-adverb token Sudachi emits with a fused と (凛と) splits into word + particle
        // when the fused surface has no entry of its own but the base does.
        yield return ["その立場に相応しい凛とした声音で応じた。",
            new[] { "その", "立場", "に", "相応しい", "凛", "と", "した", "声音", "で", "応じた" }];
        // Mixed-script compound verbs resolve through the kana form of their deconjugated base
        // (帰りつけた → かえりつく) when the kanji-mixed key is not in the lookups.
        yield return ["潰走した東征軍で、西の人界に帰りつけた者はごく僅かだったという。",
            new[] { "潰走した", "東征", "軍", "で", "西", "の", "人界", "に", "帰りつけた", "者", "は", "ごく僅か", "だった", "という" }];
        // Renyoukei + aspectual だす stays split when the compound is unattested (混じり出す),
        // so the aspectual verb remains visible; attested compounds still merge (走り出した).
        yield return ["湖に塩が混じりだしたということなのか。",
            new[] { "湖", "に", "塩", "が", "混じり", "だした", "という", "こと", "な", "の", "か" }];
        yield return ["彼は突然走りだした。", new[] { "彼", "は", "突然", "走りだした" }];
        // Fossilised adverbial compounds recombine when Sudachi splits them (ゆえ+に, とう+に —
        // the latter otherwise strands とう on the homograph 塔).
        yield return ["ゆえに馬鹿げている、度し難い", new[] { "ゆえに", "馬鹿げている", "度し難い" }];
        yield return ["奴らは、自国の化外をとうに滅ぼしているのだから",
            new[] { "奴ら", "は", "自国", "の", "化外", "を", "とうに", "滅ぼしている", "の", "だから" }];
        // Literary そも: Sudachi emits pronoun そ + も; the conjunction entry is the word.
        yield return ["「否定は出来ぬね。そも東征に参加するという時点で、身の安全も何もない」",
            new[] { "否定", "は", "出来ぬ", "ね", "そも", "東征", "に", "参加する", "という", "時点", "で", "身の安全", "も", "何もない" }];
        // The honorific benefactive 差し上げる is a counted word, not a swallowed auxiliary.
        yield return ["吉凶を判じて差し上げるくらいしか役目を与えられぬだろうし、それすらそもそも信じまい",
            new[] { "吉凶", "を", "判じて", "差し上げる", "くらい", "しか", "役目", "を", "与えられぬだろう", "し", "それすら", "そもそも", "信じまい" }];
        // An adverb-tagged lead (一向) may still head an attested noun compound (一向一揆).
        yield return ["一向一揆", new[] { "一向一揆" }];
        // Sigh spellings survive standalone (small-vowel promotion attests ふぅ→ふう)…
        yield return ["こころ「ふぅ……」", new[] { "こころ", "ふぅ" }];
        // …but shards of an unsegmentable kana blob stay phonetic material and drop.
        yield return ["ずがんっ！と響いた。", new[] { "と", "響いた" }];
        yield return ["ぱん！と乾いた音がした。", new[] { "と", "乾いた", "音がした" }];
        yield return ["ぼんっ！と空で音がした。", new[] { "と", "空", "で", "音がした" }];
        // Full-width space after the exclamation is transparent: the quotative-と gate must still see
        // と as the next token (VN typography ぱん！　と), yielding the same drop as the spaceless case.
        yield return ["ぱん！　と乾いた音がした。", new[] { "と", "乾いた", "音がした" }];
        yield return ["ぼんっ！　と空で音がした。", new[] { "と", "空", "で", "音がした" }];
        yield return ["ぴーー！と笛が鳴る。", new[] { "と", "笛", "が", "鳴る" }];
        yield return ["「きゃーっ！　そんなところ掴めるわけないでしょっ！！」",
            new[] { "そんなところ", "掴める", "わけない", "でしょ" }];
        // A reduplicated kana mimetic with no entry (ずりずり) must not resegment into its unit twice
        yield return ["ドアを閉めると、腕を引っ張られ、そのままずりずりと階段まで連れてこられる。",
            new[] { "ドア", "を", "閉める", "と", "腕", "を", "引っ張られ", "そのまま", "と", "階段", "まで", "連れてこられる" }];
        // Small-vowel stretch of a mimetic adverb collapses to its base form (すぅっと → すっと)
        yield return ["目の前の闇がすぅっと消え去っていくようにして、私の視界は光に包まれていった。",
            new[] { "目の前", "の", "闇", "が", "すっと", "消え去っていく", "ようにして", "私", "の", "視界", "は", "光", "に", "包まれていった" }];
        // Legitimate words in SFX-like frames must survive the mimetic gate: attested
        // interjection/expression entries, usually-kana vocatives, and unpunctuated coordination
        yield return ["「うっす！」", new[] { "うっす" }];
        yield return ["「うそっ！」", new[] { "うそ" }];
        yield return ["「ばかっ！」", new[] { "ばか" }];
        yield return ["パンとバターを買った。", new[] { "パン", "と", "バター", "を", "買った" }];
        yield return ["ガシャーンと皿が割れた。", new[] { "ガシャーン", "と", "皿", "が", "割れた" }];
        yield return ["ぼーっとしていた。", new[] { "ぼーっと", "していた" }];

        // A potential form is one lexeme (Sudachi lemmatises 思い出せる as itself, base verb in
        // NormalizedForm) — it must not be cut into noun + causative (思い出+せる)
        yield return ["胸に走る激痛も思い出せる。", new[] { "胸", "に", "走る", "激痛", "も", "思い出せる" }];
        yield return ["どうしても名前が思い出せない。", new[] { "どうしても", "名前", "が", "思い出せない" }];
        // Completion auxiliary 切る after a 連用形 merges when JMDict attests the compound (逃げ切る)
        yield return ["彼は逃げ切った。", new[] { "彼", "は", "逃げ切った" }];
        yield return ["「よし、逃げ切ったぁーー！！」", new[] { "よし", "逃げ切ったー" }];
        // A short katakana fragment of a pure-katakana span must not resegment through
        // cross-script verb/suffix readings (ディ→"day", スク→空く)
        yield return ["ゆに「テラバイトディスク」", new[] { "に", "テラバイト", "ディスク" }];
        // Katakana spelling of a conjugated word resolves whole (オカシクナイ → おかしい), never
        // as nominal fragments (オカ+シク)
        yield return ["なんか、それって、オカシクナイ？", new[] { "なんか", "それ", "って", "オカシクナイ" }];
        // A bare あ/I directly against いつも is the stolen first mora of あいつ; with a pause it
        // is the interjection
        yield return ["あいつも幹部だから、ここに集合しなきゃいけないんじゃないのか？",
            new[] { "あいつ", "も", "幹部", "だから", "ここ", "に", "集合しなきゃ", "いけない", "ん", "じゃない", "の", "か" }];
        yield return ["あ、いつも通りだね。", new[] { "あ", "いつも通り", "だ", "ね" }];
        // さっき gives its stolen き back (さっ|きみ|ごと → さっき + みごと, さっ|きみ|たい → さっき + みたい)
        yield return ["さっきみごと反故にされたばかりだ…。", new[] { "さっき", "みごと", "反故にされた", "ばかり", "だ" }];
        yield return ["さっきみたいなことはやめてくれ。", new[] { "さっき", "みたい", "な", "こと", "は", "やめてくれ" }];
        // The whole burst drops once its fragments expose each other (ず|がんっ)
        yield return ["ずがんっ！！", new string[] { }];

        // ない + quotative って must not let いく steal ない's final mora (出られな|いって)
        // ない folds into the potential like any negative; って must still not steal its い
        yield return ["「出られないってことか？」", new[] { "出られない", "って", "こと", "か" }];
        // Kana からだ directly after a predicate is から + だ "because it is"; 体つき compounds
        // and the body noun elsewhere stay intact
        yield return ["逃げたのは怖かったからだ。", new[] { "逃げた", "の", "は", "怖かった", "から", "だ" }];
        yield return ["鍛え上げたからだつきだった。", new[] { "鍛え上げた", "からだつき", "だった" }];
        // A case particle after からだ marks the body noun — the preceding adjective is attributive
        yield return ["弱いからだを鍛える", new[] { "弱い", "からだ", "を", "鍛える" }];
        // 何かって is 何 + か + quotative って, not 何 + かつて
        yield return ["何かって思った", new[] { "何", "か", "って", "思った" }];

        // The wrist is the head noun of 右手首 (右+手首, not 右手+首); 主人格 is 主+人格
        yield return ["右手首を掴まれた。", new[] { "右", "手首", "を", "掴まれた" }];
        yield return ["主人格が支配している。", new[] { "主", "人格", "が", "支配している" }];
        // A real word after a dropped burst fragment must survive (うぅ drops, なぜ stays;
        // そっか survives its dropped neighbour わりっ)
        yield return ["「うぅっ…なぜ！？」", new[] { "なぜ" }];
        yield return ["「そっか、わりっ」", new[] { "そっか" }];
        // A stutter-dedup drop is a repeated real word: the surviving twin stays (one わーい kept,
        // like はいはい), and a speaker tag before a stutter is untouched
        yield return ["ゆに「わ〜いわ〜い！」", new[] { "に", "わーい" }];
        yield return ["こころ「ちょ、ちょっと待って！」", new[] { "こころ", "ちょっと", "待って" }];
        // A mimetic that resolves to its own on-mim entry is vocabulary and survives the
        // quotative frame (ごくり、と / がたん、と); noun-only coincidences (ぱん→パン) still drop
        yield return ["ごくり、と固唾を飲む音がした。", new[] { "ごくり", "と", "固唾を飲む", "音がした" }];
        yield return ["がたん、と警官が立ち上がる。", new[] { "がたん", "と", "警官", "が", "立ち上がる" }];
        // いじらしい思いで = 思い + で after an adjective, not the memory noun 思い出
        yield return ["ゆにが、いじらしい思いで私を励ましてくれたように。",
            new[] { "に", "が", "いじらしい", "思い", "で", "私", "を", "励ましてくれた", "ように" }];

        // Emphatic prefix ど + i-adjective forms one lexeme when JMDict attests the compound
        // (ど+えれえ → どえらい); the bare ど must not drop as noise
        yield return ["うむ何しろどえれえ大仕事だ", new[] { "うむ", "何しろ", "どえれえ", "大仕事", "だ" }];
        // 面さ is a Sudachi 面す(verb) lattice error before a sentence-final さ — in a nominal
        // clause the reading is the compound noun 間抜け面 + particle さ
        yield return ["その間抜け面さ", new[] { "その", "間抜け面", "さ" }];
        // ねえ after the 仮定形 なら is the slang negative of 成る (sentence-final ね can only
        // follow a finite form); the expression matches through its ねえ tail
        yield return ["鼻持ちならねえ", new[] { "鼻持ちならねえ" }];
        // Noun/particle-cluster sequences whose full surface attests a JMDict expression match whole
        yield return ["ひと足先に参るぞ", new[] { "ひと足先に", "参る", "ぞ" }];
        yield return ["時には胸が痛みます", new[] { "時には", "胸が痛みます" }];
        // Emphatic small-vowel insertion collapses to the base word (たぁっぷり → たっぷり),
        // never to a cross-script loanword via kana stripping
        yield return ["お楽しみはたぁっぷり時間をかけて行こう。",
            new[] { "お楽しみ", "は", "たぁっぷり", "時間をかけて行こう" }];
        // じゃ+あ after a clause boundary is the conjunction じゃあ, not じゃ + interjection あ
        yield return ["「確か百八発鳴らすんだよな。じゃあ百八って何の数字よ？」",
            new[] { "確か", "百八", "発", "鳴らす", "んだ", "よ", "な", "じゃあ", "百八", "って", "何の", "数字", "よ" }];
        // ん directly after a verb stem is the negative ぬ (the nominaliser ん needs the plain
        // form); と+したら after だ is the suppositional conjunction としたら
        yield return ["俺の素晴らしさを天下に称えるためだとしたら、百八ごときじゃ足りんだろう。",
            new[] { "俺", "の", "素晴らしさ", "を", "天下", "に", "称える", "ため", "だ", "としたら", "百八", "ごとき", "じゃ", "足りん", "だろう" }];
        // The counter つ after a numeral must not feed the つ+か (つーか) merge
        yield return ["当時の御身は三つか四つであったかな。",
            new[] { "当時", "の", "御身", "は", "三つ", "か", "四つ", "であった", "かな" }];
        // An OOV katakana noun ending in a particle-shaped mora must not strip it to reveal a
        // name entry (ブリタニカ is not the surname ブリタニ + か)
        yield return ["ザ・ブリタニカを検索した。", new[] { "を", "検索した" }];
        // てりゃ(あ) is the contracted conditional ていれば and stays on the verb chain; the
        // following よかった must survive the OOV-blob re-cut
        yield return ["今まで田舎のシケた術屋を相手にしてりゃあよかったから、何とか隠し通せていただけで……",
            new[] { "今まで", "田舎", "の", "シケた", "術", "屋", "を", "相手にしてりゃあ", "よかった", "から", "何とか", "隠し通せていただけ", "で" }];
        yield return ["見てりゃもろバレっていうか", new[] { "見てりゃ", "もろバレ", "っていうか" }];
        // や+ばい after a bare noun is the i-adjective やばい, not copula や + emphatic ばい
        // A sentence-final particle after a resolved word must reach the output
        yield return ["やべえよ母ちゃん", new[] { "やべえ", "よ", "母ちゃん" }];

        // という-contraction family: っつー/っちゅう and conjugated つって keep the contraction
        // whole (Sudachi's dict=つう rules the fishing verb out); ない gets its stolen い back
        yield return ["いくら僕でも、そんな芸当できないっつーの",
            new[] { "いくら", "僕", "でも", "そんな", "芸当", "できない", "っつー", "の" }];
        yield return ["ロボットアニメが語れるかっつー話", new[] { "ロボット", "アニメ", "が", "語れる", "か", "っつー", "話" }];
        yield return ["いやぁ、子どもっつっても、まだ幼い", new[] { "いやぁ", "子ども", "っつって", "も", "まだ", "幼い" }];
        yield return ["ロボットが反乱を起こしたっちゅうわけじゃ",
            new[] { "ロボット", "が", "反乱", "を", "起こした", "っちゅう", "わけ", "じゃ" }];
        // Clause-initial てこ+と is ということ, not the lever 梃子
        yield return ["要は、皆が同じ予想している、てことか", new[] { "要は", "皆", "が", "同じ", "予想している", "て", "こと", "か" }];
        // な(だ)+きゃっ+て is the ければ-contraction なきゃ + quotative って
        yield return ["なんかしなきゃって気にもなる", new[] { "なんか", "しなきゃ", "って", "気", "に", "も", "なる" }];
        // いたって before a 言う-form after a case particle is いた + って
        yield return ["確か、今の部署にいたって言ってましたよね",
            new[] { "確か", "今", "の", "部署", "に", "いた", "って", "言ってました", "よね" }];
        // 連用形+てって at clause end is て + quotative って
        yield return ["一度でいいから顔出してって……", new[] { "一度", "で", "いい", "から", "顔出し", "て", "って" }];

        // A sokuon contraction after a kanji verb stem makes Sudachi strand the okurigana on the
        // contraction and leave the kanji bare (探|しっス, 探|すっ|たっ|て), so every boundary in the
        // っ-run sits one character early.
        yield return ["「ああ、本探しっスよ」", new[] { "ああ", "本", "探し", "っス", "よ" }];
        yield return ["探すったって", new[] { "探す", "ったって" }];
        yield return ["よかった探しっていう", new[] { "よかった", "探し", "っていう" }];
        yield return ["「アホを探せっつってな」", new[] { "アホ", "を", "探せ", "っつって", "な" }];
        yield return ["犯人捜しっス", new[] { "犯人", "捜し", "っス" }];
        // A kanji noun Sudachi reads as a rare verb before って/ッス (番っ[番う], 主っ[司る]) is the noun
        // + quotative って or copula っす; common verbs outrank their kanji nouns and keep the te-form.
        yield return ["「じゃあ、次はウチの番ってことでいいよね」", new[] { "じゃあ", "次", "は", "ウチ", "の", "番", "って", "こと", "で", "いい", "よね" }];
        yield return ["俺様の出番ッスね！", new[] { "俺様", "の", "出番", "ッス", "ね" }];
        yield return ["「河の主って、どんなのかな」", new[] { "河", "の", "主", "って", "どんな", "の", "かな" }];
        yield return ["…とりあえず、コイツはこの店の主ってことか。", new[] { "とりあえず", "コイツ", "は", "この", "店", "の", "主", "って", "こと", "か" }];
        yield return ["彼の言ってることは正しい。", new[] { "彼", "の", "言ってる", "こと", "は", "正しい" }];
        yield return ["打ってみろ。", new[] { "打ってみろ" }];
        // Clause-initial noun + よ is a vocative, not an imperative of a fabricated verb (主る)
        yield return ["主よどうか我らを平安の地平へ導きたまえ。", new[] { "主", "よ", "どうか", "我ら", "を", "平安", "の", "地平", "へ", "導き", "たまえ" }];
        // Question か after a plain verb stays split even when the next line runs on (no アルか "erhua")
        yield return ["あんた、口づけしたことあるか?\n俺はない。", new[] { "あんた", "口づけ", "した", "こと", "ある", "か", "俺", "は", "ない" }];
        // A loanword head Sudachi tags as a proper noun, with its last mora fused into the particle (ドラ|マで)
        yield return ["あ、いや、そうか、刑事ドラマでよくあるところの", new[] { "あ", "いや", "そう", "か", "刑事ドラマ", "で", "よくある", "ところ", "の" }];
        // Katakana-headed mixed surface must not fold onto an all-hiragana expression (しょうとして 証として)
        yield return ["断線した部分がショートして火災の原因になったり", new[] { "断線した", "部分", "が", "ショートして", "火災", "の", "原因", "に", "なったり" }];
        // Question か never reattaches into a kanji noun (か行) when the mora-theft repair re-cuts 行っ|て
        yield return ["そうか行ってくれるか！", new[] { "そう", "か", "行ってくれる", "か" }];
        // Sudachi's 結構人 "good-natured person" is the adverb 結構 + 人 in running text
        yield return ["校庭に結構人が居るし", new[] { "校庭", "に", "結構", "人", "が", "居る", "し" }];
        // A stranded head kanji rejoins the lexicalised 女っぷり only when the pair is a word (巫女)
        yield return ["そして本日もまたステキな巫女っぷりですねー", new[] { "そして", "本日", "も", "また", "ステキな", "巫女", "っぷり", "です", "ね" }];
        yield return ["いい女っぷりだ。", new[] { "いい", "女っぷり", "だ" }];
        // Prefix kanji paired into a rare word (当薬) re-cuts to the far more frequent 薬局
        yield return ["平素より当薬局をご利用いただき", new[] { "平素より", "当", "薬局", "を", "ご", "利用", "いただき" }];
        yield return ["大学生になった。", new[] { "大学生", "に", "なった" }];
        // An N+particle+V expression that swallowed a compound's tail gives it back (両|手を入れる)
        yield return ["襟の中に両手を入れる", new[] { "襟", "の", "中", "に", "両手", "を", "入れる" }];
        // Suru-noun whose last kanji Sudachi reads as a verb stem (不時|着し)
        yield return ["公園の端に不時着した。", new[] { "公園", "の", "端", "に", "不時着", "した" }];
        // Passive suru chains still recover the noun compound
        yield return ["彼は指名手配されている。", new[] { "彼", "は", "指名手配", "されている" }];
        // っ-final shred whose word ends one mora into the next token
        yield return ["よーしちびっこども", new[] { "よーし", "ちびっこ", "ども" }];
        yield return ["とんでもなく盛り上がっております", new[] { "とんでもなく", "盛り上がっております" }];
        yield return ["これは心ばかりだが…", new[] { "これ", "は", "心ばかり", "だが" }];
        yield return ["心ばかりが焦る。", new[] { "心", "ばかり", "が", "焦る" }];
        // だもの is だ + sentence-final もの, not 駄物
        yield return ["「だって、あの子にとって、拓也くんは特別だもの」", new[] { "だって", "あの子", "にとって", "拓也", "くん", "は", "特別", "だ", "もの" }];
        // Verb 連用形 + 方: Sudachi's unattested 張り方 splits into stem + かた
        yield return ["「どういう意地の張り方なの、それは？」", new[] { "どういう", "意地", "の", "張り", "方", "なの", "それ", "は" }];
        yield return ["「…次は結界張りますよ」", new[] { "次", "は", "結界", "張ります", "よ" }];
        // Ellipsis before a lone interjection kana must not glue it to the previous word (が…ん → がん)
        yield return ["あんまり見られたくないんだが…ん？", new[] { "あんまり", "見られたくない", "んだ", "が", "ん" }];
        yield return ["あてぃしだけの責任にしたら", new[] { "あてぃし", "だけ", "の", "責任", "に", "したら" }];
        // A kana-less line of non-Shift_JIS hanzi is a Chinese subtitle track, not Japanese
        yield return ["我爱你，这是我们的约定\n私はあなたを愛している。", new[] { "私", "は", "あなた", "を", "愛している" }];
        // Sudachi's adverb もさ is も + さ (kana 猛者 must not claim it)
        yield return ["でもさあの人って", new[] { "でも", "さ", "あの人", "って" }];
        yield return ["ソーマくんもさ……ハルモニーに来てから", new[] { "ソーマ", "くん", "も", "さ", "ハルモニー", "に", "来て", "から" }];
        yield return ["でもサ……どうする気？", new[] { "でも", "サ", "どう", "する", "気" }];
        // VN ruby/emphasis markup (base#［N reading］) is stripped, never parsed as text
        yield return ["「癒#［１なお］すがよい。」", new[] { "癒す", "が", "よい" }];
        yield return ["「御厨#［２みくりや］は起きた」", new[] { "御厨", "は", "起きた" }];
        // Sudachi's passive lemma 揺られる stays one verb, not stem 揺 + られる
        yield return ["電車に揺られて、目的地の駅に着く。", new[] { "電車", "に", "揺られて", "目的地", "の", "駅", "に", "着く" }];
        yield return ["そのまま揺られ続けた。", new[] { "そのまま", "揺られ", "続けた" }];
        yield return ["「いいから来いって」", new[] { "いい", "から", "来い", "って" }];

        // Sudachi's 暇|はな|いっ|て fuses the topic は into はなる (離る); the particle peels off when ない is the common reading
        yield return ["「休んでいる暇はないって言っただろ」", new[] { "休んでいる", "暇", "は", "ない", "って", "言った", "だろ" }];
        yield return ["ないって、じゃあ幸せなことが南さんにはないってこと？", new[] { "ない", "って", "じゃあ", "幸せな", "こと", "が", "南", "さん", "には", "ない", "って", "こと" }];
        // A rare word must not swallow the particle it starts with when an OOV blob is re-tokenised (の|はそう|いう)
        yield return ["「消えるってのはそういうことか」", new[] { "消える", "ってのは", "そういうことか" }];
        // くっ|て can't be 来る's te-form, so the stolen く returns to しばらく
        yield return ["それもけっこうだけどね、あたしにいわせていただければ、しばらくっていったら、ふつう十日ぐらいよ。", new[] { "それも", "けっこう", "だけど", "ね", "あたし", "に", "いわせて", "いただければ", "しばらく", "って", "いったら", "ふつう", "十日", "ぐらい", "よ" }];
        // The copula っす gives back the う it stole (そ|うっす, 手伝|うっす)
        yield return ["そうっすね。", new[] { "そう", "っす", "ね" }];
        yield return ["「よかったら自分も探すの手伝うっすよ？」", new[] { "よかったら", "自分", "も", "探す", "の", "手伝う", "っす", "よ" }];
        // けどっ|て after a predicate is けど + って, not 気取る
        yield return ["「どうして忘れたのかはよくわからないけどって」", new[] { "どうして", "忘れた", "の", "か", "は", "よく", "わからない", "けど", "って" }];
        // An interjection げっ cut from a verb stem goes back to it (広|げっ|放し, 丸|投|げっ|ぽかっ)
        yield return ["俺も急な来客、つまりいろはが来たせいでスケッチブックを広げっ放しにしてたのを", new[] { "俺", "も", "急な", "来客", "つまり", "いろは", "が", "来た", "せい", "で", "スケッチブック", "を", "広げ", "っ放し", "に", "してた", "の", "を" }];
        yield return ["不言不動のリーダーは、最後の最後まで実質的なリーダーに丸投げっぽかった。", new[] { "不言", "不動", "の", "リーダー", "は", "最後の最後", "まで", "実質的な", "リーダー", "に", "丸投げ", "っぽかった" }];
        // A name's honorific never closes a compound (シュウ|さん is not 蓚酸 or 集散)
        yield return ["シュウさん、痛い。", new[] { "シュウ", "さん", "痛い" }];
        // Sudachi's adverb 見るも swallows もの's も
        yield return ["今日は他になにか見るものある？", new[] { "今日", "は", "他", "に", "なにか", "見る", "もの", "ある" }];
        // Kana-only text: もうしょう(猛将)|が|ない, そ|れいぜん(霊前), いい|ない|しょ
        yield return ["はるかさんがっかりと思った方がいたら、もうしょうがない。", new[] { "はるか", "さん", "がっかり", "と", "思った", "方", "が", "いたら", "もう", "しょうがない" }];
        yield return ["「それいぜんに、うちの子にならないだろう」", new[] { "それ", "いぜん", "に", "うちの子", "に", "ならない", "だろう" }];
        yield return ["いいないしょね。", new[] { "いい", "ないしょ", "ね" }];
        // The film title is the phrase in running text
        yield return ["もう、勝手にしやがれ。", new[] { "もう", "勝手に", "しやがれ" }];
        // Sudachi reads 終|了っ|と as 了う; っと, like って, steals the noun's tail kanji
        yield return ["これでボクの番は終了っと。", new[] { "これ", "で", "ボク", "の", "番", "は", "終了", "っと" }];
        // An OOV blob ending in ぜ re-tokenises once ぜ is a known sentence-final particle
        yield return ["もう終わりってことだぜ...", new[] { "もう", "終わり", "って", "こと", "だ", "ぜ" }];
        // A kana compound verb missing from JMDict splits into its verbs instead of losing っ to って
        yield return ["下ではお客さんたちが、こんなことをささやきあっていました。", new[] { "下", "では", "お客さん", "たち", "が", "こんな", "こと", "を", "ささやき", "あっていました" }];
        // A te-form never takes a copula: あさっ|て|なの is the noun あさって
        yield return ["おや、まあ、あさってなの、まだまだ先のことかと思ってたけど", new[] { "おや", "まあ", "あさって", "なの", "まだまだ", "先", "の", "こと", "か", "と", "思ってた", "けど" }];
        // Kana words starting with あずま (東) stay whole instead of splitting off the noun
        yield return ["あずましくねえべさ", new[] { "あずましくねえ", "べ", "さ" }];
        yield return ["あずまや近くの一画。", new[] { "あずまや", "近く", "の", "一画" }];
        yield return ["貴広さん！まってください", new[] { "貴広", "さん", "まってください" }];
        yield return ["作業を続ける。もってきた鎌で雑草を刈る。", new[] { "作業", "を", "続ける", "もってきた", "鎌", "で", "雑草", "を", "刈る" }];
        yield return ["「この日のために、とっておいたんだ」", new[] { "この", "日", "の", "ために", "とっておいた", "んだ" }];
        yield return ["「今日の昼休み、めぐみ先生の手伝いってなんだったの？」", new[] { "今日", "の", "昼休み", "めぐみ", "先生", "の", "手伝い", "って", "なん", "だった", "の" }];
        yield return ["むろん、ノッたんだけどな。", new[] { "むろん", "ノッた", "んだ", "けど", "な" }];
        yield return ["ここにいるじゃん、るみたんだよ", new[] { "ここ", "に", "いる", "じゃん", "るみ", "たん", "だ", "よ" }];
        yield return ["お母さんはさ 伝説のシーフなんでしょ？", new[] { "お母さん", "は", "さ", "伝説", "の", "シーフ", "なん", "でしょ" }];
        yield return ["ゆうべは　ごめんなさいね。", new[] { "ゆうべ", "は", "ごめんなさい", "ね" }];
        yield return ["「信用して」と彼は言った。", new[] { "信用して", "と", "彼", "は", "言った" }];
        yield return ["僕は彼女を幸せにすると言った。", new[] { "僕", "は", "彼女", "を", "幸せにする", "と", "言った" }];
        yield return ["彼は「みなさん、さよなら」と言って立ち上がった。", new[] { "彼", "は", "みなさん", "さよなら", "と", "言って", "立ち上がった" }];
        yield return ["彼女は私に「買い物に行こう」といった。", new[] { "彼女", "は", "私", "に", "買い物", "に", "行こう", "と", "いった" }];
        yield return ["「美しい」とか「醜い」といった言葉は相対的な用語である。", new[] { "美しい", "とか", "醜い", "といった", "言葉", "は", "相対的な", "用語", "である" }];
        yield return ["彼女は電話を使ってよいか私に尋ねた。", new[] { "彼女", "は", "電話", "を", "使って", "よい", "か", "私", "に", "尋ねた" }];
        yield return ["なんだよ俺は知らないぞ", new[] { "なん", "だ", "よ", "俺", "は", "知らない", "ぞ" }];
        yield return ["この法律案が通らなかった場合において、おまえはどういう責任をとるのだ。", new[] { "この", "法律案", "が", "通らなかった", "場合", "において", "おまえ", "は", "どういう", "責任をとる", "の", "だ" }];
        yield return ["中国語においては文脈によるものが多い。", new[] { "中国語", "において", "は", "文脈", "による", "もの", "が", "多い" }];
        yield return ["彼女は編物を横において立ち上がった。", new[] { "彼女", "は", "編物", "を", "横", "に", "おいて", "立ち上がった" }];
        yield return ["そのたこは、海に帰ったのであった。", new[] { "その", "たこ", "は", "海", "に", "帰った", "の", "であった" }];
        yield return ["私は決して彼が嫌いなのではない。", new[] { "私", "は", "決して", "彼", "が", "嫌いな", "の", "ではない" }];
        yield return ["約束を守る人が一番偉い人なのであります。", new[] { "約束を守る", "人", "が", "一番", "偉い人", "なのであります" }];
        yield return ["雨が降ったので行かなかった。", new[] { "雨が降った", "ので", "行かなかった" }];
        yield return ["溶剤は使用時に蒸発し大気に放出されている。", new[] { "溶剤", "は", "使用時", "に", "蒸発し", "大気", "に", "放出されている" }];
        yield return ["彼は学生だし、まだ若い。", new[] { "彼", "は", "学生", "だ", "し", "まだ", "若い" }];
        // Sudachi steals the negative ん into the interjection んっ (い|ませ|んっ|て)
        yield return ["彼女なんていませんって", new[] { "彼女", "なんて", "いません", "って" }];
        // A kanji noun after a prenominal modifier is the object of する, not a kanji+する verb (目する)
        yield return ["「じゃあなんで、あんな不審な目してたのよ？」", new[] { "じゃあ", "なんで", "あんな", "不審な", "目", "してた", "の", "よ" }];
        yield return ["彼女は綺麗な目してるね。", new[] { "彼女", "は", "綺麗な", "目", "してる", "ね" }];
        // A verb stem that compounds with the kanji (忘れ物, 調べ物) keeps it; 物する is never the reading
        yield return ["「もしかして俺、また忘れ物しちゃった？」", new[] { "もしかして", "俺", "また", "忘れ物", "しちゃった" }];
        yield return ["図書館で調べ物してた。", new[] { "図書館", "で", "調べ物", "してた" }];
        // Noun + かって before a quote verb is か + って, not かつて
        yield return ["だから私は後者を選択し、女優かっていうぐらい一生懸命声を上げた。",
            new[] { "だから", "私", "は", "後者", "を", "選択し", "女優", "か", "っていう", "ぐらい", "一生懸命", "声を上げた" }];
        // A mimetic split from its と rejoins its adverb entry
        yield return ["「何となく、フラっと。」", new[] { "何となく", "フラっと" }];
        yield return ["父親はイラッとして母親に怒鳴る。", new[] { "父親", "は", "イラッと", "して", "母親", "に", "怒鳴る" }];
        // Sudachi fuses ああやって and strands られん
        yield return ["ああやってられん！！", new[] { "ああ", "やってられん" }];
        // Sudachi reads 何|かきっかけ as 書きかけ
        yield return ["必ず、何かきっかけがあるはずだ", new[] { "必ず", "何か", "きっかけ", "が", "ある", "はずだ" }];
        // ちゃ|んっ|て after a name is ちゃん + って
        yield return ["「椋ちゃんってそんなに強いの？」", new[] { "椋", "ちゃん", "って", "そんなに", "強い", "の" }];
        yield return ["彼は一気に駆け抜けた。", new[] { "彼", "は", "一気に", "駆け抜けた" }];
        yield return ["彼は何度も頷いた。", new[] { "彼", "は", "何度も", "頷いた" }];
        yield return ["なにも言わない。", new[] { "なにも", "言わない" }];
        yield return ["何度か会った。", new[] { "何度か", "会った" }];
        yield return ["一度も会わなかった。", new[] { "一度も", "会わなかった" }];
        yield return ["少しずつ治まってきた。", new[] { "少しずつ", "治まってきた" }];
        yield return ["なにか隠している。", new[] { "なにか", "隠している" }];
        yield return ["もしも彼女が犯人なら。", new[] { "もしも", "彼女", "が", "犯人", "なら" }];
        yield return ["ただの道具に過ぎない。", new[] { "ただ", "の", "道具", "に過ぎない" }];
        yield return ["ま、いいか。", new[] { "ま", "いい", "か" }];
        yield return ["でも、ま、元気そうで何より。", new[] { "でも", "ま", "元気そう", "で", "何より" }];
        yield return ["ま……境遇が似てる。", new[] { "ま", "境遇", "が", "似てる" }];
        yield return ["でもま、たまにはケンカする。", new[] { "でも", "ま", "たまに", "は", "ケンカする" }];
        yield return ["ま、待ってくれ。", new[] { "待ってくれ" }];
        yield return ["ま、まさか。", new[] { "まさか" }];
        yield return ["ま、魔法だ。", new[] { "魔法", "だ" }];
        yield return ["まァ、そうだな。", new[] { "まぁ", "そう", "だ", "な" }];
        yield return ["へェ、すごいな。", new[] { "へぇ", "すごい", "な" }];
        yield return ["五月二十一日の朝。", new[] { "五月", "二十一日", "の", "朝" }];
        yield return ["今日の二十一時だ。", new[] { "今日", "の", "二十一時", "だ" }];
        yield return ["彼女は二十代だ。", new[] { "彼女", "は", "二十代", "だ" }];
        yield return ["二十分待つ。", new[] { "二十", "分", "待つ" }];
        yield return ["四十分かかった。", new[] { "四十", "分", "かかった" }];
        yield return ["百二十人いる。", new[] { "百", "二十", "人", "いる" }];
        yield return ["二百四十人の前。", new[] { "二百", "四十", "人", "の", "前" }];
        yield return ["二十三人の生徒。", new[] { "二十", "三", "人", "の", "生徒" }];
        yield return ["百八十馬力。", new[] { "百", "八十", "馬力" }];
        yield return ["二十万円だ。", new[] { "二十", "万", "円", "だ" }];
        yield return ["四五人いる。", new[] { "四", "五人", "いる" }];
        yield return ["三十五六歳だ。", new[] { "三十", "五", "六歳", "だ" }];
        yield return ["二十五六の男。", new[] { "二十五", "六", "の", "男" }];
        yield return ["三人目の子。", new[] { "三人", "目", "の", "子" }];
        yield return ["二十五人目の客。", new[] { "二十五", "人", "目", "の", "客" }];
        yield return ["人目を避ける。", new[] { "人目", "を", "避ける" }];
        yield return ["八時十二分だ。", new[] { "八時", "十二", "分", "だ" }];
        yield return ["十二分に注意する。", new[] { "十二分", "に", "注意する" }];
        yield return ["五分五分だ。", new[] { "五分五分", "だ" }];
        yield return ["二十四時間営業。", new[] { "二十四時間", "営業" }];
        yield return ["三分の一だ。", new[] { "三分の一", "だ" }];
        yield return ["国を二分した戦い。", new[] { "国", "を", "二分", "した", "戦い" }];
        yield return ["はァ、疲れた。", new[] { "はぁ", "疲れた" }];
        yield return ["何言ってんのョ。", new[] { "何", "言ってん", "の", "よ" }];
        yield return ["思い出したョ！", new[] { "思い出した", "よ" }];
        yield return ["いいでしョ。", new[] { "いい", "でしョ" }];
        yield return ["なぁ…日向よ。", new[] { "なぁ", "日向", "よ" }];
        yield return ["な…なに？", new[] { "なに" }];
        yield return ["昨夜からどうも様子が変だ。", new[] { "昨夜", "から", "どうも", "様子", "が", "変", "だ" }];
        yield return ["どうもしない。", new[] { "どう", "も", "しない" }];
        yield return ["野菜だの小麦粉だのを受け取る。", new[] { "野菜", "だの", "小麦粉", "だの", "を", "受け取る" }];
        yield return ["それは厄介だのぉ。", new[] { "それ", "は", "厄介", "だ", "のぉ" }];
        yield return ["理由はなにかな？", new[] { "理由", "は", "なに", "かな" }];
        yield return ["お互いにとって大切な存在だ。", new[] { "お互い", "にとって", "大切な", "存在", "だ" }];
        yield return ["お互いに頷いた。", new[] { "お互いに", "頷いた" }];
        yield return ["別にどうも思わない。", new[] { "別に", "どう", "も", "思わない" }];
        yield return ["この、しがない泥棒が必ずや。", new[] { "この", "しがない", "泥棒", "が", "必ずや" }];
        yield return ["俺みたいなしがない講師に話しかける。", new[] { "俺", "みたい", "な", "しがない", "講師", "に", "話しかける" }];
        yield return ["見落としがない場合は進む。", new[] { "見落とし", "が", "ない", "場合", "は", "進む" }];
        yield return ["ご飯を食べてからにしよう。", new[] { "ご飯", "を", "食べて", "から", "に", "しよう" }];
        yield return ["移動するのは話を聞いてからになる。", new[] { "移動する", "の", "は", "話", "を", "聞いて", "から", "に", "なる" }];
        yield return ["コップをからにする。", new[] { "コップ", "を", "からにする" }];
        yield return ["今はしなくてもいいわけだし。", new[] { "今", "は", "しなくて", "も", "いい", "わけ", "だ", "し" }];
        yield return ["仕事をさぼっていいわけないでしょう。", new[] { "仕事", "を", "さぼって", "いい", "わけない", "でしょう" }];
        yield return ["運動神経がいいわけでもない。", new[] { "運動神経", "が", "いい", "わけ", "でもない" }];
        yield return ["そんな様子でいいわけじみたことを言う。", new[] { "そんな", "様子", "で", "いいわけ", "じみた", "こと", "を", "言う" }];
        yield return ["いいわけは聞きたくない。", new[] { "いいわけ", "は", "聞きたくない" }];
        yield return ["集中力がないせいだ。", new[] { "集中力", "が", "ない", "せい", "だ" }];
        yield return ["しかも色男ときたもんだ。", new[] { "しかも", "色男", "と", "きた", "もん", "だ" }];
        yield return ["だんだんハイになってきた。", new[] { "だんだん", "ハイ", "に", "なってきた" }];
        yield return ["天井裏のネズミさんの声だ。", new[] { "天井裏", "の", "ネズミ", "さん", "の", "声", "だ" }];
        yield return ["ねずみさんがいる。", new[] { "ねずみ", "さん", "が", "いる" }];
        yield return ["由羅さんちの方かな。", new[] { "由羅", "さん", "ち", "の", "方", "かな" }];
        yield return ["目も当てらんねーぞ。", new[] { "目", "も", "当てらんね", "ぞ" }];
        yield return ["それは大変だにゃ。", new[] { "それ", "は", "大変", "だ" }];
        yield return ["あんにゃろは昔っからそうです。", new[] { "は", "昔", "っから", "そう", "です" }];
        yield return ["す、すみません。", new[] { "すみません" }];
        yield return ["魚が好きにゃだ。", new[] { "魚", "が", "好き", "だ" }];
        yield return ["そッス。", new[] { "そッ", "ス" }];
        yield return ["はいすいませぇ〜ん。", new[] { "はい", "ん" }];
        yield return ["あっ すいません。", new[] { "あっ", "すいません" }];
        yield return ["はい すいません。", new[] { "はい", "すいません" }];
        yield return ["おお… そうだな。", new[] { "おお", "そう", "だ", "な" }];
        yield return ["不思議で しょうがない。", new[] { "不思議", "で", "しょうがない" }];
        yield return ["私だけじゃ ない。", new[] { "私", "だけ", "じゃない" }];
        yield return ["これに ついて話す。", new[] { "これ", "について", "話す" }];
        yield return ["織田 信長が来た。", new[] { "織田信長", "が", "来た" }];
        yield return ["伯 爵 公 子を解放する。", new[] { "伯爵", "公子", "を", "解放する" }];
        yield return ["ええ それで いいじゃない。", new[] { "ええ", "それ", "で", "いい", "じゃない" }];
        yield return ["よくやった それで 君の意見は。", new[] { "よくやった", "それで", "君", "の", "意見", "は" }];
        yield return ["走って\nいる人がいる。", new[] { "走っている", "人", "が", "いる" }];
        yield return ["中身が死んじゃったんじゃ\nないかと思って。", new[] { "中身", "が", "死んじゃった", "ん", "じゃないか", "と", "思って" }];
        yield return ["下拵\nえとか難しい。", new[] { "下拵え", "とか", "難しい" }];
        yield return ["また会おうや\nまたいきましょう。", new[] { "また", "会おう", "や", "また", "いきましょう" }];
        yield return ["それが一番いい\nうおーやるぞ。", new[] { "それ", "が", "一番", "いい", "うおー", "やる", "ぞ" }];
        // Separate words around an elongation never fuse into a respelling (うーん|そう is not 運送)
        yield return ["うーんそうだね", new[] { "うーん", "そうだね" }];
        // A usually-kana word cut off by 、 and restarted (いら、いられない) is a stutter, not 伊良
        yield return ["「お、落ち着いてなんて、いら、いられないよっ」", new[] { "落ち着いて", "なんて", "いられない", "よ" }];
        // A frequent word repeated after 、 is deliberate, not a stutter
        yield return ["「ママのうた、うたって」", new[] { "ママ", "の", "うた", "うたって" }];
        // Unknown katakana names drop out instead of resolving to fragments (ハン, ラ, ロン, パラ, レイ)
        yield return ["この物語は、中年男性ハンバート・ハンバートの告白の形式をとっているの。",
            new[] { "この", "物語", "は", "中年", "男性", "の", "告白", "の", "形式", "を", "とっている", "の" }];
        yield return ["この組み合わせはムードラっていうんだけど、新しいカクテルは今までのヤツには当てはまらない。",
            new[] { "この", "組み合わせ", "は", "っていう", "んだ", "けど", "新しい", "カクテル", "は", "今まで", "の", "ヤツ", "には", "当てはまらない" }];
        yield return ["以前描いたポポロンのイラストをプロフィール写真にすることにした。",
            new[] { "以前", "描いた", "の", "イラスト", "を", "プロフィール写真", "に", "する", "ことにした" }];
        yield return ["イギリスの作家サッカレイが書いたの。", new[] { "イギリス", "の", "作家", "が", "書いた", "の" }];
        yield return ["それからＰＣに向かい、腰を落ち着けてフレパラにログインした。",
            new[] { "それ", "から", "ＰＣ", "に", "向かい", "腰を落ち着けて", "に", "ログインした" }];
        // おくれ is never absorbed as the subsidiary おく; お呉れ and 遅れる stay their own tokens
        yield return ["読んでおくれ。", new[] { "読んで", "おくれ" }];
        yield return ["寝坊しておくれた。", new[] { "寝坊", "して", "おくれた" }];
        yield return ["部屋に入って行く。", new[] { "部屋", "に", "入って", "行く" }];
        yield return ["自分で弁当作ってくるって感じか？", new[] { "自分", "で", "弁当", "作ってくる", "って", "感じ", "か" }];
        yield return ["あわあわ、めぐみんったら一体、何やらかしたの？", new[] { "あわあわ", "ったら", "一体", "何", "やらかした", "の" }];
    }

    [Theory]
    [MemberData(nameof(SegmentationCases))]
    public async Task SegmentationTest(string text, string[] expectedResult)
    {
        (await Parse(text)).Should().Equal(expectedResult);
    }

}
