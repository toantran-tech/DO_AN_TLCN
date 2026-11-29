using WashGo.Domain.Entities.WashOrder;
using WashGo.Domain.Entities.SystemConfig;
using WashGo.Domain.Shared.Enums;

namespace WashGo.Application.Features.PaymentApplication.Services;

internal sealed record StorageCommissionPortion(Guid CycleId, Guid MerchantId, decimal Due, decimal Outstanding);

internal static class StorageCommissionQuote
{
    public static List<StorageCommissionPortion> Build(WashOrder order, IEnumerable<OrderStorageCycle> cycles,
        DateTime now, SystemSetting settings)
    {
        var portions = new List<StorageCommissionPortion>();
        var paid = order.StorageFeeTotal;
        foreach (var cycle in cycles.OrderBy(x => x.CreatedAt).ThenBy(x => x.Id))
        {
            // Apply cash in the order the customer incurred the charges.
            paid = Math.Max(0m, paid - cycle.LockerFee);
            var warehouse = cycle.WarehouseFee;
            if (cycle.Id == order.ActiveStorageCycleId && order.Status == WashOrderStatus.MovedToStorage)
                warehouse = OverdueFeeCalculator.CalculateStorageFee(cycle.IntakeAt, now, settings);
            if (!cycle.IntakeAt.HasValue || warehouse <= 0m) continue;
            portions.Add(new(cycle.Id, cycle.MerchantId, warehouse, Math.Max(0m, warehouse - paid)));
            paid = Math.Max(0m, paid - warehouse);
        }
        return portions;
    }
}
