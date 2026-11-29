using System;
using System.Text.Json;
using System.Threading.Tasks;
using Volo.Abp.Domain.Repositories;
using WashGo.Application.Features.AuditApplication.Services;
using WashGo.Domain.Entities.Finance;
using WashGo.Domain.Entities.Payment;
using WashGo.Domain.Entities.WashOrder;

namespace WashGo.Application.Features.PaymentApplication.Services;

public partial class PaymentAppService
{
    private async Task ApplyFinancialSnapshotAsync(WashOrder order, PaymentTransaction receipt)
    {
        var cancellation = receipt.GetCancellationCash();
        if (cancellation > 0 && order.CancellationFeeMerchantId.HasValue &&
            order.CancellationFeeCommissionRate is { } cancellationRate)
        {
            var previous = order.CancelFeePaidAmount - cancellation;
            receipt.MerchantCancellationShare = cancellation -
                (CommissionMath.Of(order.CancelFeePaidAmount, cancellationRate) - CommissionMath.Of(previous, cancellationRate));
            receipt.CancellationMerchantId = order.CancellationFeeMerchantId;
        }

        if (receipt.QuotedCommissionBase is not { } quotedBase) return;
        var basis = Math.Max(0m, quotedBase - (receipt.LoyaltyApplied ? receipt.PointsToRedeem : 0));
        if (order.PaymentCommissionLockedAt == null && (receipt.GetLaundryCash() > 0 || receipt.LoyaltyApplied))
        {
            order.PaymentCommissionBase = basis;
            order.PaymentCommissionVersion = 2;
            order.PaymentCommissionStorageBase = receipt.QuotedStorageCommissionBase;
            order.PaymentCommissionRate = receipt.CommissionRateSnapshot;
            order.PaymentCommissionMerchantId = receipt.MerchantIdSnapshot;
            order.PaymentCommissionLockedAt = receipt.CompletedAt;
            await _orders.UpdateAsync(order, autoSave: true);
        }

        if ((order.PaymentCommissionRate ?? receipt.CommissionRateSnapshot) is not { } rate) return;
        if (receipt.GetLaundryCash() > 0 || receipt.LoyaltyApplied)
            receipt.MerchantCommission = CommissionMath.Of(receipt.GetLaundryCash(), rate);
        if (receipt.GetStorageCash() <= 0 || receipt.QuotedStorageAllocationJson == null) return;

        var portions = JsonSerializer.Deserialize<List<StorageCommissionPortion>>(receipt.QuotedStorageAllocationJson)!;
        var runningBase = Math.Max(0m, (order.PaymentCommissionBase ?? basis) -
            (order.PaymentCommissionStorageBase ?? receipt.QuotedStorageCommissionBase.GetValueOrDefault())) +
            portions.Sum(x => x.Due - x.Outstanding);
        var allocations = LazyServiceProvider.LazyGetRequiredService<IRepository<MerchantStorageAllocation, Guid>>();
        var storageCommission = 0m;
        foreach (var portion in portions.Where(x => x.Outstanding > 0))
        {
            var commission = CommissionMath.Of(runningBase + portion.Outstanding, rate) - CommissionMath.Of(runningBase, rate);
            await allocations.InsertAsync(new MerchantStorageAllocation(Guid.NewGuid())
            {
                PaymentTransactionId = receipt.Id, StorageCycleId = portion.CycleId, MerchantId = portion.MerchantId,
                Amount = portion.Outstanding, Rate = rate, Commission = commission
            });
            runningBase += portion.Outstanding;
            storageCommission += commission;
        }
        receipt.PlatformFeeCommission = storageCommission;
        if (portions.Any(x => x.Outstanding > 0) && receipt.QuotedStorageCommissionBase.GetValueOrDefault() >
            order.PaymentCommissionStorageBase.GetValueOrDefault())
            await Audit.LogAsync(new AuditEntry("Finance", "PaymentCommissionAdjustment",
                "WashOrder", order.Id.ToString(), order.OrderCode)
            {
                Details = new { orderId = order.Id, receiptId = receipt.Id,
                    lockedBase = order.PaymentCommissionBase, receiptBase = basis,
                    storageAmount = portions.Sum(x => x.Outstanding), commission = storageCommission,
                    portions = portions.Where(x => x.Outstanding > 0).ToArray() }
            });
    }
}
