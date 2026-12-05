namespace Jiten.Api.Services.Worker;

public interface IWorkerJobHandler
{
    string Capability { get; }

    /// <summary>Queue lanes a worker with this capability leases from; <paramref name="voices"/> is what the worker advertised.</summary>
    IEnumerable<string> Lanes(IReadOnlyCollection<string> voices);

    bool Owns(string jobId);

    int MaxResultBytes { get; }

    /// <summary>The body may be one byte over <see cref="MaxResultBytes"/>, so an oversized result can be told apart and refused.</summary>
    Task<(ResultAcceptance Acceptance, string? Error)> AcceptResultAsync(string jobId, string workerId, byte[] body, string? recipeVersion,
                                                                        CancellationToken ct);

    /// <summary>Null when the job is not this worker's or has no inputs; an empty array when the input no longer exists.</summary>
    Task<byte[]?> ReadInputAsync(string jobId, string workerId, int index, CancellationToken ct);

    /// <summary>Called on every instance once the queue has dropped the job as failed; must be safe to run more than once.</summary>
    Task OnJobFailedAsync(string jobId, CancellationToken ct);
}
