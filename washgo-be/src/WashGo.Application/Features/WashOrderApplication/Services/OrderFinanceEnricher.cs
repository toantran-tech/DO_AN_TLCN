using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Volo.Abp.DependencyInjection;
using Volo.Abp.Domain.Repositories;
using Volo.Abp.Linq;
using WashGo.Application.Contracts.Features.PaymentContracts.Results;
using OrderEntity = WashGo.Domain.Entities.WashOrder.WashOrder;
using WashGo.Application.Contracts.Features.WashOrderContracts.Results;
using WashGo.Application.Features.PaymentApplication.Services;
using WashGo.Application.Features.SystemSettingApplication.Services;
using WashGo.Domain.Entities.Finance;
using WashGo.Domain.Entities.Payment;
using WashGo.Domain.Entities.WashOrder;
using WashGo.Domain.Shared.Enums;

namespace WashGo.Application.Features.WashOrderApplication.Services
{
    /// <summary>Số đã thu/hoàn và trạng thái tài chính từng đơn cho Admin/Merchant, nạp theo lô cho cả trang.</summary>
    public class OrderFinanceEnricher : ITransientDependency
    {
        private readonly IRepository<PaymentTransaction, Guid> _paymentRepo;
        private readonly IRepository<RefundRequest, Guid> _refundRepo;
        private readonly IRepository<MerchantSettlement, Guid> _settlementRepo;
        private readonly IAsyncQueryableExecuter _executer;
        private readonly IRepository<OrderEntity, Guid> _orderRepo;
        private readonly IRepository<MerchantCancellationOffset, Guid> _offsetRepo;
        private readonly IRepository<MerchantStorageAllocation, Guid> _storageRepo;
        private readonly IRepository<OrderStorageCycle, Guid> _cycleRepo;
        private readonly SystemSettingProvider _settings;

        public OrderFinanceEnricher(IRepository<PaymentTransaction, Guid> paymentRepo, IRepository<RefundRequest, Guid> refundRepo,
            IRepository<MerchantSettlement, Guid> settlementRepo, IAsyncQueryableExecuter executer,
            IRepository<OrderEntity, Guid> orderRepo, IRepository<MerchantCancellationOffset, Guid> offsetRepo,
            IRepository<MerchantStorageAllocation, Guid> storageRepo, IRepository<OrderStorageCycle, Guid> cycleRepo,
            SystemSettingProvider settings)
        {
            _paymentRepo = paymentRepo;
            _refundRepo = refundRepo;
            _settlementRepo = settlementRepo;
            _executer = executer;
            _orderRepo = orderRepo;
            _offsetRepo = offsetRepo;
            _storageRepo = storageRepo;
            _cycleRepo = cycleRepo;
            _settings = settings;
        }

        private sealed class Tx
        {
            public Guid OrderId { get; init; }
            public decimal Cash { get; init; }
            public long Points { get; init; }
            public decimal Amount => Cash + Points;
            public decimal? Rate { get; init; }
            public Guid? SettlementId { get; init; }
            public bool Refund { get; init; }
            public Guid? MerchantId { get; init; }
            public decimal? Commission { get; init; }
            public PaymentPurpose Purpose { get; init; }
        }

        /// <summary>
        /// Thu/hoàn từng đơn tính theo từng giao dịch với tỷ lệ chốt của chính giao dịch (CommissionMath). FinancialStatus:
        /// Unpaid; Collected (chưa vào kỳ đối soát đã chi trả); Settled (mọi khoản thu/hoàn đã thuộc kỳ đã chi trả);
        /// Adjusted (có khoản thu/hoàn phát sinh sau kỳ đã chi trả, chờ kỳ sau). Số đã/chưa đối soát trả riêng.
        /// </summary>
        public async Task FillAsync<T>(List<T> orders, string role, Guid? merchantId = null) where T : WashOrderResultDto
        {
            if (orders.Count == 0 || role is not ("Admin" or "Merchant"))
                return;
            var ids = orders.Select(x => x.Id).ToList();
            var rateOf = orders.ToDictionary(x => x.Id, x => x.CommissionRateApplied);
            var snapshots = (await _orderRepo.GetListAsync(x => ids.Contains(x.Id))).ToDictionary(x => x.Id);
            var receipts = (await _paymentRepo.GetQueryableAsync())
                .Where(p => ids.Contains(p.OrderId) && p.CompletedAt != null);
            var cycles = (await _cycleRepo.GetListAsync(x => ids.Contains(x.OrderId))).ToLookup(x => x.OrderId);
            var settings = await _settings.GetAsync();
            var now = DateTime.UtcNow;
            var offsets = (await _offsetRepo.GetQueryableAsync()).Where(x => ids.Contains(x.OrderId));
            var txs = await _executer.ToListAsync(receipts.MerchantAllocations(offsets, await _storageRepo.GetQueryableAsync())
                .Select(p => new Tx { OrderId = p.OrderId, Cash = p.Amount, Points = p.Points, SettlementId = p.SettlementId,
                    Commission = p.Commission, Purpose = p.Purpose,
                    Rate = p.FinancialSnapshotBasis != null ? p.CommissionRateSnapshot : null,
                    MerchantId = p.FinancialSnapshotBasis != null ? p.MerchantIdSnapshot : null }));
            txs.AddRange(await _executer.ToListAsync((await _refundRepo.GetQueryableAsync())
                .Where(r => ids.Contains(r.OrderId) && !r.IsDeleted && !r.IsExcessPayment && r.Status == RefundRequestStatus.Refunded)
                .Select(r => new Tx { OrderId = r.OrderId, Cash = r.Amount, Points = r.PointsAmount, SettlementId = r.SettlementId, Refund = true,
                    Commission = r.MerchantCommissionReversed, Purpose = PaymentPurpose.Order,
                    Rate = r.FinancialSnapshotBasis != null ? r.CommissionRateSnapshot : null,
                    MerchantId = r.FinancialSnapshotBasis != null ? r.MerchantIdSnapshot : null })));
            var settlementIds = txs.Where(x => x.SettlementId.HasValue).Select(x => x.SettlementId!.Value).Distinct().ToList();
            var paidSettlements = (await _executer.ToListAsync((await _settlementRepo.GetQueryableAsync())
                .Where(s => settlementIds.Contains(s.Id) && !s.IsDeleted && s.Status == SettlementStatus.Paid).Select(s => s.Id))).ToHashSet();
            foreach (var order in orders)
            {
                var viewerMerchant = merchantId ?? order.MerchantId;
                // Same Merchant scope as reports/settlements: the Merchant snapshotted on each transaction (legacy: the order's).
                // A Merchant only sees money attributed to it; Admin sees every transaction of the order.
                var mine = txs.Where(x => x.OrderId == order.Id &&
                                          (role == "Admin" || (x.MerchantId ?? order.MerchantId) == viewerMerchant)).ToList();
                decimal Net(Tx x) => x.Amount - (x.Commission ?? ((x.Rate ?? rateOf[order.Id]) is { } fallback
                    ? CommissionMath.Of(x.Amount, fallback) : 0m));
                decimal Signed(Tx x) => x.Refund ? -Net(x) : Net(x);
                var collected = mine.Where(x => !x.Refund).Sum(x => x.Amount);
                var back = mine.Where(x => x.Refund).Sum(x => x.Amount);
                order.CollectedLaundryAmount = mine.Where(x => !x.Refund && x.Purpose == PaymentPurpose.Order).Sum(x => x.Amount);
                order.RefundedAmount = back;
                // Transactions without their own snapshot use the rate locked on the order (legacy).
                var rates = mine.Select(x => x.Rate ?? rateOf[order.Id]).ToList();
                order.CommissionOnCollected = rates.All(r => r.HasValue)
                    ? mine.Sum(x => (x.Refund ? -1 : 1) * (x.Commission ??
                        CommissionMath.Of(x.Amount, (x.Rate ?? rateOf[order.Id])!.Value))) : null;
                if (mine.Count == 0 && order.CommissionRateApplied.HasValue) order.CommissionOnCollected = 0m;
                order.MerchantPayoutOnCollected = order.CommissionOnCollected.HasValue ? collected - back - order.CommissionOnCollected.Value : null;
                var settled = mine.Where(x => x.SettlementId.HasValue && paidSettlements.Contains(x.SettlementId.Value)).ToList();
                order.SettledNetAmount = settled.Sum(Signed);
                order.UnsettledNetAmount = mine.Except(settled).Sum(Signed);
                order.FinancialStatus = collected == 0m ? "Unpaid"
                    : settled.Count == mine.Count ? "Settled"
                    : settled.Count > 0 ? "Adjusted"
                    : back > 0m ? "Adjusted" : "Collected";
                order.MerchantFinance = new(mine.Where(x => !x.Refund && x.Purpose == PaymentPurpose.Order).Sum(x => x.Cash),
                    mine.Where(x => !x.Refund).Sum(x => x.Points),
                    mine.Where(x => x.Refund).Sum(x => x.Cash), mine.Where(x => x.Refund).Sum(x => x.Points),
                    order.CollectedLaundryAmount.GetValueOrDefault() - back, order.CommissionOnCollected,
                    order.MerchantPayoutOnCollected, order.FinancialStatus);
                if (!snapshots.TryGetValue(order.Id, out var snapshot)) continue;
                var basis = snapshot.PaymentCommissionBase;
                var rate = snapshot.PaymentCommissionRate;
                decimal? fullCommission = basis.HasValue && rate.HasValue ? CommissionMath.Of(basis.Value, rate.Value) : null;
                var canSeeSnapshot = role == "Admin" || snapshot.PaymentCommissionMerchantId == viewerMerchant;
                var canSeeCancellation = role == "Admin" || snapshot.CancellationFeeMerchantId == null && snapshot.MerchantId == viewerMerchant ||
                    snapshot.CancellationFeeMerchantId == viewerMerchant;
                var cancellationRate = snapshot.CancellationFeeCommissionRate;
                var shopQuotes = StorageCommissionQuote.Build(snapshot, cycles[order.Id], now,
                    OrderOperationalPolicy.Resolve(snapshot, settings));
                var shopCollected = mine.Where(x => x.Purpose == PaymentPurpose.OverdueStorageFee).ToList();
                var shopDue = shopQuotes.Where(x => role == "Admin" || x.MerchantId == viewerMerchant).Sum(x => x.Due);
                var feeCommission = shopCollected.Sum(x => x.Commission ?? 0m);
                var quoteRate = rate ?? snapshot.CommissionRateApplied;
                decimal? shopQuoted = quoteRate.HasValue ? 0m : null;
                var runningBase = Math.Max(0m, (basis ?? snapshot.FinalAmount) - snapshot.PaymentCommissionStorageBase.GetValueOrDefault());
                foreach (var quote in shopQuotes)
                {
                    if (quoteRate is { } qr && (role == "Admin" || quote.MerchantId == viewerMerchant))
                        shopQuoted += quote.Due - (CommissionMath.Of(runningBase + quote.Due, qr) - CommissionMath.Of(runningBase, qr));
                    runningBase += quote.Due;
                }
                order.MerchantFinance = order.MerchantFinance with
                {
                    CommissionSnapshot = canSeeSnapshot && snapshot.PaymentCommissionLockedAt.HasValue
                        ? new("Locked", basis, rate, fullCommission, basis - fullCommission, order.CommissionOnCollected,
                            feeCommission, snapshot.PaymentCommissionLockedAt, snapshot.PaymentCommissionVersion ?? 1)
                        : new(snapshot.PaidAt.HasValue ? "Legacy" : "Provisional", null, null, null, null, null, feeCommission, null, null),
                    StorageShare = shopDue > 0m || shopCollected.Count > 0
                        ? new(shopDue, shopQuoted, shopCollected.Sum(x => x.Cash), feeCommission,
                            shopCollected.Sum(Net), settled.Where(x => x.Purpose == PaymentPurpose.OverdueStorageFee).Sum(Net))
                        : null,
                    CancellationShare = canSeeCancellation && snapshot.CancelledAt.HasValue
                        ? new(snapshot.CancellationFeeEligibility ?? "RequiresReview", snapshot.CancelFeeAmount,
                            snapshot.CancelFeePaidAmount, Math.Max(0m, snapshot.CancelFeeAmount - snapshot.CancelFeePaidAmount),
                            cancellationRate, snapshot.CancellationFeeEligibility == "NotReceived" ||
                                snapshot.CancellationFeeEligibility == "NotConfirmed" ? 0m :
                                cancellationRate.HasValue ? snapshot.CancelFeeAmount -
                                    CommissionMath.Of(snapshot.CancelFeeAmount, cancellationRate.Value) : null,
                            mine.Where(x => x.Purpose == PaymentPurpose.CancellationFee).Sum(x => x.Cash),
                            settled.Where(x => x.Purpose == PaymentPurpose.CancellationFee).Sum(x => x.Cash))
                          {
                              FeeBasis = snapshot.CancellationFeeBasis, LockedAt = snapshot.CancelledAt,
                              Version = snapshot.CancellationFeeEligibility == null ? null : 1
                          }
                        : null
                };
            }
        }
    }
}
