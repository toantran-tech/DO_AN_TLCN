# Điều khoản dịch vụ đa ngôn ngữ (VI/EN)

## Hợp đồng API

`GET /policy/current`, `GET /policy/customer`, `POST /policy/customer/acknowledge`, `GET /policy/versions` và `POST /policy` trả `terms` có thêm:

```json
"terms": {
  "version": "1.0",
  "title": "Điều khoản sử dụng dịch vụ WashGo",
  "content": "1. Đặt đơn và gửi đồ: ...",
  "defaultLocale": "vi",
  "availableLocales": ["vi", "en"],
  "translations": {
    "vi": { "title": "Điều khoản sử dụng dịch vụ WashGo", "content": "1. Đặt đơn và gửi đồ: ..." },
    "en": { "title": "WashGo terms of service", "content": "1. Booking and drop-off: ..." }
  }
}
```

- `title`/`content` giữ nguyên (bản gốc tiếng Việt) để client cũ không bị ảnh hưởng; `translations.vi` luôn bằng hai trường này.
- `translations.en` là bản tiếng Anh **đã duyệt của đúng phiên bản đó**. Phiên bản chưa có bản dịch trả `en: null` và `availableLocales: ["vi"]`; client hiển thị `vi`, không lấy bản dịch của phiên bản khác và không tự dịch.
- Cả hai ngôn ngữ đều trả trong một lần gọi, đổi ngôn ngữ trên FE không cần gọi lại API.
- Đồng ý điều khoản vẫn chỉ gửi `version`; server ghi nhận đúng phiên bản bất kể khách đọc bằng ngôn ngữ nào.

## Phát hành phiên bản mới (Admin)

`POST /policy` bắt buộc thêm `titleEn` (tối đa 200 ký tự) và `contentEn`:

```json
{ "version": "1.1", "title": "...", "content": "...", "titleEn": "...", "contentEn": "...", "effectiveFrom": 1767225600 }
```

Thiếu hoặc rỗng bản tiếng Anh → 400 "Vui lòng nhập bản tiếng Anh đã duyệt ...".

## Dữ liệu hiện có

- Migration `AddTermsPolicyTranslations` thêm cột `title_en`, `content_en` (nullable) vào `terms_policies`.
- Chỉ phiên bản có tiêu đề và toàn văn **khớp đúng** bản gốc đã duyệt (`TermsPolicy.DefaultTitle`/`DefaultContent`, bỏ qua khác biệt CRLF/LF và khoảng trắng đầu/cuối) được điền bản tiếng Anh gốc (`DefaultTitleEn`/`DefaultContentEn`, cùng nội dung với `customer.policyBaseline` của FE). Phiên bản có nội dung khác giữ `en = null`.
- `TermsPolicyBootstrap` phát hành bản gốc kèm bản tiếng Anh.
- Không đổi version, quy định (`rules`) hay dữ liệu đồng ý (`terms_acceptances`).

## Gợi ý cho FE

Ưu tiên `terms.translations[lang]`, nếu `null` thì dùng `terms.translations.vi`. Có thể bỏ việc so khớp baseline trong `localizedTerms.js` sau khi BE này được deploy.
