using FluentAssertions;
using Jiten.Api.Helpers;
using Jiten.Core;
using Microsoft.EntityFrameworkCore;

namespace Jiten.Tests;

public class VocabularyStoryOrderQueryTests
{
    /// <summary>A bare ORDER BY "DeckWordId" lets Postgres walk PK_DeckWords for a small LIMIT, a full-table scan for most decks.</summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void StoryOrder_SortsOnAnExpression_NotTheBarePrimaryKey(bool ascending)
    {
        var options = new DbContextOptionsBuilder<JitenDbContext>()
                      .UseNpgsql("Host=localhost;Database=translation_check_only")
                      .Options;
        using var context = new JitenDbContext(options);

        var sql = VocabularyFilterHelper.OrderByStoryPosition(context.DeckWords.AsNoTracking().Where(dw => dw.DeckId == 1), ascending)
                                        .Skip(0).Take(2)
                                        .ToQueryString();

        sql.Should().Contain("ORDER BY d.\"DeckWordId\" + 0" + (ascending ? "" : " DESC"));
    }
}
