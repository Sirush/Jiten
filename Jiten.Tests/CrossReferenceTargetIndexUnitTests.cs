using FluentAssertions;
using Jiten.Api.Helpers;
using Jiten.Core.Data.JMDict;
using Xunit;

namespace Jiten.Tests;

public class CrossReferenceTargetIndexUnitTests
{
    [Fact]
    public void Resolver_PrefersActiveNonSearchOnlyForms_AndFallsBackToZero()
    {
        var forms = new Dictionary<(int, short), JmDictWordForm>
        {
            [(1, 0)] = new() { WordId = 1, ReadingIndex = 0, Text = "甲" },
            [(1, 1)] = new() { WordId = 1, ReadingIndex = 1, Text = "こう", IsSearchOnly = true },
            [(1, 2)] = new() { WordId = 1, ReadingIndex = 2, Text = "こう" },
            [(2, 3)] = new() { WordId = 2, ReadingIndex = 3, Text = "こう" }
        };

        ApiExtensions.ResolveTargetReadingIndex(new JmDictCrossReference { TargetWordId = 1, TargetReading = "こう" }, forms)
                     .Should().Be(2);
        ApiExtensions.ResolveTargetReadingIndex(new JmDictCrossReference { TargetWordId = 1, TargetKanji = "甲", TargetReading = "こう" }, forms)
                     .Should().Be(0);
        ApiExtensions.ResolveTargetReadingIndex(new JmDictCrossReference { TargetWordId = 1 }, forms).Should().Be(0);
        ApiExtensions.ResolveTargetReadingIndex(new JmDictCrossReference { TargetWordId = 1, TargetReading = "こう" }, null)
                     .Should().Be(0);
        ApiExtensions.ResolveTargetReadingIndex(new JmDictCrossReference { TargetWordId = null, TargetReading = "こう" }, forms)
                     .Should().Be(0);
    }
}
