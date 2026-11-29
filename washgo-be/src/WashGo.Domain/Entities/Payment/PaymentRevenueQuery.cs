using System;
using System.Linq;
using WashGo.Domain.Entities.Finance;
using WashGo.Domain.Shared.Enums;

namespace WashGo.Domain.Entities.Payment;

public sealed class PaymentRevenueAllocation
{
    public Guid TransactionId { get; init; }
    public Guid OrderId { get; init; }
    public Guid? SettlementId { get; init; }
    public Guid? MerchantIdSnapshot { get; init; }
    public decimal? CommissionRateSnapshot { get; init; }
    public string? FinancialSnapshotBasis { get; init; }
    public DateTime? CompletedAt { get; init; }
    public PaymentPurpose Purpose { get; init; }
    public decimal Amount { get; init; }
    public long Points { get; init; }
    public decimal? Commission { get; init; }
    public decimal? CancellationShare { get; init; }
    public Guid? CancellationMerchantId { get; init; }
}

public static class PaymentRevenueQuery
{
    public static IQueryable<PaymentTransaction> WithLaundry(this IQueryable<PaymentTransaction> source) =>
        source.Where(p => p.Purpose == PaymentPurpose.Order || p.Purpose == PaymentPurpose.Combined && p.LaundryAmount > 0m);

    private static IQueryable<PaymentTransaction> ConfirmedReceipts(IQueryable<PaymentTransaction> source) =>
        source.Where(p => !p.IsDeleted && !p.RequiresReconciliation &&
            (p.Status == PaymentTransactionStatus.Succeeded || p.Status == PaymentTransactionStatus.Refunded));

    public static IQueryable<PaymentRevenueAllocation> RevenueAllocations(this IQueryable<PaymentTransaction> source)
    {
        var receipts = ConfirmedReceipts(source);
        var laundry = receipts.WithLaundry().Select(p => new PaymentRevenueAllocation
        {
            TransactionId = p.Id, OrderId = p.OrderId, SettlementId = p.SettlementId, MerchantIdSnapshot = p.MerchantIdSnapshot,
            CommissionRateSnapshot = p.CommissionRateSnapshot, FinancialSnapshotBasis = p.FinancialSnapshotBasis,
            CompletedAt = p.CompletedAt, Purpose = PaymentPurpose.Order,
            Amount = p.Purpose == PaymentPurpose.Order ? p.Amount : p.LaundryAmount - p.PointsToRedeem,
            Points = p.LoyaltyApplied ? p.PointsToRedeem : 0,
            Commission = p.MerchantCommission, CancellationShare = null, CancellationMerchantId = null
        });
        var storage = receipts.Where(p => p.Purpose == PaymentPurpose.OverdueStorageFee ||
            p.Purpose == PaymentPurpose.Combined && p.StorageAmount > 0m).Select(p => new PaymentRevenueAllocation
        {
            TransactionId = p.Id, OrderId = p.OrderId, SettlementId = p.SettlementId, MerchantIdSnapshot = p.MerchantIdSnapshot,
            CommissionRateSnapshot = p.CommissionRateSnapshot, FinancialSnapshotBasis = p.FinancialSnapshotBasis,
            CompletedAt = p.CompletedAt, Purpose = PaymentPurpose.OverdueStorageFee,
            Amount = p.Purpose == PaymentPurpose.OverdueStorageFee ? p.Amount : p.StorageAmount, Points = 0,
            Commission = p.PlatformFeeCommission, CancellationShare = null, CancellationMerchantId = null
        });
        var cancellation = receipts.Where(p => p.Purpose == PaymentPurpose.CancellationFee ||
            p.Purpose == PaymentPurpose.Combined && p.CancellationAmount > 0m).Select(p => new PaymentRevenueAllocation
        {
            TransactionId = p.Id, OrderId = p.OrderId, SettlementId = p.CancellationSettlementId, MerchantIdSnapshot = p.MerchantIdSnapshot,
            CommissionRateSnapshot = p.CommissionRateSnapshot, FinancialSnapshotBasis = p.FinancialSnapshotBasis,
            CompletedAt = p.CompletedAt, Purpose = PaymentPurpose.CancellationFee,
            Amount = p.Purpose == PaymentPurpose.CancellationFee ? p.Amount : p.CancellationAmount, Points = 0,
            Commission = null, CancellationShare = p.MerchantCancellationShare, CancellationMerchantId = p.CancellationMerchantId
        });
        return laundry.Concat(storage).Concat(cancellation);
    }

    public static IQueryable<PaymentRevenueAllocation> MerchantAllocations(this IQueryable<PaymentTransaction> source,
        IQueryable<MerchantCancellationOffset> offsets, IQueryable<MerchantStorageAllocation> storage) =>
        source.RevenueAllocations().Where(x => x.Purpose == PaymentPurpose.Order ||
            x.Purpose == PaymentPurpose.CancellationFee && x.CancellationShare > 0)
        .Select(x => new PaymentRevenueAllocation
        {
            TransactionId = x.TransactionId, OrderId = x.OrderId, SettlementId = x.SettlementId,
            CompletedAt = x.CompletedAt, Purpose = x.Purpose, Points = x.Points,
            FinancialSnapshotBasis = x.Purpose == PaymentPurpose.CancellationFee ? "cancellation-share" : x.FinancialSnapshotBasis,
            MerchantIdSnapshot = x.Purpose == PaymentPurpose.CancellationFee ? x.CancellationMerchantId : x.MerchantIdSnapshot,
            CommissionRateSnapshot = x.Purpose == PaymentPurpose.CancellationFee ? 0m : x.CommissionRateSnapshot,
            Commission = x.Purpose == PaymentPurpose.CancellationFee ? 0m : x.Commission,
            Amount = x.Purpose == PaymentPurpose.CancellationFee ? x.CancellationShare!.Value : x.Amount
        }).Concat(offsets.Select(x => new PaymentRevenueAllocation
        {
            TransactionId = x.Id, OrderId = x.OrderId, SettlementId = x.SettlementId,
            CompletedAt = x.RecordedAt, Purpose = x.IsFeeIncome ? PaymentPurpose.CancellationFee : PaymentPurpose.Order,
            Points = x.Points, FinancialSnapshotBasis = "cancellation-offset", MerchantIdSnapshot = x.MerchantId,
            CommissionRateSnapshot = 0m, Commission = x.Commission, Amount = x.Amount - x.Points
        })).Concat(
            from p in ConfirmedReceipts(source)
            where p.Purpose == PaymentPurpose.OverdueStorageFee || p.Purpose == PaymentPurpose.Combined && p.StorageAmount > 0m
            join s in storage on p.Id equals s.PaymentTransactionId
            select new PaymentRevenueAllocation
            {
                TransactionId = s.Id, OrderId = p.OrderId, SettlementId = s.SettlementId,
                CompletedAt = p.CompletedAt, Purpose = PaymentPurpose.OverdueStorageFee, Points = 0,
                FinancialSnapshotBasis = "merchant-storage", MerchantIdSnapshot = s.MerchantId,
                CommissionRateSnapshot = s.Rate, Commission = s.Commission, Amount = s.Amount
            });
}
