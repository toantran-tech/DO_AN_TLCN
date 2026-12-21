using WashGo.Application.Features.NotificationApplication.Services;
using WashGo.EntityFrameworkCore.WorkSignals;

namespace WashGo.HttpApi.Host.Workers;

/// <summary>Delivers the notification outbox when a delivery is committed, when a retry or lease is due, or at the idle scan.</summary>
public class NotificationDeliveryWorker(IServiceScopeFactory scopes, BackgroundWorkSignals signals, IConfiguration config,
    ILogger<NotificationDeliveryWorker> logger) : WakeableWorker(signals, config, logger)
{
    protected override BackgroundWork Work => BackgroundWork.Notifications;

    protected override async Task<WorkerPass> RunOnceAsync(CancellationToken cancellationToken)
    {
        using var scope = scopes.CreateScope();
        var runner = scope.ServiceProvider.GetRequiredService<INotificationDeliveryRunner>();
        // A full batch means more due rows are waiting: drain again right away instead of one batch per wake-up.
        if (await runner.DrainAsync() >= NotificationDeliveryRunner.BatchSize) return WorkerPass.Continue;
        return new WorkerPass(false, await runner.NextDueAsync());
    }
}
