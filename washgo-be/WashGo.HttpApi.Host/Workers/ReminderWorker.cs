using WashGo.Application.Contracts.Features.NotificationContracts.Services;
using WashGo.EntityFrameworkCore.WorkSignals;

namespace WashGo.HttpApi.Host.Workers;

/// <summary>
/// Sends time-based reminders. Runs in the API process so notifications reach the SignalR hub in real time.
/// Instead of scanning every minute it scans when an order, storage task or setting change is committed, at the
/// next reminder threshold computed from active orders, and at the shared idle scan. Disable with
/// <c>Reminders:Enabled=false</c>; <c>Reminders:IntervalSeconds</c> is no longer used.
/// </summary>
public class ReminderWorker(IServiceScopeFactory scopes, BackgroundWorkSignals signals, IConfiguration config,
    ILogger<ReminderWorker> logger) : WakeableWorker(signals, config, logger)
{
    protected override BackgroundWork Work => BackgroundWork.Reminders;

    protected override bool Enabled => Configuration.GetValue("Reminders:Enabled", true);

    protected override async Task<WorkerPass> RunOnceAsync(CancellationToken cancellationToken)
    {
        using var scope = scopes.CreateScope();
        var reminders = scope.ServiceProvider.GetRequiredService<IOrderReminderAppService>();
        var result = await reminders.RunAsync();
        if (result.Data?.Total > 0)
            Logger.LogInformation("Reminder worker sent {Total} reminders.", result.Data.Total);
        return new WorkerPass(false, await reminders.GetNextDueAtAsync());
    }
}
