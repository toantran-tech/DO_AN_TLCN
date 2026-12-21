namespace WashGo.Application.Features.NotificationApplication.Services;
public interface INotificationDeliveryRunner
{
    /// <summary>Handles one batch of due deliveries and returns how many it claimed or suppressed.</summary>
    Task<int> DrainAsync();

    /// <summary>Earliest time a pending retry or an expired lease needs the worker again; null when nothing is queued.</summary>
    Task<DateTime?> NextDueAsync();
}
