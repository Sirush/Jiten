using Hangfire;
using Jiten.Api.Services.Transcription;

namespace Jiten.Api.Jobs;

public class TranscriptionSweepJob(TranscriptionService transcriptions, ILogger<TranscriptionSweepJob> logger)
{
    [Queue("default")]
    [AutomaticRetry(Attempts = 0)]
    [DisableConcurrentExecution(timeoutInSeconds: 0)]
    public async Task Run()
    {
        var handled = await transcriptions.SweepAsync(CancellationToken.None);
        if (handled > 0) logger.LogInformation("Transcription sweep settled {Handled} rows", handled);
    }
}
