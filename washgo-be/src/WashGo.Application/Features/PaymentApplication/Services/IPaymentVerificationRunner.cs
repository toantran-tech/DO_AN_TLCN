namespace WashGo.Application.Features.PaymentApplication.Services;

public interface IPaymentVerificationRunner
{
    /// <summary>Processes one batch of due verification operations and returns how many it picked up.</summary>
    Task<int> DrainVerificationAsync();

    /// <summary>Earliest time an active operation is due for its next attempt or lease recovery; null when none is active.</summary>
    Task<DateTime?> NextVerificationDueAsync();
}
