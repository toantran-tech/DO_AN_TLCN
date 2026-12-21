using Microsoft.AspNetCore.SignalR;
using Microsoft.EntityFrameworkCore;
using WashGo.EntityFrameworkCore.EntityFrameworkCore;
using WashGo.EntityFrameworkCore.WorkSignals;
using WashGo.HttpApi.Hubs;

namespace WashGo.HttpApi.Host.Workers;

/// <summary>
/// Pushes order change events from the durable outbox to SignalR. Wakes when a write to an order or one of its
/// child tables commits, when a claimed event's lease expires, and at the shared idle scan.
/// </summary>
public sealed class OrderChangeDeliveryWorker(
    IServiceScopeFactory scopes,
    IHubContext<NotificationHub> hub,
    BackgroundWorkSignals signals,
    IConfiguration config,
    ILogger<OrderChangeDeliveryWorker> logger) : WakeableWorker(signals, config, logger)
{
    private const int BatchSize = 40;

    protected override BackgroundWork Work => BackgroundWork.OrderChanges;

    protected override async Task<WorkerPass> RunOnceAsync(CancellationToken cancellationToken)
    {
        using var scope = scopes.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<WashGoDbContext>();
        // Keep draining while a full batch was available.
        if (await DeliverBatchAsync(db, cancellationToken) == BatchSize) return WorkerPass.Continue;
        // Claimed but unacknowledged events become available again when their lease ends.
        var next = await db.Database.SqlQuery<DateTime?>($"""
            SELECT MIN(available_at) AS "Value" FROM washgo.order_change_outbox
            """).ToListAsync(cancellationToken);
        return new WorkerPass(false, next.SingleOrDefault());
    }

    private async Task<int> DeliverBatchAsync(WashGoDbContext db, CancellationToken cancellationToken)
    {
        var lease = Guid.NewGuid();
        var events = await db.Database.SqlQuery<OrderChangeRow>($"""
            SELECT event_id AS "EventId", order_id AS "OrderId", revision AS "Revision",
                   change_type AS "ChangeType", occurred_at AS "OccurredAt", previous_merchant_id AS "PreviousMerchantId"
            FROM washgo.claim_order_changes({lease}, {BatchSize})
            """).ToListAsync(cancellationToken);

        foreach (var change in events)
        {
            await DeliverAsync(db, change, cancellationToken);
            await db.Database.ExecuteSqlInterpolatedAsync($"""
                DELETE FROM washgo.order_change_outbox WHERE event_id = {change.EventId} AND lease_token = {lease}
                """, cancellationToken);
        }
        return events.Count;
    }

    private async Task DeliverAsync(WashGoDbContext db, OrderChangeRow change, CancellationToken cancellationToken)
    {
        var audience = await db.WashOrders.AsNoTracking()
            .Where(order => order.Id == change.OrderId && !order.IsDeleted)
            .Select(order => new { order.CustomerId, order.MerchantId })
            .SingleOrDefaultAsync(cancellationToken);

        var activeUsers = from user in db.Users.AsNoTracking()
                          join role in db.Roles.AsNoTracking() on user.RoleId equals role.Id
                          where user.IsActive && !user.IsDeleted && role.IsActive
                          select new { user.Id, Role = role.Name };

        if (audience != null)
        {
            var recipients = await activeUsers
                .Where(user => user.Role == "Admin" ||
                    user.Role == "Customer" && user.Id == audience.CustomerId ||
                    user.Role == "Merchant" && user.Id == audience.MerchantId)
                .Select(user => user.Id.ToString()).ToListAsync(cancellationToken);

            await hub.Clients.Users(recipients).SendAsync(NotificationHub.OrderChangedMethod, new
            {
                change.EventId, change.OrderId, change.Revision, change.ChangeType, change.OccurredAt
            }, cancellationToken);
        }

        if (change.PreviousMerchantId is { } previous && previous != audience?.MerchantId &&
            await activeUsers.AnyAsync(user => user.Id == previous && user.Role == "Merchant", cancellationToken))
        {
            await hub.Clients.User(previous.ToString()).SendAsync(NotificationHub.OrderScopeChangedMethod,
                new { change.EventId, change.OccurredAt }, cancellationToken);
        }
    }

    public sealed class OrderChangeRow
    {
        public Guid EventId { get; set; }
        public Guid OrderId { get; set; }
        public long Revision { get; set; }
        public string ChangeType { get; set; } = string.Empty;
        public DateTime OccurredAt { get; set; }
        public Guid? PreviousMerchantId { get; set; }
    }
}
