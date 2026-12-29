using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using WashGo.Application.Features.PaymentApplication.Services;
using WashGo.Domain.Entities.Payment;
using WashGo.Domain.Shared.Enums;

namespace WashGo.UnitTests;

/// <summary>An unpaid VNPay session is released only by an authenticated answer, after its deadline plus the grace period.</summary>
public class VnPayUnpaidSessionTests
{
    private const string Secret = "unit-test-secret-not-a-real-key";
    private static readonly DateTime Now = new(2026, 12, 29, 8, 0, 0, DateTimeKind.Utc);
    private static readonly GatewayQueryRequest Request = new(PaymentMethod.VnPay, "ref-001", 150_000m, Now, "attempt-1");

    private static GatewayQueryResult Query(string response, string status, string amount = "15000000", string reference = "ref-001",
        string merchant = "TESTTMN", string type = "01", string signingSecret = Secret)
    {
        // Same order as the VNPay querydr response checksum.
        var fields = new Dictionary<string, string>
        {
            ["vnp_ResponseId"] = "r1", ["vnp_Command"] = "querydr", ["vnp_ResponseCode"] = response, ["vnp_Message"] = "m",
            ["vnp_TmnCode"] = merchant, ["vnp_TxnRef"] = reference, ["vnp_Amount"] = amount, ["vnp_BankCode"] = "", ["vnp_PayDate"] = "",
            ["vnp_TransactionNo"] = "0", ["vnp_TransactionType"] = type, ["vnp_TransactionStatus"] = status,
            ["vnp_OrderInfo"] = "q", ["vnp_PromotionCode"] = "", ["vnp_PromotionAmount"] = ""
        };
        fields["vnp_SecureHash"] = Convert.ToHexString(HMACSHA512.HashData(Encoding.UTF8.GetBytes(signingSecret),
            Encoding.UTF8.GetBytes(string.Join("|", fields.Values))));
        return PaymentQueryGateway.ValidateVnPay(JsonSerializer.SerializeToElement(fields), Request, "TESTTMN", Secret);
    }

    [Fact]
    public void Signed_not_found_or_incomplete_answers_mean_unpaid()
    {
        Assert.Equal(GatewayQueryOutcome.Unpaid, Query("91", "", amount: "", type: "").Outcome);
        Assert.Equal(GatewayQueryOutcome.Unpaid, Query("91", "").Outcome);
        Assert.Equal(GatewayQueryOutcome.Unpaid, Query("00", "01").Outcome);
    }

    [Fact]
    public void Unauthenticated_or_mismatched_answers_never_mean_unpaid()
    {
        Assert.Equal(GatewayQueryOutcome.Unknown, Query("91", "", signingSecret: "another-secret").Outcome);
        Assert.Equal(GatewayQueryOutcome.Unknown, Query("00", "01", signingSecret: "another-secret").Outcome);
        Assert.Equal(GatewayQueryOutcome.Unknown, Query("91", "", reference: "ref-002").Outcome);
        Assert.Equal(GatewayQueryOutcome.Unknown, Query("91", "", merchant: "OTHER").Outcome);
        Assert.Equal(GatewayQueryOutcome.Unknown, Query("91", "", amount: "1").Outcome);
        Assert.Equal(GatewayQueryOutcome.Unknown, Query("00", "01", amount: "").Outcome);
    }

    [Theory]
    [InlineData("94", "")]
    [InlineData("97", "")]
    [InlineData("99", "")]
    [InlineData("00", "04")]
    [InlineData("00", "05")]
    [InlineData("00", "06")]
    [InlineData("00", "07")]
    public void Other_codes_keep_the_session(string response, string status) =>
        Assert.True(Query(response, status).Outcome is GatewayQueryOutcome.Unknown or GatewayQueryOutcome.Pending);

    [Fact]
    public void Logged_codes_never_echo_free_text_from_the_gateway()
    {
        Assert.Equal("VNPay response=91 status=none signed=True", Query("91", "").GatewayCode);
        Assert.Equal("VNPay response=none status=none signed=False", Query("9\n1", "<x>", signingSecret: "another-secret").GatewayCode);
    }

    [Fact]
    public void Expired_unpaid_session_is_not_shown_as_a_customer_cancellation() =>
        Assert.False(PaymentOutcomeRules.IsCustomerCancellation($"{Query("91", "").GatewayCode}: verified by gateway query"));

    [Fact]
    public void Session_closes_after_the_deadline_later_when_the_gateway_is_unreachable()
    {
        var stored = new PaymentTransaction { PaymentMethod = PaymentMethod.VnPay, GatewayExpiresAt = Now };
        var fromUrl = new PaymentTransaction { PaymentMethod = PaymentMethod.VnPay,
            PaymentUrl = "https://pay.example/vpcpay.html?vnp_ExpireDate=20261229150000" };
        foreach (var t in new[] { stored, fromUrl })
        {
            Assert.Equal(Now.AddMinutes(5), PaymentSessionRules.CloseAt(t, GatewayQueryOutcome.Unpaid));
            Assert.Equal(Now.AddMinutes(15), PaymentSessionRules.CloseAt(t, GatewayQueryOutcome.Unreachable));
        }
    }

    [Theory]
    [InlineData(GatewayQueryOutcome.Unknown)]
    [InlineData(GatewayQueryOutcome.Pending)]
    public void Doubtful_answers_never_close_a_session(GatewayQueryOutcome outcome) =>
        Assert.Null(PaymentSessionRules.CloseAt(new PaymentTransaction { PaymentMethod = PaymentMethod.VnPay, GatewayExpiresAt = Now }, outcome));

    [Theory]
    [InlineData(PaymentMethod.VnPay)]
    [InlineData(PaymentMethod.Momo)]
    public void Session_without_a_known_deadline_is_never_closed_by_time(PaymentMethod method) =>
        Assert.Null(PaymentSessionRules.CloseAt(new PaymentTransaction { PaymentMethod = method }, GatewayQueryOutcome.Unreachable));

    [Fact]
    public void Checks_back_off_but_wait_for_the_deadline_instead_of_running_out()
    {
        Assert.Equal(Now.AddSeconds(60), PaymentSessionRules.NextCheckAt(Now, 1, 5, null));
        Assert.Equal(Now.AddSeconds(900), PaymentSessionRules.NextCheckAt(Now, 9, 10, null));
        var closeAt = Now.AddMinutes(3);
        Assert.Equal(Now.AddSeconds(60), PaymentSessionRules.NextCheckAt(Now, 1, 5, closeAt)); // a payment in progress is still seen quickly
        Assert.Equal(closeAt, PaymentSessionRules.NextCheckAt(Now, 3, 5, closeAt));
        Assert.Equal(closeAt, PaymentSessionRules.NextCheckAt(Now, 5, 5, closeAt));
    }
}
