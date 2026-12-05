namespace Jiten.Api.Services.Worker;

/// <summary>Finds the handler for a job and relays every failed job to it; built once, it listens for failures from construction on.</summary>
public sealed class WorkerJobRouter
{
    private readonly IReadOnlyList<IWorkerJobHandler> _handlers;
    private readonly ILogger<WorkerJobRouter> _logger;

    public WorkerJobRouter(IEnumerable<IWorkerJobHandler> handlers, IWorkerJobQueue queue, ILogger<WorkerJobRouter> logger)
    {
        _handlers = handlers.ToList();
        _logger = logger;
        queue.Signals.ListenForFailures(OnJobFailedAsync);
    }

    public IWorkerJobHandler? For(string jobId) => _handlers.FirstOrDefault(h => h.Owns(jobId));

    public IReadOnlyList<string> Lanes(IReadOnlyCollection<string> capabilities, IReadOnlyCollection<string> voices) =>
        _handlers.Where(h => capabilities.Contains(h.Capability)).SelectMany(h => h.Lanes(voices)).Distinct().ToList();

    private async Task OnJobFailedAsync(string jobId)
    {
        var handler = For(jobId);
        if (handler == null) return;

        try
        {
            await handler.OnJobFailedAsync(jobId, CancellationToken.None);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Handling the failure of job {JobId} failed", jobId);
        }
    }
}

/// <summary>Builds the router and subscribes to queue events at startup, so this instance handles failures even before it serves a worker.</summary>
public sealed class WorkerJobRouterStartup(WorkerJobRouter router, IWorkerJobQueue queue, ILogger<WorkerJobRouterStartup> logger) : IHostedService
{
    public async Task StartAsync(CancellationToken cancellationToken)
    {
        _ = router;
        try
        {
            await queue.SubscribeAsync();
        }
        catch (Exception ex)
        {
            logger.LogWarning(ex, "Subscribing to worker queue events failed; the first queue call will retry");
        }
    }

    public Task StopAsync(CancellationToken cancellationToken) => Task.CompletedTask;
}
