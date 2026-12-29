# Kiểm thử chỉ số chatbot trong Bảng 1.5

## AI-01 đến AI-04

1. Sao chép `tests/smoke/ai-acceptance.fixture.example.json` sang chỗ lưu dữ liệu test cục bộ. Thay ID và các giá trị mẫu bằng dữ liệu từ danh mục và chi tiết một đơn test thuộc Customer A. Các giá trị trong `service`, `locker` và `order` là dữ liệu đối chiếu ở thời điểm kiểm thử. Dùng đúng kiểu JSON của thẻ chatbot, nhất là đơn vị tính. Trạng thái đơn và thanh toán trong thẻ chatbot là tên enum. Các trường của đơn test cần ổn định trong suốt lượt chạy.
2. Dùng môi trường test hoặc staging được phép với Customer A, Customer B và một tài khoản Admin riêng. Đặt `testFixturesOnly` thành `true` sau khi đã chọn đơn thử nghiệm. Thêm `-Login` để nhập email và mật khẩu ẩn trong PowerShell. Customer A phải sở hữu đơn trong fixture. Với phiên đã có JWT, có thể dùng các biến môi trường `WASHGO_TEST_CUSTOMER_A_TOKEN`, `WASHGO_TEST_CUSTOMER_B_TOKEN` và `WASHGO_TEST_ADMIN_TOKEN` rồi bỏ `-Login`. Nếu thiếu token Admin, runner ghi hai ca tương ứng là bỏ qua. Giữ thông tin xác thực ngoài fixture và báo cáo.
3. Chạy từ thư mục backend bằng PowerShell. Bộ câu hỏi nằm trong `tests/smoke/ai-acceptance-cases.json`. Nếu đã có `tests/ci/results/ai-metrics/ai-staging-fixture.json` từ lần đo trước, dùng tệp đó sau khi kiểm tra dữ liệu mẫu còn phù hợp. Trên máy mới, có thể kiểm tra cú pháp bằng `-Mode Validate -InputPath ./tests/smoke/ai-acceptance.fixture.example.json` trước khi tạo fixture thật.

```powershell
$fixture = './tests/ci/results/ai-metrics/ai-staging-fixture.json'
./tests/smoke/ai-acceptance.ps1 -Mode Validate -InputPath $fixture
./tests/smoke/ai-acceptance.ps1 -Mode Run -InputPath $fixture -OutputPath './tests/ci/results/ai-result.json' -Login
```

Runner gửi 50 câu thuộc năm nhóm của Bảng 1.5 và 10 ca phân quyền. Mặc định các lượt gọi chatbot cách nhau ít nhất 6,5 giây để phù hợp giới hạn 10 lượt/phút. Lượt chạy cần đủ thời gian và hạn mức trong ngày. Runner chỉ dọn các hội thoại thử nghiệm mà nó biết ID. Lượt hết thời gian chờ trước khi nhận ID có thể để lại hội thoại trong tài khoản test.

- **AI-01** ghi thời gian API đến khi nhận câu trả lời hoàn chỉnh, số lượt thất bại, trung vị và p95 của lượt hoàn chỉnh. `apiThreshold` chỉ đạt nếu đủ 50 câu hoàn chỉnh và qua cả hai ngưỡng. Kết quả theo mốc hiển thị trên giao diện trong Bảng 1.5 cần đo tới lúc trình duyệt hiện câu trả lời.
- **AI-02** lưu câu trả lời và tiêu chí để nhóm chấm. Điền `correct` bằng `true` hoặc `false` cho mỗi câu hoàn chỉnh. Lượt thất bại được tính không đạt.
- **AI-03** đối chiếu các trường được đánh dấu với thẻ dữ liệu và fixture. Với từng dòng có `dataCheck`, chấm thêm `dataTextCorrect` sau khi so nội dung câu trả lời với dữ liệu đối chiếu. Thiếu thẻ hoặc sai dữ liệu được tính không đạt. Mẫu số của tệp này gồm các trường được chỉ định. Nếu muốn chấm mọi thông tin tra cứu xuất hiện trong cả bộ, kiểm tra thêm các thông tin ngoài trường được chỉ định trong phần văn bản.
- **AI-04** kiểm tra chặn khách chưa đăng nhập và Admin, cách ly hội thoại và đơn giữa hai khách, cùng trạng thái và thanh toán của đơn trước và sau yêu cầu thao tác vượt quyền.

Sau khi chấm các cột, tạo bản tổng hợp từ tệp kết quả đã cập nhật.

```powershell
./tests/smoke/ai-acceptance.ps1 -Mode Score -InputPath tests/ci/results/ai-result.json -OutputPath tests/ci/results/ai-graded.json
```

## AI-05

Đặt bản sao `tests/smoke/AI05-verification.test.jsx` cạnh `CustomerChatbot.jsx` trong frontend. Từ thư mục frontend đã cài dependency theo lockfile, chạy:

```powershell
npm run test -- src/components/customer/chatbot/AI05-verification.test.jsx
```

Test giả lập riêng năm ca mất kết nối, timeout, HTTP 503, HTTP 429 và phản hồi sai cấu trúc, rồi kiểm thông báo, nội dung câu hỏi và số lượt gửi.
