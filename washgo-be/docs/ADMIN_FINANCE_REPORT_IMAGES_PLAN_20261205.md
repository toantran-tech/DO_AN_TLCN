# Kế hoạch bổ sung ảnh cho báo cáo tài chính Admin

Ngày lập 05/12/2026. Yêu cầu gốc nằm trong [BACKEND (3).md](<BACKEND (3).md>).

## Hợp đồng API

| Endpoint | Trường bổ sung | Nguồn ảnh |
| --- | --- | --- |
| `POST /finance/revenue-report` | `data.byMerchant[].imageUrls` | Ảnh loại `store` của hồ sơ Merchant hiện hành, theo đúng `merchantId` |
| `POST /finance/revenue-report` | `data.byService[].imageUrls` | Ảnh danh mục dịch vụ hiện hành, theo đúng `serviceId` |
| `GET /admin/lookups/merchants` | `list[].imageUrls` | Cùng nguồn ảnh với `byMerchant`, trong phạm vi trang đang trả về |

`imageUrls` là mảng chuỗi. Trả `[]` cho dòng chưa gán Merchant, dữ liệu nguồn không tồn tại hoặc không có ảnh. Dịch vụ đã xóa cũng trả `[]` và vẫn xuất hiện trong báo cáo lịch sử. Dùng URL ảnh hiện có. FE dùng ảnh đầu tiên theo thứ tự trả về làm thumbnail.

## Trình tự triển khai

- [x] **Merchant trong báo cáo.** Thêm `ImageUrls` vào `MerchantRevenueDto`. Trong `FinanceAppService.GetRevenueReportAsync`, gom các `merchantId` từ cả giao dịch và khoản hoàn tiền. Nạp ảnh `MerchantImage` loại `store` theo lô, sắp theo `DisplayOrder` và dùng ID để ổn định thứ tự khi trùng. Đọc tên và ảnh trong cùng snapshot báo cáo để phản ánh hồ sơ đã lưu sau duyệt. Nguồn đọc là hồ sơ hiện hành, nên ảnh từ yêu cầu đang chờ duyệt và avatar tài khoản Admin nằm ngoài kết quả.
- [x] **Dịch vụ trong báo cáo.** Thêm `ImageUrls` vào `ServiceRevenueDto`. Nạp các dịch vụ theo lô dựa trên `ServiceId` có trong dòng đơn đã được chọn cho báo cáo. Tái sử dụng cách đọc JSON từ `WashService.Images`, trả `[]` với dữ liệu rỗng hoặc không đọc được. Tiếp tục dùng tên lịch sử trên dòng đơn và công thức hiện có cho số lượng, thành tiền. Giữ dòng lịch sử ngay cả khi dịch vụ đã xóa hoặc không còn bản ghi danh mục.
- [x] **Lookup Merchant.** Bổ sung `ImageUrls` cho kết quả Merchant trong `AdminDashboardAppService.LookupMerchantsAsync`. Dùng chung truy vấn đọc ảnh Merchant với báo cáo. Lọc và phân trang trước, sau đó mới nạp ảnh cho các ID trong trang. Giữ hợp đồng lookup Locker.
- [x] **Tài liệu API.** Cập nhật OpenAPI và tài liệu bàn giao để mô tả nguồn ảnh và `[]`. Các đường đọc giữ quyền `AdminOnly`. Phạm vi thay đổi là dữ liệu hiển thị. Giữ nguyên công thức doanh thu, hoàn tiền, số đơn, phân nhóm, thứ tự, bộ lọc thời gian/Merchant, `asOf`, giới hạn báo cáo và cột CSV. Dùng dữ liệu hiện có nên không cần migration.
- [ ] **Tích hợp FE sau khi có hợp đồng BE.** Trong `FinancePage.jsx`, bảng doanh thu ưu tiên `row.imageUrls`. Khi trường vắng mặt trên bản BE cũ, cột Merchant có thể dùng lookup làm dự phòng. Bảng hoa hồng và đối soát tiếp tục lấy ảnh từ lookup. Cột dịch vụ trong source hiện đang render tên/link, nên cần thêm `ResourceThumbnail` và giữ cách điều hướng hiện tại. Ảnh rỗng hoặc lỗi tải hiển thị icon mặc định. Hai bảng lấy ảnh trực tiếp từ response, tránh gọi chi tiết từng dòng.

Phần tích hợp giao diện nằm trong [tài liệu bàn giao FE](ADMIN_FINANCE_REPORT_IMAGES_HANDOFF.md).

## Kiểm thử và nghiệm thu

| Ca kiểm thử | Kết quả mong đợi |
| --- | --- |
| Merchant có nhiều ảnh, thiếu ảnh, chưa gán Merchant hoặc chỉ có khoản hoàn trong kỳ | Khớp đúng ID và thứ tự ảnh. Dòng thiếu nguồn ảnh trả `[]`; dòng chỉ có hoàn tiền vẫn lấy được ảnh Merchant nếu có. |
| Merchant gửi hồ sơ sửa tên và ảnh rồi được duyệt | Trước duyệt, báo cáo dùng tên và ảnh hiện hành. Sau duyệt, lần tải lại hiển thị cả tên và ảnh mới. |
| Dịch vụ đổi tên và đổi ảnh sau khi đơn đã thanh toán | Báo cáo dùng ảnh mới của đúng dịch vụ, giữ tên trên dòng đơn và các số liệu đã ghi nhận. |
| Dịch vụ thiếu ảnh, đã xóa hoặc thiếu bản ghi danh mục | Dòng vẫn có tên, số lượng và thành tiền lịch sử; ảnh trả `[]`. FE tiếp tục hiển thị icon dự phòng khi ảnh lỗi tải. |
| Lookup Merchant nhiều trang | Ảnh khớp ID của từng dòng trong trang; `keyword`, `status`, thứ tự, `total` và giới hạn `take` giữ hành vi cũ. |
| Báo cáo trước và sau trên cùng fixture | Tổng doanh thu, hoàn tiền, số đơn, số lượng, thành tiền, bộ lọc, `asOf`, dữ liệu theo ngày/giờ và cấu trúc CSV khớp. |
| Quyền và số lượt gọi | Admin nhận dữ liệu. Request thiếu token hoặc sai vai trò vẫn trả `401`/`403`. Kiểm tra truy vấn ảnh theo lô và Network của FE để xác nhận không có request chi tiết theo từng dòng. |

- [x] Mở rộng `tests/smoke/finance.ps1` và `tests/smoke/admin-dashboard-alerts.ps1` cho các ca phù hợp. Dùng API upload và fixture riêng, chạy trên PostgreSQL cô lập theo [hướng dẫn CI](BACKEND_CI_GUIDE.md).
- [x] Build Release, `tools/ci/Analyze.ps1` và hai smoke suite tài chính/dashboard đã qua trên PostgreSQL cô lập.
- [ ] Sau khi FE tích hợp, kiểm tra response có ảnh, mảng rỗng và response cũ thiếu trường.
