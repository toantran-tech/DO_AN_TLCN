using System.Data;
using System.Net;
using Volo.Abp.Domain.Repositories;
using Volo.Abp.Uow;
using WashGo.Application.Contracts.Features.PaymentContracts.Results;
using WashGo.Application.Contracts.Features.WashOrderContracts.Results;
using WashGo.Application.Features.WashOrderApplication.Services;
using WashGo.Core.Domain.Shared.Bases;
using WashGo.Domain.Entities.Finance;
using WashGo.Domain.Entities.Payment;
using WashGo.Domain.Entities.WashOrder;
using WashGo.Domain.Shared.Enums;

namespace WashGo.Application.Features.PaymentApplication.Services;

public partial class PaymentAppService
{
    public async Task<BaseResponse<OrderPaymentOverviewDto>> GetOrderPaymentOverviewAsync(Guid orderId)
    {
        if (StaffPaymentRole() == null)
            return new() { StatusCode = HttpStatusCode.Forbidden, Message = "Staff access required." };

        var data = await ReadPaymentOverviewsAsync([orderId], includeFinance: true);
        return data.TryGetValue(orderId, out var overview)
            ? Success(overview) : NotFound<OrderPaymentOverviewDto>("Không tìm thấy đơn hàng.");
    }

    public async Task<Dictionary<Guid, OrderPaymentOverviewTotals>> GetOrderPaymentOverviewTotalsAsync(Guid[] orderIds) =>
        (await ReadPaymentOverviewsAsync(orderIds, includeFinance: false))
        .ToDictionary(x => x.Key, x => x.Value.Totals);

    private string? StaffPaymentRole()
    {
        if (!CurrentUser.Id.HasValue) return null;
        if (CurrentUser.IsInRole("Admin")) return "Admin";
        return CurrentUser.IsInRole("Merchant") ? "Merchant" : null;
    }

    private async Task<Dictionary<Guid, OrderPaymentOverviewDto>> ReadPaymentOverviewsAsync(Guid[] orderIds, bool includeFinance)
    {
        var role = StaffPaymentRole();
        if (role == null || orderIds.Length == 0) return [];
        using var snapshot = UnitOfWorkManager.Begin(requiresNew: true, isTransactional: true,
            isolationLevel: IsolationLevel.RepeatableRead);
        var now = DateTime.UtcNow;
        var merchantId = CurrentUser.Id;
        var query = (await _orders.GetQueryableAsync()).Where(x => orderIds.Contains(x.Id) && !x.IsDeleted);
        if (role == "Merchant")
        {
            if (includeFinance)
            {
                var offsets = await LazyServiceProvider.LazyGetRequiredService<IRepository<MerchantCancellationOffset, Guid>>().GetQueryableAsync();
                var storage = await LazyServiceProvider.LazyGetRequiredService<IRepository<MerchantStorageAllocation, Guid>>().GetQueryableAsync();
                var historicalPayments = (await _transactionRepo.GetQueryableAsync())
                    .MerchantAllocations(offsets, storage)
                    .Where(x => x.CompletedAt != null && x.FinancialSnapshotBasis != null && x.MerchantIdSnapshot == merchantId);
                var historicalRefunds = (await _refundRequestRepo.GetQueryableAsync())
                    .Where(x => !x.IsDeleted && !x.IsExcessPayment && x.Status == RefundRequestStatus.Refunded &&
                        x.FinancialSnapshotBasis != null && x.MerchantIdSnapshot == merchantId);
                query = query.Where(x => x.MerchantId == merchantId || historicalPayments.Any(p => p.OrderId == x.Id) ||
                    historicalRefunds.Any(r => r.OrderId == x.Id));
            }
            else query = query.Where(x => x.MerchantId == merchantId);
        }
        var orders = await AsyncExecuter.ToListAsync(query);
        if (orders.Count == 0) return [];
        var ids = orders.Select(x => x.Id).ToArray();
        var needsConfirmation = (await AsyncExecuter.ToListAsync(RequiringItemConfirmation(query).Select(x => x.Id))).ToHashSet();

        var txQuery = (await _transactionRepo.GetQueryableAsync()).Where(x => ids.Contains(x.OrderId) && !x.IsDeleted);
        var transactions = (await AsyncExecuter.ToListAsync(txQuery)).ToLookup(x => x.OrderId);
        var receipts = (await AsyncExecuter.ToListAsync(txQuery.RevenueAllocations().Where(x => x.CompletedAt != null)))
            .ToLookup(x => x.OrderId);
        var refunds = (await _refundRequestRepo.GetListAsync(x => ids.Contains(x.OrderId) && !x.IsDeleted &&
            x.Status != RefundRequestStatus.Rejected)).ToLookup(x => x.OrderId);
        var verificationRepo = LazyServiceProvider.LazyGetRequiredService<IRepository<PaymentVerification, Guid>>();
        var verifications = (await AsyncExecuter.ToListAsync((await verificationRepo.GetQueryableAsync())
            .Where(x => ids.Contains(x.OrderId) && x.TransactionId != null && x.ParentOperationId == null)
            .Select(x => new { x.Id, x.TransactionId, x.State, x.CreatedAt })))
            .OrderByDescending(x => x.CreatedAt).ThenByDescending(x => x.Id).ToLookup(x => x.TransactionId);

        var settings = await _settings.GetAsync();
        var financeRows = new List<WashOrderResultDto>();
        if (includeFinance)
        {
            financeRows.AddRange(orders.Select(x => new WashOrderResultDto
                { Id = x.Id, MerchantId = x.MerchantId, CommissionRateApplied = x.CommissionRateApplied }));
            await LazyServiceProvider.LazyGetRequiredService<OrderFinanceEnricher>().FillAsync(financeRows, role, merchantId);
        }
        var financeById = financeRows.ToDictionary(x => x.Id);
        var overview = new Dictionary<Guid, OrderPaymentOverviewDto>();
        foreach (var order in orders)
        {
            if (role == "Merchant" && order.MerchantId != merchantId)
            {
                overview.Add(order.Id, new(order.Id, order.OrderCode, order.Revision, null, "Restricted", [],
                    new(0, 0, 0, 0, 0), [], null, [],
                    new(now, "MerchantLedgerOnly", 0m, null, null, null), null, false, false,
                    new(0m, 0m, 0, 0), new(0m, 0m, 0, 0), 0m, financeById[order.Id].MerchantFinance));
                continue;
            }
            var summary = BuildObligations(order, now, OrderOperationalPolicy.Resolve(order, settings),
                needsConfirmation.Contains(order.Id));
            var candidates = transactions[order.Id].Where(PaymentSessionRules.BlocksNewPayment)
                .OrderBy(x => x.CreatedOn).ThenBy(x => x.Id).ToList();
            var recent = candidates.Count > 0 ? candidates : transactions[order.Id]
                .OrderByDescending(x => x.CreatedOn).ThenByDescending(x => x.Id).Take(1).ToList();
            var sessions = recent.Select(t =>
            {
                var view = PaymentSessionRules.View(order.Id, t.Purpose, [t], now, UseLiveGateway);
                var verification = verifications[t.Id].FirstOrDefault()?.State;
                var reason = verification is "Queued" or "Verifying" ? "PaymentVerificationInProgress" : view.ReasonCode;
                return new OrderPaymentOverviewSession(t.Id, t.Purpose, t.Status, t.SessionState, t.Amount,
                    t.PointsToRedeem, t.PointsHeld, view.ExpiresAt, verification,
                    PaymentSessionRules.BlocksNewPayment(t) ? reason : null, t.RequiresReconciliation);
            }).ToList();
            var pricingConfirmed = !needsConfirmation.Contains(order.Id) &&
                (order.IncludedWeightKg is not > 0m || order.ActualWeightKg.HasValue) &&
                (order.ActualsConfirmedAt.HasValue || order.PaymentStatus == PaymentStatus.Paid ||
                    LaundryPaymentDue(order, needsConfirmation.Contains(order.Id)).Error == null);
            overview.Add(order.Id, ProjectPaymentOverview(order, summary, transactions[order.Id], receipts[order.Id],
                refunds[order.Id], candidates, sessions, pricingConfirmed, financeById.GetValueOrDefault(order.Id)));
        }
        await snapshot.CompleteAsync();
        return overview;
    }

    private OrderPaymentOverviewDto ProjectPaymentOverview(WashOrder order, OrderPaymentSummaryDto summary,
        IEnumerable<PaymentTransaction> transactions, IEnumerable<PaymentRevenueAllocation> receipts,
        IEnumerable<RefundRequest> refunds, List<PaymentTransaction> candidates, List<OrderPaymentOverviewSession> sessions,
        bool pricingConfirmed, WashOrderResultDto? finance)
    {
        var reasons = new List<string>();
        var applied = receipts.ToLookup(x => x.Purpose);
        var orderRefunds = refunds.ToLookup(x => x.IsExcessPayment);
        var regularRefund = SummarizeRefunds(orderRefunds[false]);
        var excessRefund = SummarizeRefunds(orderRefunds[true]);
        var lines = new List<OrderPaymentOverviewLine>();
        foreach (var purpose in new[] { PaymentPurpose.Order, PaymentPurpose.OverdueStorageFee, PaymentPurpose.CancellationFee })
        {
            var obligation = summary.Obligations.FirstOrDefault(x => x.Purpose == purpose);
            var paid = obligation?.Paid ?? 0m;
            var cash = applied[purpose].Sum(x => x.Amount);
            var points = applied[purpose].Sum(x => x.Points);
            var offset = purpose == PaymentPurpose.CancellationFee ? Math.Max(0m, paid - cash) : 0m;
            var cashKnown = obligation == null || paid == cash + points + offset;
            if (!cashKnown) reasons.Add("PaymentAllocationIncomplete");
            var applicability = obligation != null ? "Recorded" :
                purpose == PaymentPurpose.Order && order.Status != WashOrderStatus.Cancelled ? "NotYetPayable" : "NotApplicable";
            lines.Add(new(purpose, applicability, obligation?.Due ?? 0m, paid, obligation?.Outstanding ?? 0m,
                cashKnown ? cash : null, points, offset));
        }

        var reconciliation = candidates.Count > 1 || candidates.Any(x => x.RequiresReconciliation);
        if (reconciliation) reasons.Add(candidates.Count > 1 ? "MultipleSessionsRequireReview" : "PaymentRequiresReview");
        var current = candidates.Count == 1 ? candidates[0] : null;
        var held = transactions.Where(x => x.PointsHeld).Sum(x => x.PointsToRedeem);
        long? applicable = reconciliation ? null : 0;
        if (current is { PointsHeld: true } && !reconciliation)
        {
            var session = sessions[0];
            var ready = session.ReasonCode == "PaymentSessionReady" &&
                (session.ExpiresAt == null || session.ExpiresAt > summary.ComputedAt);
            var fits = current.Purpose switch
            {
                PaymentPurpose.Order => current.Amount + current.PointsToRedeem == OutstandingOf(summary, PaymentPurpose.Order),
                PaymentPurpose.Combined => CombinedAllocationApplies(order, current, summary),
                _ => false
            };
            if (ready && fits) applicable = current.PointsToRedeem;
            else reasons.Add("HeldPointsNotApplicable");
        }
        else if (held > 0 && !reconciliation)
        {
            applicable = null;
            reasons.Add("HeldPointsUnattributed");
        }

        decimal? cashPaid = lines.Any(x => x.CashApplied == null) ? null : lines.Sum(x => x.CashApplied);
        decimal? cashOutstanding = applicable.HasValue ? Math.Max(0m, summary.Outstanding - applicable.Value) : null;
        var totals = new OrderPaymentOverviewTotals(summary.ComputedAt,
            reconciliation ? "RequiresReview" : reasons.Count > 0 ? "Partial" : "Complete",
            summary.Outstanding, cashOutstanding, cashPaid, cashPaid + cashOutstanding);
        var pointsView = new OrderPaymentOverviewPoints(held, applied[PaymentPurpose.Order].Sum(x => x.Points),
            regularRefund.PendingPoints, regularRefund.RefundedPoints, orderRefunds[false]
                .Where(x => x.Status == RefundRequestStatus.Refunded).Sum(x => x.RewardPointsReversed));
        var unapplied = transactions.Where(x => x.RequiresReconciliation &&
            (x.Status is PaymentTransactionStatus.Succeeded or PaymentTransactionStatus.Refunded or PaymentTransactionStatus.RequiresReview))
            .Sum(x => x.Amount);

        var merchantFinance = finance?.MerchantFinance;
        if (merchantFinance?.CommissionSnapshot is { Status: "Provisional" } provisional &&
            pricingConfirmed && order.CommissionRateApplied is { } provisionalRate)
        {
            var capturedBase = StaffPaymentRole() == "Admin" ? current?.QuotedCommissionBase : null;
            var estimatedBase = Math.Max(0m, (capturedBase ??
                ((summary.Obligations.FirstOrDefault(x => x.Purpose == PaymentPurpose.Order)?.Due ?? 0m) +
                    (merchantFinance.StorageShare?.GrossQuoted ?? 0m))) - (applicable ?? 0));
            var estimatedCommission = CommissionMath.Of(estimatedBase, provisionalRate);
            merchantFinance = merchantFinance with
            {
                CommissionSnapshot = provisional with
                {
                    Base = estimatedBase, Rate = provisionalRate, Commission = estimatedCommission,
                    AfterCommission = estimatedBase - estimatedCommission
                }
            };
        }
        return new(order.Id, order.OrderCode, order.Revision, order.FinalAmount > 0 ? order.FinalAmount : null,
            pricingConfirmed ? "Confirmed" : "Provisional", lines, pointsView, sessions, current?.Id,
            reasons.Distinct().ToArray(), totals, applicable, summary.Settled, reconciliation, regularRefund, excessRefund,
            unapplied, merchantFinance);
    }

    private static PaymentRefundSummaryDto SummarizeRefunds(IEnumerable<RefundRequest> refunds)
    {
        var pending = refunds.Where(x => x.Status is RefundRequestStatus.Pending or RefundRequestStatus.Approved).ToList();
        var completed = refunds.Where(x => x.Status == RefundRequestStatus.Refunded).ToList();
        return new(pending.Sum(x => x.Amount), completed.Sum(x => x.Amount),
            pending.Sum(x => x.PointsAmount), completed.Sum(x => x.PointsAmount));
    }
}
