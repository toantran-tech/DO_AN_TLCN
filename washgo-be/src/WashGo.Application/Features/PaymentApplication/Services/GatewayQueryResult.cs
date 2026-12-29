using WashGo.Domain.Shared.Enums;

namespace WashGo.Application.Features.PaymentApplication.Services;

/// <summary>
/// Unpaid = an authenticated answer that no payment was completed yet; Unreachable = no answer at all (network or timeout).
/// Neither is final before the session deadline.
/// </summary>
public enum GatewayQueryOutcome { Unknown, Pending, Succeeded, Failed, Unpaid, Unreachable }

/// <summary>GatewayCode keeps the provider result code of a verified failure (e.g. MoMo 1006 = customer cancelled) or the VNPay codes of an unresolved answer, for logs.</summary>
public sealed record GatewayQueryResult(GatewayQueryOutcome Outcome, string ReasonCode, string? ProviderTransactionId = null, string? GatewayCode = null);

public sealed record GatewayQueryRequest(PaymentMethod Method, string Reference, decimal Amount,
    DateTime? CreatedAt, string AttemptId);
