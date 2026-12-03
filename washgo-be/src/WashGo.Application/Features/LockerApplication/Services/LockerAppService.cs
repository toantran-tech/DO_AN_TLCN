using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using System.Threading.Tasks;
using Microsoft.Extensions.Configuration;
using WashGo.Application.Contracts.Features.LockerContracts.Commands;
using WashGo.Application.Contracts.Features.LockerContracts.Queries;
using WashGo.Application.Contracts.Features.LockerContracts.Results;
using WashGo.Application.Contracts.Features.LockerContracts.Services;
using WashGo.Application.Features.FileApplication.Services;
using WashGo.Core.Domain.Shared.Bases;
using WashGo.Domain.Entities.Locker;
using WashGo.Domain.Entities.Locker.Interfaces;
using WashGo.Domain.Entities.Partner;
using WashGo.Domain.Entities.WashOrder;
using WashGo.Domain.Entities.WashOrder.Interfaces;
using WashGo.Domain.Shared.Enums;
using WashGo.Domain.Shared.Validation;
using WashGo.Domain.Entities.SystemConfig;
using Volo.Abp.Domain.Repositories;
using Volo.Abp.Uow;
using WashGo.Application.Features.AuditApplication.Services;
using System.Data;
using System.Net;
using WashGo.Application.Contracts.Features.AuditContracts.Commands;
using WashGo.Application.Contracts.Features.AuditContracts.Results;

namespace WashGo.Application.Features.LockerApplication.Services
{
    public class LockerAppService : WashGoAppService, ILockerAppService
    {
        private const int MaxBoxes = 200;

        private readonly ILockerRepository _lockerRepo;
        private readonly IWashOrderRepository _orderRepo;
        private readonly IRepository<WashOrderTimeline, Guid> _timelineRepo;
        private readonly IRepository<LockerBox, Guid> _boxRepo;
        private readonly IRepository<Merchant, Guid> _merchantRepo;
        private readonly IRepository<LockerMerchant, Guid> _linkRepo;
        private readonly IRepository<ServiceArea, Guid> _areaRepo;
        private readonly IConfiguration _configuration;

        public LockerAppService(
            ILockerRepository lockerRepo,
            IWashOrderRepository orderRepo,
            IRepository<WashOrderTimeline, Guid> timelineRepo,
            IRepository<LockerBox, Guid> boxRepo,
            IRepository<Merchant, Guid> merchantRepo,
            IRepository<LockerMerchant, Guid> linkRepo,
            IRepository<ServiceArea, Guid> areaRepo,
            IConfiguration configuration)
        {
            _lockerRepo = lockerRepo;
            _orderRepo = orderRepo;
            _timelineRepo = timelineRepo;
            _boxRepo = boxRepo;
            _merchantRepo = merchantRepo;
            _linkRepo = linkRepo;
            _areaRepo = areaRepo;
            _configuration = configuration;
        }

        // UC 2.5: Merchants only see lockers assigned to them (Merchant id = user id); Admin sees all.
        private Guid? ScopeMerchantId => CurrentUser.IsInRole("Admin") ? null : CurrentUser.Id;

        public async Task<PaginatedResult<LockerResultDto>> GetListAsync(LockerFilterQuery query)
        {
            var links = await _linkRepo.GetQueryableAsync();
            var (data, total) = await _lockerRepo.FilterProjectedDataAsync<LockerResultDto>(
                filterFunc: q =>
                {
                    q = q.Where(x => !x.IsDeleted);
                    if (ScopeMerchantId.HasValue)
                        q = q.Where(x => links.Any(l => l.LockerId == x.Id && l.MerchantId == ScopeMerchantId.Value));
                    if (query.Status.HasValue)
                        q = q.Where(x => x.Status == query.Status.Value);
                    if (!string.IsNullOrWhiteSpace(query.City))
                        q = q.Where(x => x.City == query.City);
                    if (!string.IsNullOrWhiteSpace(query.District))
                        q = q.Where(x => x.District == query.District);
                    if (query.ServiceAreaId.HasValue)
                        q = q.Where(x => x.ServiceAreaId == query.ServiceAreaId.Value);
                    if (query.MerchantId.HasValue)
                        q = q.Where(x => links.Any(l => l.LockerId == x.Id && l.MerchantId == query.MerchantId.Value));
                    if (!string.IsNullOrWhiteSpace(query.Keyword))
                    {
                        var kw = query.Keyword.Trim().ToLower();
                        q = q.Where(x => x.Code.ToLower().Contains(kw) ||
                                         x.Name.ToLower().Contains(kw) ||
                                         x.Address.ToLower().Contains(kw));
                    }
                    return q;
                },
                parameters: query,
                defaultOrder: q => q.OrderBy(x => x.Code)
            );

            await FillNamesAsync(data);
            return Success(data, total, query.Page, query.Take,
                total > 0 ? null : ScopeMerchantId.HasValue ? "Bạn chưa được gán locker nào." : "Chưa có locker nào.");
        }

        public async Task<BaseResponse<LockerResultDto>> GetByIdAsync(Guid id)
        {
            var locker = await _lockerRepo.GetWithBoxesAsync(id);
            if (locker == null || !await InScopeAsync(locker.Id))
            {
                return NotFound<LockerResultDto>("Không tìm thấy thông tin tủ Locker!");
            }

            return Success(await DetailAsync(locker));
        }

        /// <summary>Locker detail: active boxes in number order, box layout version and (Admin) which boxes can be reconfigured.</summary>
        private async Task<LockerResultDto> DetailAsync(Locker locker)
        {
            var dto = ObjectMapper.Map<Locker, LockerResultDto>(locker);
            dto.Boxes = dto.Boxes.Where(b => locker.Boxes.Any(x => x.Id == b.Id && !x.IsDeleted))
                .OrderBy(b => int.TryParse(b.BoxNumber, out var n) ? n : int.MaxValue).ToList();
            await FillNamesAsync([dto]);
            dto.ImageUrls = ReadImages(locker.Images);
            dto.BoxLayoutVersion = LayoutVersion(locker);
            if (CurrentUser.IsInRole("Admin"))
            {
                dto.CanEditBoxLayout = !locker.IsDeleted;
                var blocked = await BlockedBoxesAsync(locker);
                foreach (var box in dto.Boxes)
                {
                    box.EditBlockedReason = blocked.GetValueOrDefault(box.Id);
                    box.CanEdit = box.EditBlockedReason == null;
                }
            }
            return dto;
        }

        // UC 3.4.2
        public async Task<BaseResponse<LockerResultDto>> CreateAsync(CreateLockerCommand command)
        {
            using var uow = UnitOfWorkManager.Begin(requiresNew: true, isTransactional: true);
            if (await Writes.ReplayAsync<LockerResultDto>(command.OperationId, CurrentUser.Id!.Value, "Locker", "Create", "new", command) is { } replay) return replay;
            await Writes.LockAsync("locker-admin-names");
            if (MerchantIdsOf(command).Count == 0 && MerchantCoverage.HasLocation(command.Latitude, command.Longitude) &&
                (await LazyServiceProvider.LazyGetRequiredService<MerchantCoverageReader>().EligibleAsync(command.Latitude, command.Longitude)).Count == 0)
                return NoEligibleMerchant();
            if (await ValidateAsync(command, null) is { } invalid)
                return invalid;
            if (await CoverageErrorAsync(null, command.Latitude, command.Longitude, MerchantIdsOf(command), []) is { } outside)
                return outside;
            var (imageError, images) = await UploadStorage.ValidateOwnedImagesAsync(LazyServiceProvider.LazyGetRequiredService<ObjectStorage>(), command.ImageUrls, CurrentUser.Id!.Value, 0);
            if (imageError != null)
                return BadRequest<LockerResultDto>(imageError);

            if (command.Boxes == null || command.Boxes.Count > MaxBoxes || command.BoxCount is < 1 or > MaxBoxes) return BadRequest<LockerResultDto>("Số ô phải từ 1 đến 200.");
            var boxes = command.Boxes.Count > 0
                ? command.Boxes
                : Enumerable.Range(1, command.BoxCount ?? 0)
                    .Select(i => new CreateLockerBoxDto { BoxNumber = i.ToString(), Size = command.DefaultBoxSize }).ToList();
            if (boxes.Count is 0 or > MaxBoxes)
                return BadRequest<LockerResultDto>($"Số ô phải từ 1 đến {MaxBoxes}.");
            if (boxes.Any(b => !int.TryParse(b.BoxNumber, out var n) || n <= 0 || !Enum.IsDefined(b.Size)))
                return BadRequest<LockerResultDto>("Số ô phải là số nguyên dương và kích thước ô hợp lệ.");
            if (boxes.Select(b => int.Parse(b.BoxNumber)).Distinct().Count() != boxes.Count)
                return BadRequest<LockerResultDto>("Số ô bị trùng.");

            // A code sent by an older client is ignored; the claim keeps codes of deleted lockers in use.
            var locker = new Locker(GuidGenerator.Create());
            locker.Code = await LazyServiceProvider.LazyGetRequiredService<IBusinessCodeAllocator>().AllocateAsync(BusinessCodeRules.Locker, locker.Id);
            locker.ServiceAreaId = command.ServiceAreaId;
            locker.Name = command.Name.Trim();
            locker.Address = command.Address.Trim();
            locker.Ward = string.IsNullOrWhiteSpace(command.Ward) ? null : command.Ward.Trim();
            locker.District = command.District?.Trim() ?? string.Empty;
            locker.City = command.City?.Trim() ?? string.Empty;
            locker.Latitude = command.Latitude;
            locker.Longitude = command.Longitude;
            locker.Status = LockerStatus.Active;
            locker.TotalBoxes = boxes.Count;
            locker.AvailableBoxes = boxes.Count;
            locker.LockerType = command.LockerType;
            locker.Description = command.Description;
            locker.Images = images.Count == 0 ? null : JsonSerializer.Serialize(images);

            foreach (var b in boxes)
            {
                locker.Boxes.Add(new LockerBox
                {
                    BoxNumber = b.BoxNumber,
                    Size = b.Size,
                    Status = LockerBoxStatus.Available
                });
            }

            await _lockerRepo.InsertAsync(locker, autoSave: true);
            await ReplaceMerchantsAsync(locker.Id, MerchantIdsOf(command));
            var dto = ObjectMapper.Map<Locker, LockerResultDto>(locker);
            await FillNamesAsync([dto]);
            dto.ImageUrls = images;
            var response = Created(dto, "Thêm Locker thành công!");
            await Audit.LogAsync(new AuditEntry("Locker", "Create", "Locker", locker.Id.ToString(), locker.Code));
            await Writes.RecordAsync(command.OperationId, CurrentUser.Id!.Value, "Locker", "Create", "new", command, response);
            await uow.CompleteAsync(); return response;
        }

        // UC 3.4.3
        public async Task<BaseResponse<LockerResultDto>> UpdateAsync(UpdateLockerCommand command)
        {
            if (!Enum.IsDefined(command.Status))
                return BadRequest<LockerResultDto>("Trạng thái tủ không hợp lệ.");

            using var uow = UnitOfWorkManager.Begin(requiresNew: true, isTransactional: true);
            if (await Writes.ReplayAsync<LockerResultDto>(command.OperationId, CurrentUser.Id!.Value, "Locker", "Update", command.Id.ToString(), command) is { } replay) return replay;
            await Writes.LockAsync("locker-admin-names");
            await _lockerRepo.LockAsync(command.Id);
            var locker = await _lockerRepo.GetWithBoxesAsync(command.Id);
            if (locker == null)
            {
                return NotFound<LockerResultDto>("Không tìm thấy trạm Locker để cập nhật!");
            }
            var version = await VersionAsync(locker);
            if (string.IsNullOrWhiteSpace(command.ExpectedVersion)) return AdministrativeWriteGuard.Error<LockerResultDto>(HttpStatusCode.BadRequest, "ExpectedVersionRequired", "Thiếu expectedVersion.");
            if (command.ExpectedVersion != version) return AdministrativeWriteGuard.Error<LockerResultDto>(HttpStatusCode.Conflict, "VersionMismatch", "Locker đã thay đổi; hãy tải lại.");
            if (!BusinessCodeRules.AcceptsOnUpdate(command.Code, locker.Code))
                return Invalid(nameof(command.Code), BusinessCodeRules.ImmutableMessage, BusinessCodeRules.ImmutableCode);
            if (await ValidateAsync(command, locker.Id) is { } invalid)
                return invalid;
            // Re-check every Merchant that will serve the locker after the change, including merchantIds = null (keep the list)
            // when the locker moves. Legacy links are not re-judged on edits that keep both list and position.
            var currentMerchants = (await _linkRepo.GetListAsync(x => x.LockerId == locker.Id)).OrderBy(x => x.Priority).Select(x => x.MerchantId).ToList();
            var requestedMerchants = MerchantIdsOf(command);
            if (requestedMerchants.Count > 0 || locker.Latitude != command.Latitude || locker.Longitude != command.Longitude)
            {
                var finalMerchants = requestedMerchants.Count > 0 ? requestedMerchants : currentMerchants;
                if (finalMerchants.Count == 0)
                    return NoEligibleMerchant();
                if (await CoverageErrorAsync(locker.Id, command.Latitude, command.Longitude, finalMerchants, currentMerchants) is { } outside)
                    return outside;
            }
            var images = ReadImages(locker.Images);
            if (command.ImageUrls != null)
            {
                // Images already on the locker stay valid; new ones must be the caller's uploads.
                var added = command.ImageUrls.Where(x => !images.Contains(x?.Trim() ?? string.Empty)).ToList();
                var imageError = (await UploadStorage.ValidateOwnedImagesAsync(LazyServiceProvider.LazyGetRequiredService<ObjectStorage>(), added, CurrentUser.Id!.Value, 0)).Error;
                if (imageError != null)
                    return BadRequest<LockerResultDto>(imageError);
                images = command.ImageUrls.Where(x => !string.IsNullOrWhiteSpace(x)).Select(x => x.Trim()).Distinct().ToList();
                if (images.Count > UploadStorage.MaxImagesPerSubmission)
                    return BadRequest<LockerResultDto>($"Tối đa {UploadStorage.MaxImagesPerSubmission} ảnh.");
            }

            // Box layout: checked under the locker row lock taken above, which every reservation/slot write also takes,
            // so no box can become occupied/reserved between this check and the commit.
            LayoutChange? layoutChange = null;
            if (command.BoxLayout != null)
            {
                if (string.IsNullOrWhiteSpace(command.ExpectedBoxLayoutVersion))
                    return AdministrativeWriteGuard.Error<LockerResultDto>(HttpStatusCode.BadRequest, "ExpectedBoxLayoutVersionRequired", "Thiếu expectedBoxLayoutVersion (cấu hình ô lúc bạn xem).");
                if (command.ExpectedBoxLayoutVersion != LayoutVersion(locker))
                    return AdministrativeWriteGuard.Error<LockerResultDto>(HttpStatusCode.Conflict, "BoxLayoutChanged", "Cấu hình ô của locker đã thay đổi; hãy tải lại.");
                var (layoutError, change) = await PrepareLayoutAsync(locker, command.BoxLayout);
                if (layoutError != null)
                    return layoutError;
                layoutChange = change;
            }

            var expectedStatus = locker.Status;
            locker.Name = command.Name.Trim();
            locker.Address = command.Address.Trim();
            // Ward/District are optional now: a form that does not send them keeps the stored (legacy) values.
            if (command.Ward != null) locker.Ward = string.IsNullOrWhiteSpace(command.Ward) ? null : command.Ward.Trim();
            if (command.District != null) locker.District = command.District.Trim();
            locker.City = command.City?.Trim() ?? string.Empty;
            locker.Latitude = command.Latitude;
            locker.Longitude = command.Longitude;
            locker.LockerType = command.LockerType;
            locker.Description = command.Description;
            locker.ServiceAreaId = command.ServiceAreaId;
            locker.Images = images.Count == 0 ? null : JsonSerializer.Serialize(images);
            locker.Status = command.Status;

            if (!await _lockerRepo.TryUpdateDetailsAsync(locker, expectedStatus))
                return BadRequest<LockerResultDto>(
                    "Tủ đang có ô/đơn cần xử lý hoặc vừa đổi trạng thái; không thể cập nhật trạng thái tủ.");
            if (MerchantIdsOf(command) is { Count: > 0 } newMerchants)
                await ReplaceMerchantsAsync(locker.Id, newMerchants);
            if (layoutChange != null)
                await ApplyLayoutAsync(locker, layoutChange);
            var dto = await DetailAsync(locker);
            dto.ImageUrls = images;
            var response = Success(dto, "Cập nhật Locker thành công!");
            await Audit.LogAsync(new AuditEntry("Locker", "Update", "Locker", locker.Id.ToString(), locker.Code)
            {
                ChangedFields = layoutChange == null ? null : ["boxLayout"]
            });
            if (layoutChange != null)
                await Audit.LogAsync(new AuditEntry("Locker", "BoxLayout", "Locker", locker.Id.ToString(), locker.Code)
                {
                    Details = new
                    {
                        added = layoutChange.Added.Select(x => new { boxNumber = x.Number, x.Size }),
                        removed = layoutChange.Removed.Select(x => new { x.Id, boxNumber = x.SlotNumber, x.Size }),
                        resized = layoutChange.Resized.Select(x => new { x.Box.Id, boxNumber = x.Box.SlotNumber, from = x.From, to = x.Box.Size }),
                        totalBoxes = locker.TotalBoxes
                    }
                });
            await Writes.RecordAsync(command.OperationId, CurrentUser.Id!.Value, "Locker", "Update", command.Id.ToString(), command, response);
            await uow.CompleteAsync(); return response;
        }

        // UC 3.4.4: soft delete the locker and its boxes; blocked while any unfinished order uses it.
        public async Task<BaseResponse<bool>> DeleteAsync(Guid id, string? expectedVersion = null, Guid? operationId = null)
        {
            using var uow = UnitOfWorkManager.Begin(requiresNew: true, isTransactional: true);
            var payload = new { id, expectedVersion };
            if (await Writes.ReplayAsync<bool>(operationId, CurrentUser.Id!.Value, "Locker", "Delete", id.ToString(), payload) is { } replay) return replay;
            await _lockerRepo.LockAsync(id);
            var locker = await _lockerRepo.GetWithBoxesAsync(id);
            if (locker == null)
                return NotFound<bool>("Không tìm thấy thông tin tủ Locker!");
            if (string.IsNullOrWhiteSpace(expectedVersion)) return AdministrativeWriteGuard.Error<bool>(HttpStatusCode.BadRequest, "ExpectedVersionRequired", "Thiếu expectedVersion.");
            if (expectedVersion != await VersionAsync(locker)) return AdministrativeWriteGuard.Error<bool>(HttpStatusCode.Conflict, "VersionMismatch", "Locker đã thay đổi.");
            var inUse = locker.Boxes.Any(b => !b.IsDeleted && b.Status is LockerBoxStatus.Occupied or LockerBoxStatus.Reserved) ||
                        await _orderRepo.AnyAsync(o => !o.IsDeleted && (o.LockerId == id || o.ReturnLockerId == id) &&
                            (o.Status == WashOrderStatus.Cancelled
                                ? o.CancelledGoodsStatus == CancelledGoodsStatus.AtDepositLocker ||
                                  o.CancelledGoodsStatus == CancelledGoodsStatus.AtReturnLocker
                                : o.Status != WashOrderStatus.Completed && o.Status != WashOrderStatus.MovedToStorage));
            if (inUse)
                return BadRequest<bool>("Không thể xóa locker đang có đơn hàng chưa xử lý.");

            var now = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
            var by = CurrentUser.Id?.ToString();
            foreach (var box in locker.Boxes.Where(b => !b.IsDeleted))
            {
                box.IsDeleted = true;
                box.DeletedOn = now;
                box.DeletedBy = by;
            }
            locker.IsDeleted = true;
            locker.DeletedOn = now;
            locker.DeletedBy = by;
            locker.Status = LockerStatus.Inactive;
            locker.AvailableBoxes = 0;
            await _lockerRepo.UpdateAsync(locker, autoSave: true);
            var response = Success(true, "Xóa Locker thành công!");
            await Audit.LogAsync(new AuditEntry("Locker", "Delete", "Locker", id.ToString(), locker.Code));
            await Writes.RecordAsync(operationId, CurrentUser.Id!.Value, "Locker", "Delete", id.ToString(), payload, response);
            await uow.CompleteAsync(); return response;
        }

        // UC 3.4.5: Admin only moves a box between Trống and Bảo trì; boxes holding goods cannot go to maintenance.
        public async Task<BaseResponse<bool>> UpdateBoxStatusAsync(UpdateLockerBoxStatusCommand command)
        {
            if (command.NewStatus is not (LockerBoxStatus.Available or LockerBoxStatus.Maintenance))
                return BadRequest<bool>("Chỉ có thể chuyển ô tủ sang Trống hoặc Bảo trì.");

            using var uow = UnitOfWorkManager.Begin(requiresNew: true, isTransactional: true);
            if (await Writes.ReplayAsync<bool>(command.OperationId, CurrentUser.Id!.Value, "Locker", "BoxStatus", command.BoxId.ToString(), command) is { } replay) return replay;
            await _lockerRepo.LockAsync(command.LockerId);
            var locker = await _lockerRepo.GetWithBoxesAsync(command.LockerId);
            if (locker == null)
            {
                return NotFound<bool>("Không tìm thấy tủ Locker!");
            }

            var box = locker.Boxes.FirstOrDefault(b => b.Id == command.BoxId && !b.IsDeleted);
            if (box == null)
            {
                return NotFound<bool>("Không tìm thấy ô tủ!");
            }
            if (string.IsNullOrWhiteSpace(command.ExpectedVersion)) return AdministrativeWriteGuard.Error<bool>(HttpStatusCode.BadRequest, "ExpectedVersionRequired", "Thiếu expectedVersion của locker.");
            if (command.ExpectedVersion != await VersionAsync(locker)) return AdministrativeWriteGuard.Error<bool>(HttpStatusCode.Conflict, "VersionMismatch", "Locker đã thay đổi.");
            // The locker version does not cover box states: the box state the Admin saw is checked under the same locker lock
            // that reservations use, so a change in between (other Admin, reservation) is a conflict, never applied blindly.
            if (!command.ExpectedBoxStatus.HasValue)
                return AdministrativeWriteGuard.Error<bool>(HttpStatusCode.BadRequest, "ExpectedBoxStatusRequired", "Thiếu expectedBoxStatus (trạng thái ô lúc bạn xem).");
            if (box.Status != command.ExpectedBoxStatus.Value)
                return AdministrativeWriteGuard.Error<bool>(HttpStatusCode.Conflict, "BoxStatusChanged", $"Ô tủ đã chuyển sang {box.Status}; hãy tải lại.");

            if (box.Status == command.NewStatus)
            {
                var unchanged = AdministrativeBatchExecutor.Unchanged(Success(true, "Ô tủ đã ở trạng thái yêu cầu."));
                await Writes.RecordAsync(command.OperationId, CurrentUser.Id!.Value, "Locker", "BoxStatus", command.BoxId.ToString(), command, unchanged);
                await uow.CompleteAsync(); return unchanged;
            }
            if (box.Status is LockerBoxStatus.Occupied or LockerBoxStatus.Reserved)
                return BadRequest<bool>("Ô tủ đang có đồ hoặc đang được giữ chỗ, không thể chuyển sang Bảo trì.");
            if (!await _lockerRepo.TrySetUnassignedBoxStatusAsync(locker.Id, box.Id,
                    box.Status, command.NewStatus))
                return BadRequest<bool>("Ô tủ đang gắn với đơn hàng hoặc vừa đổi trạng thái; không thể cập nhật trực tiếp.");
            var response = Success(true, "Cập nhật ô tủ thành công!");
            await Audit.LogAsync(new AuditEntry("Locker", "BoxStatus", "LockerBox", box.Id.ToString(), locker.Code) { Details = new { command.NewStatus } });
            await Writes.RecordAsync(command.OperationId, CurrentUser.Id!.Value, "Locker", "BoxStatus", command.BoxId.ToString(), command, response);
            await uow.CompleteAsync(); return response;
        }

        // ------------------------------------------------------------------ box layout (Admin reconfigures sizes/counts)

        private static readonly WashOrderStatus[] DepositBoxHolders =
            [WashOrderStatus.Pending, WashOrderStatus.Deposited, WashOrderStatus.MerchantAssigned, WashOrderStatus.CollectionShipperAssigned];
        private static readonly WashOrderStatus[] ReturnBoxHolders =
            [WashOrderStatus.ReadyToReturn, WashOrderStatus.ReturnShipperAssigned, WashOrderStatus.ReturningFromStorage];

        private sealed class LayoutChange
        {
            public List<LockerBox> Removed { get; } = [];
            public List<(LockerBox Box, LockerBoxSize From, LockerBoxSize To)> Resized { get; } = [];
            public List<(int Number, LockerBoxSize Size)> Added { get; } = [];
        }

        /// <summary>Id, number and size of the active boxes. Box states are not part of it, so reservations never invalidate it.</summary>
        private static string LayoutVersion(Locker locker) => AdministrativeWriteGuard.Version(
            locker.Boxes.Where(b => !b.IsDeleted).OrderBy(b => b.SlotNumber).ThenBy(b => b.Id)
                .Select(b => new { b.Id, b.SlotNumber, b.Size }).ToList());

        /// <summary>
        /// Active boxes that must not be removed or resized, with the reason: holding goods, reserved, or still held by an
        /// order/flow (deposit box until collection, return box from return assignment until pickup, goods of a cancelled order).
        /// </summary>
        private async Task<Dictionary<Guid, string>> BlockedBoxesAsync(Locker locker)
        {
            var active = locker.Boxes.Where(b => !b.IsDeleted).ToList();
            var ids = active.Select(b => b.Id).ToList();
            var blocked = new Dictionary<Guid, string>();
            foreach (var box in active)
            {
                if (box.Status == LockerBoxStatus.Occupied) blocked[box.Id] = "Ô đang có đồ.";
                else if (box.Status == LockerBoxStatus.Reserved) blocked[box.Id] = "Ô đang được giữ chỗ cho đơn hàng.";
            }
            if (ids.Count == 0)
                return blocked;
            var orders = await AsyncExecuter.ToListAsync((await _orderRepo.GetQueryableAsync())
                .Where(o => !o.IsDeleted && (ids.Contains(o.BoxId) || (o.ReturnBoxId.HasValue && ids.Contains(o.ReturnBoxId.Value))))
                .Where(o => DepositBoxHolders.Contains(o.Status) || ReturnBoxHolders.Contains(o.Status) ||
                            (o.Status == WashOrderStatus.Cancelled &&
                             (o.CancelledGoodsStatus == CancelledGoodsStatus.AtDepositLocker || o.CancelledGoodsStatus == CancelledGoodsStatus.AtReturnLocker)))
                .Select(o => new { o.BoxId, o.ReturnBoxId, o.Status, o.CancelledGoodsStatus, o.OrderCode }));
            foreach (var o in orders)
            {
                Guid? held = o.Status == WashOrderStatus.Cancelled
                    ? (o.CancelledGoodsStatus == CancelledGoodsStatus.AtDepositLocker ? o.BoxId : o.ReturnBoxId)
                    : DepositBoxHolders.Contains(o.Status) ? o.BoxId
                    : o.ReturnBoxId ?? (o.Status == WashOrderStatus.ReadyToReturn ? o.BoxId : null);
                if (held.HasValue && ids.Contains(held.Value) && !blocked.ContainsKey(held.Value))
                    blocked[held.Value] = $"Ô đang gắn với đơn {o.OrderCode}.";
            }
            return blocked;
        }

        /// <summary>Every slot number ever used by the locker, including removed (soft-deleted) boxes: numbers are never reused.</summary>
        private async Task<HashSet<int>> UsedNumbersAsync(Guid lockerId)
        {
            using (DataFilter.Disable<Volo.Abp.ISoftDelete>())
            {
                return (await AsyncExecuter.ToListAsync((await _boxRepo.GetQueryableAsync())
                    .Where(b => b.LockerId == lockerId).Select(b => b.SlotNumber))).ToHashSet();
            }
        }

        private static BaseResponse<T> Blocked<T>(List<(LockerBox Box, string Action, string Reason)> rows) => new()
        {
            Succeeded = false,
            StatusCode = HttpStatusCode.Conflict,
            Message = "Không thể gỡ hoặc đổi kích thước ô đang dùng: " +
                      string.Join("; ", rows.Select(x => $"ô {x.Box.SlotNumber} ({x.Reason.TrimEnd('.')})")) + ".",
            Errors = new Dictionary<string, string[]> { ["boxLayout"] = rows.Select(x => $"Ô {x.Box.SlotNumber}: {x.Reason}").ToArray() },
            Meta = new
            {
                code = "BoxLayoutBlocked",
                fields = new[] { "boxLayout" },
                boxes = rows.Select(x => new { id = x.Box.Id, boxNumber = x.Box.BoxNumber, size = x.Box.Size, status = x.Box.Status, action = x.Action, reason = x.Reason })
            }
        };

        /// <summary>
        /// Validates the desired layout against the current boxes (field errors per item) and the boxes it would remove or
        /// resize (409 BoxLayoutBlocked naming each box). Existing boxes keep their Id and number; new boxes get unused numbers.
        /// </summary>
        private async Task<(BaseResponse<LockerResultDto>? Error, LayoutChange? Change)> PrepareLayoutAsync(Locker locker, List<LockerBoxLayoutItemDto> layout)
        {
            if (layout.Count is 0 or > MaxBoxes)
                return (Invalid("boxLayout", $"Locker phải có từ 1 đến {MaxBoxes} ô."), null);
            var active = locker.Boxes.Where(b => !b.IsDeleted).ToDictionary(b => b.Id);
            var used = await UsedNumbersAsync(locker.Id);
            var errors = new Dictionary<string, string[]>();
            void Add(string key, string message) => errors[key] = [message];
            var seenIds = new HashSet<Guid>();
            var newNumbers = new HashSet<int>();
            var change = new LayoutChange();
            var pendingNew = new List<(int Index, int? Number, LockerBoxSize Size)>();
            for (var i = 0; i < layout.Count; i++)
            {
                var item = layout[i];
                if (item == null) { Add($"boxLayout[{i}]", "Ô không hợp lệ."); continue; }
                if (!Enum.IsDefined(item.Size))
                    Add($"boxLayout[{i}].size", "Kích thước ô phải là 1 (Nhỏ), 2 (Tiêu chuẩn) hoặc 3 (Lớn).");
                if (item.Id.HasValue)
                {
                    if (!active.TryGetValue(item.Id.Value, out var box))
                    {
                        Add($"boxLayout[{i}].id", "Ô không thuộc locker này hoặc đã bị gỡ.");
                        continue;
                    }
                    if (!seenIds.Add(box.Id))
                    {
                        Add($"boxLayout[{i}].id", "Ô bị lặp trong danh sách.");
                        continue;
                    }
                    if (!string.IsNullOrWhiteSpace(item.BoxNumber) && item.BoxNumber.Trim() != box.SlotNumber.ToString())
                        Add($"boxLayout[{i}].boxNumber", $"Không thể đổi số của ô hiện có (ô {box.SlotNumber}).");
                    if (Enum.IsDefined(item.Size) && item.Size != box.Size)
                        change.Resized.Add((box, box.Size, item.Size));
                }
                else
                {
                    int? number = null;
                    if (!string.IsNullOrWhiteSpace(item.BoxNumber))
                    {
                        if (!int.TryParse(item.BoxNumber.Trim(), out var n) || n <= 0)
                            Add($"boxLayout[{i}].boxNumber", "Số ô phải là số nguyên dương.");
                        else if (used.Contains(n))
                            Add($"boxLayout[{i}].boxNumber", $"Số ô {n} đã được dùng ở locker này; ô mới phải dùng số chưa từng dùng.");
                        else if (!newNumbers.Add(n))
                            Add($"boxLayout[{i}].boxNumber", $"Số ô {n} bị lặp trong danh sách.");
                        else
                            number = n;
                    }
                    pendingNew.Add((i, number, item.Size));
                }
            }
            if (errors.Count > 0)
                return (Invalid(errors), null);

            var next = Math.Max(used.Count == 0 ? 0 : used.Max(), newNumbers.Count == 0 ? 0 : newNumbers.Max());
            foreach (var (_, number, size) in pendingNew)
                change.Added.Add((number ?? ++next, size));
            change.Removed.AddRange(active.Values.Where(b => !seenIds.Contains(b.Id)).OrderBy(b => b.SlotNumber));

            var blocked = await BlockedBoxesAsync(locker);
            var rows = change.Removed.Where(b => blocked.ContainsKey(b.Id)).Select(b => (b, "Remove", blocked[b.Id]))
                .Concat(change.Resized.Where(x => blocked.ContainsKey(x.Box.Id)).Select(x => (x.Box, "Resize", blocked[x.Box.Id])))
                .OrderBy(x => x.Item1.SlotNumber).ToList();
            if (rows.Count > 0)
                return (Blocked<LockerResultDto>(rows), null);
            return (null, change);
        }

        private async Task ApplyLayoutAsync(Locker locker, LayoutChange change)
        {
            var now = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
            var by = CurrentUser.Id?.ToString();
            foreach (var box in change.Removed)
            {
                box.IsDeleted = true;
                box.DeletedOn = now;
                box.DeletedBy = by;
            }
            foreach (var (box, _, to) in change.Resized)
                box.Size = to;
            foreach (var (number, size) in change.Added)
                locker.Boxes.Add(new LockerBox(GuidGenerator.Create())
                {
                    LockerId = locker.Id,
                    SlotNumber = number,
                    Size = size,
                    Status = LockerBoxStatus.Available
                });
            var active = locker.Boxes.Where(b => !b.IsDeleted).ToList();
            locker.TotalBoxes = active.Count;
            locker.AvailableBoxes = active.Count(b => b.Status == LockerBoxStatus.Available);
            await _lockerRepo.UpdateAsync(locker, autoSave: true);
        }

        // Admin: concrete plan from per-size counts. Read-only; PUT /locker re-checks everything under the locker lock.
        public async Task<BaseResponse<LockerBoxLayoutPlanDto>> PlanBoxLayoutAsync(Guid id, PlanLockerBoxLayoutCommand command)
        {
            var locker = await _lockerRepo.GetWithBoxesAsync(id);
            if (locker == null)
                return NotFound<LockerBoxLayoutPlanDto>("Không tìm thấy tủ Locker!");
            var groups = command?.Groups ?? [];
            var errors = new Dictionary<string, string[]>();
            for (var i = 0; i < groups.Count; i++)
            {
                if (!Enum.IsDefined(groups[i].Size)) errors[$"groups[{i}].size"] = ["Kích thước ô phải là 1 (Nhỏ), 2 (Tiêu chuẩn) hoặc 3 (Lớn)."];
                else if (groups.Take(i).Any(g => g.Size == groups[i].Size)) errors[$"groups[{i}].size"] = ["Mỗi kích thước chỉ khai báo một lần."];
                if (groups[i].Count is < 0 or > MaxBoxes) errors[$"groups[{i}].count"] = [$"Số lượng phải từ 0 đến {MaxBoxes}."];
            }
            var total = groups.Sum(g => Math.Max(0, g.Count));
            if (errors.Count == 0 && total is 0 or > MaxBoxes)
                errors["groups"] = [$"Tổng số ô phải từ 1 đến {MaxBoxes}."];
            if (errors.Count > 0)
                return new BaseResponse<LockerBoxLayoutPlanDto>
                {
                    Succeeded = false, StatusCode = HttpStatusCode.BadRequest, Message = errors.First().Value[0],
                    Errors = errors, Meta = new { code = "ValidationFailed", fields = errors.Keys.ToArray() }
                };

            var blocked = await BlockedBoxesAsync(locker);
            var used = await UsedNumbersAsync(locker.Id);
            var next = used.Count == 0 ? 0 : used.Max();
            var active = locker.Boxes.Where(b => !b.IsDeleted).ToList();
            var kept = new List<LockerBox>();
            var removed = new List<LockerBox>();
            var added = new List<(int Number, LockerBoxSize Size)>();
            var shortages = new List<(LockerBox Box, string Action, string Reason)>();
            // Omitted sizes mean 0 boxes of that size. Removal takes free, unreferenced boxes, highest number first.
            foreach (var size in new[] { LockerBoxSize.Small, LockerBoxSize.Standard, LockerBoxSize.Large })
            {
                var want = groups.FirstOrDefault(g => g.Size == size)?.Count ?? 0;
                var current = active.Where(b => b.Size == size).OrderBy(b => b.SlotNumber).ToList();
                if (want >= current.Count)
                {
                    kept.AddRange(current);
                    for (var k = current.Count; k < want; k++)
                        added.Add((++next, size));
                    continue;
                }
                var removable = current.Where(b => !blocked.ContainsKey(b.Id)).OrderByDescending(b => b.SlotNumber)
                    .Take(current.Count - want).ToList();
                if (removable.Count < current.Count - want)
                    shortages.AddRange(current.Where(b => blocked.ContainsKey(b.Id)).Select(b => (b, "Remove", blocked[b.Id])));
                removed.AddRange(removable);
                kept.AddRange(current.Except(removable));
            }
            if (shortages.Count > 0)
                return Blocked<LockerBoxLayoutPlanDto>(shortages.OrderBy(x => x.Box.SlotNumber).ToList());

            LockerBoxResultDto BoxResult(LockerBox b) => ObjectMapper.Map<LockerBox, LockerBoxResultDto>(b);
            var layout = kept.Select(b => new LockerBoxLayoutItemDto { Id = b.Id, BoxNumber = b.BoxNumber, Size = b.Size })
                .Concat(added.Select(a => new LockerBoxLayoutItemDto { BoxNumber = a.Number.ToString(), Size = a.Size }))
                .OrderBy(x => int.Parse(x.BoxNumber!)).ToList();
            return Success(new LockerBoxLayoutPlanDto
            {
                BoxLayoutVersion = LayoutVersion(locker),
                TotalBoxes = layout.Count,
                BoxLayout = layout,
                KeptCount = kept.Count,
                Removed = removed.OrderBy(b => b.SlotNumber).Select(BoxResult).ToList(),
                Added = added.Select(a => new LockerBoxResultDto { LockerId = locker.Id, BoxNumber = a.Number.ToString(), Size = a.Size, Status = LockerBoxStatus.Available, CanEdit = true }).ToList()
            }, removed.Count == 0 && added.Count == 0 ? "Cấu hình ô không thay đổi." : null);
        }

        /// <summary>One field error: message, errors[field] and meta.code (ValidationFailed unless given).</summary>
        private static BaseResponse<LockerResultDto> Invalid(string field, string message, string code = "ValidationFailed") =>
            Invalid(new Dictionary<string, string[]> { [Camel(field)] = [message] }, code);

        private static BaseResponse<LockerResultDto> Invalid(Dictionary<string, string[]> errors, string code = "ValidationFailed") => new()
        {
            Succeeded = false, StatusCode = HttpStatusCode.BadRequest, Message = errors.First().Value[0],
            Errors = errors, Meta = new { code, fields = errors.Keys.ToArray() }
        };

        private static string Camel(string name) => char.ToLowerInvariant(name[0]) + name[1..];

        /// <summary>
        /// Field-by-field validation: every invalid input field is reported under its own key (name, address, city,
        /// district, ward, description, latitude/longitude, lockerType, merchantIds, serviceAreaId). Code, Ward and
        /// District are not required.
        /// </summary>
        private async Task<BaseResponse<LockerResultDto>?> ValidateAsync(CreateLockerCommand command, Guid? currentId)
        {
            var errors = new Dictionary<string, string[]>();
            void Add(string field, string message) => errors.TryAdd(Camel(field), [message]);
            var name = command.Name?.Trim() ?? string.Empty;
            if (name.Length is 0 or > 200)
                Add(nameof(command.Name), "Tên locker phải có từ 1 đến 200 ký tự.");
            if (string.IsNullOrWhiteSpace(command.Address) || command.Address.Trim().Length > 500)
                Add(nameof(command.Address), "Địa chỉ không được để trống (tối đa 500 ký tự).");
            if (string.IsNullOrWhiteSpace(command.City) || command.City.Trim().Length > 100)
                Add(nameof(command.City), "Tỉnh/thành không được để trống (tối đa 100 ký tự).");
            if (command.District?.Trim().Length > 100)
                Add(nameof(command.District), "Quận/huyện tối đa 100 ký tự.");
            if (command.Ward?.Trim().Length > 100)
                Add(nameof(command.Ward), "Phường/xã tối đa 100 ký tự.");
            if (command.Description?.Length > 2000)
                Add(nameof(command.Description), "Mô tả tối đa 2000 ký tự.");
            if (double.IsNaN(command.Latitude) || command.Latitude is < -90 or > 90 || command.Latitude == 0 && command.Longitude == 0)
                Add(nameof(command.Latitude), "Vĩ độ không hợp lệ; vui lòng xác nhận vị trí trên bản đồ.");
            if (double.IsNaN(command.Longitude) || command.Longitude is < -180 or > 180 || command.Latitude == 0 && command.Longitude == 0)
                Add(nameof(command.Longitude), "Kinh độ không hợp lệ; vui lòng xác nhận vị trí trên bản đồ.");
            if (!Enum.IsDefined(command.LockerType))
                Add(nameof(command.LockerType), "Loại locker không hợp lệ.");
            // Several Merchants may share a locker; the Admin picks one per order (UC 3.3).
            var merchantIds = MerchantIdsOf(command);
            if (currentId == null || merchantIds.Count > 0 || command.MerchantIds != null)
            {
                if (merchantIds.Count == 0)
                    Add(nameof(command.MerchantIds), "Vui lòng chọn ít nhất một Merchant phụ trách locker.");
                else if (merchantIds.Distinct().Count() != merchantIds.Count)
                    Add(nameof(command.MerchantIds), "Mỗi Merchant chỉ được chọn một lần.");
                else if (await AsyncExecuter.CountAsync((await _merchantRepo.GetQueryableAsync())
                    .Where(x => merchantIds.Contains(x.Id) && x.Status == MerchantStatus.Active)) != merchantIds.Count)
                    Add(nameof(command.MerchantIds), "Merchant phụ trách không tồn tại hoặc không hoạt động.");
            }
            if (command.ServiceAreaId.HasValue && !await _areaRepo.AnyAsync(x => x.Id == command.ServiceAreaId.Value && x.IsActive))
                Add(nameof(command.ServiceAreaId), "Khu vực không tồn tại hoặc đã ngừng hoạt động.");
            var normalized = name.ToLower();
            if (name.Length > 0 && await _lockerRepo.AnyAsync(x => !x.IsDeleted && x.Id != currentId && x.Name.ToLower() == normalized))
                Add(nameof(command.Name), "Tên locker này đã được sử dụng.");
            return errors.Count == 0 ? null : Invalid(errors);
        }
        public async Task<BaseResponse<LockerResultDto>> SetStatusAsync(Guid id, SetLockerStatusCommand command)
        {
            using var uow = UnitOfWorkManager.Begin(requiresNew: true, isTransactional: true);
            if (await Writes.ReplayAsync<LockerResultDto>(command.OperationId, CurrentUser.Id!.Value, "Locker", "Status", id.ToString(), command) is { } replay) return replay;
            await _lockerRepo.LockAsync(id);
            var locker = await _lockerRepo.GetWithBoxesAsync(id);
            if (locker == null) return NotFound<LockerResultDto>("Không tìm thấy locker.");
            if (!Enum.IsDefined(command.Status) || string.IsNullOrWhiteSpace(command.ExpectedVersion)) return BadRequest<LockerResultDto>("Cần trạng thái hợp lệ và expectedVersion.");
            if (command.ExpectedVersion != await VersionAsync(locker)) return AdministrativeWriteGuard.Error<LockerResultDto>(HttpStatusCode.Conflict, "VersionMismatch", "Locker đã thay đổi.");
            var old = locker.Status; locker.Status = command.Status;
            if (!await _lockerRepo.TryUpdateDetailsAsync(locker, old)) return BadRequest<LockerResultDto>("Locker đang có đồ/giữ chỗ; chưa thể đổi trạng thái.");
            if (old != command.Status) await Audit.LogAsync(new AuditEntry("Locker", "Status", "Locker", id.ToString(), locker.Code) { ChangedFields = ["status"] });
            var dto = ObjectMapper.Map<Locker, LockerResultDto>(locker); await FillNamesAsync([dto]);
            var response = Success(dto);
            if (old == command.Status) AdministrativeBatchExecutor.Unchanged(response);
            await Writes.RecordAsync(command.OperationId, CurrentUser.Id!.Value, "Locker", "Status", id.ToString(), command, response);
            await uow.CompleteAsync(); return response;
        }

        public Task<BaseResponse<AdministrativeBatchResultDto>> BatchAsync(AdministrativeBatchCommand command) =>
            LazyServiceProvider.LazyGetRequiredService<AdministrativeBatchExecutor>().RunAsync("Locker", command, 50, async (item, key) =>
            {
                if (command.Action == "Delete") return AdministrativeBatchExecutor.Item(item.Id, await DeleteAsync(item.Id, item.ExpectedVersion, key));
                if (!command.Status.HasValue || !Enum.IsDefined((LockerStatus)command.Status.Value)) return AdministrativeBatchExecutor.Invalid(item.Id, "InvalidTargetStatus", "Status đích không hợp lệ.");
                return AdministrativeBatchExecutor.Item(item.Id, await SetStatusAsync(item.Id, new() { ExpectedVersion = item.ExpectedVersion, OperationId = key, Status = (LockerStatus)command.Status.Value }));
            });

        // Admin: Merchants that may serve a locker position (new locker, or an edit with lockerId; then linked Merchants are always listed).
        public async Task<PaginatedResult<EligibleMerchantDto>> GetEligibleMerchantsAsync(double? latitude, double? longitude, Guid? lockerId,
            string? keyword, bool includeIneligible, int page, int take)
        {
            if (keyword?.Length > 200)
                return PageError<EligibleMerchantDto>("InvalidFilter", "Từ khóa tối đa 200 ký tự.", "keyword");
            if (latitude.HasValue != longitude.HasValue)
                return PageError<EligibleMerchantDto>("InvalidLocation", "Cần gửi cả latitude và longitude.", "latitude", "longitude");
            if (!latitude.HasValue && lockerId.HasValue)
            {
                var stored = await _lockerRepo.FindAsync(lockerId.Value);
                if (stored == null || stored.IsDeleted)
                    return new PaginatedResult<EligibleMerchantDto> { Succeeded = false, StatusCode = HttpStatusCode.NotFound, Message = "Không tìm thấy locker." };
                (latitude, longitude) = (stored.Latitude, stored.Longitude);
            }
            if (!latitude.HasValue || !MerchantCoverage.HasLocation(latitude.Value, longitude!.Value))
                return PageError<EligibleMerchantDto>(MerchantCoverage.LockerLocationRequired, "Cần tọa độ locker hợp lệ (không phải 0,0).", "latitude", "longitude");
            page = Math.Max(1, page);
            take = Math.Clamp(take, 1, 100);
            var rows = await LazyServiceProvider.LazyGetRequiredService<MerchantCoverageReader>()
                .ListAsync(latitude.Value, longitude.Value, lockerId, keyword, includeIneligible);
            var eligible = rows.Count(x => x.Eligible);
            var result = Success(rows.Skip((page - 1) * take).Take(take).ToList(), rows.Count, page, take,
                eligible == 0 ? "Không có Merchant nào có bán kính phục vụ bao gồm vị trí locker." : null);
            result.Meta = new
            {
                latitude, longitude, lockerId, eligibleCount = eligible,
                code = eligible == 0 ? MerchantCoverage.NoEligibleMerchant : null,
                distanceUnit = "km", distanceDecimals = 2
            };
            return result;
        }

        // Admin: stored links outside the service radius (legacy data). They stay stored but do not take new orders.
        public async Task<PaginatedResult<LockerCoverageIssueDto>> GetCoverageIssuesAsync(int page, int take)
        {
            page = Math.Max(1, page);
            take = Math.Clamp(take, 1, 100);
            var rows = await LazyServiceProvider.LazyGetRequiredService<MerchantCoverageReader>().IssuesAsync();
            return Success(rows.Skip((page - 1) * take).Take(take).ToList(), rows.Count, page, take,
                rows.Count == 0 ? "Mọi liên kết Merchant–locker đều nằm trong bán kính phục vụ." : null);
        }

        private static PaginatedResult<T> PageError<T>(string code, string message, params string[] fields) =>
            new() { Succeeded = false, StatusCode = HttpStatusCode.BadRequest, Message = message, Meta = new { code, fields } };

        /// <summary>
        /// Service radius rule at write time. Locks each Merchant (same key as Merchant edits and order assignment) before
        /// reading its position/radius, so a concurrent radius/location change cannot let an out-of-range link through.
        /// Newly added Merchants must also have an active login and an unexpired contract.
        /// </summary>
        private async Task<BaseResponse<LockerResultDto>?> CoverageErrorAsync(Guid? lockerId, double latitude, double longitude,
            List<Guid> merchantIds, List<Guid> currentMerchantIds)
        {
            foreach (var id in merchantIds.Distinct().OrderBy(x => x))
                await Writes.LockAsync($"merchant-capacity:{id}");
            if (!MerchantCoverage.HasLocation(latitude, longitude))
                return CoverageError(MerchantCoverage.LockerLocationRequired, "Locker cần tọa độ hợp lệ để kiểm tra bán kính phục vụ.",
                    ["latitude", "longitude"], new { code = MerchantCoverage.LockerLocationRequired, fields = new[] { "latitude", "longitude" }, lockerId });
            var reader = LazyServiceProvider.LazyGetRequiredService<MerchantCoverageReader>();
            var rows = await reader.EvaluateAsync(merchantIds, latitude, longitude, currentMerchantIds);
            var failed = rows.Where(x => x.BlockedReasonCode != null).ToList();
            if (failed.Count == 0) return null;
            var code = failed.Any(x => x.BlockedReasonCode == MerchantCoverage.OutsideRadius) ? MerchantCoverage.OutsideRadius
                : failed.Any(x => x.BlockedReasonCode == MerchantCoverage.MerchantLocationUnavailable) ? MerchantCoverage.MerchantLocationUnavailable
                : "MerchantNotEligible";
            var message = code == MerchantCoverage.OutsideRadius
                ? $"Locker nằm ngoài bán kính phục vụ của: {string.Join(", ", failed.Where(x => x.BlockedReasonCode == MerchantCoverage.OutsideRadius).Select(x => $"{x.BusinessName} ({x.DistanceKm:0.##}/{x.ServiceRadiusKm} km)"))}."
                : code == MerchantCoverage.MerchantLocationUnavailable
                    ? $"Merchant chưa có tọa độ cửa hàng: {string.Join(", ", failed.Where(x => x.BlockedReasonCode == MerchantCoverage.MerchantLocationUnavailable).Select(x => x.BusinessName))}."
                    : "Merchant phụ trách không tồn tại hoặc không đủ điều kiện nhận locker.";
            return CoverageError(code, message, ["merchantIds"], new
            {
                code, fields = new[] { "merchantIds" }, lockerId, latitude, longitude,
                merchants = failed.Select(x => new { x.MerchantId, x.BusinessName, x.DistanceKm, x.ServiceRadiusKm, x.BlockedReasonCode })
            });
        }

        private static BaseResponse<LockerResultDto> CoverageError(string code, string message, string[] fields, object meta) => new()
        {
            Succeeded = false, StatusCode = HttpStatusCode.BadRequest, Message = message,
            Errors = fields.ToDictionary(x => x, _ => new[] { message }), Meta = meta
        };

        private static BaseResponse<LockerResultDto> NoEligibleMerchant() => CoverageError(MerchantCoverage.NoEligibleMerchant,
            "Không có Merchant đang hoạt động nào có bán kính phục vụ bao gồm vị trí locker; chưa thể đưa locker vào phục vụ.",
            ["merchantIds"], new { code = MerchantCoverage.NoEligibleMerchant, fields = new[] { "merchantIds" }, reasons = new[] { "NoActiveMerchantWithinServiceRadius" } });

        private static List<Guid> MerchantIdsOf(CreateLockerCommand command) =>
            command.MerchantIds is { Count: > 0 } ids ? ids
            : command.MerchantId.HasValue ? [command.MerchantId.Value] : [];

        // Merchants only see lockers they are assigned to (UC 2.5); Admin sees all.
        private async Task<bool> InScopeAsync(Guid lockerId) =>
            !ScopeMerchantId.HasValue ||
            await _linkRepo.AnyAsync(x => x.LockerId == lockerId && x.MerchantId == ScopeMerchantId.Value);

        private async Task ReplaceMerchantsAsync(Guid lockerId, List<Guid> merchantIds)
        {
            var existing = await _linkRepo.GetListAsync(x => x.LockerId == lockerId);
            await _linkRepo.DeleteManyAsync(existing, autoSave: true);
            await _linkRepo.InsertManyAsync(merchantIds.Select((id, i) => new LockerMerchant(GuidGenerator.Create())
            {
                LockerId = lockerId,
                MerchantId = id,
                Priority = i + 1
            }), autoSave: true);
        }

        private async Task FillNamesAsync(List<LockerResultDto> lockers)
        {
            var lockerIdsForLinks = lockers.Select(x => x.Id).ToList();
            var links = await _linkRepo.GetListAsync(x => lockerIdsForLinks.Contains(x.LockerId));
            var merchantIds = links.Select(x => x.MerchantId).Distinct().ToList();
            var areaIds = lockers.Where(x => x.ServiceAreaId.HasValue).Select(x => x.ServiceAreaId!.Value).Distinct().ToList();
            var merchants = (await _merchantRepo.GetListAsync(x => merchantIds.Contains(x.Id))).ToDictionary(x => x.Id, x => x.BusinessName);
            var areas = (await _areaRepo.GetListAsync(x => areaIds.Contains(x.Id))).ToDictionary(x => x.Id, x => x.Name);
            var lockerIds = lockers.Select(x => x.Id).ToList();
            // Projected list rows skip the images column: read it for this page only, keeping the stored order.
            var images = (await AsyncExecuter.ToListAsync((await _lockerRepo.GetQueryableAsync())
                    .Where(x => lockerIds.Contains(x.Id)).Select(x => new { x.Id, x.Images })))
                .ToDictionary(x => x.Id, x => ReadImages(x.Images));
            var entities = await _lockerRepo.GetListAsync(x => lockerIds.Contains(x.Id));
            var pending = (await _orderRepo.GetQueryableAsync()).Where(o => !o.IsDeleted &&
                (o.Status == WashOrderStatus.Cancelled ? o.CancelledGoodsStatus == CancelledGoodsStatus.AtDepositLocker || o.CancelledGoodsStatus == CancelledGoodsStatus.AtReturnLocker :
                    o.Status != WashOrderStatus.Completed && o.Status != WashOrderStatus.MovedToStorage));
            var blocking = await AsyncExecuter.ToListAsync(pending.Where(o => lockerIds.Contains(o.LockerId)).Select(o => o.LockerId)
                .Concat(pending.Where(o => o.ReturnLockerId.HasValue && lockerIds.Contains(o.ReturnLockerId.Value)).Select(o => o.ReturnLockerId!.Value)).Distinct());
            // Projected list rows do not load boxes, so count empty boxes here (UC 3.4.1 "Số ô trống").
            var empty = (await AsyncExecuter.ToListAsync((await _boxRepo.GetQueryableAsync())
                    .Where(b => lockerIds.Contains(b.LockerId) && !b.IsDeleted && b.Status == LockerBoxStatus.Available)
                    .GroupBy(b => b.LockerId).Select(g => new { LockerId = g.Key, Count = g.Count() })))
                .ToDictionary(x => x.LockerId, x => x.Count);
            foreach (var dto in lockers)
            {
                var entity = entities.First(x => x.Id == dto.Id);
                dto.Version = Version(entity, links.Where(x => x.LockerId == dto.Id));
                dto.CanDelete = CurrentUser.IsInRole("Admin") && entity.AvailableBoxes == entity.TotalBoxes && !blocking.Contains(dto.Id);
                dto.EmptyBoxesCount = empty.GetValueOrDefault(dto.Id);
                dto.ImageUrls = images.GetValueOrDefault(dto.Id) ?? [];
                dto.Merchants = links.Where(x => x.LockerId == dto.Id).OrderBy(x => x.Priority)
                    .Select(x => new LockerMerchantDto
                    {
                        MerchantId = x.MerchantId,
                        BusinessName = merchants.GetValueOrDefault(x.MerchantId, string.Empty),
                        Priority = x.Priority
                    }).ToList();
                dto.ServiceAreaName = dto.ServiceAreaId.HasValue ? areas.GetValueOrDefault(dto.ServiceAreaId.Value) : null;
            }
        }

        private async Task<string> VersionAsync(Locker locker) => Version(locker, await _linkRepo.GetListAsync(x => x.LockerId == locker.Id));
        private static string Version(Locker x, IEnumerable<LockerMerchant> links) => AdministrativeWriteGuard.Version(new
        {
            x.Id, x.Name, x.Code, x.Address, x.Ward, x.District, x.City, x.Latitude, x.Longitude, x.Status, x.LockerType,
            x.Description, x.ServiceAreaId, Images = ReadImages(x.Images), x.IsDeleted,
            Merchants = links.OrderBy(l => l.Priority).ThenBy(l => l.MerchantId).Select(l => new { l.MerchantId, l.Priority })
        });

        private static List<string> ReadImages(string? json)
        {
            if (string.IsNullOrWhiteSpace(json))
                return [];
            try
            {
                return JsonSerializer.Deserialize<List<string>>(json) ?? [];
            }
            catch (JsonException)
            {
                return [];
            }
        }

        public async Task<BaseResponse<LockerSummaryDto>> GetSummaryAsync(Guid? merchantId)
        {
            var scope = ScopeMerchantId ?? merchantId;
            // Both counts in one repeatable-read transaction so lockers and boxes describe the same moment.
            using var uow = UnitOfWorkManager.Begin(requiresNew: true, isTransactional: true,
                isolationLevel: IsolationLevel.RepeatableRead);
            var links = await _linkRepo.GetQueryableAsync();
            var lockers = (await _lockerRepo.GetQueryableAsync()).Where(x => !x.IsDeleted);
            if (scope.HasValue)
                lockers = lockers.Where(x => links.Any(l => l.LockerId == x.Id && l.MerchantId == scope.Value));
            var byStatus = await AsyncExecuter.ToListAsync(lockers.GroupBy(x => x.Status)
                .Select(g => new { Status = g.Key, Count = g.Count() }));
            var lockerIds = lockers.Select(x => x.Id);
            var boxes = await AsyncExecuter.ToListAsync((await _boxRepo.GetQueryableAsync())
                .Where(b => !b.IsDeleted && lockerIds.Contains(b.LockerId))
                .GroupBy(b => b.Status).Select(g => new { Status = g.Key, Count = g.Count() }));
            await uow.CompleteAsync();
            int L(LockerStatus s) => byStatus.Where(x => x.Status == s).Sum(x => x.Count);
            int B(LockerBoxStatus s) => boxes.Where(x => x.Status == s).Sum(x => x.Count);
            return Success(new LockerSummaryDto
            {
                TotalLockers = byStatus.Sum(x => x.Count),
                ActiveLockers = L(LockerStatus.Active),
                MaintenanceLockers = L(LockerStatus.Maintenance),
                InactiveLockers = L(LockerStatus.Inactive),
                TotalBoxes = boxes.Sum(x => x.Count),
                AvailableBoxes = B(LockerBoxStatus.Available),
                OccupiedBoxes = B(LockerBoxStatus.Occupied),
                ReservedBoxes = B(LockerBoxStatus.Reserved),
                MaintenanceBoxes = B(LockerBoxStatus.Maintenance),
                GeneratedAt = DateTime.UtcNow
            });
        }

        private static PaginatedResult<LockerUsageDto> UsageError(HttpStatusCode status, string message) => new()
        {
            Succeeded = false, StatusCode = status, Message = message
        };

        public async Task<PaginatedResult<LockerUsageDto>> GetUsageHistoryAsync(Guid id, LockerUsageQuery query)
        {
            const long maxUnix = BaseFilterQuery.MaxUnixSeconds;
            if (query.FromDate is < 0 or > maxUnix || query.ToDate is < 0 or > maxUnix)
                return UsageError(HttpStatusCode.BadRequest, "Khoảng ngày không hợp lệ (fromDate/toDate là Unix giây, không âm).");
            if (query.FromDate is > 0 && query.ToDate is > 0 && query.FromDate > query.ToDate)
                return UsageError(HttpStatusCode.BadRequest, "Ngày bắt đầu phải trước hoặc bằng ngày kết thúc.");
            var locker = await _lockerRepo.FindAsync(id);
            if (locker == null || locker.IsDeleted || !await InScopeAsync(locker.Id))
                return UsageError(HttpStatusCode.NotFound, "Không tìm thấy thông tin tủ Locker!");
            // A box of another locker is an input error, not an empty history; deleted boxes keep their history.
            if (query.BoxId.HasValue && !await _boxRepo.AnyAsync(x => x.Id == query.BoxId.Value && x.LockerId == id))
                return UsageError(HttpStatusCode.BadRequest, "Ô tủ không thuộc locker này.");

            var page = Math.Max(1, query.Page); var take = Math.Clamp(query.Take, 1, 100);
            DateTime? from = query.FromDate is > 0 ? DateTimeOffset.FromUnixTimeSeconds(query.FromDate.Value).UtcDateTime : null;
            DateTime? to = query.ToDate is > 0 ? DateTimeOffset.FromUnixTimeSeconds(query.ToDate.Value).UtcDateTime : null;
            using var snapshot = UnitOfWorkManager.Begin(requiresNew: true, isTransactional: true, isolationLevel: IsolationLevel.RepeatableRead);
            var (rows, total) = await LazyServiceProvider.LazyGetRequiredService<ILockerUsageReader>().ReadAsync(id, ScopeMerchantId, query.BoxId, from, to, page, take);
            var dtos = rows.Select(x => new LockerUsageDto { UsageId = $"{x.OrderId}:{x.UsageType}", OrderId = x.OrderId, OrderCode = x.OrderCode,
                BoxId = x.BoxId, BoxNumber = x.BoxNumber, UsageType = x.UsageType, PutInAt = x.PutInAt, TakenOutAt = x.TakenOutAt, OrderStatus = (WashOrderStatus)x.OrderStatus }).ToList();
            await snapshot.CompleteAsync();
            return Success(dtos, total, page, take, total == 0 ? "Locker này chưa được sử dụng." : null);
        }
        public async Task<BaseResponse<List<ColumnFilterDistinctValueDto>>> GetColumnDistinctValuesAsync(string fieldName, LockerFilterQuery query)
        {
            var merchantId = ScopeMerchantId;
            var links = await _linkRepo.GetQueryableAsync();
            var result = await _lockerRepo.GetColumnDistinctValuesAsync(fieldName, query,
                merchantId.HasValue ? q => q.Where(x => links.Any(l => l.LockerId == x.Id && l.MerchantId == merchantId.Value)) : null);
            return Success(result);
        }
    }
}
