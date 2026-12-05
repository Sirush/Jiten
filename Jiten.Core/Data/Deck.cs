using System.ComponentModel.DataAnnotations;
using System.ComponentModel.DataAnnotations.Schema;
using System.Text;
using Microsoft.EntityFrameworkCore;
using WanaKanaShaapu;

namespace Jiten.Core.Data;

public class Deck
{
    /// <summary>
    /// Autoincrement id, starting at 1
    /// </summary>
    public int DeckId { get; set; }

    public DateTimeOffset CreationDate { get; set; } = DateTime.UtcNow;

    public DateTimeOffset LastUpdate { get; set; } = DateTime.UtcNow;

    public DateOnly ReleaseDate { get; set; } = default;

    /// <summary>
    /// Name of the image cover file
    /// </summary>
    public string CoverName { get; set; } = "nocover.jpg";

    /// <summary>
    /// Complete name of the source file this deck was created from
    /// </summary>
    [MaxLength(1024)]
    public string? OriginalFileName { get; set; }

    /// <summary>
    /// Type of media the deck belongs to
    /// </summary>
    public MediaType MediaType { get; set; } = new();

    /// <summary>
    /// Original title of the work, generally in kanji
    /// </summary>
    public string OriginalTitle { get; set; } = "Unknown";

    /// <summary>
    /// Romaji transcription of the title
    /// </summary>
    public string? RomajiTitle { get; set; }

    /// <summary>
    /// English translation of the title, if it exists
    /// </summary>
    public string? EnglishTitle { get; set; }

    /// <summary>
    /// Description or summary for media decks
    /// </summary>
    [MaxLength(2000)]
    public string? Description { get; set; }

    /// <summary>
    /// Total character count, without punctuation
    /// </summary>
    public int CharacterCount { get; set; }

    /// <summary>
    /// Total word count, non-unique
    /// </summary>
    public int WordCount { get; set; }

    /// <summary>
    /// Total unique word count after deconjugation
    /// </summary>
    public int UniqueWordCount { get; set; }

    /// <summary>
    /// Total unique word count after deconjugation, used only once
    /// </summary>
    public int UniqueWordUsedOnceCount { get; set; }

    /// <summary>
    /// Total unique kanji count
    /// </summary>
    public int UniqueKanjiCount { get; set; } // Unique Kanji count

    /// <summary>
    /// Total unique kanji count, used only once
    /// </summary>
    public int UniqueKanjiUsedOnceCount { get; set; }

    /// <summary>
    ///  Difficulty rating from 0 to 5
    /// </summary>
    public float Difficulty { get; set; }

    /// <summary>
    /// Manual override of difficulty that will replace Difficulty if it's not equal to -1
    /// </summary>
    public float DifficultyOverride { get; set; }
    
    /// <summary>
    /// External rating from 0 to 100, pulled from metadata providers
    /// </summary>
    public byte ExternalRating { get; set; }

    /// <summary>Nightly blend of decayed engagement and all-time rank, 0..1; parents only, children stay 0.</summary>
    public double PopularityScore { get; set; }

    /// <summary>Rank within the media type; 0 outside the display window, so any stored rank is one worth showing.</summary>
    public int PopularityRank { get; set; }

    public int PopularityGlobalRank { get; set; }

    public bool IsTrending { get; set; }

    /// <summary>Distinct users with any status on the deck or a child.</summary>
    public int PopularityListCount { get; set; }

    public int PopularityFavouriteCount { get; set; }

    public int PopularityStudyDeckCount { get; set; }

    /// <summary>
    /// Amount of sentences
    /// </summary>
    public int SentenceCount { get; set; }

    /// <summary>
    /// Total duration of the speech extracted from the subtitles milliseconds (merged intervals)
    /// </summary>
    public long SpeechDuration { get; set; }

    /// <summary>
    /// Total mora count for the speech extracted from the subtitles text (after reading conversion)
    /// </summary>
    public long SpeechMoraCount { get; set; }

    /// <summary>
    /// Media length in seconds where known (video runtime); a parent holds the sum of its children
    /// </summary>
    public int? RuntimeSeconds { get; set; }

    /// <summary>
    /// Median child runtime in seconds; what the browse runtime filter uses for a parent, since the sum says
    /// nothing about how long one video is
    /// </summary>
    public int? MedianChildRuntimeSeconds { get; set; }

    public DeckSubtitleTrack? SubtitleTrack { get; set; }

    /// <summary>
    /// Mora per minute, computed from SpeechMoraCount and SpeechDuration
    /// </summary>
    [NotMapped]
    public double SpeechSpeed => SpeechDuration > 0 ? SpeechMoraCount / (SpeechDuration / 60000.0) : 0;

    /// <summary>
    /// Average sentence length with decimal precision
    /// </summary>
    public float AverageSentenceLength => SentenceCount is 0 or 1 ? 0 : (float)CharacterCount / SentenceCount;

    /// <summary>
    /// Percentage of dialogue in the whole text
    /// </summary>
    public float DialoguePercentage
    {
        get
        {
            if (MediaType is MediaType.Anime or MediaType.Drama or MediaType.Movie or MediaType.Manga or MediaType.VideoGame or MediaType.Audio or MediaType.YouTube)
                return 100;

            return _dialoguePercentage;
        }
        set => _dialoguePercentage = value;
    }
    
    /// <summary>Fields a person corrected; provider imports and bulk re-imports leave them alone.</summary>
    public MetadataEdits.MetadataField MetadataLocks { get; set; } = MetadataEdits.MetadataField.None;

    /// <summary>
    /// Whether to hide the dialogue percentage on the deck card
    /// </summary>
    public bool HideDialoguePercentage { get; set; } = false;
    public bool HideAverageSentenceLength { get; set; } = false;

    /// <summary>
    /// Parent deck, null if no parent
    /// </summary>
    public int? ParentDeckId { get; set; }

    /// <summary>
    /// Parent deck, null if no parent
    /// </summary>
    public Deck? ParentDeck { get; set; }

    /// <summary>
    /// Order of the deck if it's a child
    /// </summary>
    public int DeckOrder { get; set; }

    public ICollection<Deck> Children { get; set; } = new List<Deck>();

    public List<DeckDictionaryEntry> DictionaryEntries { get; set; } = new();

    /// <summary>
    /// List of words that appear in this deck
    /// </summary>
    public ICollection<DeckWord> DeckWords { get; set; } = new List<DeckWord>();

    /// <summary>
    /// List of links to external websites
    /// </summary>
    public List<Link> Links { get; set; } = new List<Link>();

    /// <summary>
    /// Raw text from which the deck was parsed with
    /// </summary>
    public DeckRawText? RawText { get; set; }

    /// <summary>Parser output carried to persistence; stored in <see cref="DeckSentenceProfile"/>.</summary>
    [NotMapped]
    public byte[]? SentenceProfile { get; set; }

    /// <summary>
    /// Example sentences in this deck
    /// </summary>
    public ICollection<ExampleSentence>? ExampleSentences { get; set; } = new List<ExampleSentence>();

    /// <summary>
    /// Advanced deck statistics
    /// </summary>
    public DeckStats? DeckStats { get; set; }

    /// <summary>
    /// Detailed difficulty metrics
    /// </summary>
    public DeckDifficulty? DeckDifficulty { get; set; }

    /// <summary>
    /// List of titles and aliases
    /// </summary>
    public ICollection<DeckTitle> Titles { get; set; } = new List<DeckTitle>();

    /// <summary>
    /// List of genres associated with this deck
    /// </summary>
    public ICollection<DeckGenre> DeckGenres { get; set; } = new List<DeckGenre>();

    /// <summary>
    /// List of tags associated with this deck
    /// </summary>
    public ICollection<DeckTag> DeckTags { get; set; } = new List<DeckTag>();

    /// <summary>
    /// Relationships where this deck is the source
    /// </summary>
    public ICollection<DeckRelationship> RelationshipsAsSource { get; set; } = new List<DeckRelationship>();

    /// <summary>
    /// Relationships where this deck is the target
    /// </summary>
    public ICollection<DeckRelationship> RelationshipsAsTarget { get; set; } = new List<DeckRelationship>();

    public ICollection<SeriesMember> SeriesMemberships { get; set; } = new List<SeriesMember>();

    /// <summary>Maintained by the franchise sync from story links and series membership; never set by hand.</summary>
    public int? FranchiseId { get; set; }

    public Franchise? Franchise { get; set; }


    private float _dialoguePercentage;

    public float GetDifficulty() => DifficultyOverride > -1 ? DifficultyOverride : Difficulty;

    /// <summary>Includes the community vote adjustment; needs <see cref="DeckDifficulty"/> loaded.</summary>
    public float GetAdjustedDifficulty() => GetDifficulty() + (float)(DeckDifficulty?.UserAdjustment ?? 0);

    /// <summary>Mean of a per-deck value weighted by CharacterCount; plain mean when no deck has characters.</summary>
    public static double WeightedByCharacters(IReadOnlyCollection<Deck> decks, Func<Deck, double> value)
    {
        if (decks.Count == 0)
            return 0;

        double totalChars = decks.Sum(d => (double)d.CharacterCount);
        return totalChars > 0
            ? decks.Sum(d => value(d) * d.CharacterCount) / totalChars
            : decks.Average(value);
    }

    public Task AddChildDeckWords(JitenDbContext context)
    {
        if (Children.Count == 0)
            return Task.CompletedTask;

        DeckWords = new List<DeckWord>();
        var deckWordLookup = new Dictionary<(int, byte), DeckWord>();

        foreach (var child in Children.OrderBy(c => c.DeckOrder))
        {
            foreach (var childDeckWord in child.DeckWords.OrderBy(dw => dw.DeckWordId))
            {
                var key = (childDeckWord.WordId, childDeckWord.ReadingIndex);
                if (deckWordLookup.TryGetValue(key, out var existingDeckWord))
                {
                    existingDeckWord.Occurrences += childDeckWord.Occurrences;
                }
                else
                {
                    var newDeckWord = new DeckWord
                                     {
                                         DeckId = DeckId, WordId = childDeckWord.WordId, ReadingIndex = childDeckWord.ReadingIndex,
                                         Occurrences = childDeckWord.Occurrences, OriginalText = childDeckWord.OriginalText, Deck = this
                                     };
                    DeckWords.Add(newDeckWord);
                    deckWordLookup[key] = newDeckWord;
                }
            }
        }

        CharacterCount = Children.Sum(c => c.CharacterCount);
        WordCount = Children.Sum(c => c.WordCount);
        UniqueWordCount = DeckWords.Select(dw => new { dw.WordId, dw.ReadingIndex }).Distinct().Count();
        UniqueWordUsedOnceCount = DeckWords.Where(dw => dw.Occurrences == 1).Select(dw => new { dw.WordId, dw.ReadingIndex }).Distinct().Count();
        SentenceCount = Children.Sum(c => c.SentenceCount);
        SpeechDuration = Children.Sum(c => c.SpeechDuration);
        SpeechMoraCount = Children.Sum(c => c.SpeechMoraCount);
        var children = Children.ToList();
        Difficulty = (float)WeightedByCharacters(children, c => c.Difficulty);
        DialoguePercentage = (float)WeightedByCharacters(children, c => c.DialoguePercentage);

        // Not the most efficient or elegant way to do it, rebuilding the text, but it works and I don't have a better idea for now

        StringBuilder sb = new();

        var wordIds = DeckWords.Select(dw => dw.WordId).ToList();
        var uniqueWordIds = wordIds.Distinct().ToList();

        var wordFormTexts = context.WordForms.AsNoTracking()
                                   .Where(wf => uniqueWordIds.Contains(wf.WordId))
                                   .ToDictionary(wf => (wf.WordId, wf.ReadingIndex), wf => wf.Text);

        var wordIdOrder = new Dictionary<int, int>(capacity: wordIds.Count);
        for (int i = 0; i < wordIds.Count; i++)
        {
            wordIdOrder.TryAdd(wordIds[i], i);
        }

        var words = DeckWords.OrderBy(dw => wordIdOrder.GetValueOrDefault(dw.WordId, int.MaxValue)).ToList();
        foreach (var dw in words)
        {
            var reading = wordFormTexts.GetValueOrDefault((dw.WordId, (short)dw.ReadingIndex), "");

            for (int i = 0; i < dw.Occurrences; i++)
            {
                sb.Append(reading);
            }
        }

        var rebuiltText = sb.ToString();
        UniqueKanjiCount = rebuiltText.Distinct().Count(c => WanaKana.IsKanji(c.ToString()));
        UniqueKanjiUsedOnceCount = rebuiltText.GroupBy(c => c).Count(g => g.Count() == 1 && WanaKana.IsKanji(g.Key.ToString()));

        return Task.CompletedTask;
    }

    public void SetParentsAndDeckWordDeck(Deck deck)
    {
        foreach (var deckWord in deck.DeckWords)
        {
            deckWord.Deck ??= deck;
        }

        foreach (var child in deck.Children)
        {
            child.ParentDeck ??= deck;

            SetParentsAndDeckWordDeck(child);
        }
    }
}
