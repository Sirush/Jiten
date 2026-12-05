using Hangfire;
using Jiten.Api.Services;
using Jiten.Api.Services.Worker;

namespace Jiten.Api.Jobs;

/// <summary>Covers voices with no live worker too: once generated, samples play from the clip index.</summary>
public class SpeechSampleJob(
    SpeechVoiceCatalog voiceCatalog,
    WorkerSpeechService workerSpeech,
    ITtsService ttsService,
    ILogger<SpeechSampleJob> logger)
{
    private static readonly WorkerRequester SampleRequester = new("voice-samples", RequesterTier.Plus);

    [Queue("default")]
    [AutomaticRetry(Attempts = 0)]
    [DisableConcurrentExecution(timeoutInSeconds: 60)]
    public async Task Run()
    {
        var voices = await voiceCatalog.GetEnabledAsync();
        var wordFacts = await ttsService.GetWordSpeechFactsAsync(TtsSamples.Words, CancellationToken.None);

        var jobs = new List<SpeechJobRequest>();
        foreach (var voice in voices)
        {
            if (voice.SupportsWords)
                jobs.AddRange(TtsSamples.Words.Where(wordFacts.ContainsKey).Select(word => WorkerSpeechService.ForWord(voice.Id, wordFacts[word])));
            if (voice.SupportsSentences)
                jobs.AddRange(TtsSamples.Sentences.Select(sentence => WorkerSpeechService.ForSentence(voice.Id, sentence)));
        }

        if (jobs.Count == 0) return;

        var statuses = await workerSpeech.PrewarmAsync(jobs, SampleRequester, bypassCap: true, CancellationToken.None);
        var queued = statuses.Count(status => status == PrewarmStatus.Queued);
        if (queued > 0) logger.LogInformation("Queued {Queued} voice sample clips", queued);
    }
}
