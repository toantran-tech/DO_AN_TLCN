# Hướng dẫn đóng góp — WashGo

Tài liệu này ghi lại các quy ước nhóm áp dụng khi phát triển WashGo, gồm backend (repository này, .NET 8, ABP, Entity Framework Core, PostgreSQL) và frontend (repository [ngocthien19/WashGo](https://github.com/ngocthien19/WashGo), React, Vite, Redux, Vitest, Playwright). Mọi thay đổi gửi vào hai repository cần tuân theo các quy ước dưới đây.

## 1. Quy ước chung

### 1.1. Nhánh

| Nhánh | Vai trò |
|---|---|
| `main` | Bản ổn định dùng để bàn giao và demo. Backend tự triển khai lên staging (Render), frontend tự triển khai lên Vercel (https://washgo-tth.vercel.app). |
| `develop` (chỉ backend) | Nhánh tích hợp của backend. Mọi nhánh chức năng được gộp vào đây qua Pull Request, sau đó `develop` được gộp vào `main` khi phát hành. |
| `<loại>/<thành-viên>/<chức-năng>` | Nhánh làm việc. Backend tách từ `develop`, frontend tách từ `main`. Ví dụ: `feat/ngochuu/order_assignment`, `fix/toantran/payment_ipn`, `feat/ngocthien/customer_payment`. |

- `<loại>` dùng cùng tập giá trị với commit: `feat`, `fix`, `test`, `style`, `docs`, `refactor`, `perf`, `chore`, `ci`.
- Mỗi nhánh chỉ phục vụ một chức năng hoặc một lỗi; nên gộp trong 1–2 ngày để tránh xung đột lớn.
- Luôn `git pull` nhánh gốc trước khi tách nhánh mới. Khi nhánh gốc có thay đổi, gộp nhánh gốc vào nhánh của mình và tự giải quyết xung đột trước khi yêu cầu review.
- Không push trực tiếp lên `main`; ở backend hạn chế push trực tiếp lên `develop`.

### 1.2. Commit message

Theo [Conventional Commits](https://www.conventionalcommits.org/):

```
<loại>(<phạm-vi>): <mô tả ngắn bằng tiếng Anh, thể mệnh lệnh>
```

Ví dụ: `feat(payment): add MoMo IPN verification`, `fix(auth): block whitespace in password fields`, `test(order): cover cancellation fee stages`.

- Một commit chứa một thay đổi có ý nghĩa; không gộp nhiều chức năng không liên quan.
- Không dùng message vô nghĩa như `update`, `fix`, `done`, `final`.
- Không commit tệp sinh tự động, log, báo cáo test hoặc thư mục build (`bin/`, `obj/`, `dist/`, `coverage/`, `test-results/`, `playwright-report/`).

### 1.3. Pull Request và review

- Backend: PR thường nhắm vào `develop`, PR phát hành đi từ `develop` vào `main`. Frontend: PR nhắm vào `main`.
- Tiêu đề PR theo cùng định dạng với commit.
- Mỗi PR cần ít nhất một thành viên khác tác giả xem xét trước khi gộp. Ở backend, GitHub Copilot code review chạy tự động; các góp ý cần được xử lý hoặc phản hồi.
- Workflow CI của repository phải đạt toàn bộ các job trước khi gộp (Mục 2.4 và 3.4).
- Thay đổi hợp đồng API (đường dẫn, DTO, mã lỗi) phải cập nhật tài liệu trong `washgo-be/docs/` và được thống nhất giữa người phụ trách backend và frontend. Thay đổi giao diện nên kèm ảnh chụp trước/sau trong PR.

### 1.4. Bảo mật và sử dụng AI

- Không commit `.env`, `docker-compose.override.yml`, chuỗi kết nối, khóa JWT, khóa cổng thanh toán, khóa Gemini hay bất kỳ secret nào. Backend dùng `appsettings.example.json`, frontend dùng `.env.example` làm mẫu cấu hình. Biến `VITE_*` được nhúng vào bundle công khai nên không chứa secret.
- Secret của staging chỉ được nhập vào biến môi trường trên Render và Vercel.
- Kiểm thử tự động dùng cơ sở dữ liệu cô lập hoặc API giả lập; không dùng tài khoản hoặc dữ liệu người dùng thật.
- Không đưa secret hoặc dữ liệu người dùng thật vào prompt khi dùng công cụ AI. Mã do AI đề xuất phải được build, chạy qua bộ kiểm thử, review và đối chiếu với đặc tả use case như mã do người viết.
- Không tắt hoặc nới lỏng các cổng kiểm tra bảo mật (gitleaks, lỗ hổng High/Critical của NuGet và npm) để vượt qua CI.
- Không báo một bước kiểm tra là đạt nếu chưa thực sự chạy.

## 2. Backend (repository này)

### 2.1. Tổ chức mã nguồn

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

### 2.2. Quy ước lập trình C#

- Thụt lề 4 dấu cách; giữ nguyên namespace và kiểu đặt ngoặc của tệp đang sửa.
- `PascalCase` cho kiểu, phương thức và thành viên public; `camelCase` cho tham số và biến cục bộ; interface bắt đầu bằng `I`.
- Dùng hậu tố mô tả vai trò: `AppService`, `Dto`, `Command`, `Query`, `Options`.
- Tôn trọng chú thích nullable; không tắt cảnh báo nullable để vượt qua build.
- Lỗi nghiệp vụ trả về mã lỗi ổn định (`meta.code`) để frontend hiển thị thông báo theo ngôn ngữ; không dùng chuỗi thông báo cứng làm hợp đồng.
- Thao tác ghi có thể bị tranh chấp phải kiểm tra phiên bản dữ liệu (`expectedVersion`) và chống thực hiện lặp yêu cầu.
- Giá, phí, hoa hồng và điểm thưởng được chốt thành snapshot tại thời điểm phát sinh; không tính lại đơn cũ theo cấu hình mới.
- Migration tạo bằng `dotnet ef` trong `src/WashGo.EntityFrameworkCore`; không sửa migration đã được gộp vào `develop`, cần thay đổi thì tạo migration mới.
- Tái sử dụng service, DTO và repository có sẵn; không thêm thư viện mới hoặc đổi hợp đồng API khi không cần thiết.

### 2.3. Kiểm thử

- Mỗi lỗi được sửa cần có kịch bản hồi quy tương ứng trong `tests/smoke/` hoặc `tests/ci/`.
- Script PowerShell đặt tên kebab-case mô tả nghiệp vụ, ví dụ `order-cancellation.ps1`.

### 2.4. Kiểm tra trước khi mở PR

Chạy từ thư mục `washgo-be/`:

```powershell
dotnet restore WashGo.HttpApi.Host/WashGo.HttpApi.Host.csproj
dotnet build WashGo.HttpApi.Host/WashGo.HttpApi.Host.csproj -c Release --no-restore -p:EnableNETAnalyzers=true -p:AnalysisLevel=latest
./tools/ci/Analyze.ps1          # khoảng trắng thừa và cú pháp PowerShell trên phần thay đổi
./tests/ci/Run-ApiSmoke.ps1     # hồi quy C# và API trên PostgreSQL cô lập (cần Docker Desktop)
./tools/ci/Security.ps1         # gitleaks và kiểm tra lỗ hổng gói NuGet
```

Build không được có lỗi analyzer. Workflow **Backend CI** gồm các job build, phân tích mã, kiểm thử hồi quy và API trên PostgreSQL cô lập, quét bảo mật và đóng gói Docker.

## 3. Frontend (repository ngocthien19/WashGo)

### 3.1. Tổ chức mã nguồn

| Thư mục | Nội dung |
|---|---|
| `src/pages/<vai trò>/` | Trang của Admin, Customer, Merchant, Shipper và Auth |
| `src/components/` | Thành phần dùng chung và UI cơ sở |
| `src/layouts/` | Bố cục theo vai trò |
| `src/apis/` | API client theo vai trò; mọi lời gọi HTTP đi qua lớp này |
| `src/redux/` | Store và slice |
| `src/routes/` | Router và kiểm tra quyền truy cập |
| `src/i18n/` | Bản dịch tiếng Việt/tiếng Anh và thông điệp đồng bộ mã lỗi backend |
| `src/utils/`, `src/hooks/` | Tiện ích HTTP, xác thực, định dạng, kiểm tra dữ liệu và hook dùng chung |
| `tests/e2e/<vai trò>/` | Kịch bản Playwright theo vai trò, fixture và helper |

### 3.2. Quy ước lập trình

Quy ước được kiểm tra tự động bằng ESLint (`eslint.config.js`). Các điểm chính:

- Thụt lề 2 dấu cách; chuỗi dùng nháy đơn; không dùng dấu chấm phẩy cuối câu lệnh.
- Luôn có ngoặc nhọn cho khối lệnh (`curly: all`), kiểu ngoặc `1tbs`.
- JSX: mỗi dòng tối đa một thuộc tính khi thẻ có nhiều thuộc tính; thụt lề JSX 2 dấu cách; JSX nhiều dòng đặt trong ngoặc tròn.
- Tuân thủ quy tắc React Hooks (`rules-of-hooks` là lỗi, `exhaustive-deps` là cảnh báo cần xem xét).
- Component đặt tên `PascalCase`; hook bắt đầu bằng `use`; biến và hàm `camelCase`.
- Import từ `src` qua alias `~/`; không gọi HTTP trực tiếp trong component mà đặt trong `src/apis`.
- Dùng component và bản dịch dùng chung; nội dung mới phải có đủ tiếng Việt và tiếng Anh. Lỗi từ backend hiển thị theo mã lỗi (`meta.code`), không hiển thị chuỗi thô.
- Form dùng `react-hook-form` và `yup`; dùng lại quy tắc chung, ví dụ số điện thoại gồm đúng 10 chữ số bắt đầu bằng 0, mật khẩu không chứa khoảng trắng.
- Giá, điểm thưởng, hoa hồng, quyền thao tác và trạng thái thanh toán lấy theo dữ liệu backend; không tự tính lại ở frontend.
- Thao tác ghi gửi kèm `expectedVersion` khi API yêu cầu và xử lý trường hợp dữ liệu đã bị thay đổi.
- Dùng `npm ci` để cài đúng lockfile; khi đổi phụ thuộc phải cập nhật `package-lock.json`.

### 3.3. Kiểm thử

- Unit/integration test đặt cạnh module với hậu tố `.test.js`/`.test.jsx` hoặc trong thư mục `__tests__`.
- Kịch bản E2E đặt trong `tests/e2e/<vai trò>/` và dùng API giả lập; không ghi dữ liệu vào backend thật.
- Mỗi lỗi được sửa cần có test hồi quy tương ứng.

### 3.4. Kiểm tra trước khi mở PR

```bash
npm ci
npm run lint            # 0 lỗi
npm run test            # Vitest
npm run test:coverage   # ngưỡng: lines ≥ 70%, branches ≥ 60%
npm run test:e2e        # Playwright (Chromium, API giả lập)
npm run build
```

Workflow **Frontend CI** gồm các job production build, phân tích mã và ESLint, unit/integration, E2E chia 3 shard, quét bảo mật và đóng gói Docker.
