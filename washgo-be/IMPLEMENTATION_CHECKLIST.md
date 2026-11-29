## Trang kết quả thanh toán VNPay/MoMo — 23/11/2026

- [x] `GET /payment/vnpay-return`, `/payment/momo-return`: kiểm chữ ký, 303 tới FE `/payment/success|failed|cancelled|pending|review?orderId&purpose&sessionId` theo trạng thái đã xác minh; chưa kết luận → pending + xếp một truy vấn cổng; origin FE theo cấu hình + allowlist.
- [x] `GET /payment/orders/{orderId}/result` (Customer, no-store): status, resultPage, reasonCode, verified, amount, obligationSettled, serverNow, retryAfterSeconds, capabilities; từng lần thanh toán theo sessionId.
- [x] Hủy (VNPay 24, MoMo 1006) tách khỏi thất bại; MoMo query giữ mã kết quả.
- [x] C# `Payments` và smoke `payment-result-redirect.ps1` (CI, khóa ký CI giả) PASS; các smoke thanh toán cũ PASS.
- [ ] FE dựng các trang kết quả và đổi VNPAY_RETURN_URL/MOMO_REDIRECT_URL sang endpoint BE.

## Giờ mở cửa Merchant và hạn thu gom — 23/11/2026

- [x] `openingSchedule` có cấu trúc (VN, ca [mở, đóng), ngày nghỉ, 24/7 tường minh) bắt buộc khi tạo/sửa Merchant và yêu cầu cập nhật hồ sơ; mã lỗi OpeningHours*; chuỗi cũ chỉ nhận dạng tính được.
- [x] Hạn thu gom = SLA giờ mở cửa từ DepositedAt, tính khi gửi/phân công, lưu cùng lịch đã áp dụng (`collectionDeadlineAt/StartsAt/State`); ScheduleMissing/NoUpcomingShift, tính lại khi Admin nhập lịch.
- [x] Một nguồn hạn cho task Shipper, cảnh báo Admin/Merchant, nhắc trễ, cảnh báo lấy đồ trễ, ETA; migration `AddCollectionDeadline` (lịch từ "HH:mm-HH:mm", đơn cũ Legacy).
- [x] C# `CollectionDeadline` và smoke `collection-deadline.ps1` (CI) PASS; dashboard/nhắc/phân công PASS.
- [ ] FE form giờ mở cửa có cấu trúc (bắt buộc) và hiển thị hạn thu gom từ BE.

## Bán kính phục vụ khi gán Merchant cho locker — 23/11/2026

- [x] Quy tắc cứng: Haversine cửa hàng→locker (chưa làm tròn) ≤ serviceRadiusKm của từng Merchant; thiếu tọa độ không tính là 0 km.
- [x] `GET /locker/eligible-merchants` (theo tọa độ locker, giữ Merchant đang gán, includeIneligible, phân trang BE) và `GET /locker/coverage-issues` cho dữ liệu cũ.
- [x] Tạo/sửa locker kiểm tra lúc lưu dưới khóa Merchant, từ chối toàn bộ; mã MerchantOutsideServiceRadius, MerchantLocationUnavailable, LockerLocationRequired, NoEligibleMerchantForLocker, MerchantNotEligible.
- [x] Sửa Merchant/duyệt đổi vị trí làm locker ra ngoài vùng → 409 MerchantCoverageWouldExcludeLockers, không ghi.
- [x] Catalog Customer, tạo đơn/báo giá và ứng viên phân công dùng cùng quy tắc; liên kết cũ được giữ, không nhận đơn mới.
- [x] Smoke `merchant-service-radius.ps1` (CI); các smoke có locker cũ dời vào bán kính Merchant mẫu.
- [ ] FE chọn Merchant theo vị trí locker, hiển thị khoảng cách/bán kính, xử lý 409 khi sửa Merchant.

## Lọc locker theo bán kính tìm kiếm — 23/11/2026

- [x] `GET /customer/lockers` thêm `radiusKm` (0–50, cần cặp tọa độ); lọc khoảng cách chưa làm tròn trước total/phân trang, gần nhất trước, rỗng không tự giãn.
- [x] Mã lỗi ổn định `LocationRequiredForRadius`, `InvalidRadius`, `InvalidLocation`, `InvalidLockerFilter`; `meta` sortBy/radiusKm trên response.
- [x] Smoke `locker-radius-filter.ps1` (CI) PASS; `locker-distance`, `customer-locker-slots` PASS.
- [ ] FE chuyển getNearbyLockers sang `radiusKm`, bỏ kiểm tra khoảng cách cục bộ.

## Duyệt và công khai đánh giá — 21/11/2026

- [x] Công khai đặt đủ content/public/guest trong một transaction; public feed/summary/ảnh dùng cùng điều kiện cho Customer và khách.
- [x] Migration `SyncGuestReviewPublication` chép mốc guest cho đánh giá đã công khai; không công khai đánh giá chỉ duyệt cho Merchant.
- [x] Batch `PublishPublic` (hoặc Publish + cờ); Publish không cờ giữ nghĩa cũ khi replay; kết quả từng dòng, audit, lookup.
- [x] Smoke `customer-public-reviews-notifications.ps1` cập nhật (dữ liệu cũ, backfill, batch, replay, khóa dùng lại) PASS; `review-publishing`, `rating-keyword-privacy` PASS.
- [ ] FE nối lại Duyệt và công khai hàng loạt.

## Giới hạn nhiệm vụ riêng từng Shipper — 23/11/2026

- [x] Merchant tạo/sửa giới hạn 1–20, mặc định 3, kiểm tra quyền sở hữu và tải mới nhất dưới cùng khóa với phân công.
- [x] API sửa hỗ trợ revision, operation, replay và tra cứu. API dispatch chung trả 410.
- [x] Thêm migration AddPerShipperTaskLimit, cập nhật smoke test và tài liệu bàn giao.
- [ ] Chạy smoke test trên PostgreSQL, xác nhận dữ liệu migration và tích hợp FE.

## Lịch sử cơ chế giới hạn chung — 21/11/2026

Cơ chế ngày 21/11 được thay thế bằng giới hạn riêng ngày 23/11/2026.

- [x] `SystemSetting.MaxActiveTasksPerShipper` (1–20, mặc định 3), `PUT /system-setting/dispatch`, migration `AddShipperTaskCapacity`.
- [x] `ShipperCapacityService` đếm theo `DeliveryTaskRules.ActiveDeliveries`, dùng cho phân công đơn, phân công kho, danh sách khả dụng (đơn + kho), quản lý Shipper và hồ sơ Shipper; kiểm tra sau khóa hàng Shipper.
- [x] 409 `ShipperCapacityExceeded` kèm số liệu; mã riêng `ShipperNotInMerchant`/`ShipperNotAvailable`; replay/cùng chuyến không chiếm thêm chỗ; giảm giới hạn không hủy nhiệm vụ.
- [x] Smoke `shipper-task-capacity.ps1` PASS, đã nối CI; `shipper-assignment.ps1` kiểm tra tranh chấp với giới hạn 1 (200/409).
- [ ] FE hiển thị "Đang có x / y nhiệm vụ", lý do không chọn được, cấu hình giới hạn trong cài đặt.

## Lọc đề xuất Merchant theo danh mục — 21/11/2026

- [x] `categoryIds` trên `POST /service-proposal/filter` (≤100, không UUID rỗng), lọc trước khi đếm/phân trang, giữ phạm vi Merchant.
- [x] Theo danh mục của nội dung đề xuất (đề xuất sửa giữ danh mục lúc đề xuất), legacy serviceType → danh mục gốc; migration điền lại `proposed_category_id`.
- [x] Smoke `proposal-category-filter.ps1` PASS, đã nối CI.
- [ ] FE thêm ô lọc danh mục ở tab Đề xuất Merchant.

## Mã lỗi tài khoản và tra cứu tạo đối tác — 21/11/2026

- [x] Đăng nhập/Google/refresh: InvalidCredentials, AccountLocked (Shipper → liên hệ Merchant), AccountDeleted chỉ khi đã xác minh mật khẩu/Google/refresh token còn hiệu lực; refresh token sai/thu hồi → InvalidRefreshToken.
- [x] 401/403 có meta.code: AccountLocked, AccountDeleted, SessionRevoked, SessionExpired, TokenExpired, InvalidToken, Unauthenticated, Forbidden; trạng thái lấy từ tài khoản của token có chữ ký hợp lệ.
- [x] `meta.accountAccessReason` cho chính chủ khi khóa/xóa (lý do khóa hiện tại hoặc lý do xóa, null nếu không có), chỉ sau khi xác minh mật khẩu/Google/phiên/refresh token hợp lệ.
- [x] Tạo Merchant/Shipper từ trang tài khoản: operation Processing → Completed trong module Account, replay/khóa dùng lại, lookup phát hiện tài khoản đã commit khi mất phản hồi, chỉ người gửi tra cứu được.
- [x] Smoke `account-status-codes.ps1` PASS, đã nối CI.
- [ ] FE dùng meta.code theo [bàn giao](docs/ACCOUNT_STATUS_CODES_API_REVIEW.md).

## Quản lý tài khoản trong Admin — 21/11/2026

- [x] Xóa mềm User (không xóa cứng, không dùng bộ lọc ABP để lịch sử vẫn đọc được), khóa/mở có người/lý do/giờ server, revision do trigger (không đổi khi đăng nhập), cờ tài khoản bảo vệ.
- [x] Email chuẩn hóa, unique lower(email) và Google trên tài khoản chưa xóa; đăng nhập/Google/làm mới token/quên mật khẩu/OTP/đăng ký bỏ qua tài khoản đã xóa; OTP đặt lại gắn đúng tài khoản; đăng ký trùng đồng thời → 409.
- [x] Quyền riêng (`user_permissions`), xác thực lại `/auth/reauthenticate`, chặn tự khóa/xóa, tài khoản bảo vệ, Admin quản trị cuối (khóa tư vấn, an toàn đồng thời).
- [x] Nghĩa vụ chặn xóa (đơn, thanh toán, hoàn tiền, khiếu nại, đối soát, Shipper, locker, nhiệm vụ, điểm); khóa Customer/Merchant cần xác nhận khi còn đơn, Shipper còn nhiệm vụ bị chặn.
- [x] Trang Merchant/Shipper dùng chung khóa/mở/xóa tài khoản; xóa Shipper xóa mềm luôn tài khoản; Merchant có tài khoản khóa/xóa không được phân công.
- [x] Hàng loạt (preview, từng dòng một transaction, replay, tra cứu operation), nhật ký tài khoản, đổi email qua OTP.
- [x] Smoke `admin-accounts.ps1` PASS (DB mới kiểu CI), đã nối CI cùng `category-classification.ps1` (trước đó bị sót).
- [ ] FE trang quản lý tài khoản theo [bàn giao](docs/ADMIN_ACCOUNT_MANAGEMENT_API_REVIEW.md).

> Customer Guest 15/11/2026: đã triển khai yêu cầu docs/BACKEND_CUSTOMER (1).md: mở đúng 7 API đọc, giữ API cá nhân/ghi có JWT; phê duyệt publishForGuests riêng không tự public review cũ, ảnh kiểm tra phạm vi/Hide mỗi lần, rate limit + input bounds. Có migration AddGuestReviewApproval. Ba smoke suite hiện có đã cập nhật/nối CI; mới kiểm tra cú pháp PowerShell và whitespace, chưa chạy tests/build/Docker local hoặc áp DB/deploy. Bàn giao: [CUSTOMER_GUEST_ACCESS_API_REVIEW.md](docs/CUSTOMER_GUEST_ACCESS_API_REVIEW.md).

## Chỉ chọn Danh mục cho dịch vụ — 19/11/2026

- [x] Tạo/sửa dịch vụ và đề xuất nhận categoryId làm phân loại duy nhất (CategoryRequired); serviceType gửi kèm không ghi đè danh mục; client cũ chỉ gửi serviceType → danh mục gốc.
- [x] Lọc serviceType/serviceTypes (Admin, Merchant, Customer, chatbot) theo danh mục gốc; ETA nhóm theo danh mục, không mượn lịch sử danh mục khác.
- [x] Migration `MakeServiceLegacyTypeOptional` (chỉ cho phép null, không ghi lại dữ liệu cũ); snapshot đơn và JSON đề xuất cũ giữ nguyên.
- [x] Smoke `category-classification.ps1` PASS trên DB local, đã nối CI; cập nhật `service-categories-workflow`, `customer-service-filter`.
- [ ] FE bỏ dropdown/payload serviceType theo [bàn giao](docs/CATEGORY_CLASSIFICATION_API_REVIEW.md).

## Mã nghiệp vụ tự sinh và validate Locker — 19/11/2026

- [x] Allocator dùng chung (`business_code_claims`, INSERT ON CONFLICT, tìm số trống khi va chạm nhiều, CodeSpaceExhausted/CodeAllocationBusy), replay cùng tài nguyên trả mã cũ.
- [x] Dịch vụ (Admin + duyệt đề xuất) SV, danh mục DM, locker LK, vùng phục vụ KV, mã lưu giữ mới ST; mã cũ/seed giữ nguyên, migration giữ chỗ mã cũ đã có dạng mới.
- [x] Sửa không cần gửi mã; gửi mã khác → 400 CodeImmutable. Locker: ward/district tùy chọn, lỗi theo trường (`errors`, `meta.fields`), sửa không gửi ward/district thì giữ giá trị cũ.
- [x] Smoke `business-codes.ps1` (replay, đồng thời, số trống cuối cùng, hết mã) PASS trên DB local, đã nối CI; cập nhật `locker-admin`, `storage-lifecycle`, `payment-overdue-storage`.
- [ ] FE khóa ô mã/bỏ phường-quận theo [bàn giao](docs/BUSINESS_CODES_API_REVIEW.md).

## Trạng thái phân công, giặt tuần tự và trả đồ — 18/11/2026

- [x] Giặt chỉ chuyển đúng bước kế tiếp (Collected→Washing→Drying→Ironing→Folding→AwaitingPayment), dùng chung cho ghi và allowedNextStatuses.
- [x] MerchantAssigned (16) khi Admin phân công tiệm; CollectionShipperAssigned (17) khi phân công Collect; Shipper chỉ lấy đồ ở 17.
- [x] Paid → ReadyForReturnDispatch (18) qua `POST /wash-order/{id}/confirm-return-ready` (Merchant, ReturnReadyConfirmed); phân công Return chỉ từ 18 → ReturnShipperAssigned (19); trả locker → 10 và bắt đầu PickupDeadline.
- [x] Đổi Shipper giữ trạng thái (ShipperReassigned, task cũ hết hiệu lực); `POST /wash-order/{id}/unassign-shipper` trả về 16/18 và đóng task.
- [x] allowedActions (canConfirmReturnReady, canUnassignShipper, ReturnNotReady), workflowSteps theo thứ tự nghiệp vụ + basis, summary/byGroup, dashboard Admin/Merchant, SLA/nhắc nhở, hủy đơn, locker, ETA, chatbot, thông báo.
- [x] Migration `OrderAssignmentAndReturnStatuses` cho đơn cũ (không sửa timeline); smoke `order-assignment-return-statuses.ps1` PASS trên DB local, đã nối CI; cập nhật các smoke cũ theo luồng mới.
- [ ] FE cập nhật enum/nhãn/nút theo [bàn giao](docs/ORDER_ASSIGNMENT_RETURN_STATUSES_API_REVIEW.md) và phát hành cùng BE.

## Phiên thanh toán và khôi phục — 16/11/2026

- [x] Source GET session/quote riêng tư, no-store, mục đích độc lập, không mở ví/giữ điểm từ GET.
- [x] Hạn mức tiền thực trả, MoMo wallet cho dưới 10k, chặn trước tạo reference/hold; không làm tròn/tăng tiền.
- [x] Operation có ownership/idempotency/cooldown/rate limit, worker lease/retry/cảnh báo Admin; query ngoài transaction.
- [x] Kết quả cổng chung đường IPN; chỉ đóng khi xác minh thất bại cuối, quote mới trước tạo lại; late receipt giữ bằng chứng/thu dư.
- [x] Migration + snapshot/Designer; viết và nối fake HTTP + smoke recovery vào CI; cập nhật tài liệu FE.
- [x] Kiểm tra biên dịch source (còn warning cũ ngoài phần thanh toán).
- [ ] Chạy test/CI mới; backup và áp migration, build Docker/deploy (người dùng thực hiện).
- [ ] Kiểm chứng quyền query/status cuối và hạn mức sandbox VNPay/MoMo của merchant; chưa coi fake HTTP là nghiệm thu cổng.
- [x] Source cụm 3–8 timeline/notification/outbox/storage handover/category đã bổ sung. Xem [plan](docs/BACKEND_REQUIREMENTS_PLAN_20261116.md).

### Cụm 3–8 — source ngày 16/11/2026, chờ người dùng kiểm thử

- [x] Timeline sự kiện cấu trúc, sequence, snapshot theo tác nhân/nhiệm vụ/vòng lưu giữ/purpose; bảo vệ dữ liệu Customer và tách event khỏi tiến độ/ETA.
- [x] LK tự sinh khi Stored, unique claim/UTC+7/replay, biên nhận tùy chọn; projection order/cycle thống nhất, xóa vị trí hiện tại khi xuất tiệm.
- [x] Inbox/outbox transaction, Admin fanout theo event, lease/retry/dead-letter, summary và kiểm tra quyền/trạng thái đọc/xóa trước gửi.
- [x] Danh mục động: migration preflight/backfill, CRUD/version/operation/audit, dependency guard, batch/recovery và lookup theo role.
- [x] CategoryIds multi-select, hiệu lực cha/con, Merchant proposal legacy, DTO catalog/staff/chatbot và snapshot category/processing type trên đơn mới.
- [x] Viết/nối WorkflowMetadata, service-categories-workflow và kiểm tra LK trong storage-lifecycle vào CI; chưa chạy các test mới.
- [ ] Người dùng chạy regression/CI mới và kiểm tra migration trên DB cô lập.
- Sửa kỳ vọng test storage-lifecycle sau lần chạy của người dùng: chỉ so order/cycle LK khi Stored; sau xuất tiệm/đưa lại locker, order phải xóa vị trí và lịch sử cycle giữ mã. Đã bỏ đoạn kiểm tra lặp sai mốc thời gian; chưa chạy lại suite.
- [ ] Backup/áp migration `20261116120715_AddOrderEventsStorageReferencesAndCategories`, build Docker/deploy và xác minh staging.

Bàn giao mới: [timeline/storage/notification](docs/ORDER_EVENTS_STORAGE_NOTIFICATION_API_REVIEW.md), [danh mục](docs/SERVICE_CATEGORIES_API_REVIEW.md). Không coi source complete là đã nghiệm thu runtime.

Bàn giao: [API payment recovery](docs/PAYMENT_SESSION_RECOVERY_API_REVIEW.md).


> Theo yêu cầu người dùng: đã bỏ công cụ chuyển dữ liệu Python và test Python khỏi repo/CI. Giữ bản sửa C# nhận diện NoSuchKey, provider contract tests .NET và kết quả 36 file đã chuyển lên cloud; thay đổi này không xóa file cloud/local.

> Đã chuyển Supabase ngày 14/11/2026: 36/36 file media cũ, tổng 44.419 byte, upload vào washgo-uploads và xác minh từng file bằng size + SHA-256 từ cloud. Nguồn local và DB giữ nguyên. Thư mục private-documents local trống, không có tài liệu cũ để chuyển. Đây là toàn bộ file trong container local đã export, chưa đối chiếu đủ tham chiếu file trong Neon. Adapter C# đã sửa trường hợp Supabase HTTP 400 có code=NoSuchKey/statusCode=404; các 400 khác vẫn là lỗi. Test cập nhật đã nối CI, chưa chạy hồi quy/build local; bản sửa cần commit/PR/deploy.


> Sửa tiếp Swagger upload: CI đã phát hiện schema bị Swashbuckle 6.6.2 ghi đè thành string/binary từ Accepts<IFormFile>. Đã chuyển sang UploadOperationFilter tại Host, áp dụng sau bước sinh schema; giữ nguyên gate multipart/file trong CI, thêm artifact swagger.json và lỗi kèm requestBody thực tế. Chưa chạy lại test/build local; chờ PR CI xác minh.

> Sửa Swagger upload 14/11/2026: khai báo multipart object + trường file binary bắt buộc cho ảnh/video/tài liệu (tài liệu thêm kind/merchantId). Ảnh thiếu file trả JSON hướng dẫn; CI API smoke kiểm tra schema cả 3 route. Chưa chạy test/build local, chờ PR CI và deploy rồi test lại chọn file trên Swagger. Curl staging trước sửa không có phần file; chưa kết luận Supabase lỗi.

> Staging 14/11/2026: đã bổ sung Brevo HTTPS (template/logo hiện có), Supabase private storage cho media/tài liệu, health endpoints và trang payment return không xác nhận giao dịch. Test hợp đồng provider đã nối vào suite EmailLogo của CI. Chưa chạy test/build/Docker local theo yêu cầu; chưa có key Brevo/Supabase và chưa chuyển file cũ lên cloud. Cấu hình/việc còn lại: [Render staging](docs/RENDER_STAGING_SETUP.md), [mẫu env](docs/render-staging.env.example).

# Checklist hoàn thiện Backend WashGo

## Điểm thưởng Customer — 15/11/2026

- [x] Quy tắc được duyệt: tích 1%, 1 điểm=1đ, dùng tối đa 20%, voucher trước; WashGo chịu giảm điểm, hoàn theo tỷ lệ sau phí hủy.
- [x] Source ví/sổ điểm và giữ/tiêu/cộng/hoàn/thu hồi/nợ điểm; unique event và khóa ví trong transaction payment/refund.
- [x] API balance/history/quote, pointsToRedeem trên tạo URL; cấu hình Admin có version/operationId, snapshot theo phiên.
- [x] Báo cáo/đối soát Merchant gồm tài trợ điểm; báo cáo tiền cổng giữ tiền thật, hoàn dư không có điểm; biên lai có dòng điểm riêng.
- [ ] Nghiệm thu snapshot hoa hồng và phân bổ phí hủy trên PostgreSQL. Xem [plan và hợp đồng BE](docs/ORDER_COMMISSION_AND_CANCELLATION_FEE_PLAN_20261129.md).
- [x] Migration 20261115210000_AddLoyaltyPoints + Designer/snapshot, bảo toàn điểm legacy; viết test công thức/HTTP và nối Run-ApiSmoke.
- [x] Kiểm tra biên dịch source; [tài liệu bàn giao/quy tắc](docs/LOYALTY_POINTS_API_REVIEW.md), [plan](docs/ADMIN_CATALOG_AND_LOYALTY_PLAN_20261115.md) cập nhật.
- [ ] Chạy CI nghiệm thu, backup/áp migration, build Docker/deploy và kiểm tra sandbox. Chưa chạy tests hoặc thao tác DB đợt này.
- [ ] Đồng bộ bản Word ngoài repo sau khi duyệt tài liệu bổ sung; đợt này cập nhật đặc tả dạng Markdown trong repo.

API danh mục Admin: tạm hoãn theo yêu cầu người dùng, không nằm trong phạm vi điểm thưởng.

## Staging Render/Neon — chuyển DB 14/11/2026

- [x] Restore backup_toan_new.sql (custom archive) do người dùng cung cấp vào Neon neondb đã xác nhận trống; transaction, no-owner/no-privileges, có backup đích trước restore. Không sửa DB local.
- [x] Đủ 45 bảng khớp số dòng nguồn; 10 users, 8 orders, 1 rating, 60 migrations; Admin yêu cầu có đúng role/active/hash. Lịch sử đã có AddPublicCustomerReviewApproval, không tự gán migration giả.
- [x] Code Host thêm guard Seeding:Enabled, mặc định chỉ seed Development; Staging dùng DB vừa nhập và không tạo demo account mặc định. Chưa chạy build/test cho thay đổi nhỏ này, để CI kiểm tra theo yêu cầu người dùng.
- [ ] Commit/CI/merge guard và deploy Render; mail HTTPS, external storage/private docs, Google/Gemini/payment callbacks và nghiệm thu URL public còn lại. DB restore không đồng nghĩa file upload/service đã deploy.

Hướng dẫn hiện hành: [RENDER_STAGING_SETUP.md](docs/RENDER_STAGING_SETUP.md). Secrets nằm trong file Git-ignored/Render, không đưa vào source.

## Customer hoàn tất ba mục bổ sung — 14/11/2026

- [x] Slots/detail một locker và giữ availableSlots; HTTP smoke customer-locker-slots PASS (status/deleted/order/PII/full locker/auth).
- [x] Feedback Customer list/summary, public UUID độc lập, predicate chung/phân trang snapshot, sao/phân bố toàn tập, không identity; ảnh proxy JWT/no-store kiểm tra lại approval/Hide, không lộ upload owner.
- [x] PublishForCustomers=true xác nhận riêng; giữ mặc định Merchant-only và replay payload cũ. Không auto public review legacy. Migration AddPublicCustomerReviewApproval thêm 3 cột nullable/index, đã áp DB test tạm từ đầu; model sạch.
- [x] Notification keyword dùng cùng safe title/content SQL/DTO trước count/paging; giữ scope/filter; HTTP smoke chứng minh nội dung bị che không lộ qua kết quả/total.
- [x] Build Release PASS, không thêm warning (clean build còn 5 nullable warnings cũ); customer-public-reviews-notifications HTTP PASS: publish/replay/ẩn danh/media/summary/Hide/Show/validation/auth và safe search. Hai suite Customer đã nối CI.
- [x] Bàn giao FE/Admin: [CUSTOMER_COMPLETION_API_REVIEW.md](docs/CUSTOMER_COMPLETION_API_REVIEW.md); yêu cầu gốc cập nhật trạng thái ở BACKEND_CUSTOMER.md.
- [ ] CI GitHub sau PR, nghiệm thu FE và triển khai container/DB chính do người dùng thực hiện. Image Docker local đã build trước tin nhắn dừng build/test; chưa recreate container/áp migration chính. Từ đây không chạy thêm test rộng/build Docker local theo yêu cầu tối ưu.

## Customer — chi tiết trạng thái ô tủ — 14/11/2026

- [x] Mục 1 [BACKEND_CUSTOMER.md](docs/BACKEND_CUSTOMER.md): GET /customer/lockers/{id} trả một locker với slots/status của mọi ô chưa xóa, sắp slotNumber rồi ID; chỉ public metadata. Giữ shape availableSlots; list/count ô trống suy ra từ cùng một lần đọc, hết ô không trả 404. Không thay cơ chế giữ ô khi tạo đơn.
- [x] Build Release PASS, 0 lỗi, 5 nullable warnings cũ; không cần migration. Có smoke riêng cho status/ordering/deleted/privacy/compatibility/full locker/auth và nối CI.
- [x] HTTP smoke riêng PASS; hai mục feedback/search đã hoàn thiện trong cập nhật phía trên. CI/triển khai chính và nghiệm thu FE do người dùng thực hiện.

## Cụm 2 — Shipper self-status, lưu kho tại tiệm và giao lại — 14/11/2026

Nhánh `feat/toantran/storage-lifecycle`, base 26398e6; chưa commit/push. [Plan C–G](docs/NEW_BACKEND_REQUIREMENTS_PLAN_20261113.md), [API FE](docs/STORAGE_WORKFLOW_API_REVIEW.md), [dự thảo Word/điều khoản](docs/STORAGE_TERMS_USECASE_DRAFT.md).

- [x] C: Shipper tự Available/Offline với revision/operation/replay/lookup, capability/lý do; chặn Offline khi còn chuyến và không ghi đè quản lý nhân sự; cùng khóa assignment.
- [x] D: cycle/request, nhiệm vụ StorageTransfer/StorageReturn, trạng thái order 14/15; bảng/index chống trùng, mốc/biên nhận/phí từng vòng; snapshot địa chỉ tiệm, không CRUD kho riêng.
- [x] E: phân công → Shipper collect giải phóng ô → handover có biên nhận mới bắt đầu lưu; bảo vệ mã/lockout, SLA 4h cảnh báo, không reset khi gán lại, không Admin xác nhận thay.
- [x] F: Customer quote ký 5 phút/yêu cầu giao lại/hủy trước xuất; đủ tiền và xác nhận lại phí tăng mới depart; transit không tính phí; place chiếm ô phù hợp hoặc rollback, mã/hạn nhận mới, nhận qua hai bước đang có. Giữ tiền/phí nhiều vòng, không tự thu phí giao lại.
- [x] Tích hợp payment phí, worker quá hạn 7 ngày, task/history/dashboard/busy predicate, cảnh báo SLA kho 4h/24h và notification ẩn danh. Exception giữ custody và audit, không tự hủy/gán lại sau lấy.
- [x] Legacy v0 không đổi tiền/ngày/biên nhận hàng loạt; cần Admin xác minh thực tế ở tiệm trước khi mở giao lại v1. Route shortcut bị chặn v1, v0 giữ tương thích.
- [x] G: nguồn Chatbot/nextStep cập nhật; API review liên kết cho FE và dự thảo Word/điều khoản đã soạn. Không publish điều khoản tự động.
- [x] Build Release 0 lỗi; model EF sạch; migration áp trên DB tạm từ đầu. Storage console PASS. HTTP lifecycle PASS: hai vòng, concurrent request replay/step replay, fee/lockout/no-slot rollback, privacy, self-status, legacy, unpaid worker và dashboard/alerts. Parser 6 script sửa PASS.
- [x] CI thêm Storage console/lifecycle; bốn smoke shortcut cũ chỉ chuyển chính fixture sang v0, không đổi dữ liệu thật.
- [ ] GitHub CI của cụm mới (gồm hồi quy rộng/security); chưa push. Kiểm thử race assignment-vs-Offline/pickup-vs-collect và các tình huống legacy mở rộng chưa phải toàn bộ đã chạy.
- [ ] Áp migration/rebuild Docker chính có backup và kiểm tra legacy; đợt này chỉ dùng source host/DB tạm, không thay container/DB chính.
- [ ] Đưa dự thảo vào Word gốc và duyệt/phát hành điều khoản qua Admin; UAT FE/Gemini thật theo nguồn mới.

Giới hạn build local: 5 nullable warnings cũ và 7 NU1900 do nguồn audit NuGet không truy cập được. Không coi dependency scan của cụm mới đã PASS; CI vẫn giữ security gate.

## Cụm 1 — Review publishing và quyền riêng tư — 13/11/2026

Nhánh: `feat/toantran/review-publishing-privacy` (base 04bb072). Đã commit 26398e6; trạng thái remote/PR do người dùng quản lý. Hợp đồng FE/Swagger: [REVIEW_PUBLISHING_PRIVACY_API.md](docs/REVIEW_PUBLISHING_PRIVACY_API.md); plan: [NEW_BACKEND_REQUIREMENTS_PLAN_20261113.md](docs/NEW_BACKEND_REQUIREMENTS_PLAN_20261113.md).

- [x] Redactor chung sau enrich cho đơn list/detail/create/mutation/conflict/replay; Customer không có identity/contact/ảnh/mã tiệm/kho của nhân sự, staff không có Customer identity/avatar/free text/locker codes. Giữ thông tin vận hành và mã riêng của Customer.
- [x] Customer không suy luận nhân sự qua merchantId/shipperId, column filters/sort, mã tiệm; staff filter/distinct không nhận trường Customer riêng tư.
- [x] Snapshot Shipper cũ che khi đọc cả replay/operation lookup, không rewrite ledger. Biên lai JSON/PDF dùng DTO theo role; thông báo kho Customer che trước lưu/push và khi đọc legacy inbox/mark-read. Key mới và giới hạn tìm title order được ghi trong hợp đồng FE.
- [x] Admin contact theo lô, timestamp/basis hồ sơ hiện tại, tên snapshot giữ nguyên, missing profile null/[]; contact không thuộc version và không đưa vào Customer/Partner DTO.
- [x] Publish riêng, canPublish/reason, version, operation/lookup, batch tối đa 50, audit actor; Hide/Show không tự phê duyệt. Merchant keyword/count/media dùng cùng ContentApprovedAt; Publish không đổi điểm.
- [x] Migration AddRatingContentApproval và backfill có điều kiện (visible, không xóa, có người/thời điểm kiểm duyệt); trước migration local: 1 rating, 0 legacy released. Không tự duyệt hidden/unreviewed.
- [x] Build .NET PASS, model EF không còn thay đổi chưa migrate; Privacy console PASS; parser 83 PowerShell scripts/diff check PASS. 5 nullable warnings cũ.
- [x] Docker CI/HTTP PASS: ABP/JWT, catalog, actual-weight/vòng đời đơn, keyword privacy và review publication. Review HTTP gồm 4 role, foreign owner, withheld filters, conflict DTO, receipt/inbox, contacts/missing profile, single/batch/replay/lookup/limit, concurrent Publish/Hide 200/409, audit và aggregate; fixture/container CI đã dọn. Mock payment và không SMTP ngoài ở CI.
- [x] Đã thêm Privacy console và hai suite review vào workflow/runner CI; chưa có run GitHub của cụm mới cho tới khi push.
- [x] Docker local đã build/recreate bản cuối; Swagger HTTP 200 có POST /rating/{id}/publish. Migration có trong history washgo_main và đủ hai cột mới; số rating giữ nguyên 1. Đã backup DB ra thư mục Temp ngoài repo trước triển khai; không đưa backup/log vào Git. Container CI đã dọn.
- [x] Code C–F và tài liệu G đã triển khai trong cụm 2 phía trên; các bước deploy/CI/UAT chưa tick riêng, không coi nghiệm thu toàn bộ đã xong.

## CI Backend đợt 1 — ngày 13/11/2026

Hướng dẫn: [BACKEND_CI_GUIDE.md](docs/BACKEND_CI_GUIDE.md). Workflow ở gốc repo `.github/workflows/backend-ci.yml`; PR #106 gồm commit 5ac8c29 và bản vá 04bb072. Theo ảnh người dùng, cả 5 check đã PASS; chưa xác nhận merge PR.

- [x] Cấu hình 5 job: build .NET, analysis, regression, secret/dependency scan, Docker package. PR vào develop/main, push develop/main, manual trigger; contents read, action SHA pin, artifact 14 ngày; chưa deploy/publish image.
- [x] Local build/analyzer/helper syntax PASS; actionlint kiểm tra workflow PASS. Analyzer giai đoạn đầu chưa là gate 0 warning/duplication toàn repo.
- [x] Regression tài liệu PDF/DOC/DOCX và email MIME PASS; không gửi email thật.
- [x] API catalog PASS trên Backend/PostgreSQL mới, migrate/seed từ đầu, test visibility/sort/filter/validation/paging và cleanup. Compose CI riêng, tmpfs, không nạp .env hay dùng DB local; chặn .env/.env.* khỏi Docker context.
- [x] Gitleaks ghim v8.30.0/digest quét 143 commit local, chưa phát hiện secret theo bộ luật công cụ; báo cáo redacted. Không tương đương chứng minh mọi rò rỉ đều bằng 0.
- [x] Người dùng chốt mapper không cần key: gỡ AutoMapper/Volo.Abp.AutoMapper, dùng Mapster 10.0.14 MIT qua provider ABP 8.2; chuyển 5 module mapping, giữ ObjectMapper call site, null clearing/in-place update/enrichment ignores. Bỏ wiring license đã thêm, không sửa .env thật. Giữ Caching.Memory 8.0.1, System.Text.Json 8.0.6 và JWT 8.14.0.
- [x] Build và regression trực tiếp 5 module Mapster PASS; đưa Mapping vào CI, thêm HTTP ABP/JWT và order lifecycle/actual-weight vào CI API. Gate giữ nguyên; trạng thái HTTP/security sau chuyển Mapster cập nhật khi chạy xong.
- [x] Sau chuyển Mapster: Security.ps1 PASS (Gitleaks 144 commit không có finding theo scanner; NuGet 0 High/Critical); resolved graph không còn AutoMapper/Volo.Abp.AutoMapper. Không sửa scanner/severity/allowlist.
- [x] Docker build + DB tạm mới PASS: mapping ABP/JWT, catalog và actual-weight đầy đủ vòng đời đơn (3/5/10kg, giá snapshot/phụ phí/ETA, quyền, replay/concurrency, Mock payment, giao nhận/hoàn tất). Container/DB test đã dọn; suite tài liệu/email vẫn PASS.
- [x] Theo ảnh/log người dùng, PR #106 đã có run GitHub-hosted: Build/Analyze/Regression PASS; Security fail đúng 3 High trên graph cũ, Docker package skip.
- [x] Người dùng đã commit/push bản vá vào PR #106; ảnh GitHub xác nhận cả 5 check xanh, gồm Security và Docker package. Các thay đổi review/privacy sau đó cần run CI mới khi được push.
- [ ] Bổ sung unit/coverage rộng, test E2E/NFR, static quality gate đầy đủ; CD/staging/registry/rollback/monitoring là chặng tiếp theo.

## Bộ lọc đánh giá Merchant — ngày 13/11/2026

- [x] Sửa keyword tại `RatingAppService.FilterAsync`: Merchant chỉ khớp Comment đã phát hành; sau cụm Publish dùng `!IsHidden && ContentApprovedAt != null` cho query và Partner DTO.
- [x] Lọc trước Count/Skip/Take nên danh sách và tổng số kết quả dùng cùng predicate; giữ Admin tìm mã đơn/tên khách/nhận xét chưa duyệt.
- [x] Không loại đánh giá chưa duyệt khỏi danh sách không keyword; sao vẫn hiển thị, comment/media tiếp tục theo redaction cũ.
- [x] Cập nhật Swagger summary; build Host PASS (0 lỗi, 5 cảnh báo nullable có sẵn); script PowerShell parse PASS; `git diff --check` PASS.
- [x] Thêm regression script `tests/smoke/rating-keyword-privacy.ps1`: fixture user/Merchant/order/rating riêng, chưa duyệt/đã phát hành/ẩn/xóa/khác Merchant, keyword chuẩn hóa, phân trang, scope và quyền HTTP; cleanup trong finally, không sửa seed. DB hiện tại không có email Merchant seed nên test dùng tài khoản tạm riêng.
- [x] Regression HTTP/PostgreSQL PASS trên container thật, DB `washgo_main`: keyword chỉ khớp nhận xét đã phát hành, không lộ qua tổng/phân trang; Admin vẫn tìm được nhận xét chưa duyệt và mã đơn; không keyword vẫn có sao chưa duyệt nhưng comment bị che; 401/403 đúng. Cleanup xác minh: 8 orders, 1 rating, 1 Merchant như trước test; fixture users/orders còn 0.
- [x] Docker build/recreate PASS sau khi người dùng khôi phục engine; container dùng đúng image mới. Swagger HTTP 200, `/rating/partner/filter` có summary mới. Không phát sinh migration; build giữ 5 cảnh báo nullable có sẵn.

Khi Docker engine đã hoạt động, tại thư mục gốc DO_AN chạy `docker compose up -d --build washgo-be`, chờ Swagger sẵn sàng rồi chạy `powershell -NoProfile -File .\washgo-be\tests\smoke\rating-keyword-privacy.ps1`.
Script mặc định dùng DB `washgo_db`; nếu Backend dùng DB khác qua `BACKEND_DB_NAME`, truyền `-Database <tên DB Backend>` (lượt này dùng `washgo_main`). Cần seed `admin@washgo.vn` với mật khẩu local `Admin@123`, các role Admin/Merchant/Customer và ít nhất một Merchant/một đơn làm mẫu clone. Test dùng tài khoản tạm, không phụ thuộc email Merchant/Customer seed. Không thay đổi provider thanh toán để chạy test này.

Phạm vi này chưa hoàn thành toàn bộ chặng A (ẩn danh đơn) hoặc chặng B (Publish riêng).

## Chatbot AI — triển khai ngày 13/11/2026

Nguồn: UC 1.5.1–1.5.6. [Plan](docs/CHATBOT_AI_IMPLEMENTATION_PLAN.md), [API review FE và cấu hình/test Gemini](docs/CHATBOT_API_REVIEW.md).

- [x] Hội thoại/tin nhắn riêng Customer; tạo cùng tin đầu, chat tiếp, xóa khỏi lịch sử, lazy load cursor có chữ ký/owner/resource.
- [x] 6 operations dưới `/customer/chatbot`; chỉ Customer, kiểm tra sở hữu cả history/send/lookup/delete; không lưu hội thoại rỗng.
- [x] RequestId/fingerprint, lookup/replay, quota, lease, transaction ngắn; không giữ transaction khi gọi AI.
- [x] Công cụ đọc dịch vụ, locker, đơn/ETA/quote, chính sách và hướng dẫn versioned; cards/sources do server sinh, allowlist dữ liệu, không đưa QR/PIN vào model.
- [x] Gemini generateContent adapter, giữ thought signatures, giới hạn response, error/timeout mapping; không có production Mock fallback.
- [x] Lịch sử 90 ngày, worker purge mỗi 30 phút; smoke xác minh ẩn và purge fixture hết hạn. Xóa hội thoại không reset quota hoặc bị response muộn làm sống lại.
- [x] `chatbot.ps1` PASS qua host test riêng: scopes, cursor/snapshot, replay, nguồn dữ liệu/privacy, lỗi provider, concurrent/busy/delete race, stale lease, purge và quota sau delete.
- [x] HTTP contract Gemini/cursor không gọi mạng PASS; model EF không còn pending changes. Migration `20261113025410_AddCustomerChatbot` đã áp dụng local.
- [x] Docker build/recreate PASS; Swagger 5 paths/6 operations; container thật thiếu key trả HTTP 503 `AiNotConfigured`.
- [x] Có .env/.env.example/compose mapping Gemini; key rỗng và .env bị ignore. Đã có API review/setup cho FE.
- [x] Gemini key đã nạp Docker; 4 live test HTTP 200/Completed: hướng dẫn nhận đồ, dịch vụ/giá, locker chưa có vị trí và có tọa độ thử. Nguồn/cards đúng; key không in ra, chat thử đã ẩn.
- [ ] Nghiệm thu rộng model thật: đơn/ETA/snapshot policy, prompt-injection ở lời trả lời, câu hỏi nhiều nghĩa, độ trễ/quota Google.
- [ ] Kiểm thử FE lazy load/giữ cuộn và trải nghiệm chatbot trên trình duyệt; đợt này chỉ làm BE.
- [ ] Kiểm thử chuyển mốc quota ngày thực tế và quan sát worker theo lịch; test hiện có gọi trực tiếp repository purge.
- [x] Tách nhánh/commit theo nhiệm vụ: using refactor và chatbot Gemini, xem [hướng dẫn push/PR](docs/CHATBOT_GIT_PUSH_PLAN.md).
- [ ] Người dùng push và tạo PR vào develop theo thứ tự; agent chưa push hoặc tạo PR.

Kết quả fixture và Gemini thật được ghi riêng. Fixture dùng project `tests/smoke/ChatbotHost`; container Backend đã gọi Gemini thật, không bật Mock.

## Shipper — triển khai ngày 11/11/2026

Hợp đồng và breaking changes FE: [SHIPPER_API_REVIEW.md](docs/SHIPPER_API_REVIEW.md). Plan gốc: [SHIPPER_IMPLEMENTATION_PLAN.md](docs/SHIPPER_IMPLEMENTATION_PLAN.md). Đợt này được chia thành 3 nhánh nối tiếp; xem [hướng dẫn PR](docs/SHIPPER_GIT_PUSH_PLAN.md).

- [x] Mở rộng DeliveryTask sẵn có: liên kết completion event/actor, snapshot địa điểm/ô, SLA; migration `20261111021910_AddShipperTaskSnapshots` đã áp dụng local. Dữ liệu cũ có nhãn LegacyCurrentResource, không bịa mốc thiếu.
- [x] API nhiệm vụ Shipper: filter/summary/detail/credential/lookup operation; preview đúng trạm, scope JWT, batch enrich, PIN/QR tách khỏi list/detail mặc định.
- [x] Collect/return có taskId/assignmentVersion/revision/operationId cho Shipper; dùng lại OrderOperation, fingerprint HMAC, replay kết quả cũ sau phân công lại; không cộng ô/lượt lần hai.
- [x] Lịch sử theo actor, eventId và snapshot; summary/keyword/type/date/locker/detail/CSV scoped. Tách trạng thái hiện tại và sự kiện; không skip dòng sau count.
- [x] Dashboard snapshot VN: pending hiện tại, hoàn tất trong kỳ, KPI/sample/coverage/kỳ trước, chart và preview; không có mẫu trả null.
- [x] Hồ sơ có revision bao phủ User+Shipper, transaction/row lock, idempotency/lookup; liên hệ Merchant, ngày tham gia, lỗi có mã; không bịa ratingCount. Nhật ký self-service theo ActorId.
- [x] Smoke `shipper-workspace.ps1` PASS: scope, profile replay/version, concurrent profile 200/409, concurrent delivery/replay, credential isolation, history/reassignment, dashboard/CSV, no-box rollback; fixture riêng, không SMTP/cổng thanh toán.
- [x] Hồi quy `shipper-profile.ps1`, `shipper-tasks.ps1`, `shipper-assignment.ps1` PASS sau cập nhật hợp đồng guard/credentials.
- [x] `qr-pin-flow.ps1` PASS trọn vòng giặt/QR/PIN/nhận đồ hai bước/chuyển kho, dùng Mock chỉ cho test local.
- [x] `order-cancellation.ps1` PASS: phí hủy/hoàn tiền, đồ còn trong tủ/tiệm, Shipper trả đơn hủy, nhận đồ và chạy đua cancel/deposit.
- [x] Migration `20261111024338_ReconcileLegacyShipperCompletions` đã áp dụng: ghép lại 21 cặp legacy lệch phần lẻ giây, giữ task gốc/event, không còn cặp trùng tương ứng. Chẩn đoán read-only: 0 tài khoản Shipper đang hoạt động thiếu hồ sơ.
- [x] Model không còn thay đổi chưa có migration; Docker build PASS, Swagger/OpenAPI tải được với 14 đường dẫn Shipper. Đã khôi phục `Payment__Provider=Live` theo `.env`; Mock/SMTP tắt chỉ dùng trong hồi quy local, không kiểm thử giao dịch thật.

Không tick đã làm: cửa tủ IoT, routing traffic, thu nhập Shipper, 2FA, tự Available/Offline, tự nhận/từ chối và task chuyển kho mới. SLA Return đơn hủy chưa chốt mốc riêng thì deadline=null. Không thay đổi nghiệp vụ Word cho các hợp đồng kỹ thuật này, không thêm Use Case trùng.

Cập nhật: 09/11/2026. Nguồn: 13 tài liệu `BACKEND_*.md` tại `C:/Users/PC/Desktop/HK1_2027/cần làm`. Đây là checklist chính trong BE. Hướng dẫn hợp đồng API: [ADMIN_COMPLETION_REVIEW.md](docs/ADMIN_COMPLETION_REVIEW.md).

Dấu [x] xác nhận phần cốt lõi đã triển khai và có kiểm thử dưới đây; không bao gồm những mở rộng ghi riêng ở cuối. Không coi có endpoint hoặc có script là đã kiểm thử thành công. Đợt 4 nhánh trước đã được nhóm merge vào develop. Đợt nghiệp vụ mới ở feat/toantran/agreed-business-rules-20261109 chưa commit/push; xem mục 10.

## Bổ sung email 10/11/2026

- [x] Email cấp tài khoản Shipper/Merchant dùng lại template HTML và logo CID hiện có.
- [x] Thông báo liên kết Google gửi sau commit đến email tài khoản WashGo; không gửi lại khi danh tính không đổi.
- [x] HTML encode các giá trị động; kiểm tra MIME/logo và loại bỏ nội dung OTP khỏi thư cấp tài khoản/liên kết Google bằng smoke EmailLogo.

## 1. Các phần đã có trước đợt này

- [x] Báo cáo Merchant: tổng hợp DB, coverage hai kỳ, CSV tạm tính và lifetime.
- [x] Đơn Merchant/Admin: scope, ảnh/liên hệ, ghi chú, operation/revision, phân công, chuyển kho, summary và ẩn mã quản trị.
- [x] Dashboard/hồ sơ Admin, bảo mật mật khẩu/phiên, audit chung; chưa có 2FA.
- [x] Dashboard Merchant snapshot, SLA phân trang/UTC; hồ sơ MST/giấy phép chuỗi và cặp tọa độ.

## 2. Merchant và tài liệu riêng tư

- [x] Hồ sơ/status/duyệt có version bắt buộc, khóa và operation replay/lookup. Tạo Merchant có clientRequestId, khóa email/MST, unique constraint được ánh xạ 409.
- [x] Tạo account/profile/operation/audit nguyên tử; trạng thái gửi mật khẩu Unknown/Sent/Failed lưu riêng. Retry không gửi lại mật khẩu; không lưu/trả mật khẩu tạm. Sent chỉ nghĩa là SMTP chấp nhận.
- [x] Summary snapshot, nhiều tiêu chí sort whitelist + Id, ngày tạo, publicRatingCount và totalRevenueBasis.
- [x] Upload PDF/DOC/DOCX tối đa 10 MB, kiểm tra cấu trúc, metadata, quyền gán/xem/tải và volume riêng.
- [x] File ID theo loại; null giữ nguyên, gỡ tường minh; đọc được dữ liệu chuỗi legacy. Admin quản lý SLA/hợp đồng; Merchant chỉ xem/tải và đề xuất giấy phép qua duyệt.
- [x] Gửi đề xuất có replay/khóa chống hai Pending. Giữ file lịch sử kể cả đề xuất bị từ chối; bản nháp chưa gán có TTL 24 giờ.

## 3. Finance Admin

- [x] Giao dịch/hoàn lưu Merchant và tỷ lệ snapshot. Hoàn khác kỳ đảo hoa hồng ở kỳ hoàn, không sửa kỳ đã trả; không cắt tiền hoàn bằng tổng thu trong kỳ B.
- [x] Quote và quoteToken; khóa kỳ chồng lấn, biên UTC gồm hai đầu. Kỳ thiếu tỷ lệ bị chặn để đối chiếu; theo quyết định mới, kỳ âm được CarryForward và kỳ 0 NoPayout (xem mục 10).
- [x] Tạo/chi trả/review refund/confirm refund có version, operation replay và lookup. Chứng từ khác sau xác nhận trả 409; tổng hoàn không vượt số được hoàn, partial refund vẫn giữ Paid.
- [x] Chi tiết/snapshot dòng đối soát, ID giao dịch và refund nguồn cho kỳ mới; refund filter/paging tại DB; thông tin liên hệ Admin theo batch; CSV chống công thức và metadata/basis rõ.
- [x] Dòng đối soát legacy không có snapshot được đánh dấu; không gọi số tính lại là lịch sử đã chốt.

## 4. Cài đặt hệ thống

- [x] Missing field không biến thành 0; version/transaction singleton; operation replay/lookup; nguồn default/DB, audit và history phân trang.
- [x] Validation range/precision/order có field errors. Đơn mới snapshot chính sách SLA/phí; đơn legacy ghi rõ migration-baseline thay vì suy ra lịch sử không tồn tại.
- [x] Đổi cấu hình không thay hạn/chính sách đơn cũ. Bồi thường lưu tỷ lệ và version cấu hình khi xử lý.

## 5. Locker Admin và Merchant

- [x] CRUD/status/bảo trì có version, operation, audit, validation và CanDelete theo dữ liệu thực.
- [x] Khóa locker trước ô; tạo đơn/reserve/giao nhận và xóa trạm dùng cùng cơ chế, không xóa khi còn đồ đơn hủy.
- [x] Lịch sử gửi/trả query/count/page ở PostgreSQL, giữ scope và usageId.
- [x] Batch 1–50 ID với kết quả từng ID; lưu intent và key thao tác con để retry sau mất kết nối, hỗ trợ partial success/replay/lookup.

## 6. Dịch vụ Admin

- [x] Ảnh list/detail, ownership ảnh mới, null giữ/[] gỡ.
- [x] Version/operation CRUD và duyệt; khóa catalog đồng bộ với tạo đơn, chặn ghi dịch vụ đã xóa mềm.
- [x] Validation, summary, thứ tự trang ổn định và batch trạng thái/xóa 1–50 ID.

## 7. Promotion Admin

- [x] Status đích thay toggle; version/operation/lookup; khóa đồng bộ update/delete với consume/release khi tạo/hủy đơn.
- [x] Giữ usage/history; không xóa voucher từng có usage kể cả đã revert. CanDelete của list/detail dựa trên history.
- [x] Validation ngày/enum/precision, summary và thống kê tổng/ngày bằng SQL.
- [x] Batch trạng thái/xóa 1–100 ID, partial success, audit/replay.

## 8. Khiếu nại và upload

- [x] Revision bao gồm thread/minh chứng; operation cho xử lý/từ chối/message/chi trả; chứng từ khác bị chặn.
- [x] Snapshot cấu hình bồi thường, precision, thông báo cùng transaction; audit tạo/sửa/rút khiếu nại.
- [x] Summary/filter theo quan hệ và compensationStatus; sort whitelist + Id; enrich liên hệ hiện tại theo batch, chỉ Admin thấy PII bổ sung.
- [x] Messages phân trang; registry upload 24 giờ, attach và cleanup cùng khóa/transaction; file đã tham chiếu giữ lịch sử, legacy không tự xóa.

## 9. Kết quả kiểm thử thực tế

| Script/project | Kết quả và phạm vi |
| --- | --- |
| merchant-admin-profile-guards / merchant-create-safety | PASS đợt trước: version/concurrency, email/MST, replay và delivery bằng Mailpit nội bộ. Không gửi email ngoài khi test. |
| merchant-private-documents.ps1 | PASS: upload/quyền/gán/gỡ, đề xuất giấy phép, lịch sử, TTL. |
| PrivateDocuments console | PASS: PDF/DOC/DOCX thật, chặn file giả/sai phần mở rộng, DOC mã hóa, DTD/macro DOCX. |
| system-setting-write-guards.ps1 | PASS: required, 0%, stale version, concurrent 200/409, replay/lookup/history; khôi phục cấu hình. |
| order-policy-snapshot.ps1 | PASS: đơn cũ giữ hạn/chính sách; đơn mới nhận cấu hình 45 phút và SLA 6/36 giờ; khôi phục cấu hình. |
| finance-write-guards.ps1 / finance.ps1 | PASS: quote, kỳ trùng, partial/cumulative refund, hoàn khác kỳ âm, snapshot kỳ không đổi, scope/chứng từ/CSV. |
| locker-admin.ps1 | PASS: validation, ảnh, sửa/bảo trì, usage theo ô, chặn xóa còn đồ và soft delete. |
| service-proposals.ps1 | PASS: đề xuất/duyệt/từ chối, scope, catalog dùng chung, CRUD và chặn xóa khi đơn chưa xong. |
| promotions.ps1 | PASS: CRUD/filter/quote, giới hạn usage đồng thời, hủy trả lượt, phí trước giảm giá, thống kê/CSV. |
| admin-resource-guards.ps1 | PASS: batch dịch vụ partial success/replay/lookup; status version; incident relation/compensation filter/sort, thread/payout và PII theo quyền. |
| upload-lifecycle.ps1 | PASS: expired attach trả 400 và rollback; orphan được dọn; file từng tham chiếu được giữ. |
| actual-weight.ps1 / order-cancellation.ps1 | PASS: cân/chốt giá và vòng đời bình thường; phí hủy, giữ đồ, nhận lại và hoàn trừ phí. |
| qr-pin-flow.ps1 | PASS lượt cuối: chặn đường tắt, lockout, phân công hai chuyến, QR/PIN, nhận hai bước, replay, phí và nhận tại kho không giải phóng ô lần hai. |

- [x] Build .NET thành công; còn 5 nullable warnings cũ, không có compile error.
- [x] EF kiểm tra không có thay đổi model chưa tạo migration.
- [x] Cả 6 migration mới đã có trong migration history PostgreSQL; model sạch. Docker build/recreate thành công, volume giấy tờ riêng được gắn; Swagger HTTP 200. Đã khôi phục compose chính, `Payment__Provider=Live` (sandbox chính thức theo `.env`), không giữ Mock sau hồi quy.

## 10. Phạm vi đã chốt và hoàn thiện ngày 09/11/2026

Căn cứ quyết định thành viên: [AGREED_BUSINESS_RULES_20261109.md](docs/AGREED_BUSINESS_RULES_20261109.md). Phân biệt chức năng đã triển khai với tính năng nhóm loại khỏi phạm vi.

- [x] Khiếu nại Pending quá 48 giờ chỉ cảnh báo Admin; không assignee/reopen. Admin được nhắn sau từ chối, khách gửi khiếu nại mới nếu còn hạn 3 ngày và không có Pending khác.
- [x] Khách khai itemValue, hư hỏng/mất đồ bắt buộc ảnh; lưu declaredItemValue riêng với giá trị Admin xác minh. Bồi thường lưu mã tham chiếu, tùy chọn 0–3 ảnh, compensationPaidBy/compensationPaidAt và audit/replay.
- [x] Hợp đồng bao gồm hết ngày kết thúc theo giờ VN; hết hạn chặn phân công mới, cảnh báo trước 30 ngày/đã hết hạn; không khóa tài khoản hoặc chặn xử lý đơn cũ. Null là không thời hạn.
- [x] Gán tự động dùng chấm điểm 35/25/25/15, chưa có đánh giá công khai dùng 3/5 trong tính điểm; trả điểm từng thành phần, thứ tự ổn định, xác nhận vẫn khóa sức chứa.
- [x] Dòng đối soát snapshot count/page tại PostgreSQL; report/CSV đồng bộ giới hạn 366 ngày và 25.000 bản ghi mỗi nguồn, quá mức trả ReportTooLarge.
- [x] Giao dịch thu tiền giặt/refund gắn settlementId đúng một kỳ; hoàn phát sinh sau vào kỳ kế, giữ snapshot kỳ trước. Kỳ âm CarryForward, kỳ 0 NoPayout; không cho xác nhận chuyển tiền giả; số âm bù một lần vào kỳ sau qua liên kết kỳ nguồn/đích.
- [x] byService giữ subtotal theo giá niêm yết trước giảm/phụ phí/hoàn, mô tả basis rõ; tổng thực thu ở totalRevenue, không phân bổ xuống từng dịch vụ.
- [x] Sort Promotion, bộ lọc đối soát và lịch sử voucher có phân trang đã PASS từ đợt trước.
- [x] Đặc tả Word đã đồng bộ tại các UC liên quan; sửa mâu thuẫn phí hủy UC 3.9.4 theo UC 1.2.7, giữ nguyên số mục và có bản sao lưu trước chỉnh.

Ngoài phạm vi theo quyết định nhóm (không phải chức năng đã code): 2FA, hẹn hiệu lực cấu hình, dự báo/học máy, assignee/reopen khiếu nại, quy trình hai người duyệt bồi thường, export nền/ledger riêng, tự động chuyển khoản ngân hàng, phân bổ thực thu từng dịch vụ. Merchant dừng hợp tác còn âm được giữ công nợ để xử lý ngoài hệ thống.

### Kiểm chứng đợt nghiệp vụ nhóm chốt

- Smoke mới `agreed-business-rules.ps1` PASS: boundary hợp đồng VN; cảnh báo; gợi ý trung lập; bù trừ âm/0/dương không lặp; cạnh tranh chốt kỳ 201/409; SLA khiếu nại; ảnh/người chi trả và khiếu nại mới sau từ chối.
- Hồi quy Finance, phân công và Customer khiếu nại đã PASS; chi tiết và giới hạn ở tài liệu nghiệp vụ mới. Không gọi chuyển tiền ngân hàng hoặc gửi SMTP ngoài trong smoke.
- Có migration AddAgreedContractsClaimsAndCarryForward, áp dụng trên PostgreSQL local. Giấy tờ lịch sử không tự gán người chi hoặc giá trị khách khai khi không có căn cứ.
- Đợt này đang ở nhánh feat/toantran/agreed-business-rules-20261109, chưa commit/push. Không sửa FE.

### Đợt bổ sung bốn mục có thể code ngay — 09/11/2026

- `tests/smoke/admin-filter-pagination.ps1` PASS: sort số/chuỗi/nhiều tiêu chí, trang kế tiếp, reject sort sai; usage joins/hoàn lượt và quyền; lọc kỳ/ngày chi trả và chống vượt scope; snapshot lines trang 2 và trang ngoài phạm vi.
- Kiểm thử report/CSV với 25.001 giao dịch trả 413; đúng 25.000 giao dịch trả đầy đủ tổng 25.000, không bị truncate. Fixture SQL riêng đã được xóa trong finally; không gọi cổng thanh toán hoặc SMTP.
- `finance-write-guards.ps1` PASS lại, bổ sung kiểm tra lines của snapshot do chính API tạo: tổng số dòng/OrderId/Collected khớp, không chỉ kiểm tra snapshot fixture.
- Không thay schema trong đợt bổ sung này; không cần migration mới. Các thay đổi đã chia commit theo nhóm, chưa push.

Smoke dùng fixture local, có SQL phục vụ chuẩn bị/cleanup; không chạy trên production. Thanh toán tự động trong smoke dùng Mock nội bộ và tắt SMTP; không phải bằng chứng cổng VNPay/MoMo chính thức đã được test lại. Parser tài liệu không thay thế quét malware. Fixture/audit test có thể còn lịch sử đã vô hiệu hóa.

## Staging: email HTTPS và file bền vững — 14/11/2026

- [x] Code Brevo HTTPS với template hiện hành, PNG logo, phân biệt Sent/Failed/Unknown; không fallback SMTP khi chọn Brevo.
- [x] Code Local/Supabase storage, kiểm tra private bucket, key path, size/signature, quyền sở hữu; giữ API tài liệu và URL media tương thích.
- [x] Health live/ready, payment return chỉ thông báo, mẫu biến môi trường và hướng dẫn cấu hình Render.
- [x] Bổ sung provider contract tests vào EmailLogo đã được CI gọi; chưa thực thi local.
- [ ] CI PR của đợt sửa này xanh; build/deploy do người dùng thực hiện.
- [ ] Người dùng tạo Brevo/Supabase, xác minh sender, tạo bucket private và điền secrets trên Render.
- [ ] Chuyển bytes file local sang đúng key/bucket; xác minh ảnh/giấy tờ còn đọc được sau redeploy.
- [ ] Test email, Google/Gemini, payment IPN, CORS/SignalR trên staging thật và ghi nhận kết quả UAT.

### Kết quả chuyển bytes lên Supabase

- [x] Export 36 file media local, upload đúng key/bucket private, xác minh đủ size/SHA-256 từ cloud; nguồn và DB nguyên vẹn.
- [x] Xác nhận thư mục tài liệu nguồn trống; không giả định đã chuyển tài liệu không tồn tại.
- [x] Bổ sung xử lý NoSuchKey 404 bọc trong HTTP 400 và test phân biệt lỗi 400 khác.
- [ ] PR CI + deploy bản sửa NoSuchKey, thử media sau redeploy.
- [ ] Kiểm thử video/tài liệu và truy cập sai quyền trên staging.
- [ ] Đối chiếu đầy đủ tham chiếu file trong Neon với cloud để phát hiện file thiếu từ trước.

> Sửa CI Guest 15/11/2026: test quyền upload ảnh ẩn danh đã đổi từ JSON sang multipart hợp lệ để kiểm tra HTTP 401, tránh router trả HTTP 415 do sai Content-Type. Assert-Status bổ sung method/path và mã HTTP thực tế khi sai kỳ vọng. Chỉ kiểm tra cú pháp PowerShell và git diff --check; chưa chạy HTTP/build Docker local, chờ PR CI xác nhận.

> Kiểm thử tranh ô cuối 15/11/2026: locker-last-slot-race.ps1 đã chạy PASS 5/5 lượt HTTP trên Docker local (washgo_main), dùng hai Customer fixture khác nhau và một locker chỉ có một ô. Giữ khóa dòng locker fixture 4 giây để buộc hai request chồng lấn; mỗi lượt đúng một 201 + một 400, DB đúng một đơn Pending/ô Reserved/available_slots=0. Hủy bằng API khôi phục ô Available/available_slots=1. Fixture được dọn theo ID riêng, không sửa đơn/locker thật. Đã nối suite vào Run-ApiSmoke.ps1; chưa chạy lại toàn bộ CI hoặc build Docker. Kết quả này xác nhận tranh ô cuối, không thay thế kiểm thử các vấn đề thanh toán/phân công trong đợt rà soát.

> Plan đồng thời thanh toán/phân công 15/11/2026: [ORDER_PAYMENT_CONCURRENCY_PLAN_20261115.md](docs/ORDER_PAYMENT_CONCURRENCY_PLAN_20261115.md). Giữ phạm vi một Admin; thứ tự A: phiên thanh toán duy nhất/lưu trước cổng, B: đối soát tiền dư, C: replay phân công, D: khóa batch theo OrderId. Đây là kế hoạch, chưa sửa nghiệp vụ hoặc áp migration; không đánh dấu các chặng đã hoàn thành.

## Chống request đồng thời thanh toán/phân công — source 15/11/2026

- [x] A — gom ba mục đích thanh toán vào quản lý phiên chung; lưu reference trước HTTP; reuse phiên, khóa đơn + unique index, giữ Unknown khi timeout/chưa có kết quả cuối.
- [x] B — ghi receipt cần đối soát và yêu cầu hoàn tiền dư đúng transaction; không đổi Paid đơn khi hoàn khoản dư; loại thu/hoàn tiền dư khỏi doanh thu, hoa hồng, payout và số hoàn tiền giặt.
- [x] C — khóa operationId trước replay/capacity/order, dùng chung các writer OrderOperation; lưu snapshot kết quả và phát hiện key dùng lại sai nội dung.
- [x] D — batch khóa Merchant rồi Order theo ID ổn định; giữ thứ tự response và rollback trọn batch khi xung đột.
- [x] Viết migration PaymentSessionConcurrency + snapshot/Designer; thêm API Admin /payment/reconciliations; viết/nối gateway unit checks và HTTP concurrency suite vào CI.
- [ ] Chạy test/build Docker, áp migration và nghiệm thu sandbox: chưa chạy theo yêu cầu người dùng. Các dấu tick phía trên chỉ xác nhận đã có source, không phải test PASS.

Bàn giao/hướng dẫn chạy: [PAYMENT_CONCURRENCY_API_REVIEW.md](docs/PAYMENT_CONCURRENCY_API_REVIEW.md). Plan và giới hạn: [ORDER_PAYMENT_CONCURRENCY_PLAN_20261115.md](docs/ORDER_PAYMENT_CONCURRENCY_PLAN_20261115.md). Chưa commit/push. Không tự đổi phí hoặc thêm nghiệp vụ nhiều Admin; chưa thêm adapter query/cancel cổng hoặc tự động hoàn qua gateway.

> Sửa lỗi compile từ lần chạy local của người dùng: thêm using Volo.Abp.Domain.Repositories cho AnyAsync và Volo.Abp.Uow cho overload Begin(isTransactional) trong hai partial PaymentAppService mới. Lần chạy trước dừng ở compile, chưa chạy regression thành công. Chưa chạy lại test/build sau sửa.

> Sửa HTTP 429 trong regression local: limiter auth-sensitive dùng chung IP giữa các suite và mặc định 10/phút. Đã thêm Testing:AuthPermitLimit chỉ có hiệu lực khi ASPNETCORE_ENVIRONMENT=Development; compose test cô lập đặt 1000/phút. Staging/Production vẫn 10/phút, Development bình thường vẫn 10 nếu không cấu hình. Không retry mù request ghi; Call-Api bổ sung method/path (không query/token) khi 429. Chưa chạy lại test/build sau sửa.

> Sửa fixture SQL từ log regression người dùng: PostgreSQL báo column actor_role does not exist trong test callback lặp. Đã đổi truy vấn timeline sang changed_by_type theo WashOrderTimelineEntityTypeConfiguration. Helper Sql bắt stderr trên Windows PowerShell, giữ mã lỗi/caller và không in toàn bộ SQL/DETAIL chứa row. Chưa chạy lại test/build sau sửa.

## Cập nhật triển khai snapshot lịch hồ sơ Merchant — 28/11/2026

- [x] Snapshot current/proposed có openingScheduleSnapshotIncluded. CurrentData lưu lịch lúc gửi, snapshot duyệt đọc lịch hiện hành sau khóa.
- [x] So sánh lịch bằng Validate và Serialize chuẩn hóa; changedFields nhận openingSchedule khi đổi lịch kể cả openingHours giữ nguyên.
- [x] Legacy thiếu lịch dùng phiên bản nền nếu có; thiếu cả lịch và phiên bản bị chặn duyệt bằng 409 MerchantProfileChanged. Admin vẫn từ chối có lý do và Merchant gửi lại.
- [x] Thêm test so sánh lịch vào CollectionDeadline và HTTP suite merchant-profile-schedule.ps1, nối Run-ApiSmoke.ps1.
- [ ] Chạy test HTTP/unit và build Docker, nghiệm thu cùng FE. Các dấu tick xác nhận source đã bổ sung.

Chi tiết và ma trận legacy tại [MERCHANT_PROFILE_SCHEDULE_SNAPSHOT_PLAN_20261128.md](docs/MERCHANT_PROFILE_SCHEDULE_SNAPSHOT_PLAN_20261128.md). Snapshot lưu JSON trong cột hiện có, không phát sinh migration schema.

## Bảng kê thanh toán Admin/Merchant — 28/11/2026

- [x] API chi tiết chỉ đọc và tổng gọn theo lô cho danh sách.
- [x] Dùng chung bộ tính nghĩa vụ Customer, phân tách điểm giữ, điểm đã dùng, tiền mặt, phí, hoàn và tài chính Merchant.
- [x] Mở rộng smoke loyalty đã có trong CI. Build BE và kiểm tra cú pháp script.
- [ ] Nghiệm thu HTTP bằng runner CI và tích hợp FE.

Bàn giao [ORDER_PAYMENT_OVERVIEW_API_REVIEW.md](docs/ORDER_PAYMENT_OVERVIEW_API_REVIEW.md).
