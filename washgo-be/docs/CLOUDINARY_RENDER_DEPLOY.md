# Deploy BE: Render + Neon + Cloudinary

Kiến trúc: **Render** chạy BE (Docker), **Neon** là PostgreSQL, **Cloudinary** lưu ảnh/video/giấy tờ. Không cần sửa code khi đổi provider, chỉ đổi biến môi trường.

## 1. Cloudinary

1. Tạo tài khoản Cloudinary (gói Free). Dashboard → **API Keys**: lấy `Cloud name`, `API Key`, `API Secret`.
2. Settings → Security: giữ thuật toán ký mặc định **SHA-1** (nếu đã chuyển sang SHA-256 thì đặt thêm `Storage__Cloudinary__SignatureAlgorithm=sha256`).
3. Không cần tạo folder trước: BE tự lưu vào `washgo/uploads/...` (ảnh, video) và `washgo/documents/...` (giấy tờ).

BE upload mọi file với kiểu **private**: không có URL công khai trên Cloudinary, API Secret chỉ nằm ở BE. FE vẫn dùng URL `/uploads/{owner}/{file}` và `/files/documents/{id}/download` như cũ. Với ảnh/video, `/uploads/...` trả chuyển hướng 302 sang link tải có chữ ký của Cloudinary (hết hạn sau 1 giờ, trình duyệt dùng lại chuyển hướng trong 10 phút), nên dữ liệu đi thẳng từ Cloudinary tới trình duyệt và không tính vào băng thông Render. Giấy tờ riêng tư vẫn do BE đọc qua API có chữ ký rồi trả về. Ảnh/video dùng loại image/video, giấy tờ dùng loại raw. Giới hạn gói Free (ảnh 10 MB, video 100 MB, raw 10 MB) đủ cho giới hạn BE (ảnh 5 MB, video 50 MB, tài liệu 10 MB).

## 2. Render (Web Service)

| Mục | Giá trị |
|---|---|
| Repository | `toantran-tech/DO_AN_TLCN` |
| Branch | `main` (bản đã merge) |
| Root Directory | `washgo-be` |
| Language / Runtime | Docker (Dockerfile `./Dockerfile`) |
| Region | Singapore (gần Neon) |
| Instance | Free |
| Health Check Path | `/health/live` (không chạm DB, để Neon được scale to zero) |

## 3. Biến môi trường

Dùng bộ biến staging hiện có (Render → Environment → *Add from .env* để dán), rồi sửa:

- **Bỏ** các dòng `Storage__Supabase__*`.
- **Đổi/thêm**:

```text
Storage__Provider=Cloudinary
Storage__Cloudinary__CloudName=<cloud name>
Storage__Cloudinary__ApiKey=<api key>
Storage__Cloudinary__ApiSecret=<api secret>
# tùy chọn: Storage__Cloudinary__Folder=washgo
```

- Sau khi Render cấp URL `https://<service>.onrender.com`, cập nhật 3 biến trỏ về URL mới:

```text
App__PublicBaseUrl=https://<service>.onrender.com
Payment__Momo__IpnUrl=https://<service>.onrender.com/payment/momo-ipn
Payment__VnPay__ReturnUrl=https://<service>.onrender.com/payment/vnpay-return
```

- Giữ nguyên các biến còn lại (Neon `ConnectionStrings__Default`, `Jwt__SecretKey`, Brevo, Google, Gemini, VNPay/MoMo sandbox, `App__CorsOrigins`, `Seeding__Enabled=false`, `ASPNETCORE_HTTP_PORTS=8080`, `PORT=8080`).
- Nhập secrets trực tiếp trên Render; không commit file `.env`.

## 4. Kiểm tra sau deploy

1. Log Render: migration chạy xong, không có lỗi kết nối Neon.
2. `GET /health/live` → 200; gọi `GET /health/ready` một lần để xác nhận kết nối DB → 200; `GET /policy/current` → 200.
3. Swagger: đăng nhập, `POST /files/images` một ảnh PNG/JPG → 201; mở URL `/uploads/...` trả về đúng ảnh. Thử thêm một video (`/files/videos`) và một tài liệu (`/files/documents`).
4. Gửi URL mới cho FE để cập nhật `VITE_API_URL`.

## 5. Lưu ý

- **File cũ trên Supabase** (36 file media đã chuyển trước đây) không tự sang Cloudinary. Sau khi đổi provider, URL cũ trong DB trỏ tới file chưa có trên Cloudinary sẽ trả 404 cho tới khi file được chuyển (giữ nguyên object key).
- **VNPay IPN** đăng ký trong cổng VNPay sandbox của người giữ `TmnCode`: cần cập nhật IPN URL thành `https://<service>.onrender.com/payment/vnpay-ipn`.
- Nếu service staging cũ vẫn chạy cùng DB Neon nhưng dùng Supabase, file upload ở hai nơi sẽ lệch nhau; nên tắt service cũ hoặc cho cả hai cùng dùng Cloudinary.
- Render Free ngủ sau một thời gian không dùng; request đầu tiên sau khi ngủ chậm.
