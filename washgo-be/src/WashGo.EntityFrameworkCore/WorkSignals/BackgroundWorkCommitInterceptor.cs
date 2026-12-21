using System.Data.Common;
using System.Runtime.CompilerServices;
using System.Text.RegularExpressions;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using WashGo.Domain.Entities.Notification;
using WashGo.Domain.Entities.Payment;
using WashGo.Domain.Entities.SystemConfig;
using WashGo.Domain.Entities.WashOrder;
using WashOrderEntity = WashGo.Domain.Entities.WashOrder.WashOrder;

namespace WashGo.EntityFrameworkCore.WorkSignals;

/// <summary>
/// Signals background workers after a write that creates or reschedules their work has committed,
/// so workers can sleep instead of polling the database. Changes are collected per DbContext and
/// only announced on commit; a rollback discards them.
/// </summary>
public sealed partial class BackgroundWorkCommitInterceptor(BackgroundWorkSignals signals)
    : ISaveChangesInterceptor, IDbTransactionInterceptor, IDbCommandInterceptor
{
    private const BackgroundWork OrderWork = BackgroundWork.OrderChanges | BackgroundWork.Reminders;
    private readonly ConditionalWeakTable<DbContext, StrongBox<BackgroundWork>> _pending = new();

    // Raw writes (ExecuteUpdate, SQL) to tables whose triggers fill the order change outbox.
    [GeneratedRegex("""\b(?:UPDATE|INSERT\s+INTO)\s+"?washgo"?\."?(?:orders|payment_transactions|payment_verifications|order_storage_cycles|storage_return_requests|delivery_tasks)\b""",
        RegexOptions.IgnoreCase)]
    private static partial Regex OrderTableWrite();

    public InterceptionResult<int> SavingChanges(DbContextEventData eventData, InterceptionResult<int> result)
    {
        Capture(eventData.Context);
        return result;
    }

    public ValueTask<InterceptionResult<int>> SavingChangesAsync(DbContextEventData eventData, InterceptionResult<int> result,
        CancellationToken cancellationToken = default)
    {
        Capture(eventData.Context);
        return ValueTask.FromResult(result);
    }

    public int SavedChanges(SaveChangesCompletedEventData eventData, int result)
    {
        FlushIfAutoCommitted(eventData.Context);
        return result;
    }

    public ValueTask<int> SavedChangesAsync(SaveChangesCompletedEventData eventData, int result, CancellationToken cancellationToken = default)
    {
        FlushIfAutoCommitted(eventData.Context);
        return ValueTask.FromResult(result);
    }

    public void SaveChangesFailed(DbContextErrorEventData eventData)
    {
        if (eventData.Context?.Database.CurrentTransaction == null) Drop(eventData.Context);
    }

    public Task SaveChangesFailedAsync(DbContextErrorEventData eventData, CancellationToken cancellationToken = default)
    {
        SaveChangesFailed(eventData);
        return Task.CompletedTask;
    }

    public void TransactionCommitted(DbTransaction transaction, TransactionEndEventData eventData) => Flush(eventData.Context);

    public Task TransactionCommittedAsync(DbTransaction transaction, TransactionEndEventData eventData, CancellationToken cancellationToken = default)
    {
        Flush(eventData.Context);
        return Task.CompletedTask;
    }

    public void TransactionRolledBack(DbTransaction transaction, TransactionEndEventData eventData) => Drop(eventData.Context);

    public Task TransactionRolledBackAsync(DbTransaction transaction, TransactionEndEventData eventData, CancellationToken cancellationToken = default)
    {
        Drop(eventData.Context);
        return Task.CompletedTask;
    }

    public void TransactionFailed(DbTransaction transaction, TransactionErrorEventData eventData) => Drop(eventData.Context);

    public Task TransactionFailedAsync(DbTransaction transaction, TransactionErrorEventData eventData, CancellationToken cancellationToken = default)
    {
        Drop(eventData.Context);
        return Task.CompletedTask;
    }

    public int NonQueryExecuted(DbCommand command, CommandExecutedEventData eventData, int result)
    {
        CaptureRawWrite(command, eventData.Context, result);
        return result;
    }

    public ValueTask<int> NonQueryExecutedAsync(DbCommand command, CommandExecutedEventData eventData, int result,
        CancellationToken cancellationToken = default)
    {
        CaptureRawWrite(command, eventData.Context, result);
        return ValueTask.FromResult(result);
    }

    private void Capture(DbContext? context)
    {
        if (context == null) return;
        var work = BackgroundWork.None;
        foreach (var entry in context.ChangeTracker.Entries())
        {
            if (entry.State is not (EntityState.Added or EntityState.Modified)) continue;
            work |= entry.Entity switch
            {
                NotificationDelivery when entry.State == EntityState.Added => BackgroundWork.Notifications,
                PaymentVerification => BackgroundWork.PaymentVerification | BackgroundWork.OrderChanges,
                WashOrderEntity or OrderStorageCycle or StorageReturnRequest => OrderWork,
                PaymentTransaction or DeliveryTask => BackgroundWork.OrderChanges,
                SystemSetting => BackgroundWork.Reminders,
                _ => BackgroundWork.None
            };
        }
        Add(context, work);
    }

    private void CaptureRawWrite(DbCommand command, DbContext? context, int rows)
    {
        if (context == null || rows <= 0 || !OrderTableWrite().IsMatch(command.CommandText)) return;
        Add(context, OrderWork);
        // Without a transaction the statement is already committed.
        if (command.Transaction == null) Flush(context);
    }

    private void Add(DbContext context, BackgroundWork work)
    {
        if (work == BackgroundWork.None) return;
        var box = _pending.GetValue(context, _ => new StrongBox<BackgroundWork>());
        box.Value |= work;
    }

    // SaveChanges without an ambient transaction has committed by the time SavedChanges runs.
    private void FlushIfAutoCommitted(DbContext? context)
    {
        if (context != null && context.Database.CurrentTransaction == null) Flush(context);
    }

    private void Flush(DbContext? context)
    {
        if (context == null || !_pending.TryGetValue(context, out var box)) return;
        var work = box.Value;
        _pending.Remove(context);
        if (work != BackgroundWork.None) signals.Notify(work);
    }

    private void Drop(DbContext? context)
    {
        if (context != null) _pending.Remove(context);
    }
}
