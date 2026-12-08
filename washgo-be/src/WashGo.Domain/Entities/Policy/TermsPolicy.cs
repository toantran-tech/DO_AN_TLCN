using System;
using Volo.Abp.Domain.Entities;
using WashGo.Core.Domain.Attributes;
using WashGo.Domain.Shared.Constants;

namespace WashGo.Domain.Entities.Policy
{
    /// <summary>
    /// Một phiên bản điều khoản dịch vụ dành cho Customer. Phiên bản hiện hành là bản có
    /// <see cref="EffectiveFrom"/> mới nhất không vượt quá thời điểm hiện tại.
    /// </summary>
    [SevagoTable(WashGoDbProperties.TermsPolicies, Schema = WashGoDbProperties.Schema)]
    public class TermsPolicy : Entity<Guid>
    {
        public static readonly Guid DefaultId = Guid.Parse("7e2a5000-0000-4000-8000-000000000001");
        public const string DefaultVersion = "1.0";
        /// <summary>Approved baseline published when no version is in force (startup bootstrap and demo seed).</summary>
        public static readonly DateTime DefaultEffectiveFrom = new(2026, 11, 1, 0, 0, 0, DateTimeKind.Utc);
        public const string DefaultTitle = "Điều khoản sử dụng dịch vụ WashGo";
        public const string DefaultContent =
            "1. Đặt đơn và gửi đồ: sau khi tạo đơn, ô tủ được giữ trong thời hạn gửi đồ (xem mục quy định bên dưới). " +
            "Quá hạn, bạn không thể gửi đồ cho đơn đó và nên hủy đơn để giải phóng ô.\n" +
            "2. Giá và thanh toán: giá tạm tính theo bảng dịch vụ; Merchant cân thực tế và chốt giá cuối cùng. " +
            "Bạn thanh toán trực tuyến (VNPay/MoMo) sau khi giặt xong; quá 7 ngày chưa thanh toán, đồ được chuyển sang lưu kho và tính phí lưu kho.\n" +
            "3. Hủy đơn: miễn phí trong thời hạn gửi đồ khi chưa gửi; sau đó tính phí hủy theo tỷ lệ đang áp dụng.\n" +
            "4. Nhận đồ: đồ được giữ miễn phí tại locker trong thời gian quy định; quá hạn tính phí theo ngày và có thể chuyển về kho.\n" +
            "5. Sự cố và bồi thường: báo cáo sự cố kèm hình ảnh/video trong thời hạn quy định; mức bồi thường theo tỷ lệ giá trị món đồ.\n" +
            "6. Dữ liệu cá nhân: WashGo chỉ dùng thông tin của bạn để xử lý đơn hàng và thông báo liên quan.";

        public TermsPolicy() { }
        public TermsPolicy(Guid id) : base(id) { }

        public string Version { get; set; } = string.Empty;
        public string Title { get; set; } = string.Empty;
        public string Content { get; set; } = string.Empty;
        public DateTime EffectiveFrom { get; set; }
        public Guid? CreatedBy { get; set; }
        public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
    }
}
