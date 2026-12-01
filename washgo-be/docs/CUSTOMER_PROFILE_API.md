# Cập nhật hồ sơ Customer

`PUT /customer/me` yêu cầu JWT của Customer. Gửi `fullName`, `phone`, `address` và `city` mỗi lần lưu. `avatarUrl` tùy chọn. Khi bỏ qua hoặc gửi `null`, API giữ avatar hiện tại. Chuỗi rỗng xóa avatar.

Để đổi mật khẩu cùng lúc với hồ sơ, gửi hai trường sau trong payload.

| Trường | Giá trị |
| --- | --- |
| `currentPassword` | Mật khẩu hiện tại |
| `password` | Mật khẩu mới, từ 8 đến 128 ký tự, có chữ hoa, chữ thường và chữ số, khác mật khẩu hiện tại |

FE kiểm tra ô nhập lại mật khẩu trước khi gửi. Khi chỉ sửa hồ sơ, bỏ qua cả hai trường mật khẩu. API trả `400` nếu thiếu một trường khi yêu cầu đổi, hoặc mật khẩu không hợp lệ. Sau 5 lần nhập sai mật khẩu hiện tại trong 15 phút, lần tiếp theo trả `429`. Số lần sai được tính chung với `POST /auth/change-password`.

Hồ sơ và mật khẩu được lưu cùng giao dịch. Đổi thành công giữ phiên hiện tại và thu hồi các phiên khác. Phản hồi là hồ sơ Customer. Tài khoản Google chưa có mật khẩu dùng luồng Quên mật khẩu để tạo mật khẩu trước.
