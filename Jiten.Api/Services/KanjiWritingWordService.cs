using System.Collections.Concurrent;
using System.Text;
using Jiten.Api.Dtos;
using Jiten.Api.Helpers;
using Jiten.Core;
using Jiten.Core.Data;
using Jiten.Core.Data.JMDict;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Caching.Memory;

namespace Jiten.Api.Services;

public interface IKanjiWritingWordService
{
    /// <summary>A page of words to write whole, from the current user's learned words or from a media deck; only words whose kanji all have stroke data. One seed keeps a random order stable, so its pages never overlap.</summary>
    Task<KanjiWritingWordPageDto> GetWords(int? deckId, int count, bool byFrequency, bool includeUnknown, int seed, int offset);

    /// <summary>Short sentences holding the form, none of which shows a blanked kanji outside the word; sentences of the deck come first.</summary>
    Task<List<KanjiWritingSentenceDto>> GetSentences(int wordId, byte readingIndex, IReadOnlyCollection<string> blankedKanji, int? deckId,
                                                     IReadOnlySet<long> excludedSentenceIds);

    /// <summary>Sentences asking for one kanji: the user's saved sentences whose marked word holds it, then sentences with the given form, the preferred decks' first.</summary>
    Task<List<KanjiCardSentenceDto>> GetCardSentences(string userId, string character, (int WordId, byte ReadingIndex)? form, int[] preferredDeckIds,
                                                      IReadOnlySet<long> excludedSentenceIds);

    /// <summary>The media decks among the user's study decks, in the user's own order.</summary>
    Task<List<KanjiWritingDeckDto>> GetDecks(string userId);

    /// <summary>The anchor word of each kanji, or its most frequent word; a word that is the kanji alone gives way to a common compound. Kanji without a usable word are absent.</summary>
    Task<Dictionary<string, KanjiWritingWordDto>> GetExampleWords(IReadOnlyCollection<string> characters);
}

public class KanjiWritingWordService(
    JitenDbContext context,
    UserDbContext userContext,
    ICurrentUserService currentUser,
    IKanjiKnowledgeService kanjiKnowledge,
    IMemoryCache memoryCache)
    : IKanjiWritingWordService
{
    public const int MaxWords = 50;
    public const int MaxSentences = 5;

    /// <summary>Saved rows whose words fail the prompt checks are skipped, so a few more than MaxSentences are loaded.</summary>
    private const int SavedRowsToTry = MaxSentences * 3;

    /// <summary>Two lines of prompt text at 375 px.</summary>
    public const int MaxSentenceLength = 36;

    /// <summary>Characters a sentence needs around the word to give it any context.</summary>
    private const int MinContextLength = 3;

    private const int CandidatesPerWordWanted = 4;
    private const int MaxCandidateBatches = 6;
    private const int DeckSentencePool = 40;
    private const int CorpusSentencePool = 48;

    private const string ExampleWordsCacheKey = "kanji-writing:example-words";
    private static readonly TimeSpan ExampleWordsLifetime = TimeSpan.FromHours(6);

    private record SentenceCandidate(long SentenceId, string Text, byte[] Tokens);

    private sealed record SavedSentenceRow(long Id, int WordId, byte ReadingIndex, string Text);

    /// <summary>Built from one anchor-word map, so reloading the anchor words starts it afresh; a null word means the kanji has none.</summary>
    private sealed record ExampleWordCache(object Anchors, ConcurrentDictionary<string, KanjiWritingWordDto?> Words);

    public async Task<KanjiWritingWordPageDto> GetWords(int? deckId, int count, bool byFrequency, bool includeUnknown, int seed, int offset)
    {
        count = Math.Clamp(count, 1, MaxWords);
        offset = Math.Max(offset, 0);

        List<(int WordId, byte ReadingIndex)> candidates;
        if (deckId is { } id)
        {
            candidates = (await context.DeckWords.AsNoTracking()
                                       .Where(dw => dw.DeckId == id)
                                       .Select(dw => new { dw.WordId, dw.ReadingIndex })
                                       .Distinct()
                                       .ToListAsync())
                         .Select(dw => (dw.WordId, dw.ReadingIndex))
                         .ToList();
            if (!includeUnknown && candidates.Count > 0)
            {
                var learned = await currentUser.GetLearnedWordKeys();
                candidates = candidates.Where(learned.Contains).ToList();
            }
        }
        else
        {
            candidates = (await currentUser.GetLearnedWordKeys()).ToList();
        }

        if (candidates.Count == 0)
            return new KanjiWritingWordPageDto();

        if (byFrequency)
        {
            candidates = await OrderByFrequency(candidates);
        }
        else
        {
            candidates.Sort();
            DeckWordResolver.ShuffleInPlace(candidates, new Random(seed));
        }

        var items = new List<KanjiWritingWordItemDto>();
        var batchSize = count * CandidatesPerWordWanted;
        var position = offset;
        for (var batch = 0; batch < MaxCandidateBatches && items.Count < count; batch++)
        {
            var keys = candidates.Skip(position).Take(batchSize).ToList();
            if (keys.Count == 0)
                break;

            var built = await BuildItems(keys);
            var room = count - items.Count;
            if (built.Count <= room)
            {
                items.AddRange(built);
                position += keys.Count;
            }
            else
            {
                items.AddRange(built.Take(room));
                var last = items[^1];
                position += keys.IndexOf((last.WordId, last.ReadingIndex)) + 1;
            }
        }

        return new KanjiWritingWordPageDto { Items = items, NextOffset = position < candidates.Count ? position : null };
    }

    private async Task<List<(int WordId, byte ReadingIndex)>> OrderByFrequency(List<(int WordId, byte ReadingIndex)> candidates)
    {
        var wordIds = candidates.Select(c => c.WordId).Distinct().ToList();
        var ranks = (await context.WordFormFrequencies.AsNoTracking()
                                  .Where(f => wordIds.Contains(f.WordId) && f.FrequencyRank > 0)
                                  .Select(f => new { f.WordId, f.ReadingIndex, f.FrequencyRank })
                                  .ToListAsync())
            .ToDictionary(f => (f.WordId, (byte)f.ReadingIndex), f => f.FrequencyRank);

        return candidates.OrderBy(c => ranks.GetValueOrDefault(c, int.MaxValue))
                         .ThenBy(c => c.WordId)
                         .ThenBy(c => c.ReadingIndex)
                         .ToList();
    }

    private async Task<List<KanjiWritingWordItemDto>> BuildItems(List<(int WordId, byte ReadingIndex)> keys)
    {
        var wordIds = keys.Select(k => k.WordId).Distinct().ToList();
        var forms = await WordFormHelper.LoadWordForms(context, wordIds);

        var drafts = new List<KanjiWritingWordItemDto>();
        foreach (var (wordId, readingIndex) in keys)
        {
            if (!forms.TryGetValue((wordId, readingIndex), out var form))
                continue;

            var boxes = KanjiOf(form.Text);
            var reading = RubyTextHelper.KanaFromRubyText(form.RubyText);
            if (boxes.Count == 0 || reading == null)
                continue;

            drafts.Add(new KanjiWritingWordItemDto
                       {
                           WordId = wordId, ReadingIndex = readingIndex, Text = form.Text, Reading = reading, Kanji = boxes
                       });
        }

        var characters = drafts.SelectMany(d => d.Kanji).Select(k => k.Character).Distinct().ToList();
        var drawable = (await context.KanjiStrokes.AsNoTracking()
                                     .Where(k => characters.Contains(k.Character))
                                     .Select(k => k.Character)
                                     .ToListAsync())
            .ToHashSet();

        var items = drafts.Where(d => d.Kanji.All(k => drawable.Contains(k.Character))).ToList();
        var glosses = await WordFormHelper.LoadFirstGlosses(context, items.Select(i => i.WordId).Distinct().ToList());
        foreach (var item in items)
            item.Gloss = glosses.GetValueOrDefault(item.WordId);

        return items;
    }

    private static List<KanjiWritingBoxDto> KanjiOf(string text)
    {
        var boxes = new List<KanjiWritingBoxDto>();
        var index = 0;
        foreach (var rune in text.EnumerateRunes())
        {
            if (JapaneseTextHelper.IsKanji(rune))
                boxes.Add(new KanjiWritingBoxDto { Character = rune.ToString(), Index = index });
            index += rune.Utf16SequenceLength;
        }

        return boxes;
    }

    public async Task<List<KanjiWritingSentenceDto>> GetSentences(int wordId, byte readingIndex, IReadOnlyCollection<string> blankedKanji,
                                                                  int? deckId, IReadOnlySet<long> excludedSentenceIds)
    {
        var rubyText = await context.WordForms.AsNoTracking()
                                    .Where(f => f.WordId == wordId && f.ReadingIndex == readingIndex)
                                    .Select(f => f.RubyText)
                                    .FirstOrDefaultAsync();
        if (rubyText == null)
            return [];

        var deckIds = deckId is { } id
            ? await context.Decks.AsNoTracking()
                           .Where(d => d.DeckId == id || d.ParentDeckId == id)
                           .Select(d => d.DeckId)
                           .ToArrayAsync()
            : [];

        return (await StoredSentences(wordId, readingIndex, rubyText, blankedKanji, deckIds, excludedSentenceIds)).Take(MaxSentences).ToList();
    }

    public async Task<List<KanjiCardSentenceDto>> GetCardSentences(string userId, string character, (int WordId, byte ReadingIndex)? form,
                                                                   int[] preferredDeckIds, IReadOnlySet<long> excludedSentenceIds)
    {
        var rows = await userContext.UserExampleSentences.AsNoTracking()
                                    .Where(e => e.UserId == userId && e.Text.Contains(character))
                                    .Select(e => new SavedSentenceRow(e.UserExampleSentenceId, e.WordId, e.ReadingIndex, e.Text))
                                    .ToListAsync();
        var savedTexts = rows.Select(r => MarkedSentence(r.Text, character)?.Text).OfType<string>().ToHashSet();
        DeckWordResolver.ShuffleInPlace(rows);
        rows = rows.Where(r => !excludedSentenceIds.Contains(-r.Id)).Take(SavedRowsToTry).ToList();

        var wordIds = rows.Select(r => r.WordId).ToHashSet();
        if (form is { } asked)
            wordIds.Add(asked.WordId);
        if (wordIds.Count == 0)
            return [];

        var forms = await WordFormHelper.LoadWordForms(context, [..wordIds]);
        var glosses = await WordFormHelper.LoadFirstGlosses(context, [..wordIds]);

        var picked = SavedSentences(rows, character, forms.Values.ToLookup(f => f.WordId), glosses).Take(MaxSentences).ToList();

        if (picked.Count < MaxSentences && form is { } wanted
            && forms.TryGetValue((wanted.WordId, wanted.ReadingIndex), out var wordForm)
            && PromptWord(wanted.WordId, wanted.ReadingIndex, wordForm.Text, wordForm.RubyText, character) is { } word)
        {
            word.Gloss = glosses.GetValueOrDefault(wanted.WordId);
            var stored = await StoredSentences(wanted.WordId, wanted.ReadingIndex, wordForm.RubyText, [character], preferredDeckIds,
                                               excludedSentenceIds);
            picked.AddRange(stored.Where(s => !savedTexts.Contains(s.Text))
                                  .Take(MaxSentences - picked.Count)
                                  .Select(s => CardSentence(s, word, isSaved: false)));
        }

        return picked;
    }

    /// <summary>In random order; a sentence of any length is kept, since the user chose it.</summary>
    private static List<KanjiCardSentenceDto> SavedSentences(List<SavedSentenceRow> rows, string character, ILookup<int, JmDictWordForm> forms,
                                                             Dictionary<int, string?> glosses)
    {
        var sentences = new List<KanjiCardSentenceDto>();
        foreach (var row in rows)
        {
            if (MarkedSentence(row.Text, character) is not (var text, var before, var surface))
                continue;

            foreach (var form in forms[row.WordId].OrderBy(f => f.ReadingIndex != row.ReadingIndex).ThenBy(f => f.ReadingIndex))
            {
                if (PromptWord(form.WordId, form.ReadingIndex, form.Text, form.RubyText, character) is not { } word
                    || PromptSentence(-row.Id, text, before.Length, surface.Length, form.RubyText, [character]) is not { } sentence)
                    continue;

                word.Gloss = glosses.GetValueOrDefault(row.WordId);
                sentences.Add(CardSentence(sentence, word, isSaved: true));
                break;
            }
        }

        DeckWordResolver.ShuffleInPlace(sentences);
        return sentences;
    }

    /// <summary>The saved sentence without its markers, around the first marked word that contains <paramref name="character"/>.</summary>
    private static (string Text, string Before, string Surface)? MarkedSentence(string savedText, string character)
    {
        var marked = savedText.ReplaceLineEndings(" ");
        var marker = SentenceMarkers.Marked().Matches(marked).FirstOrDefault(m => m.Groups[1].Value.Contains(character, StringComparison.Ordinal));
        if (marker == null)
            return null;

        var before = SentenceMarkers.Remove(marked[..marker.Index]).TrimStart();
        var surface = marker.Groups[1].Value;
        return (before + surface + SentenceMarkers.Remove(marked[(marker.Index + marker.Length)..]).TrimEnd(), before, surface);
    }

    public async Task<Dictionary<string, KanjiWritingWordDto>> GetExampleWords(IReadOnlyCollection<string> characters)
    {
        var anchors = await kanjiKnowledge.GetAnchorWordsByKanji();
        if (!memoryCache.TryGetValue(ExampleWordsCacheKey, out ExampleWordCache? cache) || cache == null || !ReferenceEquals(cache.Anchors, anchors))
        {
            cache = new ExampleWordCache(anchors, new ConcurrentDictionary<string, KanjiWritingWordDto?>(StringComparer.Ordinal));
            memoryCache.Set(ExampleWordsCacheKey, cache, ExampleWordsLifetime);
        }

        var missing = characters.Where(c => !cache.Words.ContainsKey(c)).Distinct().ToList();
        if (missing.Count > 0)
        {
            var built = await BuildExampleWords(anchors, missing);
            foreach (var character in missing)
                cache.Words[character] = built.GetValueOrDefault(character);
        }

        var words = new Dictionary<string, KanjiWritingWordDto>();
        foreach (var character in characters)
        {
            if (cache.Words.TryGetValue(character, out var word) && word != null)
                words[character] = word with { };
        }

        return words;
    }

    private async Task<Dictionary<string, KanjiWritingWordDto>> BuildExampleWords(IReadOnlyDictionary<string, (int WordId, byte ReadingIndex)> anchors,
                                                                                 List<string> characters)
    {
        var picks = await KanjiWordRanking.AnchorOrTopWords(context, anchors, characters);
        if (picks.Count == 0)
            return [];

        var forms = (await WordFormHelper.LoadWordForms(context, picks.Values.Select(p => p.WordId).Distinct().ToList()))
                    .ToDictionary(f => f.Key, f => (f.Value.Text, f.Value.RubyText));
        var bare = picks.Where(p => forms.TryGetValue(p.Value, out var form) && form.Text == p.Key).Select(p => p.Key).ToList();
        foreach (var (character, compound) in await KanjiWordRanking.CommonCompounds(context, bare))
        {
            picks[character] = (compound.WordId, compound.ReadingIndex);
            forms[(compound.WordId, compound.ReadingIndex)] = (compound.Text, compound.RubyText);
        }

        var glosses = await WordFormHelper.LoadFirstGlosses(context, picks.Values.Select(p => p.WordId).Distinct().ToList());

        var words = new Dictionary<string, KanjiWritingWordDto>();
        foreach (var (character, pick) in picks)
        {
            if (!forms.TryGetValue(pick, out var form) || PromptWord(pick.WordId, pick.ReadingIndex, form.Text, form.RubyText, character) is not { } word)
                continue;

            word.Gloss = glosses.GetValueOrDefault(pick.WordId);
            words[character] = word;
        }

        return words;
    }

    /// <summary>Null when the form does not hold the kanji or has no kana reading.</summary>
    private static KanjiWritingWordDto? PromptWord(int wordId, short readingIndex, string text, string rubyText, string character)
    {
        var kanjiStart = text.IndexOf(character, StringComparison.Ordinal);
        var reading = RubyTextHelper.KanaFromRubyText(rubyText);
        return kanjiStart < 0 || reading == null
            ? null
            : new KanjiWritingWordDto { WordId = wordId, ReadingIndex = (byte)readingIndex, Text = text, Reading = reading, KanjiStart = kanjiStart };
    }

    private static KanjiCardSentenceDto CardSentence(KanjiWritingSentenceDto sentence, KanjiWritingWordDto word, bool isSaved) =>
        new()
        {
            SentenceId = sentence.SentenceId, Text = sentence.Text, WordStart = sentence.WordStart, WordLength = sentence.WordLength,
            Reading = sentence.Reading, Word = word, IsSaved = isSaved
        };

    private async Task<List<KanjiWritingSentenceDto>> StoredSentences(int wordId, byte readingIndex, string rubyText,
                                                                      IReadOnlyCollection<string> blankedKanji, int[] preferredDeckIds,
                                                                      IReadOnlySet<long> excludedSentenceIds)
    {
        var key = ExampleSentenceTokens.WordKey(wordId, readingIndex);
        var picked = new List<KanjiWritingSentenceDto>();

        var deckIds = await DecksHoldingWord(preferredDeckIds, wordId, readingIndex);
        if (deckIds.Length > 0)
        {
            var fromDecks = await context.ExampleSentences.AsNoTracking()
                                         .Where(s => deckIds.Contains(s.DeckId) && s.WordKeys.Contains(key))
                                         .OrderBy(_ => EF.Functions.Random())
                                         .Take(DeckSentencePool)
                                         .Select(s => new SentenceCandidate(s.SentenceId, s.Text, s.Tokens))
                                         .ToListAsync();
            picked.AddRange(Usable(fromDecks, wordId, readingIndex, rubyText, blankedKanji, excludedSentenceIds));
        }

        if (picked.Count < MaxSentences)
        {
            var sampled = (await SentenceSampler.SampleAsync(context, [key], CorpusSentencePool)).GetValueOrDefault(key, []);
            var fromCorpus = await context.ExampleSentences.AsNoTracking()
                                          .Where(s => sampled.Contains(s.SentenceId))
                                          .Select(s => new SentenceCandidate(s.SentenceId, s.Text, s.Tokens))
                                          .ToListAsync();
            DeckWordResolver.ShuffleInPlace(fromCorpus);

            var taken = picked.Select(p => p.SentenceId).ToHashSet();
            picked.AddRange(Usable(fromCorpus, wordId, readingIndex, rubyText, blankedKanji, excludedSentenceIds)
                                .Where(s => !taken.Contains(s.SentenceId)));
        }

        return picked;
    }

    /// <summary>Guards the deck sentence query, which otherwise probes every sentence of a common word the titles never use.</summary>
    private async Task<int[]> DecksHoldingWord(int[] deckIds, int wordId, byte readingIndex) =>
        deckIds.Length == 0
            ? []
            : await context.DeckWords.AsNoTracking()
                           .Where(dw => deckIds.Contains(dw.DeckId) && dw.WordId == wordId && dw.ReadingIndex == readingIndex)
                           .Select(dw => dw.DeckId)
                           .Distinct()
                           .ToArrayAsync();

    private static IEnumerable<KanjiWritingSentenceDto> Usable(IEnumerable<SentenceCandidate> candidates, int wordId, byte readingIndex,
                                                               string rubyText, IReadOnlyCollection<string> blankedKanji,
                                                               IReadOnlySet<long> excludedSentenceIds)
    {
        var texts = new HashSet<string>();
        foreach (var candidate in candidates)
        {
            var indent = candidate.Text.Length - candidate.Text.TrimStart().Length;
            var text = candidate.Text.Trim();
            if (excludedSentenceIds.Contains(candidate.SentenceId) || text.Length > MaxSentenceLength || text.Contains('\n'))
                continue;

            if (ExampleSentenceTokens.FindForm(ExampleSentenceTokens.Decode(candidate.Tokens), wordId, readingIndex) is not { } token)
                continue;

            var start = token.Position - indent;
            if (start < 0 || start + token.Length > text.Length || text.Length < token.Length + MinContextLength)
                continue;

            if (PromptSentence(candidate.SentenceId, text, start, token.Length, rubyText, blankedKanji) is { } sentence && texts.Add(text))
                yield return sentence;
        }
    }

    /// <summary>Null when the sentence shows a blanked kanji outside the word, or the word has no kana reading there.</summary>
    private static KanjiWritingSentenceDto? PromptSentence(long sentenceId, string text, int start, int length, string rubyText,
                                                           IReadOnlyCollection<string> blankedKanji)
    {
        var surface = text.Substring(start, length);
        var around = string.Concat(text.AsSpan(0, start), text.AsSpan(start + length));
        if (blankedKanji.Any(k => !surface.Contains(k, StringComparison.Ordinal) || around.Contains(k, StringComparison.Ordinal)))
            return null;

        var reading = SurfaceReading(surface, rubyText, text.AsSpan(start + length));
        return reading == null
            ? null
            : new KanjiWritingSentenceDto { SentenceId = sentenceId, Text = text, WordStart = start, WordLength = length, Reading = reading };
    }

    /// <summary>The inflected surface in kana (食べた gives たべた); null when a kanji of it has no reading.</summary>
    private static string? SurfaceReading(string surface, string rubyText, ReadOnlySpan<char> trailing)
    {
        var reading = new StringBuilder();
        var cursor = 0;
        foreach (var (offset, length, kana) in SentenceFurigana.Align(surface, rubyText, trailing))
        {
            reading.Append(surface, cursor, offset - cursor).Append(kana);
            cursor = offset + length;
        }

        reading.Append(surface, cursor, surface.Length - cursor);

        var result = reading.ToString();
        return result.EnumerateRunes().Any(JapaneseTextHelper.IsKanji) ? null : result;
    }

    public async Task<List<KanjiWritingDeckDto>> GetDecks(string userId)
    {
        var deckIds = (await userContext.UserStudyDecks.AsNoTracking()
                                        .Where(sd => sd.UserId == userId && sd.DeckType == StudyDeckType.MediaDeck && sd.DeckId != null)
                                        .OrderByDescending(sd => sd.IsActive)
                                        .ThenBy(sd => sd.SortOrder)
                                        .Select(sd => sd.DeckId!.Value)
                                        .ToListAsync())
            .Distinct()
            .ToList();
        if (deckIds.Count == 0)
            return [];

        var decks = await context.Decks.AsNoTracking()
                                 .Where(d => deckIds.Contains(d.DeckId))
                                 .Select(d => new KanjiWritingDeckDto
                                              {
                                                  DeckId = d.DeckId, OriginalTitle = d.OriginalTitle, RomajiTitle = d.RomajiTitle,
                                                  EnglishTitle = d.EnglishTitle
                                              })
                                 .ToDictionaryAsync(d => d.DeckId);

        return deckIds.Where(decks.ContainsKey).Select(id => decks[id]).ToList();
    }
}
