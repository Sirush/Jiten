using Hangfire;
using Jiten.Api.Services.UserVoices;

namespace Jiten.Api.Jobs;

/// <summary>Removes the recordings and clips of a deleted voice; a failed run throws so that it is retried until the files are gone.</summary>
public class UserVoiceFileDeletionJob(UserVoiceService voices, ILogger<UserVoiceFileDeletionJob> logger)
{
    [Queue("default")]
    [AutomaticRetry(Attempts = 10)]
    public async Task Run(int key)
    {
        if (!await voices.DeleteFilesOfDeletedVoiceAsync(key, CancellationToken.None))
            logger.LogWarning("User voice {Key} is not marked deleted; its files were left in place", key);
    }
}
