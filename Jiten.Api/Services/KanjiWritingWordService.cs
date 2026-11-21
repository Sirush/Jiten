using System.Text;
using Jiten.Api.Dtos;
using Jiten.Api.Helpers;
using Jiten.Core;
using Jiten.Core.Data;
using Jiten.Core.Data.JMDict;
using Microsoft.EntityFrameworkCore;

namespace Jiten.Api.Services;

public interface IKanjiWritingWordService
{
    /// <summary>A page of words to write whole, from the current user's learned words or from a media deck; only words whose kanji all have stroke data. One seed keeps a random order stable, so its pages never overlap.</summary>
    Task<KanjiWritingWordPageDto> GetWords(int? deckId, int count, bool byFrequency, bool includeUnknown, int seed, int offset);

    /// <summary>Short sentences holding the form, none of which shows a blanked kanji outside the word; sentences of the deck come first.</summary>
    Task<List<KanjiWritingSentenceDto>> GetSentences(int wordId, byte readingIndex, IReadOnlyCollection<string> blankedKanji, int? deckId,
                                                     IReadOnlySet<long> excludedSentenceIds);

    /// <summary>The media decks among the user's study decks, in the user's own order.</summary>
    Task<List<KanjiWritingDeckDto>> GetDecks(string userId);
}

public class KanjiWritingWordService(JitenDbContext context, UserDbContext userContext, ICurrentUserService currentUser)
    : IKanjiWritingWordService
{
    public const int MaxWords = 50;
    public const int MaxSentences = 5;

    /// <summary>Two lines of prompt text at 375 px.</summary>
    public const int MaxSentenceLength = 36;

    /// <summary>Characters a sentence needs around the word to give it any context.</summary>
    private const int MinContextLength = 3;

    private const int CandidatesPerWordWanted = 4;
    private const int MaxCandidateBatches = 6;
    private const int DeckSentencePool = 40;
    private const int CorpusSentencePool = 48;

    private record SentenceCandidate(long SentenceId, string Text, byte[] Tokens);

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
        var glosses = await LoadGlosses(context, items.Select(i => i.WordId).Distinct().ToList());
        foreach (var item in items)
            item.Gloss = glosses.GetValueOrDefault(item.WordId);

        return items;
    }

    /// <summary>The first meaning of each word's first sense.</summary>
    public static async Task<Dictionary<int, string?>> LoadGlosses(JitenDbContext context, List<int> wordIds)
    {
        var glosses = new Dictionary<int, string?>();
        if (wordIds.Count == 0)
            return glosses;

        var definitions = await context.Definitions.AsNoTracking()
                                       .Where(d => wordIds.Contains(d.WordId))
                                       .OrderBy(d => d.WordId).ThenBy(d => d.SenseIndex)
                                       .Select(d => new { d.WordId, Meaning = d.EnglishMeanings.FirstOrDefault() })
                                       .ToListAsync();
        foreach (var definition in definitions)
            glosses.TryAdd(definition.WordId, definition.Meaning);
        return glosses;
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

        var key = ExampleSentenceTokens.WordKey(wordId, readingIndex);
        var picked = new List<KanjiWritingSentenceDto>();

        if (deckId is { } id)
        {
            var deckIds = await context.Decks.AsNoTracking()
                                       .Where(d => d.DeckId == id || d.ParentDeckId == id)
                                       .Select(d => d.DeckId)
                                       .ToListAsync();

            if (await DeckHoldsWord(deckIds, wordId, readingIndex))
            {
                var fromDeck = await context.ExampleSentences.AsNoTracking()
                                            .Where(s => deckIds.Contains(s.DeckId) && s.WordKeys.Contains(key))
                                            .OrderBy(_ => EF.Functions.Random())
                                            .Take(DeckSentencePool)
                                            .Select(s => new SentenceCandidate(s.SentenceId, s.Text, s.Tokens))
                                            .ToListAsync();
                picked.AddRange(Usable(fromDeck, wordId, readingIndex, rubyText, blankedKanji, excludedSentenceIds));
            }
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

        return picked.Take(MaxSentences).ToList();
    }

    /// <summary>Guards the deck sentence query, which otherwise probes every sentence of a common word the title never uses.</summary>
    private Task<bool> DeckHoldsWord(List<int> deckIds, int wordId, byte readingIndex) =>
        context.DeckWords.AsNoTracking().AnyAsync(dw => deckIds.Contains(dw.DeckId) && dw.WordId == wordId && dw.ReadingIndex == readingIndex);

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

            var surface = text.Substring(start, token.Length);
            var around = string.Concat(text.AsSpan(0, start), text.AsSpan(start + token.Length));
            if (blankedKanji.Any(k => !surface.Contains(k, StringComparison.Ordinal) || around.Contains(k, StringComparison.Ordinal)))
                continue;

            var reading = SurfaceReading(surface, rubyText, text.AsSpan(start + token.Length));
            if (reading == null || !texts.Add(text))
                continue;

            yield return new KanjiWritingSentenceDto
                         {
                             SentenceId = candidate.SentenceId, Text = text, WordStart = start, WordLength = token.Length, Reading = reading
                         };
        }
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
