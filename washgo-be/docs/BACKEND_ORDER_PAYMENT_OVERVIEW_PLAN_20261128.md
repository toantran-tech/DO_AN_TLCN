# Kế hoạch bảng kê thanh toán đơn hàng cho Admin và Merchant

Ngày 28/11/2026. Đã triển khai BE và build thành công. Kiểm thử HTTP và tích hợp FE đang chờ nghiệm thu.
Nguồn yêu cầu là [BACKEND_ORDER.md](BACKEND_ORDER.md) trong docs, tiêu đề Bổ sung bảng kê thanh toán đơn hàng cho Admin/Merchant ngày 28/11/2026.

Bản cùng tên tại thư mục cần làm ngoài repo có nội dung timeline ngày 15/11/2026. Hai file khác nội dung. Kế hoạch này xử lý bản trong docs vừa thêm.

## 1. Kết quả đối chiếu source

| Thành phần | Hiện trạng | Việc cần làm |
| --- | --- | --- |
| PaymentHandler.cs, GET /payment/orders/{orderId}/summary | CustomerOnly, service kiểm tra CustomerId | Thêm API đọc cho nhân viên với scope riêng |
| PaymentAppService.Combined.cs | BuildObligationsAsync tính due/paid/outstanding dịch vụ, lưu giữ, hủy; BuildOrderPaymentSummaryAsync có hoàn tiền và reconciliation | Tái sử dụng phần đọc nghĩa vụ, tách khỏi quote có quyền checkout |
| PaymentAppService.Quotes.cs | Quote có số dư ví, maximumPoints, methods và token báo giá; blockers có sắp thứ tự phiên | Projection staff chỉ lấy dữ liệu đơn, giao dịch và điểm của đơn |
| PaymentTransaction | Amount, PointsToRedeem, PointsHeld, LoyaltyApplied, PointsReturned, các phần LaundryAmount/StorageAmount/CancellationAmount | Dựng nguồn tiền mặt và điểm theo trạng thái áp dụng thực tế |
| LoyaltyLedger | Hold/Release/Redeem/RefundPoints/ReverseReward; giữ điểm khác tiêu điểm | Đối chiếu điểm của giao dịch, phân biệt held, redeemed, returned và reward reversal |
| StorageAppService / OverdueFeeCalculator | Phí hiện tại tính theo đơn và cấu hình, feePaid từ StorageFeeTotal | Dùng chung mốc now, không cộng vòng lịch sử |
| OrderFinanceEnricher | RevenueAllocations cộng cash + points; Refunds đã gồm Amount + PointsAmount | Thêm projection rõ tiền mặt/điểm và ý nghĩa số hiện có |
| MerchantFinanceAggregator | Có PointsFunding, giá trị thu/hoàn dịch vụ gồm điểm | Kiểm tra nhất quán với bảng kê, giữ snapshot hoa hồng/kỳ đối soát |
| WashOrderAppService | Có scope query Admin/Merchant/Customer/Shipper và Revision | API staff kiểm tra Admin hoặc Merchant đúng MerchantId tại service |
| WashOrderResultDto | Có FinalAmount, Revision và các tổng tài chính, thiếu bảng kê điểm/tiền mặt đầy đủ | Bổ sung dữ liệu đọc cho chi tiết/danh sách theo phạm vi cần thiết |

Yêu cầu mới chủ yếu là mở nguồn dữ liệu đọc phù hợp vai trò và chuẩn hóa nghĩa của số tiền trả FE. Các chức năng thu tiền, giữ/tiêu điểm, IPN và hoàn tiền hiện có vẫn là nguồn nghiệp vụ.

Một điểm cần xử lý kỹ là BuildObligationsAsync có thể trả nghĩa vụ dịch vụ bằng 0 khi đơn chưa đến giai đoạn được trả tiền. Bảng kê cần trả riêng giá trị dịch vụ đang được báo/chốt, trạng thái chốt và nghĩa vụ hiện được thanh toán để FE không hiển thị 0 như giá đơn.

## 2. Hợp đồng API đề xuất

### Chi tiết

GET /wash-order/{id}/payment-overview

- Policy MerchantOrAdmin.
- Admin đọc đơn trong quyền quản trị. Merchant chỉ đọc đơn có MerchantId bằng tài khoản hiện tại, scope ở truy vấn/service; sai scope hoặc đơn không tồn tại trả 404.
- Customer/Shipper trả 403, chưa đăng nhập trả 401.
- Tham số duy nhất là ID đơn. Không nhận merchantId, customerId hoặc số điểm muốn dùng từ staff.
- Response riêng OrderPaymentOverviewDto, không trả PaymentQuoteDto hoặc PaymentSessionDto nguyên bản.
- Không ghi DB, giữ/giải phóng điểm, query gateway, tạo verification, xác nhận hay tạo phiên qua API này.

| Nhóm DTO dự kiến | Nội dung |
| --- | --- |
| orderId, orderCode, revision, computedAt, currency | Định danh đơn và mốc tính chung |
| dataStatus, reasonCodes | Complete / Partial / RequiresReview; lý do thiếu căn cứ hoặc nhiều phiên chưa giải quyết |
| serviceValueBeforePoints, servicePricingState | Giá dịch vụ sau voucher/phụ phí và trạng thái tạm tính/chốt, không trừ điểm lần nữa |
| obligations[] | purpose, applicability, due, paid, outstanding, cashApplied, pointsApplied, offsetApplied |
| points | held, redeemed, returned, pendingReturn, netRedeemed và value tương ứng theo 1 điểm = 1 VND |
| sessions[] | sessionId, purpose, trạng thái, amount, pointsToRedeem, pointsHeld, expiresAt, verificationState, requiresReconciliation và mốc thay đổi |
| currentSessionId | Có giá trị khi xác định duy nhất phiên liên quan. Nhiều phiên chưa giải quyết thì null kèm lý do |
| totals | grossOutstanding, heldPointsApplicable, cashOutstandingAfterPoints, cashPaid, cashRefunded, cashPendingRefund, cashTargetTotal, obligationSettled |
| refunds | Tiền/điểm đang hoàn và đã hoàn; khoản hoàn thanh toán dư tách riêng |
| merchantFinance | Tiền mặt dịch vụ áp dụng, điểm nền tảng tài trợ, hoàn tiền/điểm, giá trị dịch vụ ghi nhận, hoa hồng và tình trạng đối soát |

Tên field là đề xuất triển khai, chưa là contract đang chạy. Tiền dùng decimal, điểm dùng long. Trường chưa đủ bằng chứng dùng null kèm reasonCode. Khoản xác nhận không áp dụng dùng applicability=NotApplicable và số 0.

### Danh sách đơn

Đề xuất thêm paymentOverview dạng compact, nullable vào DTO staff đang dùng cho danh sách, gồm computedAt, dataStatus, grossOutstanding, cashOutstandingAfterPoints, cashPaid và cashTargetTotal.

Nạp theo lô trên các ID đã lọc quyền. Không gọi API chi tiết cho từng dòng. Nếu cần triển khai theo chặng, bàn giao API chi tiết trước và ghi danh sách đang chờ, chỉ nghiệm thu toàn bộ khi cả hai nguồn đủ dữ liệu FE.

## 3. Quy tắc tính và hiển thị

### Nghĩa vụ và điểm

- due là giá trị nghĩa vụ trước điểm, paid là giá trị đã tất toán bằng tiền, điểm hoặc cấn trừ hợp lệ. cashApplied và pointsApplied giải thích nguồn tất toán.
- outstanding từ cùng bộ tính Customer; lưu riêng tính áp dụng/được thanh toán để không nhầm khoản chưa đến hạn với khoản không phát sinh.
- Giữ điểm chưa làm tăng paid hoặc cashPaid và chưa làm obligationSettled=true.
- redeemed chỉ lấy giao dịch đã áp dụng điểm thành công, có đối chiếu LoyaltyApplied/ledger khi cần; không lấy mọi PointsToRedeem của phiên.
- returned lấy hoàn điểm đã hoàn tất, pendingReturn lấy yêu cầu hoàn chưa hoàn tất; tách đảo điểm thưởng khỏi hoàn điểm đã dùng.
- heldPointsApplicable chỉ là điểm thực đang giữ trên phiên còn có căn cứ và có thể phân bổ vào dịch vụ còn thiếu. Phiên hết hạn có điểm chưa giải phóng cần thể hiện held nhưng không tự coi toàn bộ điểm đó là giảm khoản phải trả mới.
- Phiên riêng dịch vụ không bao phủ phí lưu giữ/hủy phát sinh ngoài phiên.
- Nhiều phiên hoặc số phân bổ mâu thuẫn thì giữ danh sách phiên và reasonCode, tổng sau điểm có thể null. Không chọn blockers[0] làm phiên chắc chắn đúng.

### Tổng tiền mặt

Trong trường hợp dữ liệu đầy đủ và không có hoàn/cấn trừ gây mơ hồ.

- grossOutstanding = tổng nghĩa vụ còn thiếu hiện tại.
- cashOutstandingAfterPoints = grossOutstanding - heldPointsApplicable, giới hạn tối thiểu 0.
- cashTargetTotal = cashPaid + cashOutstandingAfterPoints.
- Dòng tiền mặt “Đã thanh toán X / Y” lấy X=cashPaid, Y=cashTargetTotal.
- cashPaid là tiền đã áp dụng cho nghĩa vụ đơn. Tiền cổng thu nhưng chưa áp dụng hoặc cần đối soát được trình bày riêng và không tăng paid.
- Phiên đã thanh toán thành công bằng tiền và điểm thì outstanding=0, giữ điểm=0, điểm đã tiêu hiện riêng. Không trừ redeemed lần nữa khỏi outstanding.
- Hoàn tiền/hoàn điểm hiển thị dòng riêng. Với hủy đơn, cấn trừ hoặc hoàn một phần, trả kèm căn cứ tính và dataStatus; chỉ trả dòng X/Y khi các phần phân bổ đã xác định. Dòng này không thay báo cáo doanh thu ròng.

### Ví dụ nghiệm thu

| Dữ liệu | Kết quả |
| --- | --- |
| Dịch vụ 240.000, phiên giữ 800 điểm, chưa trả | outstanding trước điểm 240.000; held 800; cashOutstanding 239.200; dòng 0 / 239.200; chưa Paid |
| Như trên và thêm phí lưu giữ ngoài phiên là 400.000 | cashOutstanding toàn đơn 639.200; phiên riêng vẫn amount 239.200 |
| Dịch vụ 45.000, lưu giữ 400.000, không điểm, chưa trả | 0 / 445.000 |
| Đã trả dịch vụ 45.000, còn lưu giữ 400.000 | 45.000 / 445.000; cashOutstanding 400.000 |
| Dịch vụ 240.000 được trả bằng 239.200 tiền + 800 điểm, không còn phí | cashPaid 239.200, redeemed 800, outstanding 0, dòng 239.200 / 239.200 |
| Phiên giữ điểm hết hạn hoặc chờ đối soát | Trả trạng thái và phần dữ liệu đã biết; không tự đổi Paid hoặc tạo phiên mới |

## 4. Chặng 1 — Tách nguồn đọc dùng chung

- Tách phần đọc nghĩa vụ từ PaymentAppService.Combined.cs thành reader nội bộ dùng chung Customer và staff; giữ contract Customer.
- Truyền now duy nhất xuống bộ tính phí, nghĩa vụ và projection để cùng snapshot cho cùng order.
- Nạp đơn/giao dịch/điểm/hoàn trong UoW đọc nhất quán, đề xuất PostgreSQL RepeatableRead. Không chỉ dựa vào order.Revision vì điểm/giao dịch có thể đổi độc lập và phí đổi theo thời gian.
- Bổ sung mốc nguồn giao dịch/hoàn nếu cần FE nhận biết lần cập nhật.
- Tránh gọi BuildOrderPaymentSummaryAsync nguyên bản vì chứa quote, số dư ví và khả năng checkout.
- Kiểm tra reader không phát sinh Opening entry ví hoặc gọi gateway.

Đầu ra gồm bộ đọc dùng chung và các regression giữ kết quả Customer trước/sau tương đương.

## 5. Chặng 2 — Projection staff và phân quyền

- Tạo OrderPaymentOverviewDto cùng DTO con theo hợp đồng trên.
- Tạo method đọc trong service và đăng ký endpoint MerchantOrAdmin; kiểm tra quyền cả ở service.
- Lọc transaction IsDeleted, phân biệt succeeded đã áp dụng, receipt chưa áp dụng và pending/reconciliation.
- Dùng GetLaundryCash/GetStorageCash/GetCancellationCash và RevenueAllocations hiện có khi phù hợp; không tự suy tổng từ Amount của mọi phiên.
- Hoàn tiền có trạng thái Pending/Approved tách Refunded; IsExcessPayment tách khỏi hoàn dịch vụ.
- DTO không chứa số dư ví, lịch sử ví ngoài đơn, paymentUrl, quote token, PIN/QR, bí mật cổng, capability thanh toán hoặc dữ liệu liên hệ khách.
- Bổ sung WithSummary, lỗi chuẩn và ví dụ Swagger.

## 6. Chặng 3 — Tài chính Merchant và dữ liệu danh sách

- OrderFinanceEnricher thêm các field rõ nguồn cash/points/refunds, giữ semantics CollectedLaundryAmount hiện tại.
- MerchantFinanceAggregator tiếp tục tính giá trị dịch vụ có điểm theo chính sách WashGo tài trợ, snapshot hoa hồng trên giao dịch và kỳ đối soát.
- Phí lưu giữ/phí hủy không cộng vào cơ sở hoa hồng dịch vụ.
- Merchant có số tài chính theo MerchantIdSnapshot, fallback legacy theo quy tắc hiện có. Trường hợp đổi Merchant phải phân biệt bảng kê Customer toàn đơn và doanh thu thuộc Merchant, không gán khoản tiệm cũ cho tiệm mới.
- Các kỳ đã chốt và đã chi trả giữ nguyên dữ liệu. Lần đọc không cập nhật settlement.
- Nạp compact overview theo lô vào danh sách staff, đánh giá query count trên trang 20–100 đơn.
- Field cũ vẫn có mặt để FE chuyển dần. FE không dùng CollectedLaundryAmount thay gateway cash.

## 7. Chặng 4 — Test và bàn giao

| Nhóm | Test bắt buộc |
| --- | --- |
| Tổng tiền | Các ví dụ tại mục 3, trả từng khoản và thanh toán gộp |
| Điểm | Hold khác Redeem; release/expiry; không trừ hai lần; refund points; reverse reward tách biệt |
| Phí động | Nhiều vòng kho, ngày tính phí mới, chuyển kho/giao lại; không cộng feeTotal lịch sử |
| Phiên | Pending/creating/expired/failed/verification/NeedsReview; nhiều blockers; receipt chưa áp dụng; phí tăng sau khi tạo phiên |
| Hủy/hoàn | Cấn trừ, phân bổ cash/points, hoàn đang xử lý khác hoàn thành, excess refund |
| Quyền | 401/403/404 đúng vai trò và tiệm; Customer API ownership vẫn giữ |
| Chỉ đọc | Trước/sau GET không đổi order revision, ledger, wallet, transaction, verification, outbox |
| Đồng thời | IPN/hoàn hoàn tất trong lúc đọc không gây nửa snapshot; dữ liệu thay đổi phản ánh ở lần GET tiếp theo |
| Hoa hồng | Điểm WashGo tài trợ, cash/points phân tách, snapshot rate và settlement giữ nguyên |
| Danh sách | Cùng thời điểm/cùng dữ liệu tương đương chi tiết, query theo lô, không N+1 |

- Thêm regression tính toán và HTTP suite riêng payment-overview, nối thực tế vào tests/ci/Run-ApiSmoke.ps1.
- Bàn giao docs/ORDER_PAYMENT_OVERVIEW_API_REVIEW.md khi contract triển khai xong, có JSON mẫu và ý nghĩa từng tổng.
- Cập nhật checklist và tiến độ theo kết quả thực tế.
- Test runtime và Docker do người dùng chạy theo quy trình đang dùng. Chưa tạo file test, chạy test hoặc build trong đợt lập plan này.

## 8. Tiêu chí chốt

- Customer/Admin/Merchant cùng dùng bộ tính nghĩa vụ và mốc tính, có số liệu tương đương trên cùng đơn trong scope.
- FE có nguồn tiền/điểm/phiên/tổng sau điểm để bỏ các giá trị Chưa xác định khi dữ liệu đủ.
- Trường hợp thiếu dữ liệu hoặc đang đối soát có reasonCode và null thích hợp.
- API staff không cấp quyền thanh toán thay khách và không ảnh hưởng số dư/phiên.
- Hoa hồng/đối soát vẫn theo chính sách hiện có.
- Dự kiến không cần migration vì dữ liệu nguồn đã có; xác nhận model diff lúc triển khai.

Contract thực tế và phạm vi test có trong [ORDER_PAYMENT_OVERVIEW_API_REVIEW.md](ORDER_PAYMENT_OVERVIEW_API_REVIEW.md). Kiểm thử HTTP được bổ sung vào suite loyalty hiện có trong CI.
