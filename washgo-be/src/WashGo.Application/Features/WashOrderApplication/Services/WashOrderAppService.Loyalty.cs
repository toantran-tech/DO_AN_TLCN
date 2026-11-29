using Volo.Abp.Domain.Repositories;
using WashGo.Application.Features.AuditApplication.Services;
using WashGo.Domain.Entities.Finance;
using WashGo.Domain.Entities.Loyalty;
using WashGo.Domain.Entities.WashOrder;
using WashGo.Domain.Shared.Enums;

namespace WashGo.Application.Features.WashOrderApplication.Services;

public partial class WashOrderAppService
{
    private async Task RecordCancellationOffsetAsync(WashOrder order, (decimal Cash, long Points, Guid? PaymentId) refund)
    {
        if (order.CancelFeePaidAmount <= 0 || refund.PaymentId is not { } paymentId) return;
        var receipt = await _payments.FindAsync(paymentId);
        if (receipt == null) return;
        var merchantId = receipt.FinancialSnapshotBasis == null ? order.MerchantId : receipt.MerchantIdSnapshot;
        var rate = receipt.FinancialSnapshotBasis == null ? order.CommissionRateApplied : receipt.CommissionRateSnapshot;
        var cash = receipt.GetLaundryCash() - refund.Cash;
        var points = (receipt.LoyaltyApplied ? receipt.PointsToRedeem : 0) - refund.Points;
        if (cash < 0 || points < 0 || cash + points != order.CancelFeePaidAmount ||
            !merchantId.HasValue || !rate.HasValue) return;

        var offsets = LazyServiceProvider.LazyGetRequiredService<IRepository<MerchantCancellationOffset, Guid>>();
        var reversed = receipt.MerchantCommission is { } commission
            ? commission - CommissionMath.Of(refund.Cash, rate.Value)
            : CommissionMath.Of(receipt.GetLaundryCash() + points + refund.Points, rate.Value)
                - CommissionMath.Of(refund.Cash + refund.Points, rate.Value);
        await offsets.InsertAsync(new MerchantCancellationOffset(Guid.NewGuid())
        {
            OrderId = order.Id, MerchantId = merchantId.Value, RecordedAt = order.CancelledAt!.Value,
            Amount = -(cash + points), Points = -points, Commission = -reversed
        });
        if (order.CancellationFeeMerchantId is { } beneficiary && order.CancellationFeeCommissionRate is { } splitRate)
            await offsets.InsertAsync(new MerchantCancellationOffset(Guid.NewGuid())
            {
                OrderId = order.Id, MerchantId = beneficiary, RecordedAt = order.CancelledAt!.Value,
                Amount = order.CancelFeePaidAmount - CommissionMath.Of(order.CancelFeePaidAmount, splitRate), IsFeeIncome = true
            });
        await Audit.LogAsync(new AuditEntry("Finance", "CancellationOffsetRecorded", "WashOrder", order.Id.ToString(), order.OrderCode)
        {
            Details = new { orderId = order.Id, paymentId, amount = cash + points, points }
        });
    }

    private async Task<(decimal Cash, long Points, Guid? PaymentId)> CancellationAllocationAsync(WashOrder order, decimal fee)
    {
        var payments = await _payments.GetListAsync(x => x.OrderId == order.Id && (x.Purpose == PaymentPurpose.Order || x.Purpose == PaymentPurpose.Combined && x.LaundryAmount > 0m) &&
            !x.RequiresReconciliation && (x.Status == PaymentTransactionStatus.Succeeded || x.Status == PaymentTransactionStatus.Refunded));
        var payment = payments.FirstOrDefault(x => x.LoyaltyApplied);
        if (payment == null)
            return (Math.Max(0, payments.Sum(x => x.GetLaundryCash()) +
                (payments.Count == 0 && order.PaymentStatus == PaymentStatus.Paid && order.PaymentMethod == PaymentMethod.Cash ? order.FinalAmount : 0) - fee), 0, payments.FirstOrDefault()?.Id);
        var refund = LoyaltyMath.CancellationRefund(payment.GetLaundryCash(), payment.PointsToRedeem, fee);
        return (refund.Cash, refund.Points, payment.Id);
    }
}
