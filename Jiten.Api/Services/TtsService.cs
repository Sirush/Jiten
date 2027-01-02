using System.Buffers.Binary;
using System.Collections.Concurrent;
using System.Text;
using System.Text.Json;
using System.Threading.RateLimiting;
using Concentus;
using Concentus.Enums;
using Concentus.Oggfile;
using System.Text.RegularExpressions;
using Jiten.Api.Helpers;
using Jiten.Core;
using Jiten.Core.Data.JMDict;
using Jiten.Core.Data.Speech;
using Microsoft.EntityFrameworkCore;

namespace Jiten.Api.Services;

public enum TtsType { Word, Sentence }

public class TtsGenerationLimitException(TimeSpan? retryAfter = null) : Exception
{
    public TimeSpan RetryAfter { get; } = retryAfter ?? TimeSpan.FromSeconds(60);
}
public class TtsTextNotFoundException : Exception;

/// <summary>The legacy resolution rides along so a fallback to a legacy voice does not load the word again; it is not part of the clip hash.</summary>
public sealed record WordSpeechFacts(string Text, string Reading, bool ReadingUnambiguous, bool UsuallyKana, int? PitchAccent,
                                     LegacyWordSpeech? Legacy = null);

public sealed record LegacyWordSpeech(string Text, int? PitchPosition, bool FixInteriorHa);

public interface ITtsService
{
    Task<byte[]> GetWordAudioAsync(int wordId, int readingIndex, string voice, string rateLimitKey, CancellationToken ct, bool bypassGenerationLimit = false);
    Task<byte[]> GetWordAudioAsync(LegacyWordSpeech word, string voice, string rateLimitKey, CancellationToken ct, bool bypassGenerationLimit = false);
    Task<byte[]> GetSentenceAudioAsync(string text, string voice, string rateLimitKey, CancellationToken ct);
    Task<WordSpeechFacts> GetWordSpeechFactsAsync(int wordId, int readingIndex, CancellationToken ct);
    Task<string> GetSentenceTextAsync(long sentenceId, CancellationToken ct);
    Task<string> GetCustomSentenceTextAsync(int userExampleSentenceId, string userId, CancellationToken ct);
    Task<IReadOnlyDictionary<(int WordId, int ReadingIndex), WordSpeechFacts>> GetWordSpeechFactsAsync(
        IReadOnlyCollection<(int WordId, int ReadingIndex)> forms, CancellationToken ct);
    Task<IReadOnlyDictionary<long, string>> GetSentenceTextsAsync(IReadOnlyCollection<long> sentenceIds, CancellationToken ct);
    Task<IReadOnlyDictionary<int, string>> GetCustomSentenceTextsAsync(IReadOnlyCollection<int> userExampleSentenceIds, string userId, CancellationToken ct);
    Task<string> GetSentenceReadingAsync(string text);
}

public class TtsService(
    IHttpClientFactory httpClientFactory,
    IServiceScopeFactory scopeFactory,
    IDbContextFactory<JitenDbContext> contextFactory,
    Worker.SpeechWordInputCatalog wordInputs,
    ILogger<TtsService> logger) : ITtsService
{
    public const string DefaultVoice = "female";

    public static IReadOnlyCollection<string> LegacyVoiceKeys => Voices.Keys;

    public static string NormaliseLegacyVoice(string voice) => Voices.ContainsKey(voice) ? voice : DefaultVoice;

    private static readonly Dictionary<string, VoiceConfig> Voices = new()
    {
        ["female"] = new("四国めたん", null),
        ["female2"] = new("九州そら", "セクシー", 1.25),
        ["male"] = new("剣崎雌雄", null),
        ["male2"] = new("青山龍星", "しっとり"),
        ["asmr"] = new("九州そら", "ささやき", 1.25),
    };

    private static readonly ConcurrentDictionary<string, int> SpeakerIds = new();

    private const int GenLimitPerMinute = 15;

    private static readonly PartitionedRateLimiter<string> GenLimiter =
        PartitionedRateLimiter.Create<string, string>(key =>
            RateLimitPartition.GetFixedWindowLimiter(key, _ => new FixedWindowRateLimiterOptions
            {
                PermitLimit = GenLimitPerMinute,
                Window = TimeSpan.FromMinutes(1),
                QueueLimit = 0,
                AutoReplenishment = true
            }));

    private readonly ConcurrentDictionary<string, Task<byte[]>> _inflight = new();

    public async Task<byte[]> GetWordAudioAsync(int wordId, int readingIndex, string voice, string rateLimitKey, CancellationToken ct, bool bypassGenerationLimit = false)
    {
        LegacyWordSpeech word;
        using (var scope = scopeFactory.CreateScope())
            word = await ResolveLegacyWordAsync(scope.ServiceProvider.GetRequiredService<JitenDbContext>(), wordId, readingIndex, ct);

        return await GetWordAudioAsync(word, voice, rateLimitKey, ct, bypassGenerationLimit);
    }

    public Task<byte[]> GetWordAudioAsync(LegacyWordSpeech word, string voice, string rateLimitKey, CancellationToken ct, bool bypassGenerationLimit = false)
    {
        voice = NormaliseLegacyVoice(voice);
        var storageText = WordStorageText(word);
        var key = $"{voice}:w:{storageText}";
        return _inflight.GetOrAdd(key, _ => GenerateAsync(key, word.Text, storageText, word.PitchPosition, TtsType.Word, voice, rateLimitKey,
                                                          CancellationToken.None, bypassGenerationLimit, word.FixInteriorHa))
                        .WaitAsync(ct);
    }

    /// <summary>The pitch and the interior は fix change the audio but not the text, so both are part of the storage key.</summary>
    private static string WordStorageText(LegacyWordSpeech word)
    {
        var storageText = word.PitchPosition.HasValue ? $"{word.Text}|p{word.PitchPosition.Value}" : word.Text;
        return word.FixInteriorHa ? storageText + "|h" : storageText;
    }

    public async Task<WordSpeechFacts> GetWordSpeechFactsAsync(int wordId, int readingIndex, CancellationToken ct)
    {
        var facts = await GetWordSpeechFactsAsync([(wordId, readingIndex)], ct);
        return facts.TryGetValue((wordId, readingIndex), out var found) ? found : throw new TtsTextNotFoundException();
    }

    /// <summary>Playback, prewarm and the bulk top-up all resolve here, so one form always yields the same clip hash.</summary>
    public async Task<IReadOnlyDictionary<(int WordId, int ReadingIndex), WordSpeechFacts>> GetWordSpeechFactsAsync(
        IReadOnlyCollection<(int WordId, int ReadingIndex)> forms, CancellationToken ct)
    {
        var result = new Dictionary<(int WordId, int ReadingIndex), WordSpeechFacts>();
        if (forms.Count == 0) return result;

        using var scope = scopeFactory.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<JitenDbContext>();

        var formsByWord = await LoadWordFormsAsync(db, forms.Select(f => f.WordId).Distinct().ToList(), ct);
        var pitchWordIds = formsByWord.Where(w => NeedsWordPitch(w.Value)).Select(w => w.Key).ToList();
        var wordPitches = pitchWordIds.Count == 0
            ? new Dictionary<int, List<int>?>()
            : await db.JMDictWords.AsNoTracking()
                      .Where(w => pitchWordIds.Contains(w.WordId))
                      .Select(w => new { w.WordId, w.PitchAccents })
                      .ToDictionaryAsync(w => w.WordId, w => w.PitchAccents, ct);

        var pending = new List<(int WordId, int ReadingIndex, string Text, string Reading, string ReadingHiragana, JmDictWordForm? Surface,
            LegacyWordSpeech Legacy)>();
        foreach (var (wordId, readingIndex) in forms.Distinct())
        {
            if (!formsByWord.TryGetValue(wordId, out var wordForms)) continue;

            LegacyWordSpeech legacy;
            try
            {
                legacy = ResolveLegacyWord(wordForms, readingIndex, wordPitches.GetValueOrDefault(wordId));
            }
            catch (TtsTextNotFoundException)
            {
                continue;
            }

            var requested = wordForms.FirstOrDefault(f => f.ReadingIndex == readingIndex)
                            ?? wordForms.Where(f => f.FormType == JmDictFormType.KanaForm).MinBy(f => f.ReadingIndex);
            if (requested == null) continue;

            var reading = RubyTextHelper.FormReading(requested, wordForms);
            var readingHiragana = JapaneseTextHelper.ToHiragana(reading);
            var surface = requested.FormType == JmDictFormType.KanjiForm
                ? requested
                : requested.IsNoKanji
                    ? null
                    : wordForms.Where(f => f.FormType == JmDictFormType.KanjiForm && !f.IsSearchOnly
                                           && JapaneseTextHelper.ToHiragana(RubyTextHelper.FormReading(f, wordForms)) == readingHiragana)
                               .OrderBy(f => f.IsObsolete).ThenBy(f => f.ReadingIndex)
                               .FirstOrDefault();

            pending.Add((wordId, readingIndex, surface?.Text ?? requested.Text, reading, readingHiragana, surface, legacy));
        }

        var surfaces = pending.Where(p => p.Surface != null).Select(p => p.Surface!.Text).Distinct().ToList();
        var wordsBySurface = new Dictionary<string, List<int>>();
        if (surfaces.Count > 0)
        {
            var lookups = await db.Lookups.AsNoTracking()
                                  .Where(l => surfaces.Contains(l.LookupKey))
                                  .Select(l => new { l.LookupKey, l.WordId })
                                  .ToListAsync(ct);
            wordsBySurface = lookups.GroupBy(l => l.LookupKey)
                                    .ToDictionary(g => g.Key, g => g.Select(l => l.WordId).Distinct().ToList());

            var missing = lookups.Select(l => l.WordId).Distinct().Where(id => !formsByWord.ContainsKey(id)).ToList();
            if (missing.Count > 0)
                foreach (var (wordId, wordForms) in await LoadWordFormsAsync(db, missing, ct))
                    formsByWord[wordId] = wordForms;
        }

        var kanjiWordIds = pending.Where(p => p.Surface != null).Select(p => p.WordId).Distinct().ToList();
        var sensesByWord = kanjiWordIds.Count == 0
            ? new Dictionary<int, List<SenseUsage>>()
            : (await db.Definitions.AsNoTracking()
                       .Where(d => kanjiWordIds.Contains(d.WordId) && d.IsActiveInLatestSource)
                       .Select(d => new SenseUsage(d.WordId, d.SenseIndex, d.Misc, d.RestrictedToReadingIndices))
                       .ToListAsync(ct))
              .GroupBy(d => d.WordId)
              .ToDictionary(g => g.Key, g => g.ToList());

        var markedKana = pending.Select(p => p.Surface != null
                                             && FirstSenseMarksKana(p.Surface, p.ReadingHiragana, formsByWord[p.WordId],
                                                                    sensesByWord.GetValueOrDefault(p.WordId) ?? []))
                                .ToList();
        var markedWordIds = pending.Where((_, i) => markedKana[i]).Select(p => p.WordId).Distinct().ToList();
        var observed = markedWordIds.Count == 0
            ? new Dictionary<(int WordId, short ReadingIndex), double>()
            : await db.WordFormFrequencies.AsNoTracking()
                      .Where(f => markedWordIds.Contains(f.WordId))
                      .Select(f => new { f.WordId, f.ReadingIndex, f.ObservedFrequency })
                      .ToDictionaryAsync(f => (f.WordId, f.ReadingIndex), f => f.ObservedFrequency, ct);

        var forcedInputs = await wordInputs.GetAsync();
        for (var i = 0; i < pending.Count; i++)
        {
            var p = pending[i];
            var unambiguous = p.Surface == null
                              || HasSingleReading(p.Surface.Text, p.ReadingHiragana, wordsBySurface.GetValueOrDefault(p.Surface.Text) ?? [], formsByWord);
            var usuallyKana = p.Surface == null
                              || (markedKana[i] && IsMostlyWrittenInKana(p.Surface, p.ReadingHiragana, formsByWord[p.WordId], observed));
            if (p.Surface != null && forcedInputs.TryGetValue((p.Surface.Text, p.ReadingHiragana), out var forced))
                (unambiguous, usuallyKana) = ForcedInput(forced, usuallyKana);
            result[(p.WordId, p.ReadingIndex)] = new WordSpeechFacts(p.Text, p.Reading, unambiguous, usuallyKana, p.Legacy.PitchPosition, p.Legacy);
        }

        return result;
    }

    /// <summary>The worker speaks the kana reading whenever a word is not single-reading, and the kanji only when it is single-reading and not usually kana.</summary>
    private static (bool Unambiguous, bool UsuallyKana) ForcedInput(SpeechWordInputForm form, bool usuallyKana) =>
        form == SpeechWordInputForm.Kanji ? (true, false) : (false, usuallyKana);

    /// <summary>Kana share of a reading's observed use needed before the dictionary's usually-kana marking counts; the marking alone also flags everyday kanji such as 下さる.</summary>
    private const double UsuallyKanaShare = 0.9;

    private static bool FirstSenseMarksKana(JmDictWordForm surface, string readingHiragana, List<JmDictWordForm> wordForms, List<SenseUsage> senses)
    {
        var kanaIndices = KanaIndices(wordForms, readingHiragana);
        var firstSense = senses.Where(s => s.RestrictedTo is not { Count: > 0 }
                                           || s.RestrictedTo.Contains(surface.ReadingIndex)
                                           || kanaIndices.Any(s.RestrictedTo.Contains))
                               .MinBy(s => s.SenseIndex);
        return firstSense != null && firstSense.Misc.Contains("uk");
    }

    private static bool IsMostlyWrittenInKana(JmDictWordForm surface, string readingHiragana, List<JmDictWordForm> wordForms,
                                              IReadOnlyDictionary<(int WordId, short ReadingIndex), double> observed)
    {
        var kanjiIndices = wordForms.Where(f => f.FormType == JmDictFormType.KanjiForm
                                                && JapaneseTextHelper.ToHiragana(RubyTextHelper.FormReading(f, wordForms)) == readingHiragana)
                                    .Select(f => f.ReadingIndex);
        var kana = KanaIndices(wordForms, readingHiragana).Sum(i => observed.GetValueOrDefault((surface.WordId, i)));
        var kanji = kanjiIndices.Sum(i => observed.GetValueOrDefault((surface.WordId, i)));
        return kana + kanji <= 0 || kana / (kana + kanji) >= UsuallyKanaShare;
    }

    private static List<short> KanaIndices(List<JmDictWordForm> wordForms, string readingHiragana) =>
        wordForms.Where(f => f.FormType == JmDictFormType.KanaForm && JapaneseTextHelper.ToHiragana(f.Text) == readingHiragana)
                 .Select(f => f.ReadingIndex)
                 .ToList();

    private sealed record SenseUsage(int WordId, int SenseIndex, List<string> Misc, List<short>? RestrictedTo);

    private static bool HasSingleReading(string surface, string readingHiragana, List<int> wordIds,
                                         IReadOnlyDictionary<int, List<JmDictWordForm>> formsByWord)
    {
        if (wordIds.Count == 0) return false;

        foreach (var wordId in wordIds)
        {
            if (!formsByWord.TryGetValue(wordId, out var group)) continue;
            var kanji = group.FirstOrDefault(f => f.FormType == JmDictFormType.KanjiForm && f.Text == surface);
            if (kanji == null) continue;

            var readings = group.Where(f => f.FormType == JmDictFormType.KanaForm && !f.IsNoKanji && !f.IsSearchOnly)
                                .Select(f => JapaneseTextHelper.ToHiragana(f.Text))
                                .Append(JapaneseTextHelper.ToHiragana(RubyTextHelper.FormReading(kanji, group)));
            if (readings.Any(r => r != readingHiragana)) return false;
        }

        return true;
    }

    private static async Task<Dictionary<int, List<JmDictWordForm>>> LoadWordFormsAsync(JitenDbContext db, List<int> wordIds, CancellationToken ct)
    {
        var forms = await db.WordForms.AsNoTracking()
                            .Where(f => wordIds.Contains(f.WordId))
                            .Select(f => new JmDictWordForm
                            {
                                WordId = f.WordId, ReadingIndex = f.ReadingIndex, Text = f.Text, RubyText = f.RubyText,
                                FormType = f.FormType, IsNoKanji = f.IsNoKanji, IsSearchOnly = f.IsSearchOnly,
                                IsObsolete = f.IsObsolete, PitchAccents = f.PitchAccents
                            })
                            .ToListAsync(ct);
        RubyTextHelper.EnrichForms(forms);
        return forms.GroupBy(f => f.WordId).ToDictionary(g => g.Key, g => g.ToList());
    }

    private static bool NeedsWordPitch(List<JmDictWordForm> wordForms) =>
        !wordForms.Any(f => f.PitchAccents != null)
        && wordForms.Where(f => f.FormType == JmDictFormType.KanaForm).Select(f => JapaneseTextHelper.ToHiragana(f.Text)).Distinct().Count() == 1;

    private static async Task<LegacyWordSpeech> ResolveLegacyWordAsync(JitenDbContext db, int wordId, int readingIndex, CancellationToken ct)
    {
        var formsByWord = await LoadWordFormsAsync(db, [wordId], ct);
        var wordForms = formsByWord.GetValueOrDefault(wordId) ?? [];

        List<int>? wordPitches = null;
        if (NeedsWordPitch(wordForms))
            wordPitches = await db.JMDictWords.AsNoTracking()
                                  .Where(w => w.WordId == wordId)
                                  .Select(w => w.PitchAccents)
                                  .FirstOrDefaultAsync(ct);

        return ResolveLegacyWord(wordForms, readingIndex, wordPitches);
    }

    private static LegacyWordSpeech ResolveLegacyWord(List<JmDictWordForm> wordForms, int readingIndex, List<int>? wordPitches)
    {
        var ri = (short)readingIndex;
        var rubyText = wordForms
            .Where(f => f.ReadingIndex == ri)
            .OrderByDescending(f => f.FormType)
            .Select(f => f.RubyText)
            .FirstOrDefault();


        string? text = !string.IsNullOrEmpty(rubyText) ? RubyToTtsKana(rubyText) : null;
        var usedRuby = !string.IsNullOrWhiteSpace(text) && !ContainsKanji(text);

        if (!usedRuby)
        {
            text = wordForms
                .Where(f => f.FormType == JmDictFormType.KanaForm)
                .OrderBy(f => f.ReadingIndex)
                .Select(f => f.Text)
                .FirstOrDefault();

            if (string.IsNullOrWhiteSpace(text)) throw new TtsTextNotFoundException();
        }

        text = FixLeadingParticleKana(text);

        var readingKana = JapaneseTextHelper.ToHiragana(text ?? "");
        var matchingKanjiRubies = wordForms
            .Where(f => f.FormType == JmDictFormType.KanjiForm && !string.IsNullOrEmpty(f.RubyText) && f.RubyText.Contains('['))
            .Where(f => JapaneseTextHelper.ToHiragana(RubyPattern.Replace(f.RubyText, m => m.Groups[1].Value)) == readingKana)
            .Select(f => f.RubyText!)
            .ToList();
        var hasLiteralHa = matchingKanjiRubies.Any(r => r.Contains('は') && !RubyPattern.Replace(r, "").Contains('は'));
        var hasParticleHa = matchingKanjiRubies.Any(r => RubyPattern.Replace(r, "").Contains('は'));

        var fixInteriorHa = !string.IsNullOrEmpty(text)
                            && text.Contains('は') && !text.Contains('わ')
                            && hasLiteralHa && !hasParticleHa;


        int? pitchPosition = null;
        if (wordForms.Any(f => f.PitchAccents != null))
        {
            var readingAccents = wordForms
                .Where(f => f.PitchAccents is { Count: > 0 }
                            && JapaneseTextHelper.ToHiragana(RubyTextHelper.FormReading(f, wordForms)) == readingKana)
                .OrderBy(f => f.ReadingIndex == ri ? 0 : 1).ThenBy(f => f.ReadingIndex)
                .Select(f => f.PitchAccents!)
                .FirstOrDefault();
            if (readingAccents != null) pitchPosition = readingAccents[0];
        }
        else if (NeedsWordPitch(wordForms) && wordPitches is { Count: > 0 })
        {
            pitchPosition = wordPitches[0];
        }

        return new LegacyWordSpeech(text!, pitchPosition, fixInteriorHa);
    }

    public Task<byte[]> GetSentenceAudioAsync(string text, string voice, string rateLimitKey, CancellationToken ct) =>
        SynthesizeSentenceText(text, NormaliseLegacyVoice(voice), rateLimitKey, ct);

    public async Task<string> GetSentenceTextAsync(long sentenceId, CancellationToken ct)
    {
        var texts = await GetSentenceTextsAsync([sentenceId], ct);
        return texts.TryGetValue(sentenceId, out var text) ? text : throw new TtsTextNotFoundException();
    }

    public async Task<string> GetCustomSentenceTextAsync(int userExampleSentenceId, string userId, CancellationToken ct)
    {
        var texts = await GetCustomSentenceTextsAsync([userExampleSentenceId], userId, ct);
        return texts.TryGetValue(userExampleSentenceId, out var text) ? text : throw new TtsTextNotFoundException();
    }

    public async Task<IReadOnlyDictionary<long, string>> GetSentenceTextsAsync(IReadOnlyCollection<long> sentenceIds, CancellationToken ct)
    {
        if (sentenceIds.Count == 0) return new Dictionary<long, string>();

        using var scope = scopeFactory.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<JitenDbContext>();
        var ids = sentenceIds.Distinct().ToList();

        return await db.ExampleSentences.AsNoTracking()
                       .Where(s => ids.Contains(s.SentenceId))
                       .Select(s => new { s.SentenceId, s.Text })
                       .ToDictionaryAsync(s => s.SentenceId, s => s.Text, ct);
    }

    public async Task<IReadOnlyDictionary<int, string>> GetCustomSentenceTextsAsync(IReadOnlyCollection<int> userExampleSentenceIds, string userId,
                                                                                    CancellationToken ct)
    {
        if (userExampleSentenceIds.Count == 0) return new Dictionary<int, string>();

        using var scope = scopeFactory.CreateScope();
        var userDb = scope.ServiceProvider.GetRequiredService<UserDbContext>();
        var ids = userExampleSentenceIds.Distinct().ToList();

        var rows = await userDb.UserExampleSentences.AsNoTracking()
                               .Where(s => ids.Contains(s.UserExampleSentenceId) && s.UserId == userId)
                               .Select(s => new { s.UserExampleSentenceId, s.Text })
                               .ToListAsync(ct);

        return rows.Select(r => (r.UserExampleSentenceId, Text: SpeakableCustomSentence(r.Text)))
                   .Where(r => r.Text != null)
                   .ToDictionary(r => r.UserExampleSentenceId, r => r.Text!);
    }

    /// <summary>Strips the highlight markers so the clip hash matches the source example sentence.</summary>
    private static string? SpeakableCustomSentence(string text)
    {
        var plain = text.Replace("**", "");
        return string.IsNullOrWhiteSpace(plain) ? null : plain;
    }

    /// <summary>The shared generation ignores the caller's token: an aborted listener would otherwise discard finished work and cancel every request joined to it.</summary>
    private Task<byte[]> SynthesizeSentenceText(string text, string voice, string rateLimitKey, CancellationToken ct)
    {
        var key = $"{voice}:s:{text}";
        return _inflight.GetOrAdd(key, _ => GenerateSentenceAsync(key, text, voice, rateLimitKey, CancellationToken.None)).WaitAsync(ct);
    }

    /// <summary>The sentence with each word written in kanji replaced by its hiragana reading; kana, punctuation and loanwords stay as written.</summary>
    public Task<string> GetSentenceReadingAsync(string text) => GetSentenceWithReadings(text, reading => JapaneseTextHelper.ToHiraganaKeepingSmallKana(reading));

    private async Task<string> GetSentenceWithReadings(string text, Func<string, string>? writeReading = null)
    {
        try
        {
            var parsedWords = await Parser.Parser.ParseText(contextFactory, text);
            if (parsedWords.Count == 0) return text;

            var result = new StringBuilder(text);
            var offset = 0;

            foreach (var word in parsedWords)
            {
                if (string.IsNullOrEmpty(word.SudachiReading)) continue;

                var hasKanji = word.OriginalText.Any(c => c >= '\u4E00' && c <= '\u9FFF');
                if (!hasKanji) continue;

                var pos = JapaneseTextHelper.IndexOfIgnoringKanaScript(text, word.OriginalText, offset);
                if (pos < 0) continue;

                var adjustedPos = pos + (result.Length - text.Length);
                result.Remove(adjustedPos, word.OriginalText.Length);
                result.Insert(adjustedPos, writeReading?.Invoke(word.SudachiReading) ?? word.SudachiReading);
                offset = pos + word.OriginalText.Length;
            }

            return result.ToString();
        }
        catch (Exception ex)
        {
            logger.LogWarning(ex, "Failed to parse sentence for readings, using raw text");
            return text;
        }
    }

    private async Task<byte[]> GenerateSentenceAsync(string key, string rawText, string voice, string rateLimitKey, CancellationToken ct)
    {
        try
        {
            var cached = await TryGetFromCdn(rawText, TtsType.Sentence, voice, ct);
            if (cached != null) return cached;

            var ttsText = await GetSentenceWithReadings(rawText);
            return await SynthesizeAndUpload(key, ttsText, rawText, null, TtsType.Sentence, voice, rateLimitKey, ct);
        }
        finally
        {
            _inflight.TryRemove(key, out _);
        }
    }

    private async Task<byte[]> GenerateAsync(string key, string ttsText, string storageText, int? pitchPosition, TtsType type, string voice, string rateLimitKey, CancellationToken ct, bool bypassGenerationLimit = false, bool fixInteriorHa = false)
    {
        try
        {
            var cached = await TryGetFromCdn(storageText, type, voice, ct);
            if (cached != null) return cached;

            return await SynthesizeAndUpload(key, ttsText, storageText, pitchPosition, type, voice, rateLimitKey, ct, bypassGenerationLimit, fixInteriorHa);
        }
        finally
        {
            _inflight.TryRemove(key, out _);
        }
    }

    private async Task<byte[]?> TryGetFromCdn(string text, TtsType type, string voice, CancellationToken ct)
    {
        string cdnUrl;
        using (var scope = scopeFactory.CreateScope())
            cdnUrl = scope.ServiceProvider.GetRequiredService<ICdnService>().GetCdnUrl(GetStoragePath(text, type, voice));

        try
        {
            var cached = await httpClientFactory.GetFileOrNullAsync(cdnUrl, ct);
            if (cached != null) logger.LogDebug("TTS cache hit: {Text}", text);
            return cached;
        }
        catch
        {
            return null;
        }
    }

    private async Task<byte[]> SynthesizeAndUpload(string key, string ttsText, string storageText, int? pitchPosition, TtsType type, string voice, string rateLimitKey, CancellationToken ct, bool bypassGenerationLimit = false, bool fixInteriorHa = false)
    {
        if (!bypassGenerationLimit)
        {
            using var lease = GenLimiter.AttemptAcquire(rateLimitKey);
            if (!lease.IsAcquired)
            {
                logger.LogWarning("TTS generation rate limited: {RateLimitKey}", rateLimitKey);
                var retryAfter = lease.TryGetMetadata(MetadataName.RetryAfter, out var wait) ? wait : (TimeSpan?)null;
                throw new TtsGenerationLimitException(retryAfter);
            }
        }

        logger.LogInformation("TTS generating: {Text} (voice={Voice}, type={Type})", ttsText, voice, type);
        using var vvClient = httpClientFactory.CreateClient("Voicevox");

        var speakerId = await GetSpeakerId(vvClient, voice, ct);

        var queryResp = await vvClient.PostAsync($"/audio_query?text={Uri.EscapeDataString(ttsText)}&speaker={speakerId}", null, ct);
        queryResp.EnsureSuccessStatusCode();
        var query = await queryResp.Content.ReadFromJsonAsync<JsonElement>(ct);

        var queryDict = JsonSerializer.Deserialize<Dictionary<string, JsonElement>>(query.GetRawText())!;
        var config = Voices[voice];
        queryDict["outputSamplingRate"] = JsonSerializer.SerializeToElement(24000);
        if (config.SpeedScale != 1.0)
            queryDict["speedScale"] = JsonSerializer.SerializeToElement(config.SpeedScale);
        if (type == TtsType.Sentence)
            queryDict["intonationScale"] = JsonSerializer.SerializeToElement(1.5);
        if (fixInteriorHa)
            FixInteriorHaMoras(queryDict);
        if (pitchPosition.HasValue)
        {
            try { await ApplyPitchAccent(vvClient, queryDict, pitchPosition.Value, speakerId, ct); }
            catch (Exception ex) { logger.LogWarning(ex, "Pitch accent override failed, using default accent for {Text}", ttsText); }
        }
        BoostVoicedConsonants(queryDict);

        var synthResp = await vvClient.PostAsJsonAsync($"/synthesis?speaker={speakerId}", queryDict, ct);
        synthResp.EnsureSuccessStatusCode();
        var wavBytes = await synthResp.Content.ReadAsByteArrayAsync(ct);

        var audioBytes = WavToOpus(wavBytes);
        logger.LogInformation("TTS generated: {Text}, {Bytes} bytes", ttsText, audioBytes.Length);

        _ = Task.Run(async () =>
        {
            try
            {
                var storagePath = GetStoragePath(storageText, type, voice);
                using var uploadScope = scopeFactory.CreateScope();
                var cdnService = uploadScope.ServiceProvider.GetRequiredService<ICdnService>();
                await cdnService.UploadFile(audioBytes, storagePath);
                logger.LogInformation("Uploaded TTS to CDN: {StoragePath}", storagePath);
            }
            catch (Exception ex)
            {
                logger.LogError(ex, "CDN upload failed for {Text}", ttsText);
            }
        });

        return audioBytes;
    }

    private async Task<int> GetSpeakerId(HttpClient client, string voice, CancellationToken ct)
    {
        if (SpeakerIds.TryGetValue(voice, out var cached))
            return cached;

        var config = Voices[voice];
        var resp = await client.GetAsync("/speakers", ct);
        resp.EnsureSuccessStatusCode();
        var speakers = await resp.Content.ReadFromJsonAsync<JsonElement[]>(ct);

        foreach (var speaker in speakers!)
        {
            if (speaker.GetProperty("name").GetString() != config.Speaker) continue;
            foreach (var style in speaker.GetProperty("styles").EnumerateArray())
            {
                var styleName = style.GetProperty("name").GetString();
                if (config.Style == null || styleName == config.Style)
                {
                    var id = style.GetProperty("id").GetInt32();
                    SpeakerIds[voice] = id;
                    logger.LogInformation("Resolved voice '{Voice}': {Speaker} ({Style}) -> id={Id}", voice, config.Speaker, styleName, id);
                    return id;
                }
            }
        }

        throw new InvalidOperationException($"VOICEVOX speaker '{config.Speaker}' style '{config.Style}' not found");
    }

    private static byte[] WavToOpus(byte[] wavBytes)
    {
        var span = wavBytes.AsSpan();
        var channels = BinaryPrimitives.ReadInt16LittleEndian(span[22..]);
        var sampleRate = BinaryPrimitives.ReadInt32LittleEndian(span[24..]);
        var bitsPerSample = BinaryPrimitives.ReadInt16LittleEndian(span[34..]);

        var dataOffset = 12;
        while (dataOffset + 8 < span.Length)
        {
            var chunkId = Encoding.ASCII.GetString(span.Slice(dataOffset, 4));
            var chunkSize = BinaryPrimitives.ReadInt32LittleEndian(span[(dataOffset + 4)..]);
            if (chunkId == "data")
            {
                dataOffset += 8;
                break;
            }
            dataOffset += 8 + chunkSize;
        }

        var pcmData = span[dataOffset..];
        var sampleCount = pcmData.Length / (bitsPerSample / 8);
        var samples = new short[sampleCount];

        for (var i = 0; i < sampleCount; i++)
            samples[i] = BinaryPrimitives.ReadInt16LittleEndian(pcmData[(i * 2)..]);

        using var ms = new MemoryStream();
        var encoder = OpusCodecFactory.CreateEncoder(sampleRate, channels, OpusApplication.OPUS_APPLICATION_AUDIO);
        encoder.Bitrate = 48000;

        var oggStream = new OpusOggWriteStream(encoder, ms);
        oggStream.WriteSamples(samples, 0, samples.Length);
        oggStream.Finish();

        return ms.ToArray();
    }

    private static string GetStoragePath(string text, TtsType type, string voice)
    {
        var kind = type == TtsType.Word ? SpeechClipKind.Word : SpeechClipKind.Sentence;
        return SpeechClipLocation.CatalogPath(voice, kind, SpeechClipLocation.Hash(kind, text));
    }

    private static readonly HashSet<string> VoicedConsonants = ["b", "d", "g", "z", "j", "dy", "by", "gy", "zy"];
    private const double VoicedBoostFactor = 2.0;
    private const double VoicedMinLength = 0.1;

    private static void BoostVoicedConsonants(Dictionary<string, JsonElement> queryDict)
    {
        if (!queryDict.TryGetValue("accent_phrases", out var phrasesEl)) return;
        var phrases = JsonSerializer.Deserialize<List<Dictionary<string, JsonElement>>>(phrasesEl.GetRawText());
        if (phrases == null) return;

        foreach (var phrase in phrases)
        {
            if (!phrase.TryGetValue("moras", out var morasEl)) continue;
            var moras = JsonSerializer.Deserialize<List<Dictionary<string, JsonElement>>>(morasEl.GetRawText());
            if (moras == null) continue;

            foreach (var mora in moras)
            {
                if (!mora.TryGetValue("consonant", out var cEl) || cEl.ValueKind != JsonValueKind.String) continue;
                var consonant = cEl.GetString();
                if (consonant == null || !VoicedConsonants.Contains(consonant)) continue;

                var currentLength = mora.TryGetValue("consonant_length", out var clEl) ? clEl.GetDouble() : 0;
                mora["consonant_length"] = JsonSerializer.SerializeToElement(
                    Math.Max(currentLength * VoicedBoostFactor, VoicedMinLength));
            }

            phrase["moras"] = JsonSerializer.SerializeToElement(moras);
        }

        queryDict["accent_phrases"] = JsonSerializer.SerializeToElement(phrases);
    }

    /// <summary>Callers pass only readings whose は is a literal kanji reading and that hold no real わ, so every ワ mora is a misvoiced interior は; editing the mora in place keeps the prosody.</summary>
    private static void FixInteriorHaMoras(Dictionary<string, JsonElement> queryDict)
    {
        if (!queryDict.TryGetValue("accent_phrases", out var phrasesEl)) return;
        var phrases = JsonSerializer.Deserialize<List<Dictionary<string, JsonElement>>>(phrasesEl.GetRawText());
        if (phrases == null) return;

        foreach (var phrase in phrases)
        {
            if (!phrase.TryGetValue("moras", out var morasEl)) continue;
            var moras = JsonSerializer.Deserialize<List<Dictionary<string, JsonElement>>>(morasEl.GetRawText());
            if (moras == null) continue;

            foreach (var mora in moras)
            {
                if (!mora.TryGetValue("text", out var tEl) || tEl.ValueKind != JsonValueKind.String || tEl.GetString() != "ワ") continue;
                mora["text"] = JsonSerializer.SerializeToElement("ハ");
                mora["consonant"] = JsonSerializer.SerializeToElement("h");
            }

            phrase["moras"] = JsonSerializer.SerializeToElement(moras);
        }

        queryDict["accent_phrases"] = JsonSerializer.SerializeToElement(phrases);
    }

    private static async Task ApplyPitchAccent(HttpClient client, Dictionary<string, JsonElement> queryDict, int position, int speakerId, CancellationToken ct)
    {
        if (!queryDict.TryGetValue("accent_phrases", out var phrasesEl) || phrasesEl.ValueKind != JsonValueKind.Array) return;

        var moras = new List<JsonElement>();
        foreach (var phrase in phrasesEl.EnumerateArray())
            if (phrase.TryGetProperty("moras", out var morasEl))
                moras.AddRange(morasEl.EnumerateArray());

        if (moras.Count == 0) return;
        var accent = position <= 0 ? moras.Count : Math.Min(position, moras.Count);

        var body = new[]
        {
            new Dictionary<string, object?>
            {
                ["moras"] = moras,
                ["accent"] = accent,
                ["pause_mora"] = null,
                ["is_interrogative"] = false,
            },
        };

        var resp = await client.PostAsJsonAsync($"/mora_pitch?speaker={speakerId}", body, ct);
        resp.EnsureSuccessStatusCode();
        queryDict["accent_phrases"] = await resp.Content.ReadFromJsonAsync<JsonElement>(ct);
    }

    private static readonly Regex RubyPattern = new(RubyTextHelper.BasePattern + @"\[([\u3040-\u309F\u30A0-\u30FF]+)\]", RegexOptions.Compiled);

    /// <summary>Readings stay hiragana so OpenJTalk keeps long vowels (どう as dō, not do-u); only a single-mora は/へ/を reading becomes katakana, as OpenJTalk would read it as a particle.</summary>
    internal static string RubyToTtsKana(string rubyText) =>
        RubyPattern.Replace(rubyText, m =>
        {
            var reading = m.Groups[1].Value;
            return reading is "は" or "へ" or "を" ? JapaneseTextHelper.ToKatakana(reading) : reading;
        });

    private static bool ContainsKanji(string text) =>
        text.Any(c => (c >= '一' && c <= '鿿') || c == '々');

    /// <summary>OpenJTalk reads a leading は/へ/を as a particle, but at the head of an isolated word it is literal (はで is hade); interior ones stay hiragana so real particles keep their reading.</summary>
    private static string FixLeadingParticleKana(string text) =>
        text.Length > 0 && text[0] is 'は' or 'へ' or 'を'
            ? JapaneseTextHelper.ToKatakana(text[0].ToString()) + text[1..]
            : text;

    private record VoiceConfig(string Speaker, string? Style, double SpeedScale = 1.0);
}
