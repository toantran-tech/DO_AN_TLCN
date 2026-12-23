using WashGo.Application.Features.PaymentApplication.Services;
using WashGo.Domain.Entities.Payment;
using WashGo.Domain.Shared.Enums;

namespace WashGo.UnitTests;

public class PaymentSessionRulesTests
{
    private static readonly DateTime Now = new(2026, 12, 23, 8, 0, 0, DateTimeKind.Utc);
    private static long Unix(DateTime t) => new DateTimeOffset(t).ToUnixTimeSeconds();

    private static PaymentTransaction Ready(DateTime? expiresAt = null) => new()
    {
        PaymentMethod = PaymentMethod.VnPay, Status = PaymentTransactionStatus.Pending, SessionState = PaymentSessionState.Ready,
        Amount = 150_000m, PaymentUrl = "https://sandbox.vnpayment.vn/paymentv2/vpcpay.html?vnp_Amount=15000000",
        GatewayExpiresAt = expiresAt ?? Now.AddMinutes(10), CreatedOn = Unix(Now.AddMinutes(-5))
    };

    [Fact]
    public void Pending_or_unreconciled_sessions_block_a_new_charge()
    {
        Assert.True(PaymentSessionRules.BlocksNewPayment(new PaymentTransaction { Status = PaymentTransactionStatus.Pending }));
        Assert.True(PaymentSessionRules.BlocksNewPayment(new PaymentTransaction { Status = PaymentTransactionStatus.Failed, RequiresReconciliation = true }));
        Assert.False(PaymentSessionRules.BlocksNewPayment(new PaymentTransaction
            { Status = PaymentTransactionStatus.Failed, RequiresReconciliation = true, ReconciledAt = Now }));
        Assert.False(PaymentSessionRules.BlocksNewPayment(new PaymentTransaction { Status = PaymentTransactionStatus.Failed }));
        Assert.False(PaymentSessionRules.BlocksNewPayment(new PaymentTransaction { Status = PaymentTransactionStatus.Pending, IsDeleted = true }));
    }

    [Fact]
    public void Gateway_dates_are_read_as_Vietnam_time()
    {
        var t = new PaymentTransaction { PaymentUrl = "https://pay.example/vpcpay.html?vnp_Amount=1&vnp_ExpireDate=20261223151500" };
        Assert.Equal(new DateTime(2026, 12, 23, 8, 15, 0, DateTimeKind.Utc), PaymentSessionRules.GatewayDate(t, "vnp_ExpireDate"));
        Assert.Null(PaymentSessionRules.GatewayDate(t, "vnp_CreateDate"));
        Assert.Null(PaymentSessionRules.GatewayDate(new PaymentTransaction { PaymentUrl = "not a url" }, "vnp_ExpireDate"));
        Assert.Null(PaymentSessionRules.GatewayDate(new PaymentTransaction { PaymentUrl = "https://x.example/?vnp_ExpireDate=soon" }, "vnp_ExpireDate"));
    }

    [Fact]
    public void Ready_unexpired_session_can_be_continued()
    {
        var dto = PaymentSessionRules.View(Guid.NewGuid(), PaymentPurpose.Order, [Ready()], Now, live: true);
        Assert.True(dto.CanContinue);
        Assert.True(dto.CanVerify);
        Assert.Equal("PaymentSessionReady", dto.ReasonCode);
        Assert.Equal(150_000m, dto.Amount);
        Assert.False(dto.CanCreateReplacement);
    }

    [Fact]
    public void Expired_VnPay_session_must_be_verified_not_continued()
    {
        var dto = PaymentSessionRules.View(Guid.NewGuid(), PaymentPurpose.Order, [Ready(Now.AddSeconds(-1))], Now, live: true);
        Assert.False(dto.CanContinue);
        Assert.Equal("PaymentExpiredRequiresVerification", dto.ReasonCode);
        Assert.Equal(10, dto.RetryAfterSeconds);
    }

    [Fact]
    public void Expiry_falls_back_to_the_signed_url_then_to_fifteen_minutes()
    {
        var fromUrl = Ready();
        fromUrl.GatewayExpiresAt = null;
        fromUrl.PaymentUrl = "https://pay.example/vpcpay.html?vnp_ExpireDate=20261223145959"; // 07:59:59 UTC
        Assert.Equal("PaymentExpiredRequiresVerification",
            PaymentSessionRules.View(Guid.NewGuid(), PaymentPurpose.Order, [fromUrl], Now, live: true).ReasonCode);

        var old = Ready();
        old.GatewayExpiresAt = null;
        old.PaymentUrl = "https://pay.example/vpcpay.html";
        old.CreatedOn = Unix(Now.AddMinutes(-16));
        Assert.False(PaymentSessionRules.View(Guid.NewGuid(), PaymentPurpose.Order, [old], Now, live: true).CanContinue);
    }

    [Fact]
    public void Session_still_being_created_asks_the_client_to_wait()
    {
        var t = Ready();
        t.SessionState = PaymentSessionState.Creating;
        t.CreatedOn = Unix(Now.AddSeconds(-30));
        var dto = PaymentSessionRules.View(Guid.NewGuid(), PaymentPurpose.Order, [t], Now, live: true);
        Assert.False(dto.CanVerify);
        Assert.Equal("PaymentInitializing", dto.ReasonCode);
        Assert.Equal(2, dto.RetryAfterSeconds);
    }

    [Fact]
    public void Reconciliation_or_ambiguous_sessions_are_locked_for_review()
    {
        var t = Ready();
        t.RequiresReconciliation = true;
        var dto = PaymentSessionRules.View(Guid.NewGuid(), PaymentPurpose.Order, [t], Now, live: true);
        Assert.False(dto.CanContinue);
        Assert.False(dto.CanVerify);
        Assert.Equal("PaymentRequiresReview", dto.ReasonCode);
        Assert.Null(dto.RetryAfterSeconds);

        var two = PaymentSessionRules.View(Guid.NewGuid(), PaymentPurpose.Order, [Ready(), Ready()], Now, live: true);
        Assert.True(two.RequiresReconciliation);
        Assert.Equal("MultipleSessionsRequireReview", two.ReasonCode);
    }
}
