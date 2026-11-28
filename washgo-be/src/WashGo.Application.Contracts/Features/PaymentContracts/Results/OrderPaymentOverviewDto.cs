using System;
using System.Collections.Generic;
using WashGo.Domain.Shared.Enums;

namespace WashGo.Application.Contracts.Features.PaymentContracts.Results;

public sealed record OrderPaymentOverviewTotals(DateTime ComputedAt, string DataStatus, decimal GrossOutstanding,
    decimal? CashOutstandingAfterPoints, decimal? CashPaid, decimal? CashTargetTotal);

public sealed record OrderPaymentOverviewLine(PaymentPurpose Purpose, string Applicability, decimal Due,
    decimal Paid, decimal Outstanding, decimal? CashApplied, long PointsApplied, decimal OffsetApplied);

public sealed record OrderPaymentOverviewPoints(long Held, long Redeemed, long PendingReturn, long Returned,
    long RewardsReversed)
{
    public int VndPerPoint => 1;
    public long NetRedeemed => Redeemed - Returned;
}

public sealed record OrderPaymentOverviewSession(Guid Id, PaymentPurpose Purpose, PaymentTransactionStatus Status,
    PaymentSessionState SessionState, decimal CashAmount, long PointsToRedeem, bool PointsHeld, DateTime? ExpiresAt,
    string? VerificationState, string? ReasonCode, bool RequiresReconciliation);

public sealed record OrderPaymentOverviewFinance(decimal CashCollected, long PointsFunded, decimal CashRefunded,
    long PointsRefunded, decimal NetServiceValue, decimal? Commission, decimal? Payout, string? SettlementStatus);

public sealed record OrderPaymentOverviewDto(Guid OrderId, string OrderCode, long Revision,
    decimal? ServiceValueBeforePoints, string ServicePricingState, List<OrderPaymentOverviewLine> Obligations,
    OrderPaymentOverviewPoints Points, List<OrderPaymentOverviewSession> Sessions, Guid? CurrentSessionId,
    IReadOnlyList<string> ReasonCodes, OrderPaymentOverviewTotals Totals, long? HeldPointsApplicable,
    bool ObligationSettled, bool RequiresReconciliation, PaymentRefundSummaryDto Refunds,
    PaymentRefundSummaryDto ExcessRefunds, decimal UnappliedCash, OrderPaymentOverviewFinance? MerchantFinance)
{
    public string Currency => "VND";
}
