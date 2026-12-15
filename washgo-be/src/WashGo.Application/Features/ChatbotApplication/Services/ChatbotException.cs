namespace WashGo.Application.Features.ChatbotApplication.Services;

/// <summary>Normalized chatbot failure. Provider details stay internal; only <see cref="Code"/> reaches the client.</summary>
public class ChatbotException(string code, bool transient = false, TimeSpan? retryAfter = null, int? providerStatus = null) : Exception(code)
{
    public string Code { get; } = code;
    /// <summary>The provider rejected the call before doing the work (429/5xx), so one more attempt is safe.</summary>
    public bool Transient { get; } = transient;
    /// <summary>Wait time requested by the provider, if it sent one.</summary>
    public TimeSpan? RetryAfter { get; } = retryAfter;
    public int? ProviderStatus { get; } = providerStatus;
}
