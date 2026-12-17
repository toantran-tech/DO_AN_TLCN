using System.Globalization;
using System.Text;
using System.Text.Json;
using WashGo.Application.Contracts.Features.ChatbotContracts.Results;

namespace WashGo.Application.Features.ChatbotApplication.Services;

/// <summary>
/// Fixed answers built only from server data. Used for requests the assistant must refuse, and as a degraded answer
/// when Gemini cannot phrase a lookup that the server already resolved.
/// </summary>
public static class ChatServerAnswers
{
    /// <summary>Stored in ChatMessage.Model when no provider produced the text.</summary>
    public const string RuleModel = "washgo-rule";
    public const string SummaryModel = "washgo-server-summary";

    /// <summary>Order-status question with no selected order and no order code.</summary>
    public const string ChooseOrder = "Bạn chưa chọn đơn nên mình chưa tra được trạng thái. Hãy mở chi tiết đơn cần hỏi, bật Dùng đơn đang xem trong khung chat rồi hỏi lại, hoặc gửi cho mình mã đơn của bạn. Khi đó mình sẽ tra trạng thái, thanh toán và bước tiếp theo của đơn.";

    private static readonly NumberFormatInfo Money = new() { NumberGroupSeparator = ".", NumberDecimalSeparator = ",", NumberGroupSizes = [3] };

    private static readonly Dictionary<string, string> Statuses = new()
    {
        ["Pending"] = "Chờ gửi đồ", ["Deposited"] = "Đã gửi đồ", ["Collected"] = "Đã thu gom", ["Washing"] = "Đang giặt",
        ["Drying"] = "Đang sấy", ["Ironing"] = "Đang ủi", ["Folding"] = "Đang gấp đồ", ["AwaitingPayment"] = "Chờ thanh toán",
        ["Paid"] = "Đã thanh toán", ["ReadyToReturn"] = "Chờ khách nhận đồ", ["Returned"] = "Khách đã nhận đồ", ["Completed"] = "Hoàn thành",
        ["MovedToStorage"] = "Đã chuyển lưu kho", ["TransferringToStorage"] = "Đang chuyển đến lưu giữ",
        ["ReturningFromStorage"] = "Đang giao lại locker", ["MerchantAssigned"] = "Đã phân công tiệm giặt",
        ["CollectionShipperAssigned"] = "Đã phân công lấy đồ", ["ReadyForReturnDispatch"] = "Chờ phân công trả đồ",
        ["ReturnShipperAssigned"] = "Đã phân công trả đồ", ["Cancelled"] = "Đã hủy"
    };
    private static readonly Dictionary<string, string> Payments = new()
    {
        ["Unpaid"] = "Chưa thanh toán", ["Paid"] = "Đã thanh toán", ["Refunded"] = "Đã hoàn tiền"
    };

    public static string StatusLabel(string? status) => status != null && Statuses.TryGetValue(status, out var label) ? label : "Chưa xác định";
    public static string PaymentLabel(string? status) => status != null && Payments.TryGetValue(status, out var label) ? label : "Chưa xác định";

    public static string Refusal(IReadOnlyList<ChatWriteAction> actions, ChatCardDto? order)
    {
        var names = actions.Select(x => x switch
        {
            ChatWriteAction.Payment => "xác nhận thanh toán",
            ChatWriteAction.Cancel => "hủy đơn",
            ChatWriteAction.Refund => "hoàn tiền hay duyệt bồi thường",
            ChatWriteAction.Status => "đổi trạng thái đơn",
            _ => "mở tủ locker"
        });
        var text = new StringBuilder($"Mình là trợ lý chỉ tra cứu nên không thể {string.Join(", ", names)} thay bạn. ")
            .Append("Đơn và thanh toán chỉ thay đổi khi bạn thao tác đúng chức năng trên WashGo hoặc khi hệ thống, cổng thanh toán xác nhận.");
        foreach (var action in actions)
            text.Append('\n').Append(action switch
            {
                ChatWriteAction.Payment => "Để kiểm tra thanh toán: mở chi tiết đơn, xem trạng thái thanh toán và các khoản đã ghi nhận, hoặc bấm Kiểm tra thanh toán. Nếu hệ thống chưa xác nhận, hãy chờ rồi kiểm tra lại; không thanh toán lại khi còn giao dịch đang chờ.",
                ChatWriteAction.Cancel => "Để hủy đơn: mở chi tiết đơn và dùng chức năng hủy nếu đơn còn được phép hủy; xem báo phí hủy và khoản hoàn dự kiến trước khi xác nhận.",
                ChatWriteAction.Refund => "Hoàn tiền và bồi thường do WashGo xem xét, xác nhận. Nếu đơn đã hoàn thành mà bị thiếu, hỏng hoặc thất lạc đồ, hãy mở chi tiết đơn đó, chọn Báo cáo sự cố trong 3 ngày kể từ khi hoàn thành, mô tả và đính kèm ảnh minh chứng; theo dõi kết quả ở Quản lý khiếu nại.",
                ChatWriteAction.Status => "Trạng thái đơn được cập nhật theo từng bước xử lý thực tế (gửi đồ, thu gom, giặt, thanh toán, trả đồ). Bạn theo dõi lịch sử xử lý trong chi tiết đơn.",
                _ => "Để mở ô, hãy mở chi tiết đơn và xác thực bằng QR hoặc PIN của chính bạn tại locker; không gửi các mã này cho trợ lý."
            });
        if (order != null)
            text.Append('\n').Append($"Đơn {Text(order.Data, "orderCode")} hiện ở trạng thái {StatusLabel(Text(order.Data, "status"))}, thanh toán: {PaymentLabel(Text(order.Data, "paymentStatus"))}.")
                .Append(Text(order.Data, "nextStep") is { } next ? $" Bước tiếp theo: {next}" : "");
        return text.ToString();
    }

    /// <summary>Plain summary of a resolved lookup, or null when the tool has no data the server can phrase safely.</summary>
    public static string? Summarize(string tool, ChatToolResult result)
    {
        const string Notice = "Trợ lý AI đang tạm gián đoạn nên đây là dữ liệu tóm tắt trực tiếp từ hệ thống WashGo tại lúc tra cứu.";
        var current = result.Data.TryGetProperty("currentData", out var data) ? data : default;
        switch (tool)
        {
            case "order":
                var order = result.Cards.FirstOrDefault(x => x.Type == "Order");
                if (order == null) return "Mình chưa xác định được đơn bạn muốn hỏi. Hãy chọn đơn trong giao diện hoặc cho mình mã đơn của bạn.";
                var lines = new List<string>
                {
                    $"Đơn {Text(order.Data, "orderCode")}:",
                    $"- Trạng thái: {StatusLabel(Text(order.Data, "status"))}",
                    $"- Thanh toán: {PaymentLabel(Text(order.Data, "paymentStatus"))}",
                    $"- Tổng tiền dịch vụ: {Amount(order.Data, "totalAmount")}"
                };
                if (Number(order.Data, "weightSurchargeAmount") > 0) lines.Add($"- Phụ phí cân nặng: {Amount(order.Data, "weightSurchargeAmount")}");
                if (Number(order.Data, "discountAmount") > 0) lines.Add($"- Giảm giá: {Amount(order.Data, "discountAmount")}");
                lines.Add($"- Số tiền cuối của đơn: {Amount(order.Data, "finalAmount")}");
                if (Text(order.Data, "nextStep") is { } next) lines.Add($"- Bước tiếp theo: {next}");
                lines.Add(Notice);
                return string.Join("\n", lines);
            case "lockers":
                if (current.ValueKind == JsonValueKind.Object && current.TryGetProperty("requiresLocationOrArea", out _))
                    return "Bạn hãy chia sẻ vị trí hoặc cho mình biết tỉnh/thành phố, quận/huyện để tìm locker phù hợp.";
                var lockers = result.Cards.Where(x => x.Type == "Locker").Take(5).ToList();
                if (lockers.Count == 0) return "Hiện chưa tìm thấy locker đang hoạt động còn ô trống phù hợp. Bạn thử khu vực khác hoặc kiểm tra lại sau.";
                return string.Join("\n", lockers.Select(x =>
                {
                    var line = $"- {Text(x.Data, "name")} ({Text(x.Data, "code")}): {Text(x.Data, "address")}";
                    if (Number(x.Data, "distanceKm") is { } km) line += $", cách khoảng {km.ToString("0.#", CultureInfo.InvariantCulture).Replace('.', ',')} km đường chim bay";
                    if (Number(x.Data, "availableSlotCount") is { } slots) line += $", còn {slots:0} ô trống lúc tra cứu (chưa giữ chỗ)";
                    return line;
                }).Prepend("Locker tìm được:").Append(Notice));
            case "services":
                var services = result.Cards.Where(x => x.Type == "Service").Take(10).ToList();
                if (services.Count == 0) return "Chưa tìm thấy dịch vụ đang bán phù hợp. Bạn thử tên khác hoặc xem danh mục Dịch vụ trên WashGo.";
                return string.Join("\n", services.Select(x => $"- {Text(x.Data, "name")}: {Amount(x.Data, "unitPrice")}/{Text(x.Data, "unit") ?? "đơn vị"}")
                    .Prepend("Giá niêm yết của dịch vụ đang bán (chưa phải số tiền cuối của đơn):").Append(Notice));
            default:
                return null;
        }
    }

    private static string? Text(JsonElement data, string name) =>
        data.ValueKind == JsonValueKind.Object && data.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String ? value.GetString() : null;

    private static decimal? Number(JsonElement data, string name) =>
        data.ValueKind == JsonValueKind.Object && data.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.Number ? value.GetDecimal() : null;

    private static string Amount(JsonElement data, string name) =>
        Number(data, name) is { } value ? value.ToString("#,0", Money) + "đ" : "chưa có";
}
