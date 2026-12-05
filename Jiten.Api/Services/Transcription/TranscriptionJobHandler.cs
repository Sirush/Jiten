using Jiten.Api.Services.Worker;
using Microsoft.Extensions.Options;

namespace Jiten.Api.Services.Transcription;

public sealed class TranscriptionJobHandler(IServiceScopeFactory scopes, IOptions<TranscriptionOptions> options) : IWorkerJobHandler
{
    public string Capability => WorkerJobKinds.TranscribeCapability;

    public IEnumerable<string> Lanes(IReadOnlyCollection<string> voices) => [WorkerJobKinds.TranscribeLane];

    public bool Owns(string jobId) => TranscriptionService.TryParseJobId(jobId, out _);

    public int MaxResultBytes => options.Value.MaxResultBytes;

    public Task<(ResultAcceptance Acceptance, string? Error)> AcceptResultAsync(string jobId, string workerId, byte[] body, string? recipeVersion,
                                                                               CancellationToken ct) =>
        WithServiceAsync(s => s.AcceptResultAsync(jobId, workerId, body, recipeVersion, ct));

    public Task<byte[]?> ReadInputAsync(string jobId, string workerId, int index, CancellationToken ct) =>
        WithServiceAsync(s => s.ReadInputAsync(jobId, workerId, index, ct));

    public Task OnJobFailedAsync(string jobId, CancellationToken ct) => WithServiceAsync(async s =>
    {
        await s.OnJobFailedAsync(jobId, ct);
        return true;
    });

    private async Task<T> WithServiceAsync<T>(Func<TranscriptionService, Task<T>> action)
    {
        await using var scope = scopes.CreateAsyncScope();
        return await action(scope.ServiceProvider.GetRequiredService<TranscriptionService>());
    }
}
