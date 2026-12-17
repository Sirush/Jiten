using FluentAssertions;
using Jiten.Api.Services;
using Jiten.Core;
using Jiten.Core.Data.Authentication;
using Jiten.Core.Data.FSRS;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Xunit;

namespace Jiten.Tests;

public class LoadBalancerSeederTests : IDisposable
{
    private const string UserId = "user-1";
    private readonly SqliteConnection _connection;
    private readonly UserDbContext _context;

    public LoadBalancerSeederTests()
    {
        _connection = new SqliteConnection("DataSource=:memory:");
        _connection.Open();
        var options = new DbContextOptionsBuilder<UserDbContext>().UseSqlite(_connection).Options;
        _context = new UserDbContext(options);
        _context.Database.EnsureCreated();
        _context.Users.Add(new User
        {
            Id = UserId,
            UserName = "tester",
            Email = "tester@example.com",
            CreatedAt = DateTime.UtcNow,
            UpdatedAt = DateTime.UtcNow
        });
        _context.SaveChanges();
    }

    public void Dispose()
    {
        _context.Dispose();
        _connection.Dispose();
    }

    [Fact]
    public async Task Seeder_GroupsScheduledLoadOnTheUsersLocalDay()
    {
        // Two cards at 20:00 UTC on the same date: local day D+1 for a UTC+9 user, day D in UTC.
        var due = DateTime.UtcNow.Date.AddDays(10).AddHours(20);
        _context.FsrsCards.Add(new FsrsCard(UserId, 1, 0, state: FsrsState.Review, stability: 20, due: due));
        _context.FsrsCards.Add(new FsrsCard(UserId, 2, 0, state: FsrsState.Review, stability: 20, due: due));
        await _context.SaveChangesAsync();

        var balancer = await FsrsLoadBalancerSeeder.SeedAsync(_context, UserId, offsetHours: 9, CardType.Word);

        balancer.GetLoad(due.AddHours(7)).Should().Be(2, "03:00 UTC the next day is the same local day");
        balancer.GetLoad(due.AddHours(-10)).Should().Be(0, "10:00 UTC the same day is the previous local day");
    }
}
