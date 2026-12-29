# Kế hoạch BE — Hoa hồng theo tổng thanh toán và chia phí hủy

Ngày lập: 29/11/2026

Yêu cầu nghiệp vụ: 28/11/2026

Trạng thái: Đã cập nhật code theo hiệu chỉnh ngày 29/11. API smoke, Docker build và migration trên PostgreSQL kiểm thử đã qua.

Hiệu chỉnh nghiệp vụ ngày 29/11/2026: phí lưu giữ tại Merchant được chia theo tỷ lệ đã chốt của đơn. BE dùng chu kỳ lưu giữ có ghi nhận nhập kho để xác định Merchant hưởng phí. Phí quá hạn phát sinh khi đồ còn ở locker giữ chính sách riêng.

## Tóm tắt plan

- **Tiền dịch vụ và phí lưu giữ tại Merchant:** chia theo tỷ lệ đã chốt của đơn, ví dụ WashGo 20%, Merchant 80%. Cơ sở là tổng tiền mặt sau giảm giá và điểm, không phải dư nợ còn lại sau khi khách trả tiền.
- **Ví dụ tổng 545.000đ:** gồm dịch vụ 45.000đ và lưu giữ 500.000đ → WashGo hưởng 109.000đ, Merchant hưởng 436.000đ khi thu đủ, không có hoàn/điều chỉnh.
- **Phí phát sinh sau thanh toán:** dịch vụ 56.000đ đã trả thì giữ nguyên phân bổ; thu thêm 20.000đ phí lưu giữ chỉ chia thêm 4.000đ cho WashGo và 16.000đ cho Merchant. Tổng hai khoản: WashGo 15.200đ, Merchant 60.800đ. Không thu lại hoặc tính hoa hồng lặp trên tiền dịch vụ.
- **Chia phí hủy:** đồ còn ở locker thì WashGo hưởng; Merchant đã nhận và xác nhận thực tế thì chia theo tỷ lệ đã chốt. Ví dụ phí hủy 50.000đ, tỷ lệ 20% → WashGo 10.000đ, Merchant 40.000đ. Khoản này được ghi riêng và không tính hoa hồng hai lần.
- **Chốt và đối soát:** lưu snapshot khi xác nhận lần thu/cấn trừ hợp lệ đầu tiên; phần phát sinh sau đó được ghi điều chỉnh có audit. Chỉ phần thu/cấn trừ đã xác nhận được đưa vào đối soát; kỳ đã chi trả giữ nguyên lịch sử.
- **Đồng bộ toàn hệ thống:** API, bảng kê, báo cáo, CSV và đối soát dùng cùng nguồn phân bổ; FE hiển thị số BE trả. Đồng thời sửa mã đơn trong nhật ký để không bị che thành WG[number], vẫn giữ bảo vệ dữ liệu nhạy cảm.
- **Việc còn lại:** xác minh riêng luồng cấn trừ phí hủy và áp dụng migration ở môi trường triển khai. Phần hoàn riêng phí hủy còn cần bổ sung nguồn hoàn theo mục đích thanh toán.

## 1. Hiện trạng

Đã đối chiếu working tree `main` tại `41d4a9e` và ref cục bộ `origin/develop` tại `2f6b054`. Chọn `develop` làm nhánh nền khi triển khai vì đã có bảng kê thanh toán.

| Khu vực | Hiện trạng đã xác minh |
| --- | --- |
| Bảng kê | `GET /wash-order/{id}/payment-overview` và `paymentOverview` trong danh sách đã có trên `develop`. |
| Hoa hồng trên đơn | `WashOrderResultDtos.cs` lấy `FinalAmount` làm cơ sở. Đây là giá trị dịch vụ, nên ví dụ 45.000đ cho ra hoa hồng 9.000đ ở tỷ lệ 20%. |
| Báo cáo và đối soát | `OrderFinanceEnricher`, `MerchantFinanceAggregator` và `FinanceAppService` tính theo các khoản thu/hoàn đã ghi nhận. Đối soát Merchant hiện chọn khoản thanh toán dịch vụ. |
| Phí hủy | `PaymentRevenueQuery.RevenueAllocations()` đã tách khoản phí hủy trong giao dịch riêng và giao dịch gộp. Báo cáo hệ thống có doanh thu phí hủy. Chưa có phân bổ phần Merchant được hưởng, gồm cả trường hợp cấn trừ. |
| Mã trong nhật ký | `AuditLogWriter` dùng `Scrub` cho `ResourceCode`. Quy tắc che chuỗi 9–12 chữ số có thể che phần số trong mã đơn. |

## 2. Phương án đã chốt

Yêu cầu đã xác định cơ sở hoa hồng là **tổng tiền mặt đã chốt của cả đơn**, sau giảm giá và điểm, gồm các phí thuộc tổng này dù được thu ở phiên khác. Phí hủy đã chia riêng được loại khỏi cơ sở để tránh tính hai lần. Người dùng đã đồng ý triển khai theo các đề xuất dưới đây.

| Quyết định | Phương án áp dụng |
| --- | --- |
| Mốc chốt tổng tính hoa hồng | Chốt khi BE xác nhận lần thu hoặc cấn trừ hợp lệ đầu tiên. Dùng tổng nghĩa vụ của cả đơn trong báo giá tương ứng và điểm thực sự áp dụng. Phí hoặc điểm thay đổi sau mốc này tạo khoản điều chỉnh có audit. Báo giá/phiên chưa được xác nhận chỉ trả số dự kiến. |
| Bên hưởng phí ngoài dịch vụ và tài trợ điểm | Phí quá hạn/lưu giữ tại Merchant được chia theo tỷ lệ đã chốt của đơn: ví dụ WashGo 20%, Merchant 80%; không giữ toàn bộ phí kho cho WashGo. Các loại phí khác giữ chính sách riêng. WashGo tiếp tục tài trợ điểm theo luồng hiện tại; trình bày rõ phần tài trợ khi tính khoản Merchant thực nhận. |

Người dùng hiệu chỉnh bằng số cụ thể ngày 29/11/2026: dịch vụ 45.000đ và phí lưu giữ tại Merchant 500.000đ, tổng 545.000đ, tỷ lệ WashGo 20%. WashGo hưởng 109.000đ, Merchant hưởng 436.000đ, gồm 36.000đ từ dịch vụ và 400.000đ từ phí lưu giữ. Phần khấu trừ tương ứng là 9.000đ từ dịch vụ và 100.000đ từ phí lưu giữ. Khi các khoản này đã thu đủ và không có hoàn/điều chỉnh, Merchant thực nhận 436.000đ, không phải 36.000đ. API, báo cáo và đối soát phải cùng thể hiện cách chia này.

### Phí phát sinh sau khi đã thanh toán dịch vụ

- Khách đã thanh toán dịch vụ nhưng chưa nhận đồ, sau đó quá hạn và chuyển về lưu giữ tại Merchant thì phát sinh **phí quá hạn/lưu giữ**, không phải phí hủy. Luồng này không tự hủy đơn và không thu lại tiền dịch vụ đã thanh toán.
- Ví dụ dịch vụ đã trả 56.000đ, tỷ lệ WashGo 20%: WashGo hưởng 11.200đ, Merchant hưởng 44.800đ. Sau đó phát sinh và thu thêm 20.000đ phí lưu giữ: WashGo hưởng thêm 4.000đ, Merchant hưởng thêm 16.000đ. Tổng hai lần khách trả 76.000đ, WashGo hưởng 15.200đ, Merchant hưởng 60.800đ.
- Trước khi khách trả khoản phí mới, dịch vụ vẫn ghi đã trả 56.000đ; nếu không có khoản nào khác, dư nợ chỉ là 20.000đ phí lưu giữ. Không dùng dư nợ 20.000đ làm lại cơ sở cho cả đơn hoặc trừ hoa hồng thêm lần nữa trên 56.000đ.
- Phần phát sinh sau snapshot được ghi thành điều chỉnh/phân bổ bổ sung theo đúng khoản thu và Merchant lưu giữ thực tế. Chỉ phần thu được xác nhận đi vào đối soát; khoản còn nợ vẫn tách riêng. Kỳ đã chi trả không bị sửa ngược, phần phát sinh được xử lý ở kỳ sau.
- Phí hủy chỉ áp dụng khi có thao tác hủy đơn còn đủ điều kiện, theo chặng 3; không dùng phí hủy để thay cho phí lưu giữ vì khách chậm nhận đồ.

### Cách ghi nhận khi triển khai

- Khi tạo báo giá hoặc phiên thanh toán, lưu tổng nghĩa vụ và các thành phần để lần xác nhận có nguồn dữ liệu đối chiếu. Các số trả trước khi xác nhận mang trạng thái dự kiến.
- Khi xác nhận lần thu hoặc cấn trừ hợp lệ đầu tiên, khóa snapshot trong cùng transaction với việc ghi nhận nguồn tiền. Chỉ khấu trừ điểm đã thực sự áp dụng. Tổng chốt bao gồm cả phần chưa thu của các nghĩa vụ trong báo giá đó.
- Thanh toán từng phần tiếp tục phân bổ theo snapshot đã khóa. Sau thanh toán đủ, cơ sở và hoa hồng vẫn đọc từ snapshot.
- Phí hoặc điểm thay đổi sau mốc khóa tạo phiên bản điều chỉnh có nguồn sự kiện và audit. Kỳ đối soát đã chốt sử dụng dữ liệu đã lưu của kỳ đó. Các chênh lệch được xử lý ở kỳ tiếp theo.
- Với phí quá hạn/lưu giữ tại Merchant, lưu riêng số phí, Merchant hưởng, tỷ lệ và phần WashGo/Merchant trên từng phân bổ. Áp dụng cùng tỷ lệ đã chốt của đơn; không gán toàn bộ phí này cho WashGo. Ví dụ không có điểm ở trên, 436.000đ là phần Merchant được hưởng khi thu đủ. Trường hợp có tài trợ điểm vẫn thể hiện riêng theo chính sách điểm đã chốt.
- Ghi nhận chính sách phiên bản mới cho các nguồn phát sinh sau triển khai. Dữ liệu cũ chỉ được bổ sung snapshot khi có đủ bằng chứng và chưa làm thay đổi kỳ đã chốt. Trường hợp thiếu bằng chứng phải trả trạng thái legacy cần rà soát.

Code hiện có sự kiện `ShipperCollected` khi Shipper mở ô và xác nhận lấy đồ, cùng `ActualsConfirmedAt`/`ActualsConfirmedBy` khi xác nhận thực tế. Bước thu gom từ locker chỉ chứng minh Shipper đã lấy đồ. Khi triển khai, kiểm tra cách liên kết mốc nhận đồ tại tiệm với xác nhận thực tế và danh tính Merchant lúc nhận. Nếu dữ liệu mới thiếu mốc bàn giao tại tiệm, bổ sung bằng chứng tại điểm xác nhận của BE. Với dữ liệu lịch sử chỉ còn trạng thái hoặc phân công, đánh dấu chưa xác định.

## 3. Các chặng triển khai

### Chặng 1 — Sửa mã nghiệp vụ trong nhật ký

- Giữ mã nghiệp vụ do BE tạo trong `ResourceCode` khi khớp định dạng và loại đối tượng thuộc danh sách cho phép gồm `Order`, alias `WashOrder`, `OrderRating`, `Incident`, `RefundRequest`.
- Với log cũ bị che, tra theo cặp loại đối tượng và ID, lấy mã từ nguồn có thẩm quyền và kiểm tra phạm vi người đọc. Nạp theo lô cho các dòng được hiển thị. Giữ giá trị đã che khi thiếu liên kết hoặc quyền đọc.
- Giữ cơ chế che dữ liệu nhạy cảm trong lý do và JSON. Có thể tách PR riêng.
- Theo yêu cầu gửi kèm, FE đã có tra cứu dự phòng theo loại và ID ở bảng nhật ký, Hoạt động gần đây và modal. Kiểm tra cả ba nơi sau khi BE trả mã chuẩn. Cảnh báo dashboard lấy mã từ dữ liệu cảnh báo.

### Chặng 2 — Chốt cơ sở hoa hồng

- Dùng báo giá và phân bổ nghĩa vụ hiện có. Tính một lần trên tổng tiền mặt của cả đơn sau giảm giá và điểm, gồm phí thuộc cơ sở hoa hồng theo chính sách đã chốt. Khoản phí hủy áp dụng quy tắc chia riêng ở chặng 3.
- Bổ sung migration lưu cơ sở tính, thành phần theo loại phí, tỷ lệ, Merchant, hoa hồng, giá trị sau hoa hồng, phiên bản chính sách và thời điểm chốt. Ghi cùng transaction xác nhận thanh toán, với khóa chống ghi trùng theo nguồn sự kiện.
- Phân bổ hoa hồng đã chốt theo các khoản thu thực tế để đối soát từng phần. Dùng tổng lũy kế và quy tắc làm tròn đến đồng để tổng phần phân bổ khớp hoa hồng snapshot. Lần thu tiếp giữ cơ sở đã chốt. Dư nợ về 0 vẫn trả được cơ sở và hoa hồng.
- Phí quá hạn/lưu giữ phát sinh sau lần thu dịch vụ phải được phân bổ bổ sung: phần WashGo theo tỷ lệ đã chốt, phần còn lại cho Merchant lưu giữ thực tế. Giữ nguyên khoản dịch vụ đã thu và đã phân bổ, không thu lại hoặc tính hoa hồng lặp trên khoản cũ.
- Ghi các khoản phát sinh, hoàn tiền hoặc hoàn điểm bằng điều chỉnh có audit. Giữ phiên bản chính sách của dữ liệu lịch sử. Chỉ backfill khi có đủ căn cứ từ báo giá hoặc giao dịch.

### Chặng 3 — Phân bổ phí hủy

- Khi hủy, chốt điều kiện, lý do, Merchant hưởng phí, cơ sở phí hủy, tỷ lệ và số tiền chia của hai bên, thời điểm và phiên bản. Đồ còn ở locker thì WashGo hưởng. Merchant đã nhận và xác nhận thực tế thì chia theo tỷ lệ đã chốt cho đơn. Nếu xác minh được chưa nhận hoặc chưa xác nhận thực tế thì Merchant chưa đủ điều kiện. Nếu lịch sử thiếu dữ liệu để kết luận thì trả chưa xác định.
- Ghi nhận phần thực thu hoặc cấn trừ đã xác nhận cho giao dịch riêng, giao dịch gộp và các lần thu từng phần. Dùng khóa duy nhất theo nguồn thu và loại phân bổ để callback/retry trả cùng kết quả.
- Rà riêng nhánh hủy đang cập nhật `CancelFeePaidAmount` và tính khoản hoàn qua `CancellationAllocationAsync`. Ghi phần cấn trừ từ nguồn thanh toán/hoàn đã xác định, đối chiếu với giao dịch phí hủy để tránh ghi hai lần. Phí còn nợ và giao dịch chờ xác minh nằm ngoài số đưa vào đối soát.
- Ghi riêng thu nhập từ phí hủy. Khi hoàn hoặc điều chỉnh, ghi bút toán cho đúng hai bên theo phân bổ gốc. Mức phí hủy, điều kiện cho phép hủy và thù lao Shipper tiếp tục dùng chính sách hiện hành.

### Chặng 4 — Đồng bộ API, báo cáo và đối soát

- Cung cấp cùng nguồn phân bổ cho bảng kê chi tiết, danh sách đơn, báo cáo Merchant, CSV và đối soát. Chốt contract trước khi bàn giao FE.
- Khoản Merchant được hưởng và thực nhận phải cộng phần phí lưu giữ tại Merchant theo quy tắc mới. Tách phần dự kiến, đã thu, đã hoàn/điều chỉnh và đã đối soát; không coi phí chưa thu là khoản đã được chi trả. Báo cáo doanh thu phí lưu giữ toàn hệ thống cần phân biệt tổng phí khách trả với phần WashGo thực hưởng.
- Bảng kê trả cơ sở, tỷ lệ, hoa hồng, giá trị sau hoa hồng và trạng thái chốt. Phần phí hủy trả điều kiện/lý do, phí đã chốt/đã thu/còn thiếu, tỷ lệ và số tiền từng bên, phần hoàn/điều chỉnh và trạng thái đối soát.
- Admin xem theo phạm vi quản trị. Merchant chỉ đọc khoản được ghi cho mình, kể cả khi Merchant hiện tại của đơn đã đổi. Rà quyền của cả endpoint đọc và truy vấn xuất báo cáo.
- Rà việc gắn nguồn đối soát theo từng khoản phân bổ của giao dịch gộp để tránh đánh dấu luôn phần thuộc mục đích hoặc Merchant khác. Giữ số đã lưu của kỳ đã chi trả và đưa chênh lệch có audit vào kỳ sau.

## 4. Kiểm thử và tiêu chí nghiệm thu

| Tình huống | Kết quả mong đợi |
| --- | --- |
| Dịch vụ 45.000đ và lưu giữ tại Merchant 500.000đ, tổng chốt 545.000đ, tỷ lệ 20% | WashGo hưởng 109.000đ; Merchant hưởng 436.000đ gồm 36.000đ dịch vụ và 400.000đ lưu giữ. Thu đủ, không hoàn/điều chỉnh thì Merchant thực nhận 436.000đ. |
| Dịch vụ 240.000đ, dùng 800 điểm, tỷ lệ 20% | Cơ sở 239.200đ, hoa hồng 47.840đ, giá trị sau hoa hồng 191.360đ. Khoản thực nhận thể hiện theo chính sách tài trợ đã chốt. |
| Có phí ngoài phiên dịch vụ, thu từng phần rồi thu đủ | Cơ sở lấy tổng nghĩa vụ đã chốt. Các lần đọc lại giữ cùng cơ sở và tổng hoa hồng phân bổ khớp snapshot. |
| Đã trả dịch vụ 56.000đ, sau đó phát sinh và trả thêm phí lưu giữ tại Merchant 20.000đ, tỷ lệ 20% | Khoản dịch vụ giữ phân bổ 11.200đ/44.800đ. Phí mới phân bổ thêm 4.000đ/16.000đ. Tổng WashGo 15.200đ, Merchant 60.800đ; không thu lại dịch vụ hoặc tính hoa hồng lặp. |
| Dịch vụ 56.000đ đã trả, phí lưu giữ 20.000đ chưa trả | Dư nợ chỉ 20.000đ; chưa ghi phần phí mới là đã thu/đã chi trả. Không biến khoản này thành phí hủy hoặc tự hủy đơn. |
| Phí hủy 50.000đ, Merchant đủ điều kiện, WashGo 20% | WashGo hưởng 10.000đ, Merchant hưởng 40.000đ. Chỉ phần thực thu/cấn trừ đi vào đối soát. |
| Đã phân công nhưng đồ còn trong locker hoặc thiếu căn cứ lịch sử | Đồ còn trong locker thì phí thuộc WashGo. Thiếu bằng chứng thì hiển thị chưa xác định. |
| Shipper đã lấy khỏi locker nhưng Merchant chưa nhận hoặc chưa xác nhận thực tế | Merchant chưa đủ điều kiện hưởng nếu các mốc cho phép kết luận. |
| Thanh toán gộp, cấn trừ, callback gửi lại hoặc đến đồng thời | Mỗi nguồn thu tạo đúng một phân bổ cho mỗi mục đích. Phí hủy được tính một lần. |
| Đổi tỷ lệ, đổi Merchant, thêm phí, hoàn tiền hoặc hoàn điểm | Giữ người hưởng và tỷ lệ lịch sử. Khoản phát sinh được điều chỉnh có audit. |
| Đối chiếu API, CSV và kỳ đối soát | Cùng cơ sở phân bổ và phạm vi quyền. Kỳ đã chi giữ nguyên số đã lưu. |
| Nhật ký mới, nhật ký cũ và đối tượng thiếu quyền | Mã nghiệp vụ hiển thị đúng khi có quyền. Dữ liệu nhạy cảm tiếp tục được che. |

Thứ tự triển khai đã chốt: PR nhật ký trước. Chặng 2–4 đưa vào sử dụng cùng nhau để bảng kê và đối soát đổi chính sách đồng bộ.

## 5. Theo dõi triển khai

- [x] Đối chiếu yêu cầu và source.
- [x] Chốt mốc khóa snapshot và phương án tài trợ điểm.
- [x] Hiệu chỉnh yêu cầu: phí quá hạn/lưu giữ tại Merchant chia theo tỷ lệ đã chốt của đơn, không thuộc toàn bộ WashGo.
- [x] Sửa mã nghiệp vụ và projection nhật ký cũ theo quyền trong source, chưa chạy kiểm thử.
- [x] Thêm migration, snapshot tổng hoa hồng, hoa hồng phí kho phát sinh và đảo khấu trừ khi hoàn tiền giặt.
- [x] Ghi Merchant và tỷ lệ tại lúc xác nhận thực tế. Phân bổ phí hủy đã thu và cấn trừ đối chiếu được.
- [x] Nối khoản khấu trừ và thu nhập từ phí hủy vào bảng kê, báo cáo Merchant, CSV Merchant và kỳ đối soát.
- [x] Bổ sung ca CI về dùng điểm, hoàn tiền giặt, thanh toán gộp và callback lặp.
- [x] Cập nhật phần triển khai phí lưu giữ theo hiệu chỉnh 29/11. Bảng kê, báo cáo, CSV và kỳ đối soát lấy phần Merchant từ các phân bổ trên khoản thu xác nhận.
- [x] Thêm `tests/smoke/order-commission-storage.ps1` vào CI cho hai ví dụ, khoản chưa thu, callback lặp, đổi Merchant và kỳ đã chi trả.
- [x] Kiểm thử hai ví dụ 545.000đ → 109.000đ/436.000đ và dịch vụ 56.000đ rồi thêm lưu giữ 20.000đ → tổng 15.200đ/60.800đ. Callback lặp giữ nguyên số tiền.
- [x] Kiểm thử đối soát trên PostgreSQL sau khi phân công lại và có khoản phát sinh sau kỳ đã chi trả.
- [x] Chạy `tests/ci/Run-ApiSmoke.ps1`. Docker build, migration trên PostgreSQL kiểm thử, API smoke và dọn môi trường đều qua.
- [ ] Xác minh riêng nghiệp vụ đối soát cấn trừ phí hủy trên PostgreSQL.
- [ ] Áp dụng migration ở môi trường triển khai.

### Hợp đồng FE

- `GET /wash-order/{id}/payment-overview` trả `merchantFinance.commissionSnapshot` với `status`, `base`, `rate`, `commission`, `afterCommission`, `merchantDeduction`, `feeCommissionCollected`, `lockedAt` và `version`. Dùng `merchantFinance.payout` cho khoản Merchant thực nhận.
- `merchantFinance.payout` bao gồm phần phí lưu giữ Merchant được hưởng đã thu hợp lệ. `merchantFinance.storageShare` trả `grossQuoted`, `merchantQuoted`, `grossCollected`, `platformCommissionCollected`, `merchantCollected` và `merchantSettled`. `commissionSnapshot.feeCommissionCollected` và `storageFeeCommission` là phần hoa hồng phí đã thu. Báo cáo hệ thống trả thêm `storageFeePlatformRevenue` cho phần WashGo hưởng từ phí, gồm phí locker theo chính sách hiện hành. Báo cáo Merchant, CSV và dòng kỳ đối soát dùng `storageFeeIncome` cho phần Merchant hưởng.
- Khi đơn đổi Merchant, Merchant từng được ghi nhận thu nhập có thể xem phần của mình qua bảng kê. `totals.dataStatus = MerchantLedgerOnly` cho biết FE chỉ hiển thị phần tài chính Merchant của phản hồi đó.
- `merchantFinance.cancellationShare` trả điều kiện hưởng, số phí, phần hai bên và số đã vào kỳ đã chi trả khi có dữ liệu. Báo cáo Merchant và dòng kỳ đối soát trả `cancellationFeeIncome`. Báo cáo doanh thu hệ thống trả `storageFeeCommission`.
- Đơn trả tiền trước lần triển khai có thể hiện `Legacy`. Các khoản chi trả đã chốt giữ theo dữ liệu của kỳ. Phần cấn trừ thiếu giao dịch gốc đủ căn cứ cần đối chiếu trước khi lập kỳ.
- Endpoint hoàn tiền hiện xử lý tiền giặt hoặc giao dịch dư. Hoàn riêng khoản phí hủy cần thêm nguồn hoàn tiền theo mục đích thanh toán.
