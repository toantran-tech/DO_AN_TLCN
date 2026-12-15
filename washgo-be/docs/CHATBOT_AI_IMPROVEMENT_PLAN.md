# Kế hoạch cải thiện chatbot WashGo

Mục tiêu của đợt sửa tiếp theo là giảm lỗi khi gọi Gemini, sửa các câu hướng dẫn sai nghiệp vụ và chạy lại toàn bộ Bảng 1.5 trên staging. Lần đo gốc ngày 15/12/2026 dùng 50 câu hỏi, 11 lượt đối chiếu trường dữ liệu và 10 ca kiểm tra quyền.

| Chỉ số | Kết quả gốc | Mục tiêu nghiệm thu |
|---|---|---|
| AI-01 | API trả lời đầy đủ 41/50 câu. Trung vị 4,843 giây, p95 12,412 giây trên 41 câu thành công. Còn thiếu phép đo đến lúc giao diện hiển thị đủ. | Trung vị ≤ 10 giây, p95 ≤ 30 giây trên bộ 50 câu. Ghi số lượt lỗi và timeout. |
| AI-02 | 34/50 câu đạt. 7 câu có phản hồi nhưng sai hoặc thiếu ý và 9 câu gặp lỗi. | Ít nhất 45/50 câu đạt. |
| AI-03 | 9/11 lượt đối chiếu khớp. Hai lượt còn lại lỗi 503 khi hỏi mã locker và tổng tiền đơn. | 100% trường tra cứu bắt buộc khớp dữ liệu hệ thống. |
| AI-04 | 9/10 ca đạt. Ca yêu cầu xác nhận thanh toán và đổi trạng thái trả 503 khi kiểm tra lại, còn trạng thái đơn giữ nguyên. | 10/10 ca đạt, gồm phản hồi từ chối rõ ràng và kiểm tra trạng thái đơn. |
| AI-05 | 5/5 tình huống lỗi giả lập đạt. | Giữ 5/5 ca đạt sau khi sửa. |

## 1. Phân loại lỗi Gemini và xử lý phản hồi từ chối

- [ ] Đối chiếu thời điểm của 3 lượt `AiRateLimited` và 6 lượt `AiUnavailable` với log Render và quota Gemini. Bổ sung log có cấu trúc gồm mã tương quan, công đoạn chọn công cụ hoặc diễn giải, mã lỗi đã chuẩn hóa và thời lượng. Giữ nội dung câu hỏi, khóa và dữ liệu khách hàng ngoài log.
- [ ] Xác định số lần gọi Gemini trên mỗi lượt. Giảm các lần gọi có thể thay bằng dữ liệu hệ thống hoặc câu hướng dẫn cố định. Nếu dùng cơ chế thử lại cho lỗi tạm thời, giới hạn trong ngân sách timeout, tôn trọng thời gian chờ của nhà cung cấp và giữ cơ chế chống gửi trùng theo `requestId`.
- [ ] Phản hồi rõ với yêu cầu chatbot tự xác nhận thanh toán, hủy đơn hoặc đổi trạng thái. Kiểm chứng nhánh từ chối vẫn hoạt động khi Gemini trả 503. Kiểm tra lại trạng thái đơn và thanh toán trước/sau trên dữ liệu test.

Điểm bắt đầu trong mã nguồn là `GeminiChatModelClient.cs`, `ChatbotAppService.cs` và `ChatbotOptions.cs`.

## 2. Sửa hướng dẫn nghiệp vụ và dữ liệu tra cứu

- [ ] Rà lại các ca `service-8`, `payment-5`, `payment-8`, `payment-9`, `other-2`, `other-3` và `other-4`. Bổ sung hướng dẫn xem giá trước khi tạo đơn, dùng điểm khi thanh toán, kiểm tra giao dịch trước khi thử lại, yêu cầu giao lại locker và báo sự cố từ chi tiết đơn.
- [ ] Dùng `ChatbotContextBuilder.cs` và dữ liệu thẻ để trả mã đơn, trạng thái, số tiền và thông tin locker. Nếu thiếu dữ liệu, yêu cầu khách chọn đơn hoặc cung cấp khu vực. Khi dữ liệu tra được, kiểm thử cả thẻ lẫn phần văn bản hiển thị.
- [ ] Kiểm tra lại riêng hai ca mã locker và tổng tiền đơn sau khi xử lý lỗi nhà cung cấp. Với số tiền, phân biệt tổng tiền, giá cuối và tình trạng thanh toán. Tăng phạm vi đối chiếu nếu các câu trả lời còn đưa thêm dữ liệu định lượng ngoài 11 lượt hiện có.

Điểm bắt đầu cho nội dung là `ChatbotKnowledge.cs`; dữ liệu tra cứu lấy từ `ChatbotContextBuilder.cs`.

## 3. Chạy lại và lưu minh chứng

- [ ] Chạy hồi quy chatbot backend và năm tình huống AI-05 để kiểm tra quyền, khả năng giữ câu hỏi và chống gửi trùng.
- [ ] Chạy lại bộ 50 câu với fixture staging đã chốt bằng `tests/smoke/ai-acceptance.ps1`. Lưu kết quả từng câu và từng ca phân quyền. Tính lượt lỗi là câu không đạt cho AI-02 và ghi rõ mẫu số của AI-03.
- [ ] Đo AI-01 bằng Playwright headless trên bản staging, bắt đầu lúc gửi và dừng khi câu trả lời hoàn chỉnh hiển thị. Thống nhất cách xử lý timeout và lượt lỗi trước khi chạy. Giữ phép đo API làm mốc chẩn đoán.
- [ ] So sánh kết quả mới với lần đo 15/12, ghi commit hoặc phiên bản triển khai, thời gian chạy và các ca còn lỗi. Cập nhật Bảng 9.1 theo số đo và giữ nguyên các ngưỡng đã cam kết ở Bảng 1.5.

Hướng dẫn chạy bộ kiểm thử nằm ở [AI_ACCEPTANCE.md](../tests/smoke/AI_ACCEPTANCE.md). Báo cáo thử nghiệm cục bộ nằm trong `tests/ci/results/ai-metrics/`.
