using Jiten.Core;
using Jiten.Core.Data.FSRS;
using Microsoft.EntityFrameworkCore;

namespace Jiten.Api.Services;

/// <summary>Seeds from the scheduled load of one card type, since each type has its own daily limits; aggregated per local day in SQL.</summary>
public static class FsrsLoadBalancerSeeder
{
    public static async Task<DictionaryFsrsLoadBalancer> SeedAsync(UserDbContext userContext, string userId, double offsetHours, CardType cardType)
    {
        var now = DateTime.UtcNow;
        var typedCards = userContext.CardsOfType(cardType);
        var loadByDay = await typedCards
                                         .AsNoTracking()
                                         .Where(c => c.UserId == userId
                                                     && c.Due > now
                                                     && c.Due < DateTime.MaxValue
                                                     && (c.State == FsrsState.Review
                                                         || c.State == FsrsState.Relearning
                                                         || c.State == FsrsState.Learning))
                                         .GroupBy(c => c.Due.AddHours(offsetHours).Date)
                                         .Select(g => new { Day = g.Key, Count = g.Count() })
                                         .ToListAsync();

        return new DictionaryFsrsLoadBalancer(
            loadByDay.Select(x => KeyValuePair.Create(DateOnly.FromDateTime(x.Day), x.Count)), offsetHours);
    }
}
