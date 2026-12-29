# Bảng kê thanh toán đơn hàng cho Admin và Merchant

GET /wash-order/{id}/payment-overview trả bảng kê chỉ đọc cho Admin và Merchant đang phụ trách đơn. Đơn ngoài phạm vi Merchant trả 404. Người chưa đăng nhập nhận 401, vai trò khác nhận 403. Danh sách POST /wash-order/filter trả paymentOverview dạng gọn cho hai vai trò này.

BE lấy nghĩa vụ từ cùng bộ tính với Customer, dùng một mốc computedAt và đọc trong snapshot PostgreSQL. Revision là phiên bản đơn. Giao dịch và phí có thể thay đổi giữa hai lần đọc dù revision giống nhau.

| Field | Cách dùng |
| --- | --- |
| serviceValueBeforePoints, servicePricingState | Giá dịch vụ trước điểm và trạng thái Provisional/Confirmed. |
| obligations | Ba dòng dịch vụ, lưu giữ, hủy. Paid gồm phần đã tất toán bằng tiền, điểm hoặc cấn trừ. CashApplied là tiền mặt có chứng từ phù hợp. |
| points | Held là điểm đang giữ, redeemed là điểm đã dùng, returned là điểm đã hoàn. PendingReturn và RewardsReversed hiển thị riêng. Mỗi điểm tương đương 1 VND. |
| sessions, currentSessionId | Các phiên đang cản thanh toán mới hoặc phiên gần nhất để tham chiếu. Khi có nhiều phiên cần xem xét, currentSessionId là null. |
| totals | Hiển thị đã thanh toán cashPaid / cashTargetTotal và còn thiếu cashOutstandingAfterPoints. Số null hiển thị chưa xác định. |
| refunds, excessRefunds, unappliedCash | Hoàn đang xử lý, đã hoàn, hoàn khoản thu dư và tiền thu chưa áp dụng. |
| merchantFinance | Tiền mặt dịch vụ, điểm tài trợ, tiền/điểm đã hoàn, giá trị dịch vụ ròng, hoa hồng và đối soát. Phạm vi phân bổ theo Merchant ghi trên giao dịch. |

Ví dụ đơn dịch vụ 240.000 VND chưa thanh toán, phiên sẵn sàng và đang giữ 800 điểm.

~~~json
{
  "points": { "held": 800, "redeemed": 0, "returned": 0 },
  "heldPointsApplicable": 800,
  "totals": {
    "dataStatus": "Complete",
    "grossOutstanding": 240000,
    "cashOutstandingAfterPoints": 239200,
    "cashPaid": 0,
    "cashTargetTotal": 239200
  },
  "obligationSettled": false
}
~~~

Phí ngoài phiên vẫn nằm trong tổng toàn đơn. Điểm giữ chỉ giảm số tiền dự kiến khi phiên đủ điều kiện áp dụng. Phiên hết hạn hoặc đang xác minh vẫn có thông tin điểm giữ nhưng phần dự kiến quay về số chưa trừ điểm. Khi có nhiều phiên hoặc giao dịch cần đối soát, totals.dataStatus là RequiresReview và tổng sau điểm có thể là null. Tiền hoàn hiển thị riêng, cashPaid là tổng tiền đã áp dụng trước hoàn.

Test HTTP được mở rộng trong tests/smoke/loyalty-points.ps1 và chạy qua tests/ci/Run-ApiSmoke.ps1. Các ca gồm giữ/tiêu/hoàn điểm, phí ngoài phiên, phạm vi Merchant, tài chính và số liệu danh sách. Không cần migration.
