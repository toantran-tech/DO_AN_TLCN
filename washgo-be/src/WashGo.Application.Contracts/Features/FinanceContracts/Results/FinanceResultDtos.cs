using System;
using System.Collections.Generic;
using WashGo.Domain.Shared.Enums;
using WashGo.Core.Domain.Shared.Bases;

namespace WashGo.Application.Contracts.Features.FinanceContracts.Results
{
    public class SettlementQuoteDto
    {
        public string QuoteToken { get; set; } = string.Empty;
        public MerchantCommissionDto Summary { get; set; } = new();
        public SettlementBreakdownDto Breakdown { get; set; } = new();
        public DateTime GeneratedAt { get; set; }
        public string TimeZone => "Asia/Ho_Chi_Minh";
        public string Boundaries => "Inclusive UTC instants; periods sharing an endpoint overlap.";
        public bool CanCreate { get; set; }
        public string? BlockingCode { get; set; }
    }
    public class RevenueReportDto
    {
        /// <summary>Giảm bằng điểm ròng do WashGo tài trợ; không thuộc TotalRevenue tiền thật.</summary>
        public decimal PointsFunding { get; set; }
        public DateTime GeneratedAt { get; set; }
        public string TimeZone => "Asia/Ho_Chi_Minh";
        public string Currency => "VND";
        public string TimeBasis => "Payment.CompletedAt / Refund.RefundedAt, inclusive UTC instants";
        public string ServiceRevenueBasis => "Order-item subtotals before allocation of discounts, weight surcharges and refunds; not service-level cash receipts.";
        public string LedgerCoverage => "Recorded gateway transactions and confirmed refunds; legacy cash without a transaction is excluded.";
        public DateTime FromDate { get; set; }
        public DateTime ToDate { get; set; }
        /// <summary>Tiền giặt + phí quá hạn/lưu kho + phí hủy đã thu, trừ tiền đã hoàn trong kỳ.</summary>
        public decimal TotalRevenue { get; set; }
        public decimal LaundryRevenue { get; set; }
        public decimal StorageFeeRevenue { get; set; }
        public decimal CancellationFeeRevenue { get; set; }
        public decimal StorageFeeCommission { get; set; }
        public decimal StorageFeePlatformRevenue { get; set; }
        public decimal RefundedAmount { get; set; }
        public int PaidOrderCount { get; set; }
        public List<MerchantRevenueDto> ByMerchant { get; set; } = [];
        public List<ServiceRevenueDto> ByService { get; set; } = [];
        public List<DailyRevenueDto> Daily { get; set; } = [];
        /// <summary>Có khi granularity = hour: thu − hoàn theo từng giờ Việt Nam (start là giờ địa phương kèm +07:00).</summary>
        public List<HourlyRevenueDto>? Hourly { get; set; }
        /// <summary>Giới hạn trên thực tế của dữ liệu (min(toDate, asOf)), UTC.</summary>
        public DateTime AsOf { get; set; }
    }

    public class MerchantRevenueDto
    {
        public Guid? MerchantId { get; set; }
        public string MerchantName { get; set; } = string.Empty;
        /// <summary>Ảnh cửa hàng hiện hành đã lưu sau duyệt, theo thứ tự hiển thị.</summary>
        public List<string> ImageUrls { get; set; } = [];
        public decimal Revenue { get; set; }
        public int PaidOrderCount { get; set; }
    }

    /// <summary>Theo giá dịch vụ trên đơn đã thanh toán (trước phụ phí cân và giảm giá).</summary>
    public class ServiceRevenueDto
    {
        public Guid ServiceId { get; set; }
        public string ServiceName { get; set; } = string.Empty;
        /// <summary>Ảnh danh mục hiện hành của dịch vụ. Tên dịch vụ vẫn lấy từ dòng đơn.</summary>
        public List<string> ImageUrls { get; set; } = [];
        public decimal Amount { get; set; }
        public int Quantity { get; set; }
    }

    public class DailyRevenueDto
    {
        /// <summary>Ngày theo giờ Việt Nam, yyyy-MM-dd.</summary>
        public string Date { get; set; } = string.Empty;
        public decimal Revenue { get; set; }
    }

    public class MerchantCommissionDto
    {
        public decimal CancellationFeeIncome { get; set; }
        public decimal StorageFeeIncome { get; set; }
        public decimal PointsFunding { get; set; }
        public decimal PlatformCommissionAfterPoints => CommissionAmount - PointsFunding;
        public string FundingBasis => "Merchant gross includes WashGo-funded points; gateway cash is reported separately in revenue.";
        public string CommissionBasis => "Merchant deductions use recorded service and storage commission and refunds. Legacy sources use their locked rate. Cancellation income is a separate share.";
        public string DisplayRateBasis => "commissionRate is the current Merchant rate; line snapshots determine money.";
        public Guid MerchantId { get; set; }
        public string MerchantName { get; set; } = string.Empty;
        public int PaidOrderCount { get; set; }
        public decimal GrossRevenue { get; set; }
        public decimal RefundedAmount { get; set; }
        public decimal NetRevenue { get; set; }
        public decimal CommissionRate { get; set; }
        public decimal CommissionAmount { get; set; }
        public decimal PayoutAmount { get; set; }
        public decimal PeriodPayoutAmount { get; set; }
        public decimal CarryForwardAmount { get; set; }
        /// <summary>Số đơn có thu/hoàn trong kỳ nhưng chưa có tỷ lệ hoa hồng chốt (cần đối chiếu; không tính hoa hồng).</summary>
        public int OrdersWithoutCommissionSnapshot { get; set; }
        /// <summary>Doanh thu thuần của các đơn trên (chưa xác định hoa hồng).</summary>
        public decimal UncoveredNetAmount { get; set; }
        /// <summary>true khi hoa hồng/thực nhận tính đủ cho toàn bộ kỳ.</summary>
        public bool CommissionComplete => OrdersWithoutCommissionSnapshot == 0;
    }

    /// <summary>Chi tiết một kỳ đối soát theo đơn: thu, hoàn, tỷ lệ chốt, hoa hồng, thực nhận.</summary>
    public class SettlementOrderLineDto
    {
        public decimal CancellationFeeIncome { get; set; }
        public decimal StorageFeeIncome { get; set; }
        public decimal LaundryCollected { get; set; }
        public decimal PointsFunding { get; set; }
        public decimal NetCash => Net - PointsFunding;
        public List<Guid> PaymentTransactionIds { get; set; } = [];
        public List<Guid> CancellationPaymentTransactionIds { get; set; } = [];
        public List<Guid> StorageAllocationIds { get; set; } = [];
        public List<Guid> RefundRequestIds { get; set; } = [];
        public Guid OrderId { get; set; }
        public string OrderCode { get; set; } = string.Empty;
        public decimal Collected { get; set; }
        public decimal Refunded { get; set; }
        public decimal Net => Collected - Refunded;
        /// <summary>Tỷ lệ chốt trên đơn; null = chưa có snapshot (cần đối chiếu).</summary>
        public decimal? CommissionRate { get; set; }
        public decimal? Commission { get; set; }
        public decimal? Payout { get; set; }
    }

    public class SettlementCarryForwardDto
    {
        public Guid SourceSettlementId { get; set; }
        public DateTime PeriodFrom { get; set; }
        public DateTime PeriodTo { get; set; }
        public decimal Amount { get; set; }
    }
    public class SettlementBreakdownDto
    {
        public decimal PeriodPayoutAmount { get; set; }
        public decimal CarryForwardAmount { get; set; }
        public List<SettlementCarryForwardDto> CarryForwardSources { get; set; } = [];
        public bool IsSnapshot { get; set; }
        public Guid SettlementId { get; set; }
        public DateTime PeriodFrom { get; set; }
        public DateTime PeriodTo { get; set; }
        public SettlementStatus Status { get; set; }
        public Guid? CarriedToSettlementId { get; set; }
        /// <summary>Số đã chốt khi tạo kỳ (không đổi theo cấu hình sau này).</summary>
        public decimal SettledCommissionAmount { get; set; }
        public decimal SettledPayoutAmount { get; set; }
        public int OrdersWithoutCommissionSnapshot { get; set; }
        public List<SettlementOrderLineDto> Lines { get; set; } = [];
    }

    public class SettlementDto
    {
        public string FundingBasis => "GrossRevenue/RefundedAmount include WashGo-funded points; see frozen breakdown lines for PointsFunding and NetCash.";
        public bool CanConfirmPaid => Status == SettlementStatus.Pending && PayoutAmount > 0;
        public string Version { get; set; } = string.Empty;
        public Guid Id { get; set; }
        public Guid MerchantId { get; set; }
        public string MerchantName { get; set; } = string.Empty;
        public DateTime PeriodFrom { get; set; }
        public DateTime PeriodTo { get; set; }
        public int OrderCount { get; set; }
        public decimal GrossRevenue { get; set; }
        public decimal RefundedAmount { get; set; }
        public decimal NetRevenue { get; set; }
        public decimal CommissionRate { get; set; }
        public decimal CommissionAmount { get; set; }
        public decimal PayoutAmount { get; set; }
        public decimal PeriodPayoutAmount { get; set; }
        public decimal CarryForwardAmount { get; set; }
        public SettlementStatus Status { get; set; }
        public Guid? CarriedToSettlementId { get; set; }
        public string? PaymentReference { get; set; }
        public DateTime? PaidAt { get; set; }
        public long CreatedOn { get; set; }
    }

    public class HourlyRevenueDto
    {
        public string HourStart { get; set; } = string.Empty;
        public decimal Revenue { get; set; }
    }

    /// <summary>Hoa hồng phân trang: totals luôn là tổng toàn phạm vi kỳ, không phụ thuộc trang.</summary>
    public class CommissionPageDto
    {
        public decimal PointsFunding { get; set; }
        public decimal PlatformCommissionAfterPoints => CommissionAmount - PointsFunding;
        public int Page { get; set; }
        public int Take { get; set; }
        public int Total { get; set; }
        public List<MerchantCommissionDto> Items { get; set; } = [];
        public decimal GrossRevenue { get; set; }
        public decimal RefundedAmount { get; set; }
        public decimal NetRevenue { get; set; }
        public decimal CommissionAmount { get; set; }
        public decimal PayoutAmount { get; set; }
        public int OrdersWithoutCommissionSnapshot { get; set; }
        public bool CommissionComplete { get; set; }
        public DateTime GeneratedAt { get; set; }
    }

    /// <summary>Trang dòng đối soát kèm căn cứ của chính trang này.</summary>
    public class SettlementLinesPageDto : PaginatedResult<SettlementOrderLineDto>
    {
        /// <summary>true: dòng chụp lúc chốt kỳ (bất biến). false: kỳ cũ chưa có snapshot, dòng tính lại từ nguồn hiện tại để tham khảo; số tiền của kỳ không đổi.</summary>
        public bool IsSnapshot { get; set; }
        public string Basis { get; set; } = string.Empty;
        public DateTime GeneratedAt { get; set; }
    }
}
