using System.Numerics;
using Jiten.Core;
using Jiten.Core.Data;
using Jiten.Parser;
using Jiten.Parser.Diagnostics;
using Jiten.Parser.Scoring;

namespace Jiten.Parser.Grammar;

internal static class TransitionRuleEngine
{
    private static readonly TransitionRule[] LeadingStripRules = Array.FindAll(
        TransitionRuleSets.HardRules, r => r.Id is "leading-aux-strip" or "particle-at-sentence-start");

    // Pass-2 rules keep their declaration order: break-on-first-match makes order load-bearing.
    private static readonly TransitionRule[] ContextHardRules = Array.FindAll(
        TransitionRuleSets.HardRules, r => r.Id is not ("leading-aux-strip" or "particle-at-sentence-start"));

    internal static void ApplyHardRules(
        List<(WordInfo word, int pos, int len)> words,
        Func<string, bool> hasLookup,
        ParserDiagnostics? diagnostics = null)
    {
        // Loops because removing index 0 exposes a new index 0.
        bool leadingRemoved;
        do
        {
            leadingRemoved = false;
            if (words.Count == 0) break;
            var window = BuildWindow(words, 0);
            foreach (var rule in LeadingStripRules)
            {
                if (!MatchesAll(window, rule.WhenToken)) continue;
                if (IsValidState(window, rule.ValidIf)) continue;
                diagnostics?.LogTransitionViolation(rule.Id, window);
                words.RemoveAt(0);
                leadingRemoved = true;
                break;
            }
        } while (leadingRemoved);

        // Backwards so merges and removals never shift unvisited indices.
        for (int i = words.Count - 1; i >= 0; i--)
        {
            var window = BuildWindow(words, i);
            foreach (var rule in ContextHardRules)
            {
                if (!MatchesAll(window, rule.WhenToken)) continue;
                if (IsValidState(window, rule.ValidIf)) continue;

                diagnostics?.LogTransitionViolation(rule.Id, window);
                ApplyViolation(rule, words, i, hasLookup);
                break;
            }
        }
    }

    // Empty ValidIf means never valid.
    private static bool IsValidState(in TokenWindow w, MatchCondition[] validIf)
    {
        if (validIf.Length == 0) return false;
        return MatchesAll(w, validIf);
    }

    private static bool MatchesAll(in TokenWindow w, MatchCondition[] conditions)
    {
        foreach (var c in conditions)
        {
            bool ok = c switch
            {
                MatchCondition.IsVerbOnlyAux =>
                    w.Current.PartOfSpeech == PartOfSpeech.Auxiliary &&
                    TransitionRuleSets.VerbOnlyAuxDictForms.Contains(w.Current.DictionaryForm),

                MatchCondition.IsVerbOrAdjAux =>
                    w.Current.PartOfSpeech == PartOfSpeech.Auxiliary &&
                    TransitionRuleSets.VerbOrAdjAuxDictForms.Contains(w.Current.DictionaryForm),

                MatchCondition.IsVerbAttachingAux =>
                    w.Current.PartOfSpeech == PartOfSpeech.Auxiliary &&
                    (TransitionRuleSets.VerbOnlyAuxDictForms.Contains(w.Current.DictionaryForm) ||
                     TransitionRuleSets.VerbOrAdjAuxDictForms.Contains(w.Current.DictionaryForm)),

                MatchCondition.IsCounter =>
                    w.Current.PartOfSpeech == PartOfSpeech.Counter ||
                    (w.Current.PartOfSpeech == PartOfSpeech.Suffix &&
                     w.Current.HasPartOfSpeechSection(PartOfSpeechSection.Counter)),

                MatchCondition.IsSentenceInitial =>
                    w.Index == 0,

                MatchCondition.PrevIsVerbOrAux =>
                    w.Prev?.PartOfSpeech is PartOfSpeech.Verb or PartOfSpeech.Auxiliary,

                MatchCondition.PrevIsVerbAuxIAdjOrSfp =>
                    w.Prev?.PartOfSpeech is PartOfSpeech.Verb or PartOfSpeech.Auxiliary
                                         or PartOfSpeech.IAdjective
                    || (w.Prev?.PartOfSpeech == PartOfSpeech.Particle &&
                        w.Prev?.HasPartOfSpeechSection(PartOfSpeechSection.SentenceEndingParticle) == true),

                MatchCondition.PrevIsNumericOrNoun =>
                    w.Prev?.PartOfSpeech is PartOfSpeech.Numeral or PartOfSpeech.Noun
                                         or PartOfSpeech.CommonNoun or PartOfSpeech.Pronoun
                                         or PartOfSpeech.Name,

                MatchCondition.IsNotEmphaticSfp =>
                    w.Current.Text is not ("ぞ" or "ぜ"),

                MatchCondition.IsStandardSfp =>
                    IsStandardSfp(w.Current.Text),

                MatchCondition.PrevExists =>
                    w.Prev != null,

                MatchCondition.IsSentenceEndingParticle =>
                    w.Current.PartOfSpeech == PartOfSpeech.Particle &&
                    w.Current.HasPartOfSpeechSection(PartOfSpeechSection.SentenceEndingParticle),

                MatchCondition.NextIsContentWord =>
                    w.Next?.PartOfSpeech is PartOfSpeech.Noun or PartOfSpeech.CommonNoun
                        or PartOfSpeech.Name or PartOfSpeech.Pronoun or PartOfSpeech.Verb
                        or PartOfSpeech.IAdjective or PartOfSpeech.NaAdjective
                        or PartOfSpeech.NominalAdjective or PartOfSpeech.Adverb
                        or PartOfSpeech.AdverbTo or PartOfSpeech.Numeral
                        or PartOfSpeech.PrenounAdjectival or PartOfSpeech.Counter
                        or PartOfSpeech.Prefix or PartOfSpeech.Expression,

                MatchCondition.IsPrefix =>
                    w.Current.PartOfSpeech == PartOfSpeech.Prefix,

                MatchCondition.IsSentenceFinal =>
                    w.Index == w.Count - 1,

                MatchCondition.NextIsParticle =>
                    w.Next?.PartOfSpeech == PartOfSpeech.Particle,

                MatchCondition.IsSuffix =>
                    w.Current.PartOfSpeech == PartOfSpeech.Suffix,

                MatchCondition.IsStrictCaseMarkingParticle =>
                    w.Current.PartOfSpeech == PartOfSpeech.Particle &&
                    TransitionRuleSets.StrictCaseMarkingParticles.Contains(w.Current.DictionaryForm),

                MatchCondition.NextIsNotQuotative =>
                    w.Next == null || !w.Next.Text.StartsWith("という", StringComparison.Ordinal),

                // Plain predicate + よ/ね is valid only before a vocative (やべえよ母ちゃん), not run-on text (食べるよ明日).
                MatchCondition.PrevIsSfpValidHost =>
                    w.Prev?.PartOfSpeech is PartOfSpeech.Auxiliary or PartOfSpeech.Particle
                    || w.Prev is { HardPinned: true, PreMatchedWordId: not null }
                    || (w.Current.Text is "ねん" or "やん" && w.Prev is { Text: not "ない" })
                    || (w.Prev != null && TransitionRuleSets.ParticleHosts.Contains(w.Prev.Text))
                    || (w.Current.Text == "な"
                        && w.Prev is { PartOfSpeech: PartOfSpeech.Verb or PartOfSpeech.IAdjective }
                        && w.Prev.Text == w.Prev.DictionaryForm)
                    || (w.Current.Text is "か" or "わ" && w.Prev is { PartOfSpeech: PartOfSpeech.Verb }
                        && w.Prev.Text == w.Prev.DictionaryForm)
                    || (w.Current.Text is "よ" or "ね"
                        && w.Prev is { PartOfSpeech: PartOfSpeech.Verb or PartOfSpeech.IAdjective }
                        && w.Prev.Text == w.Prev.DictionaryForm
                        && IsVocativeFollower(w.Next))
                    // Clause-initial noun + よ is the vocative (主よ, 神よ); merging it fabricates a verb (主る).
                    || (w.Current.Text == "よ" && w.Index == 1
                        && w.Prev?.PartOfSpeech is PartOfSpeech.Noun or PartOfSpeech.CommonNoun
                            or PartOfSpeech.Pronoun or PartOfSpeech.Name),

                _ => false
            };
            if (!ok) return false;
        }
        return true;
    }

    private static bool IsStandardSfp(string text)
    {
        var core = KanaConverter.ToHiragana(text, convertLongVowelMark: false).AsSpan().TrimEnd("ーぁぃぅぇぉあいうえお");
        return core.Length > 0
               && TransitionRuleSets.StandardSentenceEndingParticles.GetAlternateLookup<ReadOnlySpan<char>>().Contains(core);
    }

    /// <summary>A drawn-out な or ね that opens a sentence calls someone (なぁ…日向); a short one is a stutter (な…なに).</summary>
    private static bool IsDrawnOutCall(string text) => text.Length > 1 && text[0] is 'な' or 'ね' && IsStandardSfp(text);

    private static bool IsVocativeFollower(WordInfo? next)
    {
        if (next?.PartOfSpeech is PartOfSpeech.Name or PartOfSpeech.Pronoun)
            return true;
        if (next?.PartOfSpeech is not (PartOfSpeech.Noun or PartOfSpeech.CommonNoun))
            return false;

        return TransitionRuleSets.HonorificSuffixes.Any(
            suffix => next.Text.EndsWith(suffix, StringComparison.Ordinal));
    }

    private static void ApplyViolation(
        TransitionRule rule,
        List<(WordInfo word, int pos, int len)> words,
        int i,
        Func<string, bool> hasLookup)
    {
        switch (rule.OnViolation)
        {
            case ViolationAction.RemoveCurrent:
                words.RemoveAt(i);
                break;

            case ViolationAction.MergeWithPrevious:
            case ViolationAction.MergeWithPreviousOrKeep:
                if (i == 0)
                {
                    if (!IsDrawnOutCall(words[i].word.Text))
                        words.RemoveAt(i);
                    break;
                }
                var (prevWord, prevPos, prevLen) = words[i - 1];
                var merged = prevWord.Text + words[i].word.Text;
                if (hasLookup(merged))
                {
                    var auxLen = words[i].len;
                    words[i - 1] = (prevWord.Recut(merged, prevWord.Reading, source: rule.Id), prevPos, prevLen + auxLen);
                    words.RemoveAt(i);
                }
                else if ((rule.OnViolation == ViolationAction.MergeWithPrevious || IsCutVerb(prevWord, words[i].word)) &&
                         prevWord.PartOfSpeech == PartOfSpeech.Noun &&
                         hasLookup(prevWord.Text + "る"))
                {
                    var auxLen = words[i].len;
                    var verbDictForm = prevWord.Text + "る";
                    words[i - 1] = (prevWord.Recut(merged, prevWord.Reading, pos: PartOfSpeech.Verb, lemma: verbDictForm, source: rule.Id), prevPos, prevLen + auxLen);
                    words.RemoveAt(i);
                }
                else if (rule.OnViolation == ViolationAction.MergeWithPrevious)
                {
                    words.RemoveAt(i);
                }
                break;

            case ViolationAction.ReclassifyCurrentAsNoun:
                words[i].word.PartOfSpeech = PartOfSpeech.Noun;
                break;
        }
    }

    /// <summary>わ never follows a noun, so 変|わ is 変わる breaking off.</summary>
    private static bool IsCutVerb(WordInfo noun, WordInfo particle) => particle.Text == "わ" && IsSingleKanji(noun.Text);

    private static bool IsSingleKanji(string? text) =>
        text is { Length: 1 } && JapaneseTextHelper.IsKanji(text[0]);

    private const uint NounSuffixBit = 1u << (int)PartOfSpeech.NounSuffix;

    private const uint NounSuffixOnly = NounSuffixBit | (1u << (int)PartOfSpeech.Unknown);

    private const uint NominalHost = PosMask.NounLike | PosMask.SuffixGroup | PosMask.NumericLike;

    private const uint ClauseMaterial =
        PosMask.Particle | PosMask.PredicateHost | PosMask.AdverbGroup | PosMask.Conjunction;

    private const string MasuStemEndings = "いきぎしじちにびみりえけげせぜてでねべめれ";

    /// <summary>A noun-suffix-only entry spelled as a kanji verb's 連用形 (探し, 捜し); plain suf entries attach to verbs (見|給え).</summary>
    internal static bool IsDeverbalBoundSuffix(uint candidateMask, string text) =>
        PosMask.Has(candidateMask, NounSuffixBit)
        && (candidateMask & ~NounSuffixOnly) == 0
        && text.Length >= 2
        && JapaneseTextHelper.IsKanji(text[0])
        && MasuStemEndings.Contains(text[^1]);

    /// <summary>An unresolved previous token may be an unknown noun, so only a resolved non-nominal or a sentence start counts.</summary>
    internal static bool IsNotNominalHost(uint prevMask, bool hasPrev, string? prevText) =>
        hasPrev
            ? PosMask.Has(prevMask, ClauseMaterial) && !PosMask.Has(prevMask, NominalHost)
            : prevText == null;

    internal static bool IsOrphanDeverbalSuffix(
        List<PartOfSpeech> currentPOS, string currentText, List<PartOfSpeech>? prevPOS, string? prevText) =>
        IsDeverbalBoundSuffix(PosMask.FromList(currentPOS), currentText)
        && IsNotNominalHost(prevPOS != null ? PosMask.FromList(prevPOS) : 0, prevPOS != null, prevText);

    private static TokenWindow BuildWindow(List<(WordInfo word, int pos, int len)> words, int i)
    {
        var prev = i > 0 ? words[i - 1].word : null;
        var next = i + 1 < words.Count ? words[i + 1].word : null;
        return new TokenWindow(prev, words[i].word, next, i, words.Count);
    }

    // ContextMatch must read only prev/next/position fields, so its mask is per token; rules past 64 evaluate live.
    private const int MaskCapacity = 64;

    internal static ulong ComputeContextApplicableMask(
        uint prevMask, bool hasPrev, string? prevText,
        uint nextMask, bool hasNext, string? nextText)
    {
        var ctx = new ConditionContext(0, "", prevMask, hasPrev, prevText, nextMask, hasNext, nextText);
        var rules = TransitionRuleSets.SoftRules;

        ulong mask = 0;
        int n = Math.Min(MaskCapacity, rules.Length);
        for (int r = 0; r < n; r++)
            if (MatchesAll(ctx, rules[r].ContextMatch))
                mask |= 1UL << r;
        return mask;
    }

    private static readonly HashSet<string> PenaltyIds = TransitionRuleSets.SoftRules.Where(r => r.Delta < 0).Select(r => r.Id).ToHashSet();

    internal static bool IsPenalty(string ruleId) => PenaltyIds.Contains(ruleId);

    internal static int EvaluateSoftRules(ScoringWindow window, ulong contextApplicableMask, List<string>? rulesMatched = null)
    {
        int bonus = 0;
        var ctx = ConditionContext.FromScoringWindow(window);
        var rules = TransitionRuleSets.SoftRules;

        for (ulong pending = contextApplicableMask; pending != 0; pending &= pending - 1)
            bonus += CandidateDelta(rules[BitOperations.TrailingZeroCount(pending)], in ctx, rulesMatched);

        for (int r = MaskCapacity; r < rules.Length; r++)
            if (MatchesAll(in ctx, rules[r].ContextMatch))
                bonus += CandidateDelta(rules[r], in ctx, rulesMatched);

        return bonus;
    }

    private static int CandidateDelta(ScoringRule rule, in ConditionContext ctx, List<string>? rulesMatched)
    {
        if (rule.RequiredCandidateMask != 0 && !PosMask.Has(ctx.CandidateMask, rule.RequiredCandidateMask))
            return 0;
        if (!MatchesAll(in ctx, rule.CandidateMatch))
            return 0;

        rulesMatched?.Add(rule.Id);
        return rule.Delta;
    }

    internal static bool CouldAnySoftRuleApply(
        List<PartOfSpeech> currentPOS, string currentText,
        List<PartOfSpeech>? prevPOS, string? prevText,
        List<PartOfSpeech>? nextPOS, string? nextText)
    {
        if (currentPOS.Count == 0) return false;

        return AnySoftRuleMatches(new ConditionContext(
            PosMask.FromList(currentPOS), currentText,
            prevPOS != null ? PosMask.FromList(prevPOS) : 0, prevPOS != null, prevText,
            nextPOS != null ? PosMask.FromList(nextPOS) : 0, nextPOS != null, nextText));
    }

    private static bool AnySoftRuleMatches(in ConditionContext ctx)
    {
        foreach (var rule in TransitionRuleSets.SoftRules)
        {
            if (rule.RequiredCandidateMask != 0 && !PosMask.Has(ctx.CandidateMask, rule.RequiredCandidateMask))
                continue;
            if (!MatchesAll(ctx, rule.CandidateMatch)) continue;
            if (MatchesAll(ctx, rule.ContextMatch)) return true;
        }

        return false;
    }

    private readonly record struct ConditionContext(
        uint CandidateMask,
        string CandidateText,
        uint PrevMask,
        bool HasPrev,
        string? PrevText,
        uint NextMask,
        bool HasNext,
        string? NextText,
        bool CandidateIsSuruNounVal = false,
        bool CandidateHasHonorificRegister = false,
        // True by default: the prefilter has no candidate, so deconjugation-dependent rules must stay applicable.
        bool CandidateHasVolitionalChainVal = true,
        bool CandidateIsInfinitiveVal = true)
    {
        public static ConditionContext FromScoringWindow(ScoringWindow w) => new(
            w.Candidate.Word.CachedPOSMask,
            w.Candidate.Form.Text,
            w.PrevMask, w.HasPrev, w.PrevText,
            w.NextMask, w.HasNext, w.NextText,
            w.Candidate.Word.IsSuruVerb,
            PosMask.Has(w.Candidate.Word.CachedPOSMask, PosMask.SuffixGroup) &&
            TransitionRuleSets.HonorificSuffixes.Contains(w.Candidate.Form.Text) &&
            w.Candidate.Word.PartsOfSpeech.Exists(TransitionRuleSets.HonorificRegisterTags.Contains),
            w.Candidate.DeconjForm?.Process.Contains("volitional") == true,
            w.Candidate.DeconjForm?.Process is { Length: > 0 } process
                && process[0] is "(infinitive)" or "(unstressed infinitive)" or "imperative");
    }

    private static bool MatchesAll(in ConditionContext ctx, ScoringCondition[] conditions)
    {
        foreach (var c in conditions)
        {
            bool ok = c switch
            {
                ScoringCondition.CandidateIsNounLike =>
                    PosMask.Has(ctx.CandidateMask, PosMask.NounLike),

                ScoringCondition.CandidateIsNaAdj =>
                    PosMask.Has(ctx.CandidateMask, PosMask.NaAdjective),

                ScoringCondition.CandidateIsAdverb =>
                    PosMask.Has(ctx.CandidateMask, PosMask.AdverbGroup),

                ScoringCondition.CandidateIsAuxiliary =>
                    PosMask.Has(ctx.CandidateMask, PosMask.Auxiliary),

                ScoringCondition.CandidateIsParticle =>
                    PosMask.Has(ctx.CandidateMask, PosMask.Particle),

                ScoringCondition.CandidateIsSingleKanaNonParticle =>
                    ctx.CandidateText.Length <= 1 && !PosMask.Has(ctx.CandidateMask, PosMask.Particle),

                ScoringCondition.NextIsCommonParticle =>
                    PosMask.Has(ctx.NextMask, PosMask.Particle)
                    && ctx.NextText != null && TransitionRuleSets.CommonParticles.Contains(ctx.NextText),

                ScoringCondition.NextIsCopula =>
                    ctx.NextText != null && TransitionRuleSets.CopulaForms.Contains(ctx.NextText),

                ScoringCondition.NextIsNaConnector =>
                    ctx.NextText is "な",

                ScoringCondition.NextIsNiParticle =>
                    ctx.NextText == "に" && PosMask.Has(ctx.NextMask, PosMask.Particle),

                ScoringCondition.NextIsVerbOrIAdj =>
                    ctx.HasNext && PosMask.Has(ctx.NextMask, PosMask.VerbOrIAdj),

                ScoringCondition.PrevIsVerbOrIAdj =>
                    ctx.HasPrev && PosMask.Has(ctx.PrevMask, PosMask.VerbOrIAdj),

                ScoringCondition.PrevIsParticle =>
                    ctx.HasPrev && PosMask.Has(ctx.PrevMask, PosMask.Particle),

                ScoringCondition.NextIsParticle =>
                    ctx.HasNext && PosMask.Has(ctx.NextMask, PosMask.Particle),

                ScoringCondition.PrevIsSingleKanaNonParticle =>
                    ctx.PrevText is { Length: 1 } && !PosMask.Has(ctx.PrevMask, PosMask.Particle),

                ScoringCondition.NextIsSingleKanaNonParticle =>
                    ctx.NextText is { Length: 1 } && !PosMask.Has(ctx.NextMask, PosMask.Particle),

                ScoringCondition.CandidateIsPredicateHost =>
                    PosMask.Has(ctx.CandidateMask, PosMask.PredicateHost),

                ScoringCondition.CandidateIsNoParticle =>
                    ctx.CandidateText == "の" && PosMask.Has(ctx.CandidateMask, PosMask.Particle),

                ScoringCondition.NextIsExplanatoryN =>
                    ctx.NextText != null
                    && TransitionRuleSets.ExplanatoryNForms.Contains(ctx.NextText),

                ScoringCondition.PrevIsVerbAuxOrIAdj =>
                    ctx.HasPrev && PosMask.Has(ctx.PrevMask, PosMask.VerbAuxOrIAdj),

                ScoringCondition.CandidateIsCounter =>
                    PosMask.Has(ctx.CandidateMask, PosMask.Counter),

                ScoringCondition.PrevIsNumeral =>
                    ctx.HasPrev && PosMask.Has(ctx.PrevMask, PosMask.Numeral),

                ScoringCondition.PrevIsNotNumericLike =>
                    !ctx.HasPrev || !PosMask.Has(ctx.PrevMask, PosMask.NumericLike),

                ScoringCondition.CandidateIsSingleKanji =>
                    IsSingleKanji(ctx.CandidateText),

                ScoringCondition.PrevIsSingleKanji =>
                    IsSingleKanji(ctx.PrevText),

                ScoringCondition.NextIsSingleKanji =>
                    IsSingleKanji(ctx.NextText),

                ScoringCondition.NextIsConditionalParticle =>
                    PosMask.Has(ctx.NextMask, PosMask.Particle)
                    && ctx.NextText != null && TransitionRuleSets.ConditionalParticles.Contains(ctx.NextText),

                ScoringCondition.CandidateIsAdvTo =>
                    PosMask.Has(ctx.CandidateMask, PosMask.AdverbTo),

                ScoringCondition.NextIsToParticle =>
                    (ctx.NextText == "と" && PosMask.Has(ctx.NextMask, PosMask.Particle))
                    || ctx.NextText == "という",

                ScoringCondition.CandidateIsVerb =>
                    PosMask.Has(ctx.CandidateMask, PosMask.Verb),

                ScoringCondition.NextIsTeFormAux =>
                    ctx.NextText != null && TransitionRuleSets.TeFormAuxiliaries.Contains(ctx.NextText),

                ScoringCondition.PrevIsNoParticle =>
                    ctx.PrevText == "の" && PosMask.Has(ctx.PrevMask, PosMask.Particle),

                ScoringCondition.NextIsNotNaAdjConnector =>
                    ctx.NextText != null
                    && ctx.NextText is not ("な" or "に" or "で" or "の")
                    && !TransitionRuleSets.CopulaForms.Contains(ctx.NextText)
                    && !PosMask.Has(ctx.NextMask, PosMask.Particle)
                    && !PosMask.Has(ctx.NextMask, PosMask.SuffixGroup),

                ScoringCondition.NextIsBaParticle =>
                    ctx.NextText == "ば" && PosMask.Has(ctx.NextMask, PosMask.Particle),

                ScoringCondition.CandidateIsPrenounAdjectival =>
                    PosMask.Has(ctx.CandidateMask, PosMask.PrenounAdjectival),

                ScoringCondition.NextIsNounLike =>
                    ctx.HasNext && PosMask.Has(ctx.NextMask, PosMask.NounLike),

                ScoringCondition.NextIsNotNounLike =>
                    !ctx.HasNext || !PosMask.Has(ctx.NextMask, PosMask.NounLike),

                ScoringCondition.CandidateIsConjunction =>
                    PosMask.Has(ctx.CandidateMask, PosMask.Conjunction),

                ScoringCondition.IsSentenceInitial =>
                    !ctx.HasPrev && ctx.PrevText == null,

                ScoringCondition.CandidateIsInterjection =>
                    PosMask.Has(ctx.CandidateMask, PosMask.Interjection)
                    && TransitionRuleSets.Interjections.Contains(ctx.CandidateText),

                ScoringCondition.CandidateIsSuruNoun =>
                    ctx.CandidateIsSuruNounVal,

                ScoringCondition.NextIsSuru =>
                    ctx.NextText != null && TransitionRuleSets.SuruForms.Contains(ctx.NextText),

                ScoringCondition.PrevIsCaseParticle =>
                    PosMask.Has(ctx.PrevMask, PosMask.Particle)
                    && ctx.PrevText != null && TransitionRuleSets.CaseMarkingParticles.Contains(ctx.PrevText),

                ScoringCondition.CandidateIsName =>
                    PosMask.Has(ctx.CandidateMask, PosMask.NameBit),

                ScoringCondition.NextIsHonorific =>
                    ctx.NextText != null && TransitionRuleSets.HonorificSuffixes.Contains(ctx.NextText),

                ScoringCondition.IsSentenceFinal =>
                    !ctx.HasNext && ctx.NextText == null,

                ScoringCondition.CandidateIsNounSuffix =>
                    PosMask.Has(ctx.CandidateMask, PosMask.SuffixGroup)
                    && TransitionRuleSets.NounSuffixes.Contains(ctx.CandidateText),

                ScoringCondition.PrevIsNounLike =>
                    ctx.HasPrev && PosMask.Has(ctx.PrevMask, PosMask.NounLike),

                ScoringCondition.CandidateIsNotNounLike =>
                    !PosMask.Has(ctx.CandidateMask, PosMask.NounLike),

                ScoringCondition.CandidateIsNotAdverb =>
                    !PosMask.Has(ctx.CandidateMask, PosMask.AdverbGroup),

                ScoringCondition.CandidateIsHonorific =>
                    TransitionRuleSets.HonorificSuffixes.Contains(ctx.CandidateText) &&
                    PosMask.Has(ctx.CandidateMask, PosMask.SuffixGroup) &&
                    ctx.CandidateHasHonorificRegister,

                ScoringCondition.CandidateIsNotHonorific =>
                    !TransitionRuleSets.HonorificSuffixes.Contains(ctx.CandidateText),

                ScoringCondition.PrevIsName =>
                    ctx.HasPrev && PosMask.Has(ctx.PrevMask, PosMask.NameBit),

                ScoringCondition.PrevIsAuxiliary =>
                    ctx.HasPrev && PosMask.Has(ctx.PrevMask, PosMask.Auxiliary),

                ScoringCondition.NextIsNaAdj =>
                    ctx.HasNext && PosMask.Has(ctx.NextMask, PosMask.NaAdjective),

                ScoringCondition.PrevIsToParticle =>
                    ctx.HasPrev && ctx.PrevText == "と"
                    && PosMask.Has(ctx.PrevMask, PosMask.Particle),

                ScoringCondition.CandidateIsNotName =>
                    !PosMask.Has(ctx.CandidateMask, PosMask.NameBit),

                ScoringCondition.CandidateHasVolitionalChain =>
                    ctx.CandidateHasVolitionalChainVal,

                ScoringCondition.NextIsVolitionalToVerb =>
                    ctx.NextText != null && TransitionRuleSets.VolitionalToVerbForms.Contains(ctx.NextText),

                ScoringCondition.CandidateIsInfinitiveOrImperative =>
                    ctx.CandidateIsInfinitiveVal,

                ScoringCondition.CandidateIsVoicedTeContraction =>
                    TransitionRuleSets.VoicedTeContractions.Contains(ctx.CandidateText),

                ScoringCondition.PrevLacksVoicingHost =>
                    ctx.PrevText is not { Length: > 0 } prevText || prevText[^1] is not ('ん' or 'い'),

                ScoringCondition.CandidateIsDeverbalBoundSuffix =>
                    IsDeverbalBoundSuffix(ctx.CandidateMask, ctx.CandidateText),

                ScoringCondition.PrevIsNotNominalHost =>
                    IsNotNominalHost(ctx.PrevMask, ctx.HasPrev, ctx.PrevText),

                _ => false
            };
            if (!ok) return false;
        }

        return true;
    }
}
