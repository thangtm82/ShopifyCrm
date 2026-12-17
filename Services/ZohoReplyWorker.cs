namespace ShopifyCrm.Services;

public sealed class ZohoReplyWorkerOptions
{
    public bool Enabled { get; set; } = true;
    public int PollIntervalSeconds { get; set; } = 60;

    public TimeSpan PollInterval()
    {
        if (PollIntervalSeconds <= 0) throw new InvalidOperationException("ZohoReplyWorker:PollIntervalSeconds must be greater than zero.");
        return TimeSpan.FromSeconds(PollIntervalSeconds);
    }
}

public interface IZohoReplyRuntime
{
    Task<ZohoReplyResult> PollOnceAsync(CancellationToken ct);
}

public sealed class ZohoReplyWorker(
    IServiceScopeFactory scopes,
    ZohoReplyWorkerOptions options,
    ILogger<ZohoReplyWorker> log,
    Func<TimeSpan, CancellationToken, Task>? delay = null) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        var workerCorrelationId = "reply-worker-" + Guid.NewGuid().ToString("N");
        if (!options.Enabled)
        {
            log.LogInformation("Zoho reply worker disabled. {CorrelationId} {Component} {Stage} {Operation} {FailureCode} {ProviderRows} {Replies} {Inserted} {Duplicates} {Errors} {ElapsedMs}", workerCorrelationId, "ZohoReplyWorker", "worker_cycle", "disabled", "worker_disabled", 0, 0, 0, 0, 0, 0);
            return;
        }
        var interval = options.PollInterval();
        delay ??= Task.Delay;
        var failures = 0;
        while (!stoppingToken.IsCancellationRequested)
        {
            var cycle = System.Diagnostics.Stopwatch.StartNew();
            try
            {
                using var scope = scopes.CreateScope();
                var result = await scope.ServiceProvider.GetRequiredService<IZohoReplyRuntime>().PollOnceAsync(stoppingToken);
                log.LogInformation("Zoho reply worker cycle completed. {CorrelationId} {Component} {Stage} {Operation} {FailureCode} {ProviderRows} {Replies} {Inserted} {Duplicates} {Errors} {ElapsedMs}", workerCorrelationId, "ZohoReplyWorker", "worker_cycle", "poll_once", result.FailureCode ?? "none", result.ProviderRows, result.Replies, result.Inserted, result.Duplicates, result.Errors, cycle.ElapsedMilliseconds);
                failures = 0;
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                break;
            }
            catch (Exception ex)
            {
                failures = Math.Min(failures + 1, 1_000_000);
                log.LogError("Zoho reply worker poll failed. Event=ZohoPollFailed {CorrelationId} {Component} {Stage} {Operation} {FailureCode} {ErrorType} {ProviderRows} {Replies} {Inserted} {Duplicates} {Errors} {ElapsedMs}", workerCorrelationId, "ZohoReplyWorker", "worker_cycle", "poll_once", "worker_failure", ex.GetType().Name, 0, 0, 0, 0, failures, cycle.ElapsedMilliseconds);
            }

            try
            {
                await delay(interval, stoppingToken);
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                break;
            }
        }
    }
}
