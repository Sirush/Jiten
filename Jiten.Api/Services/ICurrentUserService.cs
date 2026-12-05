using System.Security.Claims;
using Jiten.Core.Data;
using Jiten.Core.Data.FSRS;

namespace Jiten.Api.Services;

/// <summary>Cards created (Inserted) versus pre-existing cards moved to the target state (Updated). Restored counts inserted cards that reclaimed an archived history.</summary>
public record VocabularyUpsertResult(int Inserted, int Updated, int Restored = 0);

public interface ICurrentUserService
{
    string? UserId { get; }
    bool IsAuthenticated { get; }
    ClaimsPrincipal? Principal { get; }
    Task<Dictionary<(int WordId, byte ReadingIndex), List<KnownState>>> GetKnownWordsState(IEnumerable<(int WordId, byte ReadingIndex)> keys);
    Task<List<KnownState>> GetKnownWordState(int wordId, byte readingIndex);
    /// <summary>Every form GetKnownWordsState gives a learned tier, including the redundant forms a learned form covers.</summary>
    Task<HashSet<(int WordId, byte ReadingIndex)>> GetLearnedWordKeys();
    /// <summary>Keys whose own card is an active leech under the user's threshold; Mastered and Blacklisted cards never count.</summary>
    Task<HashSet<(int WordId, byte ReadingIndex)>> GetLeechKeys(IEnumerable<(int WordId, byte ReadingIndex)> keys);
    /// <summary>Card-less, set-less forms the given cards and set states make redundant, with the tiers GetKnownWordsState implies.</summary>
    Task<RedundantTiers> ResolveRedundantTiers(
        IReadOnlyDictionary<(int WordId, byte ReadingIndex), KnownCardSnapshot> cardsByKey,
        UserWordSets wordSets);
    /// <summary>Null when the form has its own card, when no enabled derivation reaches it, or when nothing in its family is known.</summary>
    Task<DerivationCover?> GetCoveringDerivation(int wordId, byte readingIndex);
    Task<UserWordSets> GetWordSets();
    /// <summary>Only inserted cards take source and batchId; countAsNewlyLearned spaces them out so the coverage journey dates them instead of treating the batch as prior knowledge.</summary>
    Task<VocabularyUpsertResult> AddKnownWords(IEnumerable<DeckWord> deckWords, CardSource source, Guid? batchId = null,
                                               bool overwriteExisting = true, bool countAsNewlyLearned = false);
    Task<VocabularyUpsertResult> BlacklistWords(IEnumerable<DeckWord> deckWords, CardSource source, Guid? batchId = null,
                                                bool overwriteExisting = true);
    Task<VocabularyUpsertResult> AddKnownWord(int wordId, byte readingIndex);
    Task RemoveKnownWord(int wordId, byte readingIndex);
}
