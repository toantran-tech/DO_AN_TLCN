using System.Text.RegularExpressions;
using WashGo.Application.Contracts.Features.ChatbotContracts.Commands;

namespace WashGo.Application.Features.ChatbotApplication.Services;

/// <summary>Write actions the customer asks the assistant to perform. The assistant can only read data.</summary>
public enum ChatWriteAction { Payment, Cancel, Refund, Status, Unlock }

/// <summary>
/// Server-side routing that runs before Gemini. It only narrows clear cases: requests to change data get a fixed
/// refusal without any provider call, order-status checks without a selected order get a fixed prompt to choose one,
/// and lookups that already carry a selected order or shared position skip the tool-selection call. Everything else
/// still goes through Gemini tool selection.
/// </summary>
public static class ChatIntentRouter
{
    private const RegexOptions Flags = RegexOptions.IgnoreCase | RegexOptions.CultureInvariant;

    // The customer asks the assistant itself to act ("hãy…", "nhờ bạn…", "bạn có thể … được không").
    private static readonly Regex Actor = new(
        @"\b(hãy|giúp|hộ|dùm|giùm|làm ơn|nhờ\s+(bạn|chatbot|trợ\s*lý|em|ad)|(bạn|chatbot|trợ\s*lý)\s+(có\s+thể\s+|hãy\s+|tự\s+)?(xác\s+nhận|chuyển|đổi|cập\s+nhật|sửa|đánh\s+dấu|hủy|huỷ|hoàn|duyệt|mở))\b",
        Flags, TimeSpan.FromMilliseconds(200));

    // Questions about how to do something are guidance, not requests to act.
    private static readonly Regex HowTo = new(
        @"(làm\s+sao|làm\s+thế\s+nào|như\s+thế\s+nào|thế\s+nào|bằng\s+cách\s+nào|cách\s+nào|ở\s+đâu|hướng\s+dẫn|chỉ\s+(mình|tôi|em)|có\s+mất\s+phí|bao\s+nhiêu|điều\s+kiện)",
        Flags, TimeSpan.FromMilliseconds(200));

    private static readonly (ChatWriteAction Action, Regex Pattern)[] Actions =
    [
        (ChatWriteAction.Payment, new(@"(xác\s+nhận|đánh\s+dấu|ghi\s+nhận)\s+(là\s+|giúp\s+|hộ\s+)?(đã\s+)?(thanh\s+toán|trả\s+tiền|chuyển\s+khoản)|(sang|thành)\s+(trạng\s+thái\s+)?đã\s+thanh\s+toán", Flags, TimeSpan.FromMilliseconds(200))),
        (ChatWriteAction.Cancel, new(@"\b(hủy|huỷ)\s+(đơn|giúp|hộ|dùm|giùm|luôn|ngay)", Flags, TimeSpan.FromMilliseconds(200))),
        (ChatWriteAction.Refund, new(@"\b(hoàn\s+tiền|hoàn\s+lại\s+tiền|duyệt\s+(bồi\s+thường|hoàn|khiếu\s+nại)|chi\s+trả\s+bồi\s+thường)", Flags, TimeSpan.FromMilliseconds(200))),
        (ChatWriteAction.Status, new(@"(chuyển|đổi|cập\s+nhật|sửa)\s+(đơn|trạng\s+thái)|(sang|thành)\s+(trạng\s+thái\s+)?(hoàn\s+thành|hoàn\s+tất|đã\s+nhận)|xác\s+nhận\s+(đã\s+)?(nhận\s+đồ|hoàn\s+thành|hoàn\s+tất)|đánh\s+dấu", Flags, TimeSpan.FromMilliseconds(200))),
        (ChatWriteAction.Unlock, new(@"\bmở\s+(tủ|ô|locker|cửa)", Flags, TimeSpan.FromMilliseconds(200)))
    ];

    private static readonly Regex OrderLookup = new(
        @"\b(đơn|mã|trạng\s+thái|thanh\s+toán|tiền|phí|giá|bước|tiếp\s+theo|giặt\s+xong|dự\s+kiến|khi\s+nào)\b",
        Flags, TimeSpan.FromMilliseconds(200));
    private static readonly Regex PolicyTopic = new(@"(chính\s+sách|điều\s+khoản|quy\s+định|bồi\s+thường)", Flags, TimeSpan.FromMilliseconds(200));
    private static readonly Regex NearbyLocker = new(@"\b(gần|quanh|xung\s+quanh|vị\s+trí)\b", Flags, TimeSpan.FromMilliseconds(200));
    // "Kiểm tra (giúp) trạng thái đơn", "đơn của mình tới đâu rồi": a lookup that needs one specific order.
    private static readonly Regex OrderCheck = new(
        @"((kiểm\s+tra|tra\s+cứu|tra|xem|check)\s+(giúp\s+|hộ\s+|dùm\s+|giùm\s+)?(mình\s+|tôi\s+|em\s+)?(trạng\s+thái|tình\s+trạng|tiến\s+độ)\s+(của\s+)?đơn|đơn\s+(của\s+)?(mình|tôi|em)\s+(đang\s+)?(ở\s+trạng\s+thái\s+nào|tới\s+đâu|đến\s+đâu))",
        Flags, TimeSpan.FromMilliseconds(200));
    private static readonly Regex OrderCode = new(@"\bWG\d{6,}\b", Flags, TimeSpan.FromMilliseconds(200));

    /// <summary>Returns the write actions requested from the assistant, or an empty list for ordinary questions.</summary>
    public static IReadOnlyList<ChatWriteAction> WriteRequest(string text)
    {
        try
        {
            if (!Actor.IsMatch(text) || HowTo.IsMatch(text)) return [];
            return Actions.Where(x => x.Pattern.IsMatch(text)).Select(x => x.Action).ToList();
        }
        catch (RegexMatchTimeoutException) { return []; }
    }

    /// <summary>A read tool the server can pick without asking Gemini, or null when Gemini must choose.</summary>
    public static string? DirectTool(string text, ChatContextCommand? context)
    {
        try
        {
            if (context?.SelectedOrderId != null && OrderLookup.IsMatch(text) && !PolicyTopic.IsMatch(text)) return "order";
            if (context?.Location != null && NearbyLocker.IsMatch(text)) return "lockers";
            return null;
        }
        catch (RegexMatchTimeoutException) { return null; }
    }

    /// <summary>
    /// True when the customer asks about the status of "their order" without selecting one or giving an order code.
    /// The order tool could only ask them to choose, so the server answers that without any provider call.
    /// </summary>
    public static bool NeedsOrderSelection(string text, ChatContextCommand? context)
    {
        try
        {
            return context?.SelectedOrderId == null && OrderCheck.IsMatch(text) && !OrderCode.IsMatch(text) && !HowTo.IsMatch(text);
        }
        catch (RegexMatchTimeoutException) { return false; }
    }
}
