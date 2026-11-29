using System;
using System.Collections.Generic;
using WashGo.Core.Domain.Attributes;
using WashGo.Core.Domain.Common;
using WashGo.Core.Domain.Shared.Enums;
using WashGo.Domain.Shared.Constants;
using WashGo.Domain.Shared.Enums;

namespace WashGo.Domain.Entities.WashOrder
{
    [SevagoTable(WashGoDbProperties.Orders, Schema = WashGoDbProperties.Schema)]
    public class WashOrder : BaseEntity, IHasAuditLog
    {
        public WashOrder()
        {
            Items = new List<WashOrderItem>();
            Timeline = new List<WashOrderTimeline>();
        }

        [Filterable(ColumnVariant.Text)]
        public string OrderCode { get; set; } = string.Empty;
        public string? MerchantOrderCode { get; set; }
        public Guid CustomerId { get; set; }

        [Filterable(ColumnVariant.Text)]
        public string CustomerName { get; set; } = string.Empty;

        [Filterable(ColumnVariant.Text)]
        public string CustomerPhoneNumber { get; set; } = string.Empty;

        public Guid LockerId { get; set; }

        [Filterable(ColumnVariant.Text)]
        public string LockerName { get; set; } = string.Empty;

        public LockerBoxSize? DepositBoxSize { get; set; }
        public Guid BoxId { get; set; }
        public string BoxNumber { get; set; } = string.Empty;
        public Guid? ReturnLockerId { get; set; }
        public Guid? ReturnBoxId { get; set; }
        public string? ReturnBoxNumber { get; set; }
        public int StorageWorkflowVersion { get; set; } = 1;
        public Guid? ActiveStorageCycleId { get; set; }
        public decimal AccumulatedStorageFee { get; set; }
        public Guid? MerchantId { get; set; }

        [Filterable(ColumnVariant.Text)]
        public string? MerchantName { get; set; }

        public Guid? ShipperId { get; set; }
        public DeliveryTaskType? AssignedTaskType { get; set; }
        [Filterable(ColumnVariant.DateRange)]
        public DateTime? ShipperAssignedAt { get; set; }
        /// <summary>Ghi chú của Merchant cho Shipper ở lần phân công gần nhất (UC 4.3.2).</summary>
        public string? ShipperNote { get; set; }

        [Filterable(ColumnVariant.Text)]
        public string? ShipperName { get; set; }

        public Guid? PromotionId { get; set; }
        public string? PromotionCode { get; set; }
        public DateTime? ActualsConfirmedAt { get; set; }
        public Guid? ActualsConfirmedBy { get; set; }
        public Guid? ActualsMerchantId { get; set; }
        public decimal? ActualsMerchantCommissionRate { get; set; }
        public decimal? PaymentCommissionBase { get; set; }
        public int? PaymentCommissionVersion { get; set; }
        public decimal? PaymentCommissionStorageBase { get; set; }
        public decimal? PaymentCommissionRate { get; set; }
        public Guid? PaymentCommissionMerchantId { get; set; }
        public DateTime? PaymentCommissionLockedAt { get; set; }
        public Guid? CancellationFeeMerchantId { get; set; }
        public decimal? CancellationFeeCommissionRate { get; set; }
        public string? CancellationFeeEligibility { get; set; }
        public string? ActualsNote { get; set; }
        public DiscountType? ActualsDiscountTypeSnapshot { get; set; }
        public decimal? ActualsDiscountValueSnapshot { get; set; }
        public decimal? ActualsMinOrderAmountSnapshot { get; set; }
        public decimal? ActualsMaxDiscountAmountSnapshot { get; set; }
        public decimal TotalAmount { get; set; }
        public decimal DiscountAmount { get; set; }
        public decimal FinalAmount { get; set; }
        /// <summary>Phiên bản dữ liệu của đơn: DB tự tăng mỗi lần cập nhật (trigger), dùng cho expectedRevision/If-Match.</summary>
        public long Revision { get; set; }
        /// <summary>Tỷ lệ hoa hồng (%) chốt cố định theo đơn tại thời điểm gán Merchant (UC 2.3.2, UC 3.8).</summary>
        public decimal? CommissionRateApplied { get; set; }
        /// <summary>Thời điểm chốt tỷ lệ hoa hồng (lúc Admin phân công Merchant); null với đơn cũ chưa có snapshot.</summary>
        public DateTime? CommissionLockedAt { get; set; }
        /// <summary>
        /// Nguồn của tỷ lệ hoa hồng đã chốt: Assignment (chốt khi Admin phân công), Legacy (đơn trước khi có trường này),
        /// LegacyUnverified (0% cũ không chứng minh được là 0% thật), AdminReconciled (Admin đối chiếu có bằng chứng); null = chưa có tỷ lệ.
        /// </summary>
        public string? CommissionSnapshotSource { get; set; }
        public decimal? ActualWeightKg { get; set; }
        public decimal? IncludedWeightKg { get; set; }
        public decimal WeightSurchargeAmount { get; set; }
        public int? BaseProcessingHours { get; set; }
        public int? ActualItemCount { get; set; }

        [Filterable(ColumnVariant.MultiSelect)]
        public WashOrderStatus Status { get; set; } = WashOrderStatus.Pending;

        [Filterable(ColumnVariant.MultiSelect)]
        public PaymentStatus PaymentStatus { get; set; } = PaymentStatus.Unpaid;

        public PaymentMethod PaymentMethod { get; set; } = PaymentMethod.Cash;
        public string DepositPinCode { get; set; } = string.Empty;
        public string PickupPinCode { get; set; } = string.Empty;
        public string QrCodeString { get; set; } = string.Empty;

        public DateTime? DepositedAt { get; set; }
        public DateTime? PaidAt { get; set; }

        public string? ShipperTaskPinCode { get; set; }
        public string? ShipperTaskQrString { get; set; }
        public int TaskPinAttemptCount { get; set; }
        public DateTime? TaskPinLockoutUntil { get; set; }

        public int CustomerDepositPinAttemptCount { get; set; }
        public DateTime? CustomerDepositLockoutUntil { get; set; }

        public int CustomerPickupPinAttemptCount { get; set; }
        public DateTime? CustomerPickupLockoutUntil { get; set; }

        public string? PickupSessionTokenHash { get; set; }
        public DateTime? PickupSessionExpiresAt { get; set; }

        public decimal? LockerOverdueFeeAtStorageTransfer { get; set; }

        [Filterable(ColumnVariant.DateRange, UnixUnit = UnixTimestampUnit.Seconds)]
        public long ExpectedDeliveryTime { get; set; }

        public DateTime? EstimatedFinishAt { get; set; }
        public DateTime? EtaUpdatedAt { get; set; }
        public DateTime? FinishedAt { get; set; }
        public DateTime? DepositDeadline { get; set; }
        public string? OperationalSettingsJson { get; set; }
        public DateTime? OperationalPolicyCapturedAt { get; set; }
        public string? OperationalPolicyBasis { get; set; }
        public int? CollectSlaHoursSnapshot { get; set; }
        /// <summary>Authoritative collect deadline: CollectSlaHoursSnapshot of open time from DepositedAt (CollectionDeadlineService).</summary>
        [Filterable(ColumnVariant.DateRange)]
        public DateTime? CollectionDeadlineAt { get; set; }
        /// <summary>First open moment at or after DepositedAt (when the collect SLA clock starts).</summary>
        public DateTime? CollectionStartsAt { get; set; }
        /// <summary>CollectionDeadlineStates value.</summary>
        public string? CollectionDeadlineState { get; set; }
        public string? CollectionScheduleVersion { get; set; }
        /// <summary>Schedule applied to this order, so later schedule edits never change a promised deadline.</summary>
        public string? CollectionScheduleSnapshot { get; set; }
        public DateTime? CollectionDeadlineComputedAt { get; set; }
        public int? ReturnSlaHoursSnapshot { get; set; }
        [Filterable(ColumnVariant.DateRange)]
        public DateTime? ReturnDeadline { get; set; }
        public DateTime? PickupDeadline { get; set; }
        public DateTime? MovedToStorageAt { get; set; }
        public string? StorageLocation { get; set; }
        public string? StorageReference { get; set; }
        public DateTime? PaymentDeadline { get; set; }
        public decimal OverdueFeeTotal { get; set; }
        public decimal StorageFeeTotal { get; set; }
        public DateTime? CancelledAt { get; set; }
        public Guid? CancelledBy { get; set; }
        public OrderActorType? CancelledByType { get; set; }
        public string? CancellationReason { get; set; }
        public decimal CancelFeeAmount { get; set; }
        public decimal? CancellationFeeBasis { get; set; }
        public int? CancellationFeePercent { get; set; }
        public decimal CancelFeePaidAmount { get; set; }
        public decimal CancellationRefundAmount { get; set; }
        public WashOrderStatus? CancellationFromStatus { get; set; }
        public CancelledGoodsStatus CancelledGoodsStatus { get; set; }
        public DateTime? CancelledGoodsReturnedAt { get; set; }
        /// <summary>Số biên lai thanh toán (cấp ở lần xuất đầu tiên, không đổi).</summary>
        public string? ReceiptNumber { get; set; }
        public DateTime? ReceiptIssuedAt { get; set; }
        public string? CustomerNote { get; set; }

        public virtual ICollection<WashOrderItem> Items { get; set; }
        public virtual ICollection<WashOrderTimeline> Timeline { get; set; }
    }
}
