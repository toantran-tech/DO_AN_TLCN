using System;
using System.Collections.Generic;
using WashGo.Core.Domain.Shared.Bases;
using WashGo.Domain.Shared.Enums;
using Volo.Abp.Application.Services;

namespace WashGo.Application.Contracts.Features.LockerContracts.Commands
{
    public class CreateLockerCommand
    {
        public Guid? OperationId { get; set; }
        /// <summary>Merchant phụ trách locker theo thứ tự ưu tiên (phần tử đầu = ưu tiên 1). Khi sửa: null = giữ nguyên.</summary>
        public List<Guid>? MerchantIds { get; set; }
        /// <summary>Cách viết ngắn khi locker chỉ có một Merchant phụ trách (dùng khi không gửi MerchantIds).</summary>
        public Guid? MerchantId { get; set; }
        public Guid? ServiceAreaId { get; set; }
        /// <summary>Không cần gửi: tạo mới thì BE tự cấp LKdddd (mã gửi kèm bị bỏ qua); sửa chỉ chấp nhận đúng mã hiện tại.</summary>
        public string? Code { get; set; }
        public string Name { get; set; } = string.Empty;
        public string Address { get; set; } = string.Empty;
        /// <summary>Không bắt buộc. Khi sửa: không gửi (null) thì giữ giá trị đã lưu.</summary>
        public string? Ward { get; set; }
        /// <summary>Không bắt buộc. Khi sửa: không gửi (null) thì giữ giá trị đã lưu.</summary>
        public string? District { get; set; }
        public string City { get; set; } = string.Empty;
        public double Latitude { get; set; }
        public double Longitude { get; set; }
        public LockerType LockerType { get; set; } = LockerType.Normal;
        public string? Description { get; set; }
        /// <summary>Ảnh đã upload qua /files/images; khi sửa, null = giữ nguyên ảnh hiện tại.</summary>
        public List<string>? ImageUrls { get; set; }
        /// <summary>Danh sách ô cụ thể; để trống thì tạo BoxCount ô đánh số 1..N với kích thước DefaultBoxSize (chỉ khi tạo mới).</summary>
        public List<CreateLockerBoxDto> Boxes { get; set; } = [];
        public int? BoxCount { get; set; }
        public LockerBoxSize DefaultBoxSize { get; set; } = LockerBoxSize.Standard;
    }

    public class UpdateLockerCommand : CreateLockerCommand
    {
        public string? ExpectedVersion { get; set; }
        public Guid Id { get; set; }
        public LockerStatus Status { get; set; } = LockerStatus.Active;
        /// <summary>
        /// Cấu hình ô mong muốn sau khi lưu (toàn bộ, 1–200 ô). null = giữ nguyên cấu hình ô (Boxes/BoxCount kế thừa từ lệnh tạo
        /// bị bỏ qua khi sửa). Ô hiện có giữ nguyên Id và số ô (chỉ đổi được kích thước); ô hiện có không nằm trong danh sách bị
        /// gỡ (xóa mềm); phần tử không có Id là ô mới. Lấy danh sách cụ thể từ POST /locker/{id}/box-layout/plan khi nhập theo nhóm.
        /// </summary>
        public List<LockerBoxLayoutItemDto>? BoxLayout { get; set; }
        /// <summary>Bắt buộc khi gửi BoxLayout: boxLayoutVersion lúc Admin xem; khác hiện tại → 409 BoxLayoutChanged.</summary>
        public string? ExpectedBoxLayoutVersion { get; set; }
    }

    /// <summary>Một ô trong cấu hình mong muốn.</summary>
    public class LockerBoxLayoutItemDto
    {
        /// <summary>Id ô hiện có; null = thêm ô mới.</summary>
        public Guid? Id { get; set; }
        /// <summary>Ô hiện có: bỏ trống hoặc đúng số hiện tại (không đổi số). Ô mới: số nguyên dương chưa từng dùng ở locker; bỏ trống thì BE tự cấp số tiếp theo.</summary>
        public string? BoxNumber { get; set; }
        /// <summary>1 = Small, 2 = Standard, 3 = Large.</summary>
        public LockerBoxSize Size { get; set; } = LockerBoxSize.Standard;
    }

    /// <summary>Số lượng ô mong muốn theo từng kích thước; BE chốt cụ thể ô nào thêm/gỡ.</summary>
    public class PlanLockerBoxLayoutCommand
    {
        public List<LockerBoxGroupDto> Groups { get; set; } = [];
    }

    public class LockerBoxGroupDto
    {
        public LockerBoxSize Size { get; set; }
        public int Count { get; set; }
    }

    public class CreateLockerBoxDto
    {
        public string BoxNumber { get; set; } = string.Empty;
        public LockerBoxSize Size { get; set; } = LockerBoxSize.Standard;
    }

    public class UpdateLockerBoxStatusCommand
    {
        public Guid? OperationId { get; set; }
        public string? ExpectedVersion { get; set; }
        public Guid LockerId { get; set; }
        public Guid BoxId { get; set; }
        public LockerBoxStatus NewStatus { get; set; }
        /// <summary>Bắt buộc: trạng thái ô lúc người dùng xem; khác hiện tại → 409 BoxStatusChanged.</summary>
        public LockerBoxStatus? ExpectedBoxStatus { get; set; }
    }
    public class SetLockerStatusCommand
    {
        public Guid? OperationId { get; set; }
        public string? ExpectedVersion { get; set; }
        public LockerStatus Status { get; set; }
    }
}

