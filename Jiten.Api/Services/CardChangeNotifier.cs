using Jiten.Api.Helpers;
using Jiten.Core;
using Jiten.Core.Data.FSRS;

namespace Jiten.Api.Services;

/// <summary>Side effects after a user's cards of one type change: coverage for words, the study overview version, the known-kanji cache for kanji.</summary>
public interface ICardChangeNotifier
{
    /// <summary>Call inside the transaction, before SaveChanges, on the request's UserDbContext; marks word coverage dirty.</summary>
    Task MarkPending(string userId, CardType type);

    /// <summary>Call after the commit; every kanji change drops the kanji-card cache, since creating or deleting a card changes the tracked set.</summary>
    Task Committed(string userId, CardType type);
}

public class CardChangeNotifier(
    UserDbContext userContext,
    IStudySessionService sessionService,
    IKanjiKnowledgeService kanjiKnowledge) : ICardChangeNotifier
{
    public Task MarkPending(string userId, CardType type) => type switch
    {
        CardType.Word => CoverageDirtyHelper.MarkCoverageDirty(userContext, userId),
        CardType.Kanji => Task.CompletedTask,
        _ => throw new ArgumentOutOfRangeException(nameof(type), type, "Unknown card type.")
    };

    public async Task Committed(string userId, CardType type)
    {
        await sessionService.BumpStudyOverviewVersion(userId);
        switch (type)
        {
            case CardType.Word:
                break;
            case CardType.Kanji:
                kanjiKnowledge.Invalidate(userId);
                break;
            default:
                throw new ArgumentOutOfRangeException(nameof(type), type, "Unknown card type.");
        }
    }
}
