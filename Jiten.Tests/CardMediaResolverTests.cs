using FluentAssertions;
using Jiten.Api.Services;
using Jiten.Core.Data.JMDict;
using Jiten.Core.Data.User;

namespace Jiten.Parser.Tests;

public class CardMediaResolverTests
{
    private static UserCardMedia Media(int wordId, byte ri, CardMediaKind kind, DateTime? created = null) => new()
    {
        Id = ri + (int)kind * 100,
        UserId = "u",
        WordId = wordId,
        ReadingIndex = ri,
        Kind = kind,
        StoragePath = $"card-media/u/{wordId}_{ri}_{kind.ToString().ToLowerInvariant()}",
        ContentType = kind == CardMediaKind.Image ? "image/png" : "audio/mpeg",
        FileSizeBytes = 100,
        CreatedAt = created ?? DateTime.UtcNow
    };

    private static JmDictWordForm Kanji(short ri, string text) =>
        new() { WordId = 1, ReadingIndex = ri, Text = text, FormType = JmDictFormType.KanjiForm };

    private static JmDictWordForm Kana(short ri, string text, bool obsolete = false, bool searchOnly = false) =>
        new() { WordId = 1, ReadingIndex = ri, Text = text, FormType = JmDictFormType.KanaForm, IsObsolete = obsolete, IsSearchOnly = searchOnly };

    private static readonly Dictionary<short, string> Throat = CardMediaResolver.Pronunciations(
        [Kanji(0, "喉"), Kana(3, "のど"), Kana(4, "のんど", obsolete: true), Kana(7, "ノド", searchOnly: true)]);

    private static readonly Dictionary<short, string> Tomorrow = CardMediaResolver.Pronunciations(
        [Kanji(0, "明日"), Kana(1, "あした"), Kana(2, "あす"), Kana(3, "アシタ")]);

    [Fact]
    public void ExactImage_Wins_NotInherited()
    {
        var media = new[] { Media(1, 0, CardMediaKind.Image) };
        var (image, audio) = CardMediaResolver.Resolve(0, media, Throat);

        image.Should().NotBeNull();
        image!.Inherited.Should().BeFalse();
        image.SourceReadingIndex.Should().Be(0);
        audio.Should().BeNull();
    }

    [Fact]
    public void MissingImage_InheritsMostRecentSibling()
    {
        var media = new[]
        {
            Media(1, 0, CardMediaKind.Image, new DateTime(2026, 1, 1)),
            Media(1, 2, CardMediaKind.Image, new DateTime(2026, 6, 1))
        };
        var (image, _) = CardMediaResolver.Resolve(5, media, Tomorrow);

        image.Should().NotBeNull();
        image!.Inherited.Should().BeTrue();
        image.SourceReadingIndex.Should().Be(2); // most recent
    }

    [Theory]
    [InlineData(3, 0, true)]
    [InlineData(0, 3, true)]
    [InlineData(3, 7, true)]
    [InlineData(0, 7, true)]
    [InlineData(3, 4, false)]
    [InlineData(4, 0, false)]
    public void Audio_IgnoresObsoleteAndSearchOnlyReadings_WhenSharing(byte source, byte requested, bool shared)
    {
        var (_, audio) = CardMediaResolver.Resolve(requested, [Media(1, source, CardMediaKind.Audio)], Throat);

        (audio != null).Should().Be(shared);
        if (shared)
        {
            audio!.Inherited.Should().BeTrue();
            audio.SourceReadingIndex.Should().Be(source);
        }
    }

    [Theory]
    [InlineData(0, 1, false)]
    [InlineData(1, 0, false)]
    [InlineData(1, 2, false)]
    [InlineData(1, 3, true)]
    public void Audio_WithSeveralReadings_SharesOnlyBetweenIdenticalKana(byte source, byte requested, bool shared)
    {
        var (_, audio) = CardMediaResolver.Resolve(requested, [Media(1, source, CardMediaKind.Audio)], Tomorrow);

        (audio != null).Should().Be(shared);
    }

    [Fact]
    public void Audio_SkipsNewerSiblingWithAnotherPronunciation()
    {
        var media = new[]
        {
            Media(1, 3, CardMediaKind.Audio, new DateTime(2026, 1, 1)),
            Media(1, 4, CardMediaKind.Audio, new DateTime(2026, 6, 1))
        };
        var (_, audio) = CardMediaResolver.Resolve(0, media, Throat);

        audio!.SourceReadingIndex.Should().Be(3);
    }

    [Fact]
    public void ExactAudio_Wins_EvenWithMultipleKanaReadings()
    {
        var media = new[] { Media(1, 1, CardMediaKind.Audio) };
        var (_, audio) = CardMediaResolver.Resolve(1, media, Tomorrow);

        audio.Should().NotBeNull();
        audio!.Inherited.Should().BeFalse();
    }
}
