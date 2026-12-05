using FluentAssertions;
using Jiten.Core;
using Jiten.Core.Data;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Xunit;

namespace Jiten.Tests;

public class ParentDeckWordOrderTests : IDisposable
{
    private readonly SqliteConnection _connection;
    private readonly JitenDbContext _context;

    public ParentDeckWordOrderTests()
    {
        _connection = new SqliteConnection("DataSource=:memory:");
        _connection.Open();
        _context = new JitenDbContext(new DbContextOptionsBuilder<JitenDbContext>().UseSqlite(_connection).Options);
        _context.Database.EnsureCreated();
    }

    public void Dispose()
    {
        _context.Dispose();
        _connection.Dispose();
    }

    private static Deck Child(int order, params (long Id, int WordId)[] words) => new()
    {
        DeckOrder = order,
        DeckWords = words.Select(w => new DeckWord { DeckWordId = w.Id, WordId = w.WordId, Occurrences = 1 }).ToList()
    };

    private async Task<Deck> AggregateAsync(params Deck[] children)
    {
        var parent = new Deck { DeckId = 1, Children = children.ToList() };
        await parent.AddChildDeckWords(_context);
        return parent;
    }

    [Fact]
    public async Task Stored_words_loaded_out_of_order_follow_their_row_ids_within_each_subdeck()
    {
        var parent = await AggregateAsync(Child(2, (6, 50), (4, 20), (5, 40)), Child(1, (12, 30), (10, 10), (11, 20)));

        parent.DeckWords.Select(w => w.WordId).Should().Equal(10, 20, 30, 40, 50);
        parent.DeckWords.Single(w => w.WordId == 20).Occurrences.Should().Be(2);
    }

    [Fact]
    public async Task Freshly_parsed_words_without_row_ids_keep_parse_order()
    {
        var parent = await AggregateAsync(Child(1, (0, 30), (0, 10), (0, 20)));

        parent.DeckWords.Select(w => w.WordId).Should().Equal(30, 10, 20);
    }
}
