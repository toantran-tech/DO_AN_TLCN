using WashGo.EntityFrameworkCore.WorkSignals;

namespace WashGo.HttpApi.Host.Workers;

/// <summary>Result of one worker pass.</summary>
/// <param name="More">A full batch was handled, so more work may be due right now.</param>
/// <param name="NextDue">Earliest known time the worker has work again; null when nothing is scheduled.</param>
public readonly record struct WorkerPass(bool More, DateTime? NextDue)
{
    public static WorkerPass Continue => new(true, null);
}

/// <summary>
/// Idle schedule shared by all workers. Idle scans fall on wall-clock boundaries (default every 15 minutes)
/// so every worker touches the database in the same window and Neon can suspend in between.
/// Configure with <c>Workers:IdleScanMinutes</c>.
/// </summary>
public static class WorkerSchedule
{
    public static TimeSpan IdlePeriod(IConfiguration config) =>
        TimeSpan.FromMinutes(Math.Clamp(config.GetValue("Workers:IdleScanMinutes", 15), 1, 60));

    /// <summary>Next boundary strictly after <paramref name="utcNow"/> that is a whole multiple of <paramref name="period"/>.</summary>
    public static DateTime NextBoundary(DateTime utcNow, TimeSpan period) =>
        new((utcNow.Ticks / period.Ticks + 1) * period.Ticks, DateTimeKind.Utc);
}

/// <summary>
/// Background worker that sleeps until it is signalled after a commit, until its next known due time,
/// or until the shared idle scan, instead of polling the database on a short fixed timer.
/// The first pass runs at startup to recover work left by a previous process.
/// </summary>
public abstract class WakeableWorker(BackgroundWorkSignals signals, IConfiguration config, ILogger logger) : BackgroundService
{
    // A job that stays due without being picked up must not turn into a tight loop against the database.
    private static readonly TimeSpan MinimumGap = TimeSpan.FromSeconds(5);
    private static readonly TimeSpan MaximumBackoff = TimeSpan.FromMinutes(5);

    protected IConfiguration Configuration => config;

    protected ILogger Logger => logger;

    protected abstract BackgroundWork Work { get; }

    protected virtual bool Enabled => true;

    /// <summary>Runs one pass over due work.</summary>
    protected abstract Task<WorkerPass> RunOnceAsync(CancellationToken cancellationToken);

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        if (!Enabled)
        {
            logger.LogInformation("{Worker} disabled by configuration.", GetType().Name);
            return;
        }
        var idle = WorkerSchedule.IdlePeriod(config);
        var failures = 0;
        while (!stoppingToken.IsCancellationRequested)
        {
            WorkerPass pass;
            try
            {
                pass = await RunOnceAsync(stoppingToken);
                failures = 0;
            }
            catch (Exception error) when (!stoppingToken.IsCancellationRequested)
            {
                failures++;
                logger.LogWarning(error, "{Worker} pass failed; durable work will be retried.", GetType().Name);
                var backoff = TimeSpan.FromSeconds(Math.Min(MaximumBackoff.TotalSeconds, 15 * Math.Pow(2, failures - 1)));
                pass = new WorkerPass(false, DateTime.UtcNow + backoff);
            }
            if (pass.More) continue;

            var now = DateTime.UtcNow;
            var wakeAt = WorkerSchedule.NextBoundary(now, idle);
            if (pass.NextDue is { } due && due < wakeAt) wakeAt = due;
            var delay = wakeAt - now;
            if (delay < MinimumGap) delay = MinimumGap;
            try { await signals.WaitAsync(Work, delay, stoppingToken); }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested) { return; }
        }
    }
}

/// <summary>Half-hourly schedule for cleanup workers, aligned with the idle scans of <see cref="WorkerSchedule"/>.</summary>
public static class CleanupSchedule
{
    private static readonly TimeSpan Period = TimeSpan.FromMinutes(30);

    /// <returns>False when the host is stopping.</returns>
    public static async Task<bool> WaitForNextRunAsync(CancellationToken stoppingToken)
    {
        var now = DateTime.UtcNow;
        try { await Task.Delay(WorkerSchedule.NextBoundary(now, Period) - now, stoppingToken); }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested) { return false; }
        return true;
    }
}
