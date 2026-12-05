using System.Net;
using FluentAssertions;
using Jiten.Api.Jobs;
using Jiten.Api.Services;
using Jiten.Api.Services.Worker;
using Jiten.Core;
using Jiten.Core.Data.Speech;
using Jiten.Parser.Tests.Integration.Infrastructure;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace Jiten.Parser.Tests.Integration;

public class TtsSampleTests(JitenWebApplicationFactory factory) : IClassFixture<JitenWebApplicationFactory>
{
    private readonly HttpClient _client = factory.CreateClient();

    [Theory]
    [InlineData(-1)]
    [InlineData(99)]
    public async Task Sample_OutsideTheList_Returns404(int index)
    {
        (await _client.GetAsync($"/api/tts/sample/sentence/{index}?voice=female")).StatusCode.Should().Be(HttpStatusCode.NotFound);
        (await _client.GetAsync($"/api/tts/sample/word/{index}?voice=female")).StatusCode.Should().Be(HttpStatusCode.NotFound);
    }

    [Fact]
    public void SampleSentences_FitTheSentenceLengthLimit()
    {
        TtsSamples.Sentences.Should().NotBeEmpty();
        foreach (var sentence in TtsSamples.Sentences)
            sentence.Length.Should().BeLessThanOrEqualTo(200);
    }

    [Fact]
    public async Task SampleJob_QueuesEnabledVoicesWithoutALiveWorker()
    {
        using var scope = factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<JitenDbContext>();
        foreach (var (id, enabled) in new[] { ("smp1", true), ("smp2", false) })
        {
            if (await db.SpeechVoices.AnyAsync(v => v.Id == id)) continue;
            db.SpeechVoices.Add(new SpeechVoice
            {
                Id = id, Label = id, Gender = SpeechVoiceGender.Female, SupportsWords = true, SupportsSentences = true,
                Tier = SpeechVoiceTier.Plus, LegacyFallbackVoice = "female", Enabled = enabled, SortOrder = 1
            });
        }

        await db.SaveChangesAsync();
        scope.ServiceProvider.GetRequiredService<SpeechVoiceCatalog>().Invalidate();

        await ActivatorUtilities.CreateInstance<SpeechSampleJob>(scope.ServiceProvider).Run();

        var queue = scope.ServiceProvider.GetRequiredService<IWorkerJobQueue>();
        foreach (var sentence in TtsSamples.Sentences)
        {
            (await queue.GetStateAsync(WorkerSpeechService.ForSentence("smp1", sentence).JobId)).Should().NotBe(WorkerJobState.None);
            (await queue.GetStateAsync(WorkerSpeechService.ForSentence("smp2", sentence).JobId)).Should().Be(WorkerJobState.None);
        }
    }
}
