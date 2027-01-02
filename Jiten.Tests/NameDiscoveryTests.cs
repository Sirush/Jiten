using System.Collections.Frozen;
using System.Text.Json;
using FluentAssertions;
using Jiten.Core.Data;
using Jiten.Parser;
using Jiten.Parser.NameDiscovery;

namespace Jiten.Tests;

public class NameDiscoveryTests
{
    private static readonly int CandidateClassFeature = Array.IndexOf(NameDiscoveryModel.FeatureNames, "candidate_class");
    private static readonly int FranchiseDfFeature = Array.IndexOf(NameDiscoveryModel.FeatureNames, "franchise_df");

    [Fact]
    public void FranchiseSpanDfCache_RejectsATruncatedFile()
    {
        var path = Path.Combine(Path.GetTempPath(), $"jiten_nsdf_{Guid.NewGuid():N}.bin");
        try
        {
            FranchiseSpanDfCache.Save(path, totalFranchises: 3, new Dictionary<ulong, FranchiseSpanStat>
            {
                [1UL] = new(2, 0.1f),
                [2UL] = new(3, 0.2f),
            });
            var bytes = File.ReadAllBytes(path);
            File.WriteAllBytes(path, bytes[..^8]);

            var load = () => FranchiseSpanDfCache.Load(path);
            load.Should().Throw<InvalidDataException>();
        }
        finally
        {
            if (File.Exists(path)) File.Delete(path);
        }
    }

    [Fact]
    public void FranchiseSpanDfCache_RoundTripAndEmptyNanBehavior()
    {
        FranchiseSpanDfCache.Empty.IsAvailable.Should().BeFalse();
        FranchiseSpanDfCache.Empty.TryGet("ミルク", isKanji: false, out float emptyDf, out float emptyRate).Should().BeFalse();
        float.IsNaN(emptyDf).Should().BeTrue();
        float.IsNaN(emptyRate).Should().BeTrue();

        var path = Path.Combine(Path.GetTempPath(), $"jiten_nsdf_{Guid.NewGuid():N}.bin");
        try
        {
            var hKata = FranchiseSpanDfCache.HashSpan("ミルク", isKanji: false);
            var hKanji = FranchiseSpanDfCache.HashSpan("神界", isKanji: true);
            hKata.Should().NotBe(hKanji);

            FranchiseSpanDfCache.Save(path, totalFranchises: 9620, new Dictionary<ulong, FranchiseSpanStat>
            {
                [hKata] = new(1434, 0.0489f),
                [hKanji] = new(34, 0f),
            });

            var loaded = FranchiseSpanDfCache.Load(path);
            loaded.IsAvailable.Should().BeTrue();
            loaded.TotalFranchises.Should().Be(9620);

            loaded.TryGet("ミルク", isKanji: false, out float df1, out float rate1).Should().BeTrue();
            df1.Should().Be(1434f);
            rate1.Should().BeApproximately(0.0489f, 1e-5f);

            loaded.TryGet("神界", isKanji: true, out float df2, out _).Should().BeTrue();
            df2.Should().Be(34f);

            loaded.TryGet("シャンドル", isKanji: false, out float dfMissing, out float rateMissing).Should().BeTrue();
            dfMissing.Should().Be(0f);
            rateMissing.Should().Be(0f);
        }
        finally
        {
            if (File.Exists(path)) File.Delete(path);
        }
    }

    [Fact]
    public void NamePhonotactics_ScoresNgramsAccurately()
    {
        var path = Path.Combine(Path.GetTempPath(), $"jiten_phono_{Guid.NewGuid():N}.json");
        try
        {
            File.WriteAllText(path, """{"kata":{"^ル":1.0,"ルー":0.5,"ス$":1.5},"kanji":{"^碧":1.2,"桜$":0.8}}""");
            var phono = NamePhonotactics.Load(path);
            phono.ScoreKatakana("ルース").Should().BeGreaterThan(0f);
            phono.ScoreKanji("碧桜").Should().BeGreaterThan(0f);
            NamePhonotactics.Empty.ScoreKatakana("ルース").Should().Be(0f);
        }
        finally
        {
            if (File.Exists(path)) File.Delete(path);
        }
    }

    [Fact]
    public void NameDiscoveryModel_EvaluatesNumericalCategoricalNanAndWsdProjection()
    {
        var path = Path.Combine(Path.GetTempPath(), $"jiten_ndm_{Guid.NewGuid():N}.json");
        try
        {
            var payload = new
            {
                version = 1,
                features = NameDiscoveryModel.FeatureNames,
                thresholds = new Dictionary<string, double> { ["0"] = 0.65, ["1"] = 0.70, ["2"] = 0.75, ["3"] = 0.85 },
                wsd_linear_w = new[] { 2.0f, -1.0f },
                wsd_linear_b = 0.5f,
                wsd_pos_centroid = new[] { 1.0f, 0.0f },
                wsd_neg_centroid = new[] { 0.0f, 1.0f },
                lgbm_dump = new
                {
                    tree_info = new[]
                    {
                        new
                        {
                            tree_structure = new
                            {
                                split_feature = CandidateClassFeature,
                                decision_type = "==",
                                threshold = "0||2",
                                default_left = false,
                                missing_type = "None",
                                left_child = new
                                {
                                    split_feature = FranchiseDfFeature,
                                    decision_type = "<=",
                                    threshold = 5.0,
                                    default_left = true,
                                    missing_type = "NaN",
                                    left_child = new { leaf_value = 2.0 },
                                    right_child = new { leaf_value = -2.0 }
                                },
                                right_child = new { leaf_value = -1.0 }
                            }
                        }
                    }
                }
            };

            File.WriteAllText(path, JsonSerializer.Serialize(payload));
            var model = NameDiscoveryModel.Load(path);

            var (logit, hSim, nSim) = model.ProjectWsdContext([0.5f, 0.5f]);
            logit.Should().BeApproximately(1.0f, 1e-5f);
            hSim.Should().BeApproximately(0.5f, 1e-5f);
            nSim.Should().BeApproximately(0.5f, 1e-5f);

            static double Sigmoid(double leaf) => 1.0 / (1.0 + Math.Exp(-leaf));

            var feats = new double[NameDiscoveryModel.FeatureNames.Length];
            feats[CandidateClassFeature] = (int)NameCandidateClass.UnlistedKatakana;
            feats[FranchiseDfFeature] = 2.0;
            model.Predict(feats).Should().BeApproximately(Sigmoid(2.0), 1e-12, "2 is under the split at 5");

            feats[FranchiseDfFeature] = double.NaN;
            model.Predict(feats).Should().BeApproximately(Sigmoid(2.0), 1e-12, "a missing value follows default_left");

            feats[FranchiseDfFeature] = 20.0;
            model.Predict(feats).Should().BeApproximately(Sigmoid(-2.0), 1e-12, "20 is over the split at 5");

            feats[CandidateClassFeature] = (int)NameCandidateClass.ExactKataCommon;
            model.Predict(feats).Should().BeApproximately(Sigmoid(-1.0), 1e-12, "the class is outside the categorical split's set");
        }
        finally
        {
            if (File.Exists(path)) File.Delete(path);
        }
    }

    [Theory]
    [InlineData("温かいミルクを飲んだ。", 3, 3, true)]
    [InlineData("旧式のテレビは観られなくなる。", 3, 3, true)]
    [InlineData("ブレイブ領に来た当初。", 0, 4, true)]
    [InlineData("ミルクは思わず声を上げた。", 0, 3, false)]
    [InlineData("「ビル、大丈夫か？」", 1, 2, false)]
    public void IsLiteralOccurrenceVeto_SeparatesLiteralNounsFromNames(string sentence, int pos, int len, bool expectedVeto)
    {
        NameCandidateExtractor.IsLiteralOccurrenceVeto(sentence, pos, len).Should().Be(expectedVeto);
    }

    [Theory]
    [InlineData("ねえ、子", "リス", true)]
    [InlineData("ねえ、羽島", "リン", false)]
    [InlineData("ねえ、", "リン", false)]
    public void IsPrefixedDictionaryWord_SeparatesPrefixedWordsFromSurnamedPeople(string before, string span, bool expected)
    {
        var wordInfo = new KataLexInfo(5_000, HasPubPriority: true, IsDerogOrSlang: false, IsUk: true, IsPronoun: false, IsExcludedPos: false);
        var lexicon = new NameLexicon(
            new Dictionary<string, KataLexInfo> { [span] = wordInfo }.ToFrozenDictionary(StringComparer.Ordinal),
            FrozenDictionary<string, KataLexInfo>.Empty,
            FrozenDictionary<string, int>.Empty,
            FrozenSet<string>.Empty,
            FrozenSet<string>.Empty);
        var sentences = Enumerable.Range(0, 200)
            .Select(_ => new SentenceInfo($"{before}{span}ちゃんが笑った。")
            {
                Words = [(new WordInfo { Text = span, PartOfSpeech = PartOfSpeech.Noun }, before.Length, span.Length)]
            })
            .ToList();

        var candidate = NameCandidateExtractor.Extract([sentences], lexicon, NamePhonotactics.Empty, FranchiseSpanDfCache.Empty)
            .Should().ContainSingle(c => c.Span == span).Subject;

        NameDiscoveryRuntime.IsPrefixedDictionaryWord(candidate).Should().Be(expected);
    }

    [Theory]
    [InlineData("ムカシ", "の写真かな。", true)]
    [InlineData("ムカシ", "さんが笑った。", false)]
    [InlineData("サル", "さんが笑った。", true)]
    [InlineData("センセイ", "さまが来た。", true)]
    public void IsUnaddressedCommonWord_KeepsCommonWordsNobodyIsCalledBy(string span, string after, bool expected)
    {
        var lexicon = new NameLexicon(
            FrozenDictionary<string, KataLexInfo>.Empty,
            new Dictionary<string, KataLexInfo>
            {
                [span] = new(325, HasPubPriority: true, IsDerogOrSlang: false, IsUk: false, IsPronoun: false, IsExcludedPos: false)
            }.ToFrozenDictionary(StringComparer.Ordinal),
            FrozenDictionary<string, int>.Empty,
            FrozenSet<string>.Empty,
            FrozenSet<string>.Empty);
        var sentences = Enumerable.Range(0, 200)
            .Select(_ => new SentenceInfo($"{span}{after}")
            {
                Words = [(new WordInfo { Text = span, PartOfSpeech = PartOfSpeech.Noun }, 0, span.Length)]
            }).ToList();

        var candidate = NameCandidateExtractor.Extract([sentences], lexicon, NamePhonotactics.Empty, FranchiseSpanDfCache.Empty)
            .Should().ContainSingle(c => c.Span == span).Subject;

        NameDiscoveryRuntime.IsUnaddressedCommonWord(candidate, lexicon).Should().Be(expected);
    }

    [Fact]
    public void DefaultResources_LoadFromSharedResources()
    {
        var model = NameDiscoveryModel.Default;
        model.Should().NotBeNull();
        foreach (var cls in Enum.GetValues<NameCandidateClass>())
            model!.GetThreshold(cls).Should().BeInRange(0.5, 1.0);
        model!.GetThreshold(NameCandidateClass.ExactKataCommon)
              .Should().BeGreaterThan(model.GetThreshold(NameCandidateClass.UnlistedKatakana), "a common word needs more evidence than an unlisted span");

        var phono = NamePhonotactics.Default;
        phono.ScoreKatakana("ルーデウス").Should().BeGreaterThan(0f);
        phono.ScoreKatakana("ポーション").Should().BeLessThan(0f);

        FranchiseSpanDfCache.Default.Should().NotBeNull("the cache file is optional");
    }

    [Fact]
    public void ApplyDiscoveredNames_MergesSplitKatakanaAndRespectsLiteralVeto()
    {
        var s1 = new SentenceInfo("ルーデウスは笑った。")
        {
            Words =
            [
                (new WordInfo { Text = "ルー", PartOfSpeech = PartOfSpeech.Noun, StartOffset = 0, EndOffset = 2 }, 0, 2),
                (new WordInfo { Text = "デウス", PartOfSpeech = PartOfSpeech.Noun, StartOffset = 2, EndOffset = 5 }, 2, 3),
                (new WordInfo { Text = "は", PartOfSpeech = PartOfSpeech.Particle, StartOffset = 5, EndOffset = 6 }, 5, 1),
                (new WordInfo { Text = "笑った", PartOfSpeech = PartOfSpeech.Verb, StartOffset = 6, EndOffset = 9 }, 6, 3),
            ]
        };
        var s2 = new SentenceInfo("ミルクは笑った。温かいミルクを飲んだ。")
        {
            Words =
            [
                (new WordInfo { Text = "ミルク", PartOfSpeech = PartOfSpeech.Noun, StartOffset = 0, EndOffset = 3 }, 0, 3),
                (new WordInfo { Text = "は", PartOfSpeech = PartOfSpeech.Particle, StartOffset = 3, EndOffset = 4 }, 3, 1),
                (new WordInfo { Text = "温かい", PartOfSpeech = PartOfSpeech.IAdjective, StartOffset = 8, EndOffset = 11 }, 8, 3),
                (new WordInfo { Text = "ミルク", PartOfSpeech = PartOfSpeech.Noun, StartOffset = 11, EndOffset = 14 }, 11, 3),
                (new WordInfo { Text = "を", PartOfSpeech = PartOfSpeech.Particle, StartOffset = 14, EndOffset = 15 }, 14, 1),
            ]
        };

        var discovered = new Dictionary<string, NameCandidateClass>
        {
            ["ルーデウス"] = NameCandidateClass.UnlistedKatakana,
            ["ミルク"] = NameCandidateClass.ExactKataCommon,
        };

        NameDiscoveryRuntime.ApplyDiscoveredNames([[s1, s2]], discovered);

        s1.Words[0].word.Text.Should().Be("ルーデウス");
        s1.Words[0].length.Should().Be(5);
        s1.Words[0].word.IsDiscoveredName.Should().BeTrue();
        s1.Words[0].word.IsPersonNameContext.Should().BeTrue();
        s1.Words.Should().HaveCount(3);

        s2.Words[0].word.IsDiscoveredName.Should().BeTrue();
        s2.Words[0].word.IsPersonNameContext.Should().BeTrue();
        s2.Words[3].word.IsDiscoveredName.Should().BeFalse("the milk someone drinks is not the character");
        s2.Words[3].word.IsPersonNameContext.Should().BeFalse();
    }

    [Fact]
    public void ApplyDiscoveredNames_MergesKanjiRunAndStopsAtHonorific()
    {
        var s = new SentenceInfo("碧桜さんは笑った。")
        {
            Words =
            [
                (new WordInfo { Text = "碧", PartOfSpeech = PartOfSpeech.Noun, StartOffset = 0, EndOffset = 1 }, 0, 1),
                (new WordInfo { Text = "桜", PartOfSpeech = PartOfSpeech.Noun, StartOffset = 1, EndOffset = 2 }, 1, 1),
                (new WordInfo { Text = "さん", PartOfSpeech = PartOfSpeech.Suffix, StartOffset = 2, EndOffset = 4 }, 2, 2),
            ]
        };

        NameDiscoveryRuntime.ApplyDiscoveredNames([[s]], new Dictionary<string, NameCandidateClass>
        {
            ["碧桜"] = NameCandidateClass.KanjiRun,
        });

        s.Words.Should().HaveCount(2);
        s.Words[0].word.Text.Should().Be("碧桜");
        s.Words[0].length.Should().Be(2);
        s.Words[0].word.IsDiscoveredName.Should().BeTrue();
        s.Words[1].word.Text.Should().Be("さん");
    }

    private static SentenceInfo Cut(string pieces)
    {
        List<(WordInfo word, int position, int length)> words = [];
        int at = 0;
        foreach (var piece in pieces.Split('|'))
        {
            var pos = piece is "さん" or "様" or "ちゃん" ? PartOfSpeech.Suffix : piece is "は" or "の" or "が" ? PartOfSpeech.Particle : PartOfSpeech.Noun;
            words.Add((new WordInfo { Text = piece, PartOfSpeech = pos, StartOffset = at, EndOffset = at + piece.Length }, at, piece.Length));
            at += piece.Length;
        }

        return new SentenceInfo(pieces.Replace("|", "")) { Words = words };
    }

    private static bool IsNamedIn(SentenceInfo sentence, string kanji) =>
        sentence.Words.First(w => w.word.Text == kanji).word.IsDiscoveredName;

    [Theory]
    [InlineData("空|は|驚いた", "空|の|声", "空|が|見えた", true)]
    [InlineData("空|さん|は", "空|さん|の", "空|が|見えた", true)]
    [InlineData("空|が|広い", "空|の|色", "空|が|見えた", false)]
    [InlineData("客|は|驚いた", "客|の|声", "客|が|見えた", false)]
    [InlineData("心|さん|は", "心|の|声", "心|が|痛む", false)]
    [InlineData("歳|さん|は", "歳|は|笑った", "歳|が|来た", true)]
    [InlineData("礼|は|言わない", "礼|の|言葉", "礼|が|要る", false)]
    [InlineData("礼|さん|は", "礼|さん|の", "礼|が|来た", true)]
    [InlineData("虎|の|穴|様", "虎|の|穴|様", "穴|が|空いた", false)]
    public void SingleKanjiNames_FollowTheEvidenceInTheWork(string first, string second, string plain, bool expected)
    {
        List<SentenceInfo> text = [];
        for (int i = 0; i < 3; i++)
            text.AddRange([Cut(first), Cut(second)]);
        var target = Cut(plain);
        text.Add(target);

        SingleKanjiNames.Apply([text], excludedNames: null, curatedNames: null);

        IsNamedIn(target, plain[..1]).Should().Be(expected);
    }

    [Theory]
    [InlineData("春|ちゃん|は", "春", true)]
    [InlineData("鏡|さん|は", "鏡", false)]
    [InlineData("お|客|様", "客", false)]
    public void SingleKanjiNames_OneUseIsEnoughOnlyBeforeAnUnambiguousHonorific(string pieces, string kanji, bool expected)
    {
        var sentence = Cut(pieces);

        SingleKanjiNames.Apply([[sentence]], excludedNames: null, curatedNames: null);

        IsNamedIn(sentence, kanji).Should().Be(expected);
    }

    [Fact]
    public void SingleKanjiNames_KeepTheSeasonTheAgeAndTheSpokenNegative()
    {
        var season = Cut("一昨年|の|春|に");
        var age = Cut("二十九|歳|の");
        List<SentenceInfo> text = [.. Enumerable.Range(0, 5).Select(_ => Cut("春|ちゃん|は")), season,
                                   .. Enumerable.Range(0, 5).Select(_ => Cut("歳|さん|は")), age];
        List<SentenceInfo> negative = [.. Enumerable.Range(0, 5).Select(_ => Cut("渡|さん|は"))];

        SingleKanjiNames.Apply([text, negative], excludedNames: null, curatedNames: null);

        IsNamedIn(season, "春").Should().BeFalse();
        IsNamedIn(age, "歳").Should().BeFalse();
        negative.Should().OnlyContain(s => !IsNamedIn(s, "渡"));
    }

    [Fact]
    public void SingleKanjiNames_RespectExcludedNames()
    {
        var sentence = Cut("空|ちゃん|は");

        SingleKanjiNames.Apply([[sentence]], excludedNames: new HashSet<string> { "空" }, curatedNames: null);

        IsNamedIn(sentence, "空").Should().BeFalse();
    }

    private static readonly HashSet<string> OrdinaryWords = ["朱鷺", "センター", "リス", "古木", "そうせき"];

    [Theory]
    [InlineData("朱鷺|宮|さん", "朱鷺宮")]
    [InlineData("百|無|さん", "百無")]
    [InlineData("美|ツ|騎|さん", "美ツ騎")]
    [InlineData("エコ|吉|さん", "エコ吉")]
    [InlineData("アレ|スター|さん", "アレスター")]
    [InlineData("しろ|は|さん", "しろは")]
    [InlineData("センター|長|さん", null)]
    [InlineData("子|リス|さん", null)]
    [InlineData("私|誠|さん", null)]
    [InlineData("ここ|は|さん", null)]
    [InlineData("そう|せき|さん", null)]
    public void CutNames_FindsWhatIsAddressedAsAWhole(string pieces, string? expected)
    {
        var sentences = Enumerable.Range(0, 6).Select(_ => Cut(pieces)).ToList();

        var found = CutNames.Find([sentences], new HashSet<string> { "しろは", "そうせき" }, OrdinaryWords.Contains);

        found.Keys.Should().BeEquivalentTo(expected == null ? [] : new[] { expected });
    }

    [Fact]
    public void CutNames_LeavesAFullNameInItsParts()
    {
        var sentences = Enumerable.Range(0, 6).SelectMany(_ => new[] { Cut("苗木|誠|さん"), Cut("苗木|さん") }).ToList();

        CutNames.Find([sentences], new HashSet<string>(), OrdinaryWords.Contains).Should().BeEmpty();
    }

    [Theory]
    [InlineData("小|佐内|さん", "小佐内|さん")]
    [InlineData("ハガ|ナの|声", "ハガナ|の|声")]
    [InlineData("弐|大の|証言", "弐大|の|証言")]
    [InlineData("回|末家|の|当主", "回末|家|の|当主")]
    [InlineData("しろ|はは|笑う", "しろは|は|笑う")]
    [InlineData("モノ|クマ|ファイル", "モノクマ|ファイル")]
    [InlineData("モノ|クマ|さん", "モノクマ|さん")]
    [InlineData("今日|ロード|ナイト|タイプ", "今日|ロード|ナイト|タイプ")]
    public void ApplyDiscoveredNames_JoinsANameWhereverItIsCut(string pieces, string expected)
    {
        var names = new Dictionary<string, NameCandidateClass>
        {
            ["小佐内"] = NameCandidateClass.KanjiRun,
            ["弐大"] = NameCandidateClass.KanjiRun,
            ["回末"] = NameCandidateClass.KanjiRun,
            ["しろは"] = NameCandidateClass.KanjiRun,
            ["ハガナ"] = NameCandidateClass.UnlistedKatakana,
            ["モノクマ"] = NameCandidateClass.UnlistedKatakana,
            ["ロードナイト"] = NameCandidateClass.UnlistedKatakana,
        };
        var sentence = Cut(pieces);
        var addressed = Enumerable.Range(0, 3).Select(_ => Cut("モノ|クマ|さん"));

        NameDiscoveryRuntime.ApplyDiscoveredNames([[sentence, .. addressed]], names);

        string.Join('|', sentence.Words.Select(w => w.word.Text)).Should().Be(expected);
        sentence.Words.Should().OnlyContain(w => w.word.EndOffset - w.word.StartOffset == w.word.Text.Length);
        sentence.Words.Skip(1).Zip(sentence.Words).Should().OnlyContain(p => p.First.position == p.Second.position + p.Second.length);
    }
}
