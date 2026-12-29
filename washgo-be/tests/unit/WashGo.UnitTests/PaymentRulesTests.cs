using WashGo.Application.Features.PaymentApplication.Services;
using WashGo.Domain.Entities.Payment;
using WashGo.Domain.Entities.WashOrder;
using WashGo.Domain.Shared.Enums;

namespace WashGo.UnitTests;

public class PaymentGatewayStatusRulesTests
{
    [Theory]
    [InlineData(1006, true)]   // customer denied
    [InlineData(1001, true)]
    [InlineData(1026, true)]
    [InlineData(0, false)]     // success is not a failure
    [InlineData(1000, false)]  // still processing
    [InlineData(7002, false)]
    [InlineData(null, false)]
    public void Momo_final_failures_release_the_session(int? code, bool expected)
    {
        Assert.Equal(expected, PaymentGatewayStatusRules.IsMomoFinalFailure(code));
    }

    [Theory]
    [InlineData("24", "02", true)]   // customer cancelled
    [InlineData("51", "02", true)]   // insufficient balance
    [InlineData("00", "00", false)]
    [InlineData("24", "01", false)]  // unfinished: needs verification
    [InlineData("07", "07", false)]  // suspected fraud: needs verification
    [InlineData("15", "02", true)]   // stayed past the payment deadline
    [InlineData("15", "01", false)]  // unfinished: needs verification
    [InlineData("99", "02", false)]  // unknown code with failed status
    public void VnPay_only_known_declines_are_final(string response, string status, bool expected)
    {
        Assert.Equal(expected, PaymentGatewayStatusRules.IsVnPayFinalFailure(response, status));
    }
}

public class PaymentOutcomeRulesTests
{
    private static PaymentTransaction Tx(PaymentTransactionStatus status, string? reason = null, bool closed = true,
        PaymentPurpose purpose = PaymentPurpose.Order) =>
        new() { Status = status, FailureReason = reason, VerifiedClosedAt = closed ? DateTime.UtcNow : null, Purpose = purpose };

    private static readonly WashOrder Paid = new() { PaymentStatus = PaymentStatus.Paid };
    private static readonly WashOrder Unpaid = new() { PaymentStatus = PaymentStatus.Unpaid };

    [Fact]
    public void Verified_success_applied_to_the_order_is_success()
    {
        Assert.Equal(("Succeeded", "success", "PaymentRecorded"), PaymentOutcomeRules.Classify(Tx(PaymentTransactionStatus.Succeeded), Paid));
    }

    [Fact]
    public void Success_not_applied_to_the_order_needs_review()
    {
        Assert.Equal("ObligationNotApplied", PaymentOutcomeRules.Classify(Tx(PaymentTransactionStatus.Succeeded), Unpaid).ReasonCode);
        Assert.Equal("ObligationNotApplied", PaymentOutcomeRules.Classify(Tx(PaymentTransactionStatus.Succeeded), null).ReasonCode);
    }

    [Fact]
    public void Fee_payments_succeed_without_the_laundry_obligation()
    {
        var fee = Tx(PaymentTransactionStatus.Succeeded, purpose: PaymentPurpose.OverdueStorageFee);
        Assert.Equal("success", PaymentOutcomeRules.Classify(fee, Unpaid).Page);
    }

    [Fact]
    public void Unreconciled_transactions_always_go_to_review()
    {
        var t = Tx(PaymentTransactionStatus.Succeeded);
        t.RequiresReconciliation = true;
        t.ReconciliationReason = "AmountMismatch";
        Assert.Equal(("RequiresReview", "review", "AmountMismatch"), PaymentOutcomeRules.Classify(t, Paid));
        t.ReconciledAt = DateTime.UtcNow;
        Assert.Equal("success", PaymentOutcomeRules.Classify(t, Paid).Page);
        Assert.Equal("PaymentRequiresReview", PaymentOutcomeRules.Classify(Tx(PaymentTransactionStatus.RequiresReview), Paid).ReasonCode);
    }

    [Fact]
    public void Refunds_are_shown_for_review()
    {
        Assert.Equal("PaymentRefunded", PaymentOutcomeRules.Classify(Tx(PaymentTransactionStatus.Refunded), Paid).ReasonCode);
    }

    [Theory]
    [InlineData("VNPay response=24, status=02", "cancelled", "CustomerCancelled")]
    [InlineData("MoMo resultCode=1006: denied", "cancelled", "CustomerCancelled")]
    [InlineData("VNPay response=51, status=02", "failed", "GatewayDeclined")]
    [InlineData("VNPay response=240", "failed", "GatewayDeclined")]
    [InlineData(null, "failed", "GatewayDeclined")]
    public void Verified_failures_distinguish_customer_cancellation(string? reason, string page, string code)
    {
        var r = PaymentOutcomeRules.Classify(Tx(PaymentTransactionStatus.Failed, reason), Unpaid);
        Assert.Equal(page, r.Page);
        Assert.Equal(code, r.ReasonCode);
    }

    [Fact]
    public void Failure_before_a_gateway_session_existed_is_reported_as_such()
    {
        Assert.Equal("SessionNotCreated", PaymentOutcomeRules.Classify(Tx(PaymentTransactionStatus.Failed, closed: false), Unpaid).ReasonCode);
    }

    [Fact]
    public void Pending_states_never_claim_success()
    {
        var waiting = Tx(PaymentTransactionStatus.Pending, closed: false);
        Assert.Equal(("Pending", "pending", "AwaitingGatewayResult"), PaymentOutcomeRules.Classify(waiting, Unpaid));
        waiting.SessionState = PaymentSessionState.Unknown;
        Assert.Equal("PaymentVerificationRequired", PaymentOutcomeRules.Classify(waiting, Unpaid).ReasonCode);
    }
}
