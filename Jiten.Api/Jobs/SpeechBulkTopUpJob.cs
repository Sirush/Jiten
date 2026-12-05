using Hangfire;
using Jiten.Api.Services;
using Jiten.Api.Services.Worker;
using Jiten.Core;
using Jiten.Core.Data.Speech;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.Options;

namespace Jiten.Api.Jobs;

public class SpeechBulkTopUpJob(
    SpeechVoiceCatalog voiceCatalog,
    IWorkerJobQueue queue,
    ITtsService ttsService,
    IServiceScopeFactory scopeFactory,
    IMemoryCache cache,
    IOptions<WorkerOptions> options,
    ILogger<SpeechBulkTopUpJob> logger)
{
    public const string TopWordsCacheKey = "speech-bulk:top-words";
    private static readonly TimeSpan TopWordsLifetime = TimeSpan.FromHours(1);

    private readonly WorkerOptions _options = options.Value;

    [Queue("default")]
    [AutomaticRetry(Attempts = 0)]
    [DisableConcurrentExecution(timeoutInSeconds: 60)]
    public async Task Run()
    {
        var voices = (await voiceCatalog.GetEnabledAsync())
                     .Where(v => v.SupportsWords)
                     .OrderBy(v => v.Tier).ThenBy(v => v.SortOrder).ThenBy(v => v.Id, StringComparer.Ordinal)
                     .ToList();

        IReadOnlyList<TopWord>? topWords = null;
        foreach (var voice in voices)
        {
            if (!await queue.IsVoiceLiveAsync(voice.Id)) continue;

            var queued = await queue.GetQueuedCountAsync(voice.Id, WorkerJobClass.Bulk);
            if (queued * 2 >= _options.BulkQueueTarget) continue;

            topWords ??= await GetTopWordsAsync();
            var created = await TopUpVoiceAsync(voice.Id, topWords, _options.BulkQueueTarget - queued);
            if (created > 0)
                logger.LogInformation("Bulk speech top-up queued {Created} words for {Voice} ({Queued} already queued)", created, voice.Id, queued);
        }
    }

    private async Task<int> TopUpVoiceAsync(string voice, IReadOnlyList<TopWord> topWords, long wanted)
    {
        HashSet<string> present;
        using (var scope = scopeFactory.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<JitenDbContext>();
            var hashes = topWords.Select(w => w.Hash).ToList();
            present = (await db.SpeechClips.AsNoTracking()
                               .Where(c => c.VoiceId == voice && c.Kind == SpeechClipKind.Word && hashes.Contains(c.Hash))
                               .Select(c => c.Hash)
                               .ToListAsync())
                      .ToHashSet(StringComparer.Ordinal);
        }

        var created = 0;
        var position = 0L;
        foreach (var word in topWords)
        {
            if (created >= wanted) break;
            if (present.Contains(word.Hash)) continue;

            var job = WorkerSpeechService.ForWord(voice, word.Facts);
            if (await queue.EnqueueAsync(job.ToSpec(), WorkerJobClass.Bulk, null, scoreOffsetMs: position++) == EnqueueOutcome.Created)
                created++;
        }

        return created;
    }

    /// <summary>Global form ranks, the same forms word audio is requested with; forms that speak identically collapse to their best rank.</summary>
    private async Task<IReadOnlyList<TopWord>> GetTopWordsAsync()
    {
        if (cache.TryGetValue(TopWordsCacheKey, out IReadOnlyList<TopWord>? cached) && cached != null) return cached;

        List<(int WordId, int ReadingIndex)> forms;
        using (var scope = scopeFactory.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<JitenDbContext>();
            var rows = await db.WordFormFrequencies.AsNoTracking()
                               .Where(f => f.FrequencyRank > 0)
                               .OrderBy(f => f.FrequencyRank).ThenBy(f => f.WordId).ThenBy(f => f.ReadingIndex)
                               .Take(_options.BulkTopWords)
                               .Select(f => new { f.WordId, f.ReadingIndex })
                               .ToListAsync();
            forms = rows.Select(r => (r.WordId, (int)r.ReadingIndex)).ToList();
        }

        var facts = await ttsService.GetWordSpeechFactsAsync(forms, CancellationToken.None);
        var seen = new HashSet<string>(StringComparer.Ordinal);
        var topWords = new List<TopWord>(forms.Count);
        foreach (var form in forms)
        {
            if (!facts.TryGetValue(form, out var wordFacts)) continue;
            var hash = WorkerSpeechService.WordHash(wordFacts);
            if (seen.Add(hash)) topWords.Add(new TopWord(hash, wordFacts));
        }

        cache.Set(TopWordsCacheKey, (IReadOnlyList<TopWord>)topWords, TopWordsLifetime);
        return topWords;
    }

    private sealed record TopWord(string Hash, WordSpeechFacts Facts);
}
