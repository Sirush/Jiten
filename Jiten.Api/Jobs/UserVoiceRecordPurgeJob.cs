using Hangfire;
using Jiten.Api.Services.UserVoices;

namespace Jiten.Api.Jobs;

/// <summary>Removes the record kept of a deleted voice once the period promised in the privacy policy has passed.</summary>
public class UserVoiceRecordPurgeJob(UserVoiceService voices, ILogger<UserVoiceRecordPurgeJob> logger)
{
    [Queue("default")]
    [AutomaticRetry(Attempts = 0)]
    public async Task Run()
    {
        var removed = await voices.PurgeExpiredRecordsAsync(CancellationToken.None);
        if (removed > 0) logger.LogInformation("Removed {Removed} expired records of deleted user voices", removed);
    }
}
