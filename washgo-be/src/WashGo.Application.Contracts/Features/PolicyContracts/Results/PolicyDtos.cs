using System;
using System.Collections.Generic;

namespace WashGo.Application.Contracts.Features.PolicyContracts.Results
{
    public class TermsPolicyDto
    {
        public Guid Id { get; set; }
        public string Version { get; set; } = string.Empty;
        /// <summary>Tiêu đề/nội dung gốc tiếng Việt của phiên bản (giữ nguyên để tương thích client cũ).</summary>
        public string Title { get; set; } = string.Empty;
        public string Content { get; set; } = string.Empty;
        /// <summary>Ngôn ngữ của <see cref="Title"/>/<see cref="Content"/> và ngôn ngữ dự phòng khi thiếu bản dịch.</summary>
        public string DefaultLocale { get; set; } = TermsLocales.Vi;
        /// <summary>Các ngôn ngữ có văn bản đã duyệt cho đúng phiên bản này, ví dụ ["vi","en"].</summary>
        public List<string> AvailableLocales { get; set; } = new();
        public TermsTranslationsDto Translations { get; set; } = new();
        public DateTime EffectiveFrom { get; set; }
        public DateTime CreatedAt { get; set; }
    }

    public static class TermsLocales
    {
        public const string Vi = "vi";
        public const string En = "en";
    }

    /// <summary>Văn bản đã duyệt theo ngôn ngữ, cùng một phiên bản điều khoản.</summary>
    public class TermsTranslationsDto
    {
        public TermsTextDto Vi { get; set; } = new();
        /// <summary>Null khi phiên bản chưa có bản tiếng Anh được duyệt; client hiển thị <c>vi</c>.</summary>
        public TermsTextDto? En { get; set; }
    }

    public class TermsTextDto
    {
        public string Title { get; set; } = string.Empty;
        public string Content { get; set; } = string.Empty;
    }

    /// <summary>Quy định đang áp dụng, lấy từ cài đặt hệ thống (UC 3.9) tại thời điểm gọi.</summary>
    public class PolicyRulesDto
    {
        public int DepositWindowMinutes { get; set; }
        public int CancelLatePendingPercent { get; set; }
        public int CancelDepositedPercent { get; set; }
        public int CancelCollectedPercent { get; set; }
        public int FreePickupHours { get; set; }
        public decimal OverdueFeeDay1 { get; set; }
        public decimal OverdueFeeDay2 { get; set; }
        public decimal OverdueFeeDay3 { get; set; }
        public decimal StorageFeePerDay { get; set; }
        public int StorageTransferAfterHours { get; set; }
        public int UnpaidStorageAfterDays { get; set; }
        public int CompensationLightPercent { get; set; }
        public int CompensationMediumPercent { get; set; }
        public int CompensationSeverePercent { get; set; }
        public int CompensationLostPercent { get; set; }
        public DateTime? SettingsUpdatedAt { get; set; }
    }

    public class CurrentPolicyDto
    {
        public TermsPolicyDto Terms { get; set; } = new();
        public PolicyRulesDto Rules { get; set; } = new();
        public DateTime ServerNow { get; set; }
    }

    /// <summary>Điều khoản + trạng thái đồng ý của Customer đang đăng nhập.</summary>
    public class CustomerPolicyDto : CurrentPolicyDto
    {
        public bool Accepted { get; set; }
        public DateTime? AcceptedAt { get; set; }
        /// <summary>Phiên bản Customer đã đồng ý gần nhất (có thể cũ hơn phiên bản hiện hành).</summary>
        public string? AcceptedVersion { get; set; }
        public bool RequiresAcceptance => !Accepted;
    }
}
