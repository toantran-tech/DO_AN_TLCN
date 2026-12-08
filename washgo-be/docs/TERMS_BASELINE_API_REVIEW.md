# Điều khoản dịch vụ luôn có phiên bản hiện hành

## Nguyên nhân lỗi staging (07/12/2026)

- Lúc khởi động, BE luôn chạy migration, nhưng seed dữ liệu chỉ chạy khi `Seeding:Enabled` (mặc định = `IsDevelopment()`). Staging/Production không seed nên bảng `terms_policies` trống và `GET /policy/current` trả 404 "Chưa có điều khoản dịch vụ đang áp dụng.".
- Seed cũ bỏ qua khi bảng đã có bất kỳ bản ghi nào, nên nếu chỉ có phiên bản hiệu lực trong tương lai thì vẫn không có phiên bản hiện hành.

## Cách xử lý

- `TermsPolicyBootstrap` chạy ở **mọi môi trường** ngay sau migration (không phụ thuộc `Seeding:Enabled`); seed demo cũng dùng chung quy tắc này.
- Chỉ khi **không có** phiên bản nào có `EffectiveFrom <= giờ UTC hiện tại` (bảng trống hoặc chỉ có bản tương lai), BE phát hành bản điều khoản gốc đã duyệt (`TermsPolicy.DefaultTitle`/`DefaultContent`):
  - bảng trống: version `1.0`, hiệu lực từ 01/11/2026 (giống seed demo cũ);
  - đã có version `1.0` hoặc bản khác nhưng đều ở tương lai: version `1.0-base` (hoặc `1.0-base2`, ...), hiệu lực từ lúc khởi động.
- Không bao giờ sửa nội dung/ngày hiệu lực của phiên bản đã có (khách có thể đã chấp nhận). Chạy lại nhiều lần không tạo bản trùng. Log cảnh báo `No terms version was in force; published baseline terms version ...` khi có phát hành.
- Tắt được bằng `Terms:EnsureBaseline=false` (mặc định bật).

## Sau khi deploy

- `GET /policy/current`, `GET /policy/customer` trả phiên bản hiện hành; Customer chưa chấp nhận phiên bản đó có `requiresAcceptance = true`; `POST /policy/customer/acknowledge` lưu đúng version.
- Staging chỉ cần deploy/khởi động lại bản BE này. Muốn dùng nội dung pháp lý khác bản gốc thì Admin phát hành version mới qua `POST /policy` như trước.

## Đã kiểm thử (stack `tests/ci`, DB tạm)

- `Seeding:Enabled=false`, DB mới (0 user): `/policy/current` 200, version `1.0`.
- Chỉ có bản tương lai: trước khi khởi động lại 404; sau khi khởi động lại 200 với `1.0-base`, bản tương lai giữ nguyên nội dung và ngày; khởi động lại lần nữa không tạo thêm bản.
- `customer-terms.ps1` (thêm kiểm tra phiên bản hiện hành trong DB khớp `/policy/current`), `account-status-codes.ps1`, `temp-password-change.ps1`: PASS.
