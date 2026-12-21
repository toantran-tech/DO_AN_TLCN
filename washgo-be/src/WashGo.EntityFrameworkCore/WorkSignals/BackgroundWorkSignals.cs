namespace WashGo.EntityFrameworkCore.WorkSignals;

/// <summary>Kinds of durable background work a committed write can create.</summary>
[Flags]
public enum BackgroundWork
{
    None = 0,
    Notifications = 1,
    OrderChanges = 2,
    PaymentVerification = 4,
    Reminders = 8
}

/// <summary>
/// In-memory wake-up signals for background workers. A signal never carries business data: the
/// outbox and job tables stay the source of truth, so a lost signal only delays work until the
/// worker's next scheduled scan.
/// </summary>
public sealed class BackgroundWorkSignals
{
    private static readonly BackgroundWork[] Kinds =
        [BackgroundWork.Notifications, BackgroundWork.OrderChanges, BackgroundWork.PaymentVerification, BackgroundWork.Reminders];

    private readonly Dictionary<BackgroundWork, SemaphoreSlim> _gates = Kinds.ToDictionary(kind => kind, _ => new SemaphoreSlim(0, 1));

    /// <summary>Wakes every worker named in <paramref name="work"/>; repeated signals collapse into one.</summary>
    public void Notify(BackgroundWork work)
    {
        foreach (var kind in Kinds)
        {
            if (!work.HasFlag(kind)) continue;
            try { _gates[kind].Release(); }
            catch (SemaphoreFullException) { /* A wake-up is already pending. */ }
        }
    }

    /// <summary>
    /// Waits for a signal or the timeout. A signal raised while the worker was busy is kept,
    /// so work committed during a scan is never missed.
    /// </summary>
    /// <returns>True when woken by a signal, false on timeout.</returns>
    public Task<bool> WaitAsync(BackgroundWork kind, TimeSpan timeout, CancellationToken cancellationToken) =>
        _gates[kind].WaitAsync(timeout, cancellationToken);
}
