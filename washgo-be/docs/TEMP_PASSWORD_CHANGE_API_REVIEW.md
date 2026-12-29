# Bắt buộc đổi mật khẩu tạm cho Merchant/Shipper — API

## Trạng thái bền vững

- `users.requires_password_change` (bool, mặc định `false`, migration `20261203090000_AddUserRequiresPasswordChange`).
- Bật (`true`) khi tạo Merchant (`POST /merchant`, kể cả qua `POST /admin/accounts` với role Merchant) và khi tạo Shipper (`POST /shipper`, kể cả qua `POST /admin/accounts` với role Shipper) — tức mọi luồng cấp mật khẩu tạm cho hai vai trò này.
- Tài khoản đã có trước bản này không được bật hồi tố.
- Chỉ tắt trong cùng giao dịch ghi mật khẩu mới thành công:
  - `POST /auth/change-password` thành công;
  - `POST /auth/reset-password` thành công.
  Sai mật khẩu hiện tại, lỗi validation, mật khẩu mới trùng mật khẩu cũ hoặc 429 đều không tắt cờ.
- Mật khẩu tạm chỉ lưu dạng hash; không trả hay ghi nhật ký plaintext.

## Trả về cho client

`AuthUserDto` (login, `POST /auth/google`, `POST /auth/google/admin`, `POST /auth/refresh-token`, `GET /auth/me`):

| Trường | Ý nghĩa |
|---|---|
| `requiresPasswordChange` | Còn phải đổi mật khẩu tạm. |
| `firstLogin` | `true` ở lần đăng nhập đầu tiên **hoặc** khi `requiresPasswordChange = true`; vì vậy cổng chặn ở FE vẫn đúng sau reload, refresh, đăng xuất/đăng nhập lại, trên thiết bị khác hay khi xóa storage. |

## Chặn API nghiệp vụ

Khi cờ còn bật, mọi request có bearer token hợp lệ của tài khoản đó trả:

```json
HTTP 403
{ "succeeded": false, "statusCode": 403,
  "message": "Bạn cần đổi mật khẩu được cấp trước khi tiếp tục sử dụng hệ thống.",
  "meta": { "code": "PasswordChangeRequired" } }
```

Áp dụng cả khi gọi API trực tiếp và với kết nối SignalR `/hubs/notifications`. Chỉ các API sau vẫn dùng được:

- `GET /auth/me`, `GET /auth/security`, `GET /auth/sessions`
- `POST /auth/change-password`
- `POST /auth/logout`, `POST /auth/refresh-token`, `POST /auth/sessions/revoke-others`, `DELETE /auth/sessions/{id}`
- Các luồng ẩn danh đăng nhập/khôi phục (`/auth/login`, `/auth/google`, `/auth/google/admin`, `/auth/register`, `/auth/send-otp`, `/auth/verify-otp`, `/auth/reset-password`) nếu client còn gửi kèm token cũ.

## Phiên đăng nhập

- Đổi mật khẩu khi cờ đang bật luôn thu hồi mọi phiên khác (bỏ qua `revokeOtherSessions = false`) và giữ phiên hiện tại; nhật ký ghi `replacedTemporaryPassword = true`.
- Đặt lại mật khẩu bằng OTP thu hồi mọi phiên như trước.
