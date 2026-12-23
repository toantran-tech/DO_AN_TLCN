using System.Net;
using System.Security.Cryptography;
using System.Text;
using WashGo.Application.Features.PaymentApplication.Services;

namespace WashGo.UnitTests;

/// <summary>The VNPay IPN/return signature is the only proof that a payment result came from VNPay.</summary>
public class VnPaySignatureTests
{
    private const string Secret = "unit-test-secret-not-a-real-key";

    private static Dictionary<string, string> Signed(string secret = Secret)
    {
        var fields = new SortedDictionary<string, string>(StringComparer.Ordinal)
        {
            ["vnp_Amount"] = "15000000", ["vnp_BankCode"] = "NCB", ["vnp_OrderInfo"] = "Thanh toan don WG-001",
            ["vnp_ResponseCode"] = "00", ["vnp_TmnCode"] = "TESTTMN", ["vnp_TransactionStatus"] = "00", ["vnp_TxnRef"] = "ref-001"
        };
        var query = string.Join("&", fields.Select(x => $"{WebUtility.UrlEncode(x.Key)}={WebUtility.UrlEncode(x.Value)}"));
        var hash = Convert.ToHexString(HMACSHA512.HashData(Encoding.UTF8.GetBytes(secret), Encoding.UTF8.GetBytes(query)));
        return new Dictionary<string, string>(fields) { ["vnp_SecureHash"] = hash, ["vnp_SecureHashType"] = "HmacSHA512" };
    }

    [Fact]
    public void Genuine_signature_is_accepted_in_any_hex_case()
    {
        var p = Signed();
        Assert.True(PaymentAppService.VerifyVnPaySignature(p, Secret));
        p["vnp_SecureHash"] = p["vnp_SecureHash"].ToLowerInvariant();
        Assert.True(PaymentAppService.VerifyVnPaySignature(p, Secret));
    }

    [Fact]
    public void Non_vnp_parameters_are_not_part_of_the_signature()
    {
        var p = Signed();
        p["utm_source"] = "mail";
        Assert.True(PaymentAppService.VerifyVnPaySignature(p, Secret));
    }

    [Theory]
    [InlineData("vnp_Amount", "1500000000")]      // amount inflated
    [InlineData("vnp_ResponseCode", "24")]        // result flipped
    [InlineData("vnp_TxnRef", "ref-002")]         // applied to another payment
    public void Tampered_fields_are_rejected(string key, string value)
    {
        var p = Signed();
        p[key] = value;
        Assert.False(PaymentAppService.VerifyVnPaySignature(p, Secret));
    }

    [Fact]
    public void Added_vnp_field_is_rejected()
    {
        var p = Signed();
        p["vnp_PayDate"] = "20261223150000";
        Assert.False(PaymentAppService.VerifyVnPaySignature(p, Secret));
    }

    [Fact]
    public void Signature_from_another_secret_is_rejected()
    {
        Assert.False(PaymentAppService.VerifyVnPaySignature(Signed("other-secret"), Secret));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("abc")]
    public void Missing_or_short_hash_is_rejected(string? hash)
    {
        var p = Signed();
        if (hash == null) p.Remove("vnp_SecureHash"); else p["vnp_SecureHash"] = hash;
        Assert.False(PaymentAppService.VerifyVnPaySignature(p, Secret));
    }

    [Fact]
    public void Non_hex_hash_of_right_length_is_rejected()
    {
        var p = Signed();
        p["vnp_SecureHash"] = new string('z', 128);
        Assert.False(PaymentAppService.VerifyVnPaySignature(p, Secret));
    }
}
