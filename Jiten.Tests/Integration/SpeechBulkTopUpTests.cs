using FluentAssertions;
using Jiten.Api.Jobs;
using Jiten.Api.Services;
using Jiten.Api.Services.Worker;
using Jiten.Core;
using Jiten.Core.Data.JMDict;
using Jiten.Core.Data.Speech;
using Jiten.Parser.Tests.Integration.Infrastructure;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;

namespace Jiten.Parser.Tests.Integration;

public class SpeechBulkTopUpTests(JitenWebApplicationFactory factory)
    : IClassFixture<JitenWebApplicationFactory>, IAsyncLifetime
{
    private const int FirstWordId = 9_500_001;

    /// <summary>Kanji, reading and global rank of the kanji form; rank 0 is unranked.</summary>
    private static readonly (string Kanji, string Kana, int Rank)[] Words =
    [
        ("山", "やま", 1), ("川", "かわ", 2), ("空", "そら", 3), ("海", "うみ", 4), ("花", "はな", 5), ("雨", "あめ", 6), ("雪", "ゆき", 0)
    ];

    private const int MountainKanaRank = 7;

    private readonly HttpClient _client = factory.CreateClient();

    private IWorkerJobQueue Queue => factory.Services.GetRequiredService<IWorkerJobQueue>();

    public async Task InitializeAsync()
    {
        using var scope = factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<JitenDbContext>();

        if (!await db.JMDictWords.AnyAsync(w => w.WordId == FirstWordId))
        {
            for (var i = 0; i < Words.Length; i++)
            {
                var (kanji, kana, rank) = Words[i];
                var wordId = FirstWordId + i;
                db.JMDictWords.Add(new JmDictWord { WordId = wordId, PartsOfSpeech = ["n"] });
                db.WordForms.Add(new JmDictWordForm
                {
                    WordId = wordId, ReadingIndex = 0, Text = kanji, RubyText = $"{kanji}[{kana}]", FormType = JmDictFormType.KanjiForm
                });
                db.WordForms.Add(new JmDictWordForm { WordId = wordId, ReadingIndex = 1, Text = kana, RubyText = kana, FormType = JmDictFormType.KanaForm });
                db.Lookups.Add(new JmDictLookup { WordId = wordId, LookupKey = kanji });
                db.WordFormFrequencies.Add(new JmDictWordFormFrequency { WordId = wordId, ReadingIndex = 0, FrequencyRank = rank });
            }

            db.WordFormFrequencies.Add(new JmDictWordFormFrequency { WordId = FirstWordId, ReadingIndex = 1, FrequencyRank = MountainKanaRank });
        }

        foreach (var voice in new[]
                 {
                     Voice("bk1", sortOrder: 2), Voice("bk2", tier: SpeechVoiceTier.Plus, sortOrder: 1), Voice("bk3"), Voice("bk4", enabled: false),
                     Voice("bk5", words: false), Voice("hf1"), Voice("pb1"), Voice("pb2")
                 })
        {
            if (!await db.SpeechVoices.AnyAsync(v => v.Id == voice.Id)) db.SpeechVoices.Add(voice);
        }

        await db.SaveChangesAsync();
        scope.ServiceProvider.GetRequiredService<SpeechVoiceCatalog>().Invalidate();
    }

    public Task DisposeAsync() => Task.CompletedTask;

    private static SpeechVoice Voice(string id, SpeechVoiceTier tier = SpeechVoiceTier.Free, bool enabled = true, bool words = true, int sortOrder = 0) =>
        TestSpeechVoices.Create(id, tier, enabled, words, sortOrder);

    private async Task RunJobAsync(int target)
    {
        using var scope = factory.Services.CreateScope();
        var job = ActivatorUtilities.CreateInstance<SpeechBulkTopUpJob>(scope.ServiceProvider,
            Options.Create(new WorkerOptions { BulkQueueTarget = target, BulkTopWords = 100 }));
        await job.Run();
    }

    private async Task<string> WordHashAsync(int index)
    {
        var facts = await factory.Services.GetRequiredService<ITtsService>().GetWordSpeechFactsAsync(FirstWordId + index, 0, CancellationToken.None);
        return WorkerSpeechService.WordHash(facts);
    }

    private async Task<List<string>> LeaseAllHashesAsync(string voice)
    {
        var hashes = new List<string>();
        for (var jobs = await Queue.LeaseAsync("test", [voice], 4); jobs.Count > 0; jobs = await Queue.LeaseAsync("test", [voice], 4))
            hashes.AddRange(jobs.Select(j => j.Id[(j.Id.LastIndexOf('.') + 1)..]));
        return hashes;
    }

    [Fact]
    public async Task TopUp_QueuesTheMostFrequentMissingWordsForLiveWordVoicesOnly()
    {
        foreach (var voice in new[] { "bk1", "bk2", "bk4", "bk5", "female" })
            await Queue.RecordPollAsync([voice]);

        using (var scope = factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<JitenDbContext>();
            db.SpeechClips.Add(new SpeechClip
            {
                VoiceId = "bk1", Kind = SpeechClipKind.Word, Hash = await WordHashAsync(1), RecipeVersion = "r1", WorkerId = "w",
                CreatedAt = DateTime.UtcNow, ByteSize = 1
            });
            await db.SaveChangesAsync();
        }

        await RunJobAsync(target: 4);

        var expectedFree = new[] { 0, 2, 3, 4 };
        var expectedPlus = new[] { 0, 1, 2, 3 };
        (await Queue.GetQueuedCountAsync("bk1", WorkerJobClass.Bulk)).Should().Be(4);
        (await LeaseAllHashesAsync("bk1")).Should().Equal(await Task.WhenAll(expectedFree.Select(WordHashAsync)), "bulk jobs lease in rank order");
        (await LeaseAllHashesAsync("bk2")).Should().Equal(await Task.WhenAll(expectedPlus.Select(WordHashAsync)));

        foreach (var voice in new[] { "bk3", "bk4", "bk5", "female" })
            (await Queue.GetQueuedCountAsync(voice, WorkerJobClass.Bulk)).Should().Be(0, voice);
    }

    [Fact]
    public async Task TopUp_LeavesAQueueThatIsAtLeastHalfFull()
    {
        await Queue.RecordPollAsync(["hf1"]);
        foreach (var id in new[] { "hf1.w.a", "hf1.w.b" })
            await Queue.EnqueueAsync(new WorkerJobSpec(id, WorkerJobKinds.SpeechWord, "hf1", "{}"), WorkerJobClass.Bulk, null);

        await RunJobAsync(target: 4);
        (await Queue.GetQueuedCountAsync("hf1", WorkerJobClass.Bulk)).Should().Be(2);

        await Queue.LeaseAsync("test", ["hf1"], 1);
        await RunJobAsync(target: 4);
        (await Queue.GetQueuedCountAsync("hf1", WorkerJobClass.Bulk)).Should().Be(4);
    }

    [Fact]
    public async Task TopUp_UsesTheSameJobAsPlaybackAndCollapsesFormsThatSoundTheSame()
    {
        var play = new HttpRequestMessage(HttpMethod.Get, $"/api/tts/word/{FirstWordId}/1?voice=pb1").WithUser(TestUsers.UserA);
        (await _client.SendAsync(play)).Headers.GetValues("X-Tts-Fallback").Should().Equal("1");
        var playbackJob = (await Queue.LeaseAsync("test", ["pb1"], 1)).Single().Id;

        await Queue.RecordPollAsync(["pb2"]);
        await RunJobAsync(target: 20);
        var bulkHashes = await LeaseAllHashesAsync("pb2");

        bulkHashes.Should().OnlyHaveUniqueItems().And.HaveCount(6);
        bulkHashes.Should().Contain(playbackJob[(playbackJob.LastIndexOf('.') + 1)..]);
        bulkHashes.Should().NotContain(await WordHashAsync(6));
    }
}
