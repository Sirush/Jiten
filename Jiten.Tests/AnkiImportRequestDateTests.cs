using System.Text.Json;
using FluentAssertions;
using Jiten.Api.Dtos.Requests;

namespace Jiten.Parser.Tests;

public class AnkiImportRequestDateTests
{
    private static readonly JsonSerializerOptions Web = new(JsonSerializerDefaults.Web);

    [Fact]
    public void OffsetDates_AreNormalisedToUtc()
    {
        const string json = """
            {"cards":[{"card":{"word":"猫","due":"2026-12-06T12:00:00+03:00","lastReview":"2026-12-05T09:00:00+03:00"},
                       "reviewLogs":[{"rating":3,"reviewDateTime":"2026-12-05T09:00:00+03:00"}]}]}
            """;

        var wrapper = JsonSerializer.Deserialize<AnkiImportRequest>(json, Web)!.Cards.Single();

        wrapper.Card.Due.Should().Be(new DateTime(2026, 12, 6, 9, 0, 0, DateTimeKind.Utc));
        wrapper.Card.Due.Kind.Should().Be(DateTimeKind.Utc);
        wrapper.Card.LastReview.Should().Be(new DateTime(2026, 12, 5, 6, 0, 0, DateTimeKind.Utc));
        wrapper.Card.LastReview!.Value.Kind.Should().Be(DateTimeKind.Utc);
        wrapper.ReviewLogs.Single().ReviewDateTime.Kind.Should().Be(DateTimeKind.Utc);
        wrapper.ReviewLogs.Single().ReviewDateTime.Should().Be(new DateTime(2026, 12, 5, 6, 0, 0, DateTimeKind.Utc));
    }

    [Fact]
    public void DatesWithoutOffset_AreTreatedAsUtc()
    {
        const string json = """{"cards":[{"card":{"word":"猫","due":"2026-12-06T12:00:00","lastReview":"2026-12-05T09:00:00Z"}}]}""";

        var card = JsonSerializer.Deserialize<AnkiImportRequest>(json, Web)!.Cards.Single().Card;

        card.Due.Should().Be(new DateTime(2026, 12, 6, 12, 0, 0, DateTimeKind.Utc));
        card.Due.Kind.Should().Be(DateTimeKind.Utc);
        card.LastReview!.Value.Kind.Should().Be(DateTimeKind.Utc);
    }
}
