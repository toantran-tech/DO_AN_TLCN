using System.Diagnostics;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using WashGo.Domain.Entities.Notification;
using WashGo.Domain.Entities.Payment;
using WashGo.EntityFrameworkCore.WorkSignals;
using WashGo.HttpApi.Host.Workers;

static void Check(bool condition, string scenario)
{
    if (!condition) throw new Exception(scenario);
}

static async Task<bool> Woken(BackgroundWorkSignals signals, BackgroundWork kind) =>
    await signals.WaitAsync(kind, TimeSpan.FromMilliseconds(50), CancellationToken.None);

// Signals: kept while the worker is busy, collapsed, and scoped to the named work.
var signals = new BackgroundWorkSignals();
Check(!await Woken(signals, BackgroundWork.Notifications), "No signal: wait times out.");
signals.Notify(BackgroundWork.Notifications);
signals.Notify(BackgroundWork.Notifications);
Check(await Woken(signals, BackgroundWork.Notifications), "A signal raised before waiting (during a scan) is not lost.");
Check(!await Woken(signals, BackgroundWork.Notifications), "Repeated signals collapse into one wake-up.");
signals.Notify(BackgroundWork.OrderChanges | BackgroundWork.Reminders);
Check(await Woken(signals, BackgroundWork.OrderChanges) && await Woken(signals, BackgroundWork.Reminders), "Combined signal wakes each named worker.");
Check(!await Woken(signals, BackgroundWork.PaymentVerification), "Other workers stay asleep.");

// Idle scans land on shared wall-clock boundaries.
var at = new DateTime(2026, 12, 21, 10, 7, 30, DateTimeKind.Utc);
Check(WorkerSchedule.NextBoundary(at, TimeSpan.FromMinutes(15)) == new DateTime(2026, 12, 21, 10, 15, 0, DateTimeKind.Utc), "15-minute boundary.");
Check(WorkerSchedule.NextBoundary(new DateTime(2026, 12, 21, 10, 15, 0, DateTimeKind.Utc), TimeSpan.FromMinutes(15)) ==
      new DateTime(2026, 12, 21, 10, 30, 0, DateTimeKind.Utc), "A boundary moment schedules the next boundary.");
Check(WorkerSchedule.NextBoundary(at, TimeSpan.FromMinutes(30)) == new DateTime(2026, 12, 21, 10, 30, 0, DateTimeKind.Utc), "Cleanup boundary coincides with an idle scan.");
var config = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?> { ["Workers:IdleScanMinutes"] = "60" }).Build();
Check(WorkerSchedule.IdlePeriod(config) == TimeSpan.FromMinutes(60), "Idle period is configurable.");
Check(WorkerSchedule.IdlePeriod(new ConfigurationBuilder().Build()) == TimeSpan.FromMinutes(15), "Idle period defaults to 15 minutes.");

// Worker loop: startup pass, drain while batches are full, wake on signal, sleep otherwise.
var loopSignals = new BackgroundWorkSignals();
var worker = new ProbeWorker(loopSignals, config);
using (var stop = new CancellationTokenSource())
{
    await worker.StartAsync(stop.Token);
    await Task.Delay(300);
    Check(worker.Passes == 3, $"Startup pass drains full batches then sleeps (passes {worker.Passes}).");
    await Task.Delay(500);
    Check(worker.Passes == 3, "An idle worker does not poll.");
    loopSignals.Notify(BackgroundWork.Notifications);
    await Task.Delay(300);
    Check(worker.Passes == 4, "A commit signal wakes the worker at once.");
    var stopwatch = Stopwatch.StartNew();
    await worker.StopAsync(CancellationToken.None);
    Check(stopwatch.Elapsed < TimeSpan.FromSeconds(5), "Stopping does not wait for the idle timer.");
}

// Commit interceptor on a real relational provider: announce only committed work.
await using var connection = new SqliteConnection("Data Source=:memory:");
await connection.OpenAsync();
await using (var attach = connection.CreateCommand())
{
    attach.CommandText = "ATTACH DATABASE ':memory:' AS washgo; CREATE TABLE washgo.orders (id TEXT PRIMARY KEY, status INTEGER);" +
                         "INSERT INTO washgo.orders VALUES ('a', 1);";
    await attach.ExecuteNonQueryAsync();
}
var dbSignals = new BackgroundWorkSignals();
var options = new DbContextOptionsBuilder<ProbeContext>().UseSqlite(connection)
    .AddInterceptors(new BackgroundWorkCommitInterceptor(dbSignals)).Options;
await using (var db = new ProbeContext(options)) await db.Database.EnsureCreatedAsync();

await using (var db = new ProbeContext(options))
{
    db.Deliveries.Add(new NotificationDelivery(Guid.NewGuid()) { NotificationId = Guid.NewGuid(), UserId = Guid.NewGuid() });
    await db.SaveChangesAsync();
}
Check(await Woken(dbSignals, BackgroundWork.Notifications), "Auto-committed SaveChanges wakes notification delivery.");

await using (var db = new ProbeContext(options))
{
    await using var tx = await db.Database.BeginTransactionAsync();
    db.Deliveries.Add(new NotificationDelivery(Guid.NewGuid()) { NotificationId = Guid.NewGuid(), UserId = Guid.NewGuid() });
    await db.SaveChangesAsync();
    Check(!await Woken(dbSignals, BackgroundWork.Notifications), "Uncommitted work is not announced.");
    await tx.CommitAsync();
}
Check(await Woken(dbSignals, BackgroundWork.Notifications), "Commit announces work saved inside the transaction.");

await using (var db = new ProbeContext(options))
{
    await using var tx = await db.Database.BeginTransactionAsync();
    db.Deliveries.Add(new NotificationDelivery(Guid.NewGuid()) { NotificationId = Guid.NewGuid(), UserId = Guid.NewGuid() });
    await db.SaveChangesAsync();
    await tx.RollbackAsync();
}
Check(!await Woken(dbSignals, BackgroundWork.Notifications), "Rolled-back work is never announced.");

await using (var db = new ProbeContext(options))
{
    var row = await db.Deliveries.FirstAsync();
    row.State = "Delivered";
    await db.SaveChangesAsync();
}
Check(!await Woken(dbSignals, BackgroundWork.Notifications), "Delivery bookkeeping by the worker itself does not re-wake it.");

await using (var db = new ProbeContext(options))
{
    db.Verifications.Add(new PaymentVerification(Guid.NewGuid()) { CustomerId = Guid.NewGuid(), OrderId = Guid.NewGuid() });
    await db.SaveChangesAsync();
}
Check(await Woken(dbSignals, BackgroundWork.PaymentVerification) && await Woken(dbSignals, BackgroundWork.OrderChanges),
    "A new verification operation wakes verification and order change delivery.");

await using (var db = new ProbeContext(options))
{
    await db.Database.ExecuteSqlRawAsync("UPDATE washgo.orders SET status = 2 WHERE id = 'a'");
}
Check(await Woken(dbSignals, BackgroundWork.OrderChanges) && await Woken(dbSignals, BackgroundWork.Reminders),
    "A raw order update outside a transaction wakes order change delivery and reminders.");

await using (var db = new ProbeContext(options))
{
    await using var tx = await db.Database.BeginTransactionAsync();
    await db.Database.ExecuteSqlRawAsync("UPDATE washgo.orders SET status = 3 WHERE id = 'a'");
    Check(!await Woken(dbSignals, BackgroundWork.OrderChanges), "A raw update inside a transaction waits for commit.");
    await tx.CommitAsync();
}
Check(await Woken(dbSignals, BackgroundWork.OrderChanges), "Commit announces the raw order update.");

await using (var db = new ProbeContext(options))
{
    await db.Database.ExecuteSqlRawAsync("UPDATE washgo.orders SET status = 4 WHERE id = 'missing'");
}
Check(!await Woken(dbSignals, BackgroundWork.OrderChanges), "A raw update that changed no row is not announced.");

Console.WriteLine("PASS: worker wake-up signals (kept, collapsed, scoped), wall-clock idle boundaries, no idle polling, " +
                  "commit-only announcements for SaveChanges and raw order writes, rollback discarded.");

sealed class ProbeWorker(BackgroundWorkSignals signals, IConfiguration config) : WakeableWorker(signals, config, NullLogger.Instance)
{
    private int _passes;
    public int Passes => Volatile.Read(ref _passes);
    protected override BackgroundWork Work => BackgroundWork.Notifications;

    protected override Task<WorkerPass> RunOnceAsync(CancellationToken cancellationToken)
    {
        // The first two passes report a full batch, as when a backlog is waiting at startup.
        var pass = Interlocked.Increment(ref _passes);
        return Task.FromResult(pass <= 2 ? WorkerPass.Continue : new WorkerPass(false, null));
    }
}

sealed class ProbeContext(DbContextOptions<ProbeContext> options) : DbContext(options)
{
    public DbSet<NotificationDelivery> Deliveries => Set<NotificationDelivery>();
    public DbSet<PaymentVerification> Verifications => Set<PaymentVerification>();
}
