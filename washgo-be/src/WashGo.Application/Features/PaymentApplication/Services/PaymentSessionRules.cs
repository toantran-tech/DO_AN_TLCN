using System.Globalization;
using System.Net;
using WashGo.Application.Contracts.Features.PaymentContracts.Results;
using WashGo.Domain.Entities.Payment;
using WashGo.Domain.Shared.Enums;

namespace WashGo.Application.Features.PaymentApplication.Services;

public static class PaymentSessionRules
{
    public static bool BlocksNewPayment(PaymentTransaction t) => !t.IsDeleted &&
        (t.Status == PaymentTransactionStatus.Pending || t.RequiresReconciliation && !t.ReconciledAt.HasValue);

    public static DateTime? GatewayDate(PaymentTransaction transaction, string key)
    {
        if (!Uri.TryCreate(transaction.PaymentUrl, UriKind.Absolute, out var uri)) return null;
        var value = uri.Query.TrimStart('?').Split('&').Select(x => x.Split('=', 2))
            .FirstOrDefault(x => x.Length == 2 && x[0] == key)?[1];
        return DateTime.TryParseExact(WebUtility.UrlDecode(value), "yyyyMMddHHmmss", CultureInfo.InvariantCulture,
            DateTimeStyles.None, out var date)
            ? new DateTimeOffset(DateTime.SpecifyKind(date, DateTimeKind.Unspecified), TimeSpan.FromHours(7)).UtcDateTime : null;
    }

    /// <summary>Time allowed after the gateway deadline for a payment made at the last moment to be reported.</summary>
    public static readonly TimeSpan UnpaidGrace = TimeSpan.FromMinutes(5);

    public static DateTime? GatewayExpiry(PaymentTransaction t) => t.GatewayExpiresAt ??
        (t.PaymentMethod == PaymentMethod.VnPay ? GatewayDate(t, "vnp_ExpireDate") : null);

    /// <summary>Longer wait when the gateway cannot be asked: a payment is then only known from its IPN.</summary>
    public static readonly TimeSpan UnreachableGrace = TimeSpan.FromMinutes(15);

    /// <summary>Earliest time this answer may close the session; null when it never may or the deadline is unknown.</summary>
    public static DateTime? CloseAt(PaymentTransaction t, GatewayQueryOutcome outcome) => outcome switch
    {
        GatewayQueryOutcome.Unpaid => GatewayExpiry(t) + UnpaidGrace,
        GatewayQueryOutcome.Unreachable => GatewayExpiry(t) + UnreachableGrace,
        _ => null
    };

    /// <summary>Next gateway check: normal back-off, but never later than the time the session may be closed.</summary>
    public static DateTime NextCheckAt(DateTime now, int attempts, int maxAttempts, DateTime? closeAt)
    {
        var next = now.AddSeconds(Math.Min(900, 30 * Math.Pow(2, attempts)));
        return closeAt.HasValue && (attempts >= maxAttempts || next > closeAt) ? closeAt.Value : next;
    }

    public static PaymentSessionDto View(Guid orderId, PaymentPurpose purpose, IReadOnlyCollection<PaymentTransaction> blockers,
        DateTime now, bool live)
    {
        var dto = new PaymentSessionDto { OrderId = orderId, Purpose = purpose, ServerNow = now };
        if (blockers.Count != 1)
        {
            dto.RequiresReconciliation = true;
            dto.ReasonCode = "MultipleSessionsRequireReview";
            return dto;
        }
        var t = blockers.Single();
        dto.SessionId = t.Id; dto.PaymentMethod = t.PaymentMethod; dto.Amount = t.Amount;
        dto.PointsToRedeem = t.PointsToRedeem; dto.TransactionStatus = t.Status; dto.SessionState = t.SessionState;
        dto.ExpiresAt = GatewayExpiry(t);
        dto.RequiresReconciliation = t.RequiresReconciliation;
        var creating = t.SessionState == PaymentSessionState.Creating &&
            t.CreatedOn >= new DateTimeOffset(now.AddMinutes(-2)).ToUnixTimeSeconds();
        var expired = live && t.PaymentMethod == PaymentMethod.VnPay &&
            (dto.ExpiresAt.HasValue ? dto.ExpiresAt <= now : t.CreatedOn < new DateTimeOffset(now.AddMinutes(-15)).ToUnixTimeSeconds());
        dto.CanContinue = !t.RequiresReconciliation && t.SessionState == PaymentSessionState.Ready &&
            !string.IsNullOrWhiteSpace(t.PaymentUrl) && !expired;
        dto.CanVerify = !t.RequiresReconciliation && !creating;
        dto.ReasonCode = t.RequiresReconciliation ? "PaymentRequiresReview" : creating ? "PaymentInitializing" :
            dto.CanContinue ? "PaymentSessionReady" : expired ? "PaymentExpiredRequiresVerification" : "PaymentVerificationRequired";
        dto.RetryAfterSeconds = creating ? 2 : dto.CanVerify ? 10 : null;
        // Replacing a pending/uncertain session is never permitted by a local clock.
        dto.CanCreateReplacement = false;
        return dto;
    }
}
