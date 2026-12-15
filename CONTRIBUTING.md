# Hướng dẫn đóng góp — WashGo Backend

Tài liệu này ghi lại các quy ước mà nhóm áp dụng khi phát triển backend WashGo (.NET 8, ABP, Entity Framework Core, PostgreSQL). Mọi thay đổi gửi vào repository cần tuân theo các quy ước dưới đây.

## 1. Nhánh

| Nhánh | Vai trò |
|---|---|
| `main` | Bản ổn định dùng để bàn giao, demo và tự động triển khai lên staging (Render). Chỉ nhận code qua Pull Request từ `develop`. |
| `develop` | Nhánh tích hợp. Mọi nhánh chức năng được gộp vào đây qua Pull Request. |
| `<loại>/<thành-viên>/<chức-năng>` | Nhánh làm việc, tách từ `develop` mới nhất. Ví dụ: `feat/ngochuu/order_assignment`, `fix/toantran/payment_ipn`, `docs/toantran/staging_guide`. |

- `<loại>` dùng cùng tập giá trị với commit: `feat`, `fix`, `test`, `docs`, `refactor`, `chore`, `ci`, `perf`.
- Mỗi nhánh chỉ phục vụ một chức năng hoặc một lỗi. Nhánh nên được gộp trong 1–2 ngày để tránh xung đột lớn.
- Luôn `git pull` nhánh `develop` trước khi tách nhánh mới. Khi `develop` có thay đổi, gộp `develop` vào nhánh của mình và tự giải quyết xung đột trước khi yêu cầu review.
- Không push trực tiếp lên `main`; hạn chế push trực tiếp lên `develop`.

## 2. Commit message

Theo [Conventional Commits](https://www.conventionalcommits.org/):

```
<loại>(<phạm-vi>): <mô tả ngắn bằng tiếng Anh, thể mệnh lệnh>
```

Ví dụ: `feat(payment): add MoMo IPN verification`, `fix(locker): release held slot after deposit timeout`, `test(order): cover cancellation fee stages`.

- Một commit chứa một thay đổi có ý nghĩa; không gộp nhiều chức năng không liên quan.
- Không dùng message vô nghĩa như `update`, `fix`, `done`, `final`.
- Không commit tệp sinh tự động, log, báo cáo test hoặc thư mục `bin/`, `obj/`.

## 3. Pull Request và review

- PR thường nhắm vào `develop`; PR phát hành đi từ `develop` vào `main`.
- Tiêu đề PR theo cùng định dạng với commit.
- Mỗi PR cần ít nhất một thành viên khác tác giả xem xét. GitHub Copilot code review chạy tự động trên PR; các góp ý cần được xử lý hoặc phản hồi trước khi gộp.
- Workflow **Backend CI** phải đạt toàn bộ các job (build, phân tích mã, kiểm thử hồi quy và API trên PostgreSQL cô lập, quét bảo mật, đóng gói Docker) trước khi gộp.
- Khi thay đổi hợp đồng API (đường dẫn, DTO, mã lỗi), cập nhật tài liệu tương ứng trong `washgo-be/docs/` và báo cho người phụ trách frontend.

## 4. Tổ chức mã nguồn

Mã nguồn nằm trong `washgo-be/`. Đặt thay đổi vào đúng tầng:

| Thư mục | Nội dung |
|---|---|
| `WashGo.HttpApi.Host/` | Điểm khởi chạy API, cấu hình, worker nền chạy cùng API |
| `WashGo.Background.Host/` | Tiến trình xử lý nền tách riêng |
| `src/WashGo.HttpApi/` | Endpoint (`Endpoints/`) và SignalR hub |
| `src/WashGo.Application/Features/<Nhóm>Application/` | Use case theo nhóm nghiệp vụ: Services, DTO, mapping |
| `src/WashGo.Application.Contracts/` | DTO và interface dịch vụ dùng chung |
| `src/WashGo.Domain/`, `src/WashGo.Domain.Shared/`, `src/Core/` | Thực thể, quy tắc nghiệp vụ, hằng số và kiểu dùng chung |
| `src/WashGo.EntityFrameworkCore/` | DbContext, repository, seed và migration |
| `tests/smoke/`, `tests/ci/` | Dự án hồi quy C#, script PowerShell và môi trường API cô lập |

## 5. Quy ước lập trình C#

- Thụt lề 4 dấu cách; giữ nguyên namespace và kiểu đặt ngoặc của tệp đang sửa.
- `PascalCase` cho kiểu, phương thức và thành viên public; `camelCase` cho tham số và biến cục bộ; interface bắt đầu bằng `I`.
- Dùng hậu tố mô tả vai trò: `AppService`, `Dto`, `Command`, `Query`, `Options`.
- Tôn trọng chú thích nullable; không tắt cảnh báo nullable để vượt qua build.
- Lỗi nghiệp vụ trả về mã lỗi ổn định (`meta.code`) để frontend hiển thị thông báo theo ngôn ngữ; không trả chuỗi thông báo cứng làm hợp đồng.
- Thao tác ghi có thể bị tranh chấp phải kiểm tra phiên bản dữ liệu (`expectedVersion`) và chống thực hiện lặp yêu cầu.
- Giá, phí, hoa hồng và điểm thưởng được chốt thành snapshot tại thời điểm phát sinh; không tính lại đơn cũ theo cấu hình mới.
- Migration tạo bằng `dotnet ef` trong `src/WashGo.EntityFrameworkCore`; không sửa migration đã được gộp vào `develop`, cần thay đổi thì tạo migration mới.
- Tái sử dụng service, DTO và repository có sẵn; không thêm thư viện mới hoặc đổi hợp đồng API khi không cần thiết.

## 6. Kiểm tra trước khi mở PR

Chạy từ thư mục `washgo-be/`:

```powershell
dotnet restore WashGo.HttpApi.Host/WashGo.HttpApi.Host.csproj
dotnet build WashGo.HttpApi.Host/WashGo.HttpApi.Host.csproj -c Release --no-restore -p:EnableNETAnalyzers=true -p:AnalysisLevel=latest
./tools/ci/Analyze.ps1          # khoảng trắng thừa và cú pháp PowerShell trên phần thay đổi
./tests/ci/Run-ApiSmoke.ps1     # hồi quy C# và API trên PostgreSQL cô lập (cần Docker Desktop)
./tools/ci/Security.ps1         # gitleaks và kiểm tra lỗ hổng gói NuGet
```

- Build không được có lỗi analyzer.
- Mỗi lỗi được sửa cần có kịch bản hồi quy tương ứng trong `tests/smoke/` hoặc `tests/ci/`; script PowerShell đặt tên kebab-case mô tả nghiệp vụ, ví dụ `order-cancellation.ps1`.
- Không báo một bước kiểm tra là đạt nếu chưa thực sự chạy.

## 7. Bảo mật và cấu hình

- Không commit `.env`, `docker-compose.override.yml`, chuỗi kết nối, khóa JWT, khóa cổng thanh toán, khóa Gemini hay bất kỳ secret nào. Dùng `appsettings.example.json` làm mẫu cấu hình.
- Secret của staging chỉ được nhập vào biến môi trường trên Render.
- Kiểm thử tự động dùng cơ sở dữ liệu cô lập và dữ liệu giả; không dùng tài khoản hoặc dữ liệu người dùng thật.
- Không đưa secret hoặc dữ liệu người dùng thật vào prompt khi dùng công cụ AI. Mã do AI đề xuất phải được build, chạy qua bộ kiểm thử và đối chiếu với đặc tả use case như mã do người viết.
- Không tắt hoặc nới lỏng các cổng kiểm tra bảo mật (gitleaks, lỗ hổng High/Critical) để vượt qua CI.
