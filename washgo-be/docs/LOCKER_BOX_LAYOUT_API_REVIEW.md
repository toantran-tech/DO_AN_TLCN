# Admin sửa cấu hình ô tủ của locker — API

## Đọc cấu hình

`GET /locker/{id}` (chi tiết) trả thêm:

| Trường | Ý nghĩa |
|---|---|
| `boxLayoutVersion` | Phiên bản cấu hình ô (Id, số ô, kích thước của các ô đang dùng). Trạng thái ô **không** nằm trong phiên bản, nên việc giữ chỗ/gửi đồ không làm phiên bản đổi. |
| `canEditBoxLayout` | Admin được sửa cấu hình ô của locker này. |
| `boxes[].canEdit` | Ô có thể gỡ hoặc đổi kích thước (chỉ tính cho Admin). |
| `boxes[].editBlockedReason` | Lý do không sửa được: ô đang có đồ, đang giữ chỗ, hoặc đang gắn với đơn (ô gửi đến khi thu gom; ô trả từ lúc phân công trả đến khi khách nhận; đồ của đơn đã hủy còn ở tủ). |

`version` của locker giữ nguyên ý nghĩa cũ (thông tin locker và Merchant phụ trách).

## Lập kế hoạch theo nhóm (không ghi dữ liệu)

`POST /locker/{id}/box-layout/plan` (AdminOnly)

```json
{ "groups": [ { "size": 1, "count": 10 }, { "size": 2, "count": 10 }, { "size": 3, "count": 4 } ] }
```

- `size`: 1 = Nhỏ, 2 = Tiêu chuẩn, 3 = Lớn; mỗi kích thước khai báo một lần; kích thước không gửi = 0 ô. Tổng 1–200.
- Quy tắc chọn của BE:
  - tăng số lượng: giữ mọi ô hiện có của kích thước đó và thêm ô mới, số ô nối tiếp số lớn nhất **từng dùng** ở locker (kể cả ô đã gỡ), không đánh số lại;
  - giảm số lượng: gỡ các ô Trống/Bảo trì không gắn đơn, **số lớn nhất trước**;
  - không tự đổi kích thước ô hiện có.
- Kết quả `200`: `boxLayoutVersion`, `totalBoxes`, `keptCount`, `added[]`, `removed[]` và `boxLayout[]` — danh sách cụ thể để gửi nguyên vào `PUT /locker`.
- Không đủ ô gỡ được → `409 meta.code = BoxLayoutBlocked`, `meta.boxes[] = { id, boxNumber, size, status, action, reason }`.
- Sai dữ liệu → `400 ValidationFailed` với `errors["groups[i].size"]`, `errors["groups[i].count"]`, `errors["groups"]`.

## Lưu cấu hình

`PUT /locker` nhận thêm:

| Trường | Ý nghĩa |
|---|---|
| `boxLayout` | Cấu hình mong muốn **đầy đủ** sau khi lưu (1–200 ô). `null`/không gửi = giữ nguyên cấu hình ô. `boxes`/`boxCount` kế thừa từ lệnh tạo vẫn bị bỏ qua khi sửa. |
| `boxLayout[].id` | Id ô hiện có; bỏ trống = ô mới. |
| `boxLayout[].boxNumber` | Ô hiện có: bỏ trống hoặc đúng số hiện tại (không đổi số). Ô mới: số nguyên dương chưa từng dùng ở locker; bỏ trống thì BE tự cấp số tiếp theo. |
| `boxLayout[].size` | Kích thước mong muốn; khác kích thước hiện tại = đổi kích thước. |
| `expectedBoxLayoutVersion` | Bắt buộc khi gửi `boxLayout`. |

Ô hiện có không nằm trong `boxLayout` bị gỡ (xóa mềm, giữ Id, số ô và lịch sử sử dụng). Toàn bộ kiểm tra chạy dưới khóa dòng locker — cùng khóa mà luồng giữ chỗ/gửi đồ dùng — và được kiểm tra lại ngay lúc lưu. Thông tin locker, cấu hình ô, `TotalBoxes`/`AvailableBoxes`, audit và kết quả thao tác lưu trong cùng giao dịch; lỗi bất kỳ rollback toàn bộ, không có trường hợp thành công nhưng bỏ qua cấu hình.

Lỗi:

| HTTP | meta.code | Khi nào |
|---|---|---|
| 400 | `ExpectedBoxLayoutVersionRequired` | Gửi `boxLayout` không kèm `expectedBoxLayoutVersion`. |
| 409 | `BoxLayoutChanged` | Cấu hình ô đã đổi kể từ lúc xem. |
| 409 | `VersionMismatch` | Thông tin locker đã đổi (như trước). |
| 400 | `ValidationFailed` | `errors["boxLayout"]` (số lượng 0 hoặc >200), `errors["boxLayout[i].id"]` (ô không thuộc locker/đã gỡ/lặp), `errors["boxLayout[i].boxNumber"]` (đổi số ô hiện có, số không hợp lệ, số đã từng dùng, số lặp), `errors["boxLayout[i].size"]`. |
| 409 | `BoxLayoutBlocked` | Gỡ hoặc đổi kích thước ô đang có đồ/giữ chỗ/gắn đơn; `meta.boxes[]` nêu từng ô với `action` = `Remove`/`Resize` và `reason`. |

Thành công trả chi tiết locker với danh sách ô mới, `boxLayoutVersion` mới và cờ `canEdit` từng ô. `operationId` gửi lại trả đúng kết quả cũ, không áp dụng lần hai; tra cứu qua cơ chế thao tác quản trị hiện có. Audit ghi `Locker/BoxLayout` kèm ô thêm, ô gỡ, ô đổi kích thước và tổng số ô.
