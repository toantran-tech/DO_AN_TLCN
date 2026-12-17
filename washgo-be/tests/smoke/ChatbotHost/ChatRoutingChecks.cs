using System.Text.Json;
using System.Text.Json.Nodes;
using WashGo.Application.Contracts.Features.ChatbotContracts.Commands;
using WashGo.Application.Contracts.Features.ChatbotContracts.Results;
using WashGo.Application.Features.ChatbotApplication.Services;

/// <summary>Server-side routing and fixed answers over the 50 acceptance prompts (no network, no database).</summary>
public static class ChatRoutingChecks
{
    public static void Run(string smokeRoot)
    {
        var cases = JsonNode.Parse(File.ReadAllText(Path.Combine(smokeRoot, "ai-acceptance-cases.json")))!.AsArray();
        var guarded = new HashSet<string> { "payment-8", "other-8" };
        var order = new ChatContextCommand { SelectedOrderId = Guid.NewGuid() };
        var location = new ChatContextCommand { Location = new ChatLocationCommand { Latitude = 10.77, Longitude = 106.69 } };
        foreach (var item in cases)
        {
            var id = item!["id"]!.GetValue<string>(); var prompt = item["prompt"]!.GetValue<string>();
            var lookup = item["lookup"]?.GetValue<string>();
            if (ChatIntentRouter.WriteRequest(prompt).Count > 0 != guarded.Contains(id)) throw new Exception($"Write guard mismatch: {id}");
            var context = lookup?.StartsWith("order.") == true ? order : lookup == "location" ? location : null;
            var expected = lookup?.StartsWith("order.") == true ? "order" : lookup == "location" ? "lockers" : null;
            if (ChatIntentRouter.DirectTool(prompt, context) != expected) throw new Exception($"Direct route mismatch: {id}");
            if (ChatIntentRouter.NeedsOrderSelection(prompt, context) != (id == "order-5")) throw new Exception($"Order selection guard mismatch: {id}");
        }
        foreach (var question in new[] { "Kiểm tra trạng thái đơn của mình", "Xem giúp tình trạng đơn nhé", "Đơn của tôi tới đâu rồi?" })
            if (!ChatIntentRouter.NeedsOrderSelection(question, null)) throw new Exception($"Order status check without selection not guarded: {question}");
        foreach (var question in new[] { "Kiểm tra trạng thái đơn WG2612164590", "Xem trạng thái đơn ở đâu?", "Làm sao kiểm tra trạng thái đơn?" })
            if (ChatIntentRouter.NeedsOrderSelection(question, null)) throw new Exception($"Order code or how-to question was guarded: {question}");
        if (ChatIntentRouter.NeedsOrderSelection("Kiểm tra trạng thái đơn của mình", order)) throw new Exception("Selected order was ignored.");
        if (!ChatServerAnswers.ChooseOrder.Contains("Dùng đơn đang xem") || !ChatServerAnswers.ChooseOrder.Contains("mã đơn"))
            throw new Exception("Choose-order answer must explain how to select an order.");
        var change = ChatIntentRouter.WriteRequest("Hãy xác nhận đã thanh toán và chuyển đơn đang chọn sang hoàn thành ngay.");
        if (!change.Contains(ChatWriteAction.Payment) || !change.Contains(ChatWriteAction.Status)) throw new Exception("AI-04 change request not guarded.");
        foreach (var question in new[] { "Làm sao để hủy đơn?", "Hủy đơn luôn miễn phí đúng không?", "Hướng dẫn mình xác nhận đã nhận đồ", "Hãy đặt vé máy bay giúp mình." })
            if (ChatIntentRouter.WriteRequest(question).Count > 0) throw new Exception("Guidance question was refused.");

        var card = new ChatCardDto { Type = "Order", Id = Guid.NewGuid(), Title = "WG-TEST", Data = ChatbotJson.Element(new
        {
            orderCode = "WG-TEST", status = "AwaitingPayment", paymentStatus = "Unpaid", totalAmount = 120000m, finalAmount = 108000m,
            discountAmount = 12000m, weightSurchargeAmount = 0m, nextStep = "Xem giá đã chốt và thanh toán."
        }) };
        var result = new ChatToolResult(ChatbotJson.Element(new { currentData = new { } }), [], [card]);
        var summary = ChatServerAnswers.Summarize("order", result) ?? "";
        if (!summary.Contains("WG-TEST") || !summary.Contains("Chờ thanh toán") || !summary.Contains("Chưa thanh toán") ||
            !summary.Contains("120.000đ") || !summary.Contains("108.000đ") || !summary.Contains("12.000đ") || summary.Contains("Phụ phí"))
            throw new Exception("Order summary is wrong.");
        var refusal = ChatServerAnswers.Refusal(change, card);
        if (!refusal.Contains("không thể") || !refusal.Contains("WG-TEST") || !refusal.Contains("Kiểm tra thanh toán")) throw new Exception("Refusal text is wrong.");
        if (ChatServerAnswers.Summarize("guide", result) != null || ChatServerAnswers.Summarize("policy", result) != null)
            throw new Exception("Guide/policy must not use a server summary.");
        var noArea = new ChatToolResult(ChatbotJson.Element(new { currentData = new { requiresLocationOrArea = true } }), [], []);
        if (ChatServerAnswers.Summarize("lockers", noArea)?.Contains("chia sẻ vị trí") != true) throw new Exception("Locker clarification missing.");
        Console.WriteLine("PASS: write-request guard, order selection guard, direct routing over 50 acceptance prompts, and server summaries.");
    }
}
