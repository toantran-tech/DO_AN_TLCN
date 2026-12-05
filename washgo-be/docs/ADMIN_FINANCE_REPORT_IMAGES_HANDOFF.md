# Bàn giao FE ảnh báo cáo tài chính Admin

## Hợp đồng backend

| API | Trường mới | Nguồn ảnh |
| --- | --- | --- |
| `POST /finance/revenue-report` | `data.byMerchant[].imageUrls` | Ảnh cửa hàng hiện hành đã lưu sau duyệt, theo đúng `merchantId` và thứ tự hiển thị |
| `POST /finance/revenue-report` | `data.byService[].imageUrls` | Ảnh danh mục hiện hành theo `serviceId`. `serviceName` vẫn là tên lưu trên dòng đơn |
| `GET /admin/lookups/merchants` | `list[].imageUrls` | Cùng nguồn ảnh Merchant với báo cáo. Ảnh đi cùng kết quả phân trang |

Cả ba trường trả mảng chuỗi. Trường hợp thiếu ảnh, chưa gán Merchant hoặc dịch vụ đã xóa trả `[]`. Dòng báo cáo và số liệu lịch sử vẫn được giữ. Các endpoint tiếp tục dùng quyền `AdminOnly`.

`imageUrls` dùng đường dẫn ảnh đang lưu, thường có dạng `/uploads/{owner}/{file}`. FE dùng bộ giải URL ảnh hiện có. Trên staging, Render phục vụ ảnh từ Supabase qua đường dẫn này. [Cấu hình storage staging](RENDER_STAGING_SETUP.md)

## Các điểm cần nối trong FE

1. Trong `src/pages/admin/Finance/FinancePage.jsx`, ở bảng **Merchant trong báo cáo**, truyền `row.imageUrls` vào `ResourceThumbnail`. Có thể lấy ảnh từ lookup dự phòng khi bản backend cũ chưa có trường. Dùng quy tắc `row.imageUrls ?? rowMerchant(row)?.imageUrls` để mảng rỗng giữ icon mặc định.
2. Ở bảng **Giá trị dịch vụ trên đơn đã thanh toán**, thêm `ResourceThumbnail` cạnh tên dịch vụ, truyền `row.imageUrls` và giữ link chi tiết hiện có. Component chọn ảnh đầu tiên và hiện icon khi thiếu ảnh hoặc tải lỗi.
3. Bảng hoa hồng và đối soát tiếp tục đọc ảnh từ lookup Merchant. Giữ lookup cho bộ lọc và các cột dùng chung. Hai bảng doanh thu có URL ngay trong response báo cáo, nên dùng dữ liệu đó để hiển thị từng dòng.

## Kiểm tra sau khi nối FE

- Merchant có ảnh hiển thị đúng thumbnail. Sau khi Admin duyệt đổi tên và ảnh, tải lại báo cáo thấy cả hai thay đổi.
- Dịch vụ có ảnh hiển thị ảnh danh mục hiện tại cùng tên lịch sử trên dòng đơn.
- Dòng thiếu ảnh, chưa gán Merchant, dịch vụ đã xóa và URL bị lỗi vẫn hiện tên, số liệu và icon mặc định.
- Kiểm tra Network để xác nhận thao tác mở báo cáo dùng các API hiện có và không phát sinh API chi tiết theo từng Merchant hoặc dịch vụ.

Backend dùng các bảng ảnh hiện có. Lần triển khai này không cần migration, cấu hình Supabase mới hay thay đổi cột CSV.
