using System.Security.Claims;
using System.Threading.RateLimiting;
using Jiten.Api.Services.Worker;
using Jiten.Api.Telemetry;
using Microsoft.AspNetCore.RateLimiting;
using Microsoft.Extensions.Options;

namespace Jiten.Api.Services.Transcription;

public static class TranscriptionRateLimits
{
    public const string Part = "transcription-part";
    public const string Segment = "transcription-segment";
    public const string Poll = "transcription-poll";
}

public static class TranscriptionServiceCollectionExtensions
{
    /// <summary>The per-minute limits are read from the options once, when the rate limiter is built.</summary>
    public static IServiceCollection AddTranscription(this IServiceCollection services, IConfiguration configuration)
    {
        services.Configure<TranscriptionOptions>(configuration.GetSection("Transcription"));
        services.AddScoped<TranscriptionVocabularyBuilder>();
        services.AddScoped<TranscriptionService>();
        services.AddSingleton<IWorkerJobHandler, TranscriptionJobHandler>();

        services.AddOptions<RateLimiterOptions>().Configure<IOptions<TranscriptionOptions>>((limiter, transcription) =>
        {
            var options = transcription.Value;
            AddPerMinutePolicy(limiter, TranscriptionRateLimits.Part, options.PartUploadsPerMinute);
            AddPerMinutePolicy(limiter, TranscriptionRateLimits.Segment, options.SegmentUploadsPerMinute);
            AddPerMinutePolicy(limiter, TranscriptionRateLimits.Poll, options.PollsPerMinute);
        });
        return services;
    }

    private static void AddPerMinutePolicy(RateLimiterOptions limiter, string name, int perMinute) =>
        limiter.AddPolicy(name, context =>
        {
            var userId = context.User.FindFirst(ClaimTypes.NameIdentifier)?.Value;
            return RateLimitPartition.GetSlidingWindowLimiter(userId != null ? $"user:{userId}" : $"ip:{ClientIp.Resolve(context)}",
                _ => new SlidingWindowRateLimiterOptions
                {
                    PermitLimit = perMinute, Window = TimeSpan.FromSeconds(60), SegmentsPerWindow = 6,
                    QueueProcessingOrder = QueueProcessingOrder.OldestFirst, QueueLimit = 0, AutoReplenishment = true
                });
        });
}
