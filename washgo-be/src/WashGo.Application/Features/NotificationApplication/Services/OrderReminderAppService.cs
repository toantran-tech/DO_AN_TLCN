using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Volo.Abp.Domain.Repositories;
using WashGo.Application.Contracts.Features.NotificationContracts.Results;
using WashGo.Application.Contracts.Features.NotificationContracts.Services;
using WashGo.Application.Features.OrderAssignmentApplication.Services;
using WashGo.Application.Features.PaymentApplication.Services;
using WashGo.Application.Features.SystemSettingApplication.Services;
using WashGo.Core.Domain.Shared.Bases;
using WashGo.Domain.Entities.Locker.Interfaces;
using WashGo.Domain.Entities.Notification;
using WashGo.Domain.Entities.SystemConfig;
using WashGo.Domain.Entities.WashOrder;
using WashGo.Domain.Entities.WashOrder.Interfaces;
using WashGo.Domain.Shared.Enums;
using System.Globalization;

namespace WashGo.Application.Features.NotificationApplication.Services
{
    /// <summary>
    /// Nhắc nhở theo thời gian (bảng thông báo real-time trong tài liệu tổng hợp chức năng).
    /// Các mốc lấy từ cấu hình SLA (UC 3.9); mỗi lời nhắc có khóa riêng trong <see cref="ReminderLog"/>
    /// nên quét lặp lại không gửi trùng. Đơn đã đổi trạng thái thì không còn khớp điều kiện và không bị nhắc.
    /// </summary>
    public class OrderReminderAppService : WashGoAppService, IOrderReminderAppService
    {
        /// <summary>Shipper được nhắc nếu sau ngần này phút kể từ khi phân công vẫn chưa lấy đồ.</summary>
        public const int ShipperCollectReminderMinutes = 30;
        private const int DepositReminderBeforeMinutes = 15;
        private static readonly TimeSpan VietnamOffset = TimeSpan.FromHours(7);

        private readonly IWashOrderRepository _orderRepo;
        private readonly ILockerRepository _lockerRepo;
        private readonly IRepository<ReminderLog, Guid> _logRepo;
        private readonly NotificationPublisher _notifications;
        private readonly SystemSettingProvider _settings;
        private readonly UnpaidOrderStorageMover _unpaidStorage;
        private readonly Dictionary<string, int> _sent = [];
        private readonly Dictionary<Guid, long> _observed = [];

        public OrderReminderAppService(
            IWashOrderRepository orderRepo,
            ILockerRepository lockerRepo,
            IRepository<ReminderLog, Guid> logRepo,
            NotificationPublisher notifications,
            SystemSettingProvider settings,
            UnpaidOrderStorageMover unpaidStorage)
        {
            _orderRepo = orderRepo;
            _lockerRepo = lockerRepo;
            _logRepo = logRepo;
            _notifications = notifications;
            _settings = settings;
            _unpaidStorage = unpaidStorage;
        }

        public async Task<BaseResponse<ReminderRunResultDto>> RunAsync()
        {
            var now = DateTime.UtcNow;
            var settings = await _settings.GetAsync();
            _sent.Clear();
            _observed.Clear();
            // All scanners share this transaction-scoped lock; inbox/claim/outbox commit together.
            await _orderRepo.AcquireLockAsync("reminder-scan");

            await RemindDepositAsync(now, settings);
            await RemindCollectionAsync(now, settings);
            await RemindReturnAsync(now, settings);
            await RemindPickupAsync(now, settings);
            await RemindPaymentAsync(now);
            await RemindStorageTasksAsync(now);

            return Success(new ReminderRunResultDto { RanAt = now, Sent = new(_sent), Total = _sent.Values.Sum() },
                "Đã quét nhắc nhở.");
        }

        /// <summary>
        /// Earliest future moment at which any rule scanned by <see cref="RunAsync"/> can newly fire. Everything already due
        /// was handled by the last scan, and changes to orders or settings wake the worker on commit, so the worker can
        /// sleep until this time instead of scanning every minute. Mirrors the thresholds of the Remind* methods.
        /// </summary>
        [Volo.Abp.RemoteService(false)]
        public async Task<DateTime?> GetNextDueAtAsync()
        {
            var now = DateTime.UtcNow;
            var settings = await _settings.GetAsync();
            DateTime? next = null;
            void At(DateTime when) { if (when > now && (next == null || when < next)) next = when; }

            var since = new DateTimeOffset(now.AddDays(-1)).ToUnixTimeSeconds();
            var watched = await AsyncExecuter.ToListAsync((await _orderRepo.GetQueryableAsync()).Where(x => !x.IsDeleted && (
                x.Status == WashOrderStatus.Pending && x.CreatedOn > since ||
                x.Status == WashOrderStatus.CollectionShipperAssigned && x.ShipperAssignedAt != null ||
                x.Status == WashOrderStatus.Deposited && x.MerchantId == null && x.DepositedAt != null ||
                WashOrderStatusFlow.AtDepositLocker.Contains(x.Status) && x.CollectionDeadlineAt != null ||
                WashOrderStatusFlow.PaidAtMerchant.Contains(x.Status) && x.PaidAt != null ||
                x.Status == WashOrderStatus.AwaitingPayment && x.PaymentStatus == PaymentStatus.Unpaid && x.PaymentDeadline != null ||
                x.Status == WashOrderStatus.ReadyToReturn && x.PickupDeadline != null)));

            var anyPickupOverdue = false;
            foreach (var o in watched)
            {
                var policy = OrderOperationalPolicy.Resolve(o, settings);
                if (o.Status == WashOrderStatus.Pending && o.CreatedOn > since)
                {
                    var deadline = OrderDepositRules.DeadlineOf(o, policy.DepositWindowMinutes);
                    var window = deadline - DateTimeOffset.FromUnixTimeSeconds(o.CreatedOn).UtcDateTime;
                    At(deadline - TimeSpan.FromMinutes(Math.Min(DepositReminderBeforeMinutes, window.TotalMinutes / 2.0)));
                    At(deadline);
                }
                if (o.Status == WashOrderStatus.CollectionShipperAssigned && o.ShipperId != null &&
                    o.AssignedTaskType == DeliveryTaskType.Collect && o.ShipperAssignedAt is { } assigned)
                    At(assigned.AddMinutes(ShipperCollectReminderMinutes));
                if (o.Status == WashOrderStatus.Deposited && o.MerchantId == null && o.DepositedAt is { } deposited)
                    At(deposited.AddMinutes(OrderAssignmentRules.AssignmentOverdueMinutes));
                if (WashOrderStatusFlow.AtDepositLocker.Contains(o.Status) && o.CollectionDeadlineAt is { } collectBy)
                    At(collectBy);
                if (WashOrderStatusFlow.PaidAtMerchant.Contains(o.Status) && o.PaidAt is { } paid)
                {
                    var sla = TimeSpan.FromHours(policy.MerchantReturnSlaHours);
                    At(Later(paid.AddMinutes(30), paid + sla / 2));
                    At(Later(paid.AddHours(1), paid + sla));
                }
                if (o.Status == WashOrderStatus.AwaitingPayment && o.PaymentStatus == PaymentStatus.Unpaid && o.PaymentDeadline is { } payBy)
                {
                    At(payBy.AddHours(-UnpaidOrderStorageMover.ReminderBeforeHours));
                    At(payBy);
                }
                if (o.Status == WashOrderStatus.ReadyToReturn && o.PickupDeadline is { } pickBy)
                {
                    At(pickBy.AddHours(-policy.FreePickupHours / 2.0));
                    At(pickBy);
                    // Overdue fee messages are sent once per started day (days 1-3).
                    At(pickBy.AddHours(24));
                    At(pickBy.AddHours(48));
                    At(pickBy.AddHours(SystemSetting.StorageTransferAfterHours));
                    anyPickupOverdue |= now >= pickBy;
                }
            }
            // The overdue summary for Admin is keyed by Vietnamese calendar day.
            if (anyPickupOverdue) At((now + VietnamOffset).Date.AddDays(1) - VietnamOffset);

            var cycles = LazyServiceProvider.LazyGetRequiredService<IRepository<OrderStorageCycle, Guid>>();
            var inbound = await AsyncExecuter.MinAsync((await cycles.GetQueryableAsync())
                .Where(x => (x.State == StorageCycleState.AwaitingCollection || x.State == StorageCycleState.InboundTransit) && x.TransferDeadline > now)
                .Select(x => x.TransferDeadline));
            if (inbound is { } transferBy) At(transferBy);
            var requests = LazyServiceProvider.LazyGetRequiredService<IRepository<StorageReturnRequest, Guid>>();
            var outbound = await AsyncExecuter.MinAsync((await requests.GetQueryableAsync())
                .Where(x => x.Deadline > now && (x.State == StorageReturnState.Requested || x.State == StorageReturnState.Assigned || x.State == StorageReturnState.InTransit))
                .Select(x => (DateTime?)x.Deadline));
            if (outbound is { } returnBy) At(returnBy);

            // Rules compare with "<" or ">" so wake just after the threshold.
            return next?.AddSeconds(1);
        }

        private static DateTime Later(DateTime a, DateTime b) => a > b ? a : b;

        private async Task RemindStorageTasksAsync(DateTime now)
        {
            var cycleRepo = LazyServiceProvider.LazyGetRequiredService<IRepository<OrderStorageCycle, Guid>>();
            var requestRepo = LazyServiceProvider.LazyGetRequiredService<IRepository<StorageReturnRequest, Guid>>();
            var inbound = (await cycleRepo.GetListAsync(x => (x.State == StorageCycleState.AwaitingCollection || x.State == StorageCycleState.InboundTransit) && x.TransferDeadline < now))
                .Select(x => new { x.OrderId, Key = $"storage-in:{x.Id}", Deadline = x.TransferDeadline!.Value });
            var outbound = (await requestRepo.GetListAsync(x => x.Deadline < now && (x.State == StorageReturnState.Requested || x.State == StorageReturnState.Assigned || x.State == StorageReturnState.InTransit)))
                .Select(x => new { x.OrderId, Key = $"storage-out:{x.Id}", x.Deadline });
            foreach (var item in inbound.Concat(outbound))
            {
                if (!await ClaimAsync("storage-sla", item.Key, item.OrderId, now)) continue;
                var order = await _orderRepo.FindAsync(item.OrderId);
                if (order == null || order.IsDeleted) continue;
                var content = $"Đơn #{order.OrderCode} trễ SLA giao nhận kho; vẫn cho phép thực hiện, cần điều phối hỗ trợ.";
                await _notifications.SendToAdminsAsync(NotificationType.SlaWarning, "Trễ SLA kho", content, "order", order.Id);
                await _notifications.SendAsync([order.MerchantId], NotificationType.SlaWarning, "Trễ SLA kho", content, "order", order.Id);
            }
        }

        /// <summary>Ghi khóa trước khi gửi; khóa đã tồn tại nghĩa là lời nhắc này đã gửi ở lần quét trước.</summary>
        private async Task<bool> ClaimAsync(string kind, string key, Guid? orderId, DateTime now)
        {
            if (orderId.HasValue)
            {
                await _orderRepo.GetForUpdateAsync(orderId.Value);
                // Scalar projection bypasses tracked instances loaded earlier in this scan.
                var current = await AsyncExecuter.FirstOrDefaultAsync((await _orderRepo.GetQueryableAsync()).Where(x => x.Id == orderId.Value && !x.IsDeleted)
                    .Select(x => new { x.Id, x.Status, x.PaymentStatus, x.Revision, x.DepositDeadline, x.PaymentDeadline, x.PickupDeadline, x.ActiveStorageCycleId }));
                if (current == null || _observed.TryGetValue(current.Id, out var revision) && revision != current.Revision) return false;
                if ((kind.StartsWith("deposit") && current.Status != WashOrderStatus.Pending) ||
                    ((kind.StartsWith("pickup") || kind is "overdue-fee" or "storage-due") && current.Status != WashOrderStatus.ReadyToReturn) ||
                    (kind.StartsWith("payment") && (current.Status != WashOrderStatus.AwaitingPayment || current.PaymentStatus != PaymentStatus.Unpaid))) return false;
                // A fresh deadline/cycle gets fresh claims; a later return cycle cannot lose its reminders.
                var due = kind.StartsWith("deposit") ? current.DepositDeadline : kind.StartsWith("payment") ? current.PaymentDeadline : current.PickupDeadline;
                if ((kind.Contains("expired") || kind.Contains("overdue")) && due > now) return false;
                if (kind == "storage-sla")
                {
                    var parts = key.Split(':');
                    if (parts.Length != 2 || !Guid.TryParse(parts[1], out var resource)) return false;
                    var valid = parts[0] == "storage-in"
                        ? await LazyServiceProvider.LazyGetRequiredService<IRepository<OrderStorageCycle, Guid>>().AnyAsync(x => x.Id == resource && x.Id == current.ActiveStorageCycleId && x.TransferDeadline < now && (x.State == StorageCycleState.AwaitingCollection || x.State == StorageCycleState.InboundTransit))
                        : await LazyServiceProvider.LazyGetRequiredService<IRepository<StorageReturnRequest, Guid>>().AnyAsync(x => x.Id == resource && x.CycleId == current.ActiveStorageCycleId && x.Deadline < now && (x.State == StorageReturnState.Requested || x.State == StorageReturnState.Assigned || x.State == StorageReturnState.InTransit));
                    if (!valid) return false;
                }
                key += $":{due?.Ticks}:{current.ActiveStorageCycleId}";
            }
            if (await _logRepo.AnyAsync(x => x.Key == key))
                return false;
            await _logRepo.InsertAsync(new ReminderLog { Key = key, OrderId = orderId, SentAt = now }, autoSave: true);
            _sent[kind] = _sent.GetValueOrDefault(kind) + 1;
            return true;
        }

        private async Task DeadlineAdminAsync(WashOrder order, string kind, NotificationType type, string title, string content, DateTime dueAt, DateTime detectedAt)
        {
            if (!await ClaimAsync(kind, $"admin-{kind}:{order.Id}", order.Id, detectedAt)) return;
            await _notifications.SendToAdminsAsync(type, title, content, "order", order.Id,
                NotificationPublisher.Message($"deadline.{kind}.admin", ("orderCode", order.OrderCode), ("dueAt", dueAt.ToString("O")), ("detectedAt", detectedAt.ToString("O"))),
                eventId: Guid.NewGuid(), dueAt: dueAt, detectedAt: detectedAt);
        }

        private async Task<List<WashOrder>> OrdersAsync(Func<IQueryable<WashOrder>, IQueryable<WashOrder>> filter)
        {
            var rows = await AsyncExecuter.ToListAsync(filter((await _orderRepo.GetQueryableAsync()).Where(x => !x.IsDeleted)).OrderBy(x => x.Id));
            foreach (var row in rows) _observed[row.Id] = row.Revision;
            return rows;
        }

        private static string Hours(double hours) => $"{Math.Max(1, (int)Math.Round(hours))} giờ";

        // Khách chưa gửi đồ: nhắc khi còn 15 phút trước hạn giữ ô (hoặc nửa thời hạn nếu thời hạn ngắn);
        // quá hạn thì báo một lần để khách hủy đơn giải phóng ô (UC 1.3.2 6b: không tự hủy đơn).
        private async Task RemindDepositAsync(DateTime now, SystemSetting s)
        {
            // Orders from the last day are enough; older pending orders expired long ago and are not announced again.
            var since = new DateTimeOffset(now.AddDays(-1)).ToUnixTimeSeconds();
            foreach (var o in await OrdersAsync(q => q.Where(x => x.Status == WashOrderStatus.Pending && x.CreatedOn > since)))
            {
                var deadline = OrderDepositRules.DeadlineOf(o, OrderOperationalPolicy.Resolve(o, s).DepositWindowMinutes);
                if (now >= deadline)
                {
                    await DeadlineAdminAsync(o, "deposit-expired-admin", NotificationType.DepositExpired, "Đơn quá hạn gửi đồ",
                        $"Đơn #{o.OrderCode} quá hạn gửi đồ; cần theo dõi ô đang giữ và hướng dẫn khách hủy đơn.", deadline, now);
                    if (await ClaimAsync("deposit-expired", $"deposit-expired:{o.Id}", o.Id, now))
                        await _notifications.SendAsync([o.CustomerId], NotificationType.DepositExpired, "Đơn đã quá hạn gửi đồ",
                            $"Đơn #{o.OrderCode} đã quá hạn gửi đồ vào {o.LockerName}, ô số {o.BoxNumber}. " +
                            "Vui lòng hủy đơn để giải phóng ô và tạo đơn mới.", "order", o.Id,
                            NotificationPublisher.Message("depositExpired.customer", ("orderCode", o.OrderCode),
                                ("lockerName", o.LockerName), ("boxNumber", o.BoxNumber), ("depositDeadline", deadline.ToString("O"))));
                    continue;
                }
                var window = deadline - DateTimeOffset.FromUnixTimeSeconds(o.CreatedOn).UtcDateTime;
                var before = TimeSpan.FromMinutes(Math.Min(DepositReminderBeforeMinutes, window.TotalMinutes / 2.0));
                if (now < deadline - before || !await ClaimAsync("deposit", $"deposit:{o.Id}", o.Id, now)) continue;
                var left = deadline - now;
                await _notifications.SendAsync([o.CustomerId], NotificationType.DepositReminder, "Nhắc nhở gửi đồ",
                    $"Bạn còn {Math.Max(1, (int)Math.Ceiling(left.TotalMinutes))} phút để gửi đồ vào {o.LockerName}, ô số {o.BoxNumber}. " +
                    "Quá hạn sẽ không thể gửi đồ cho đơn này.", "order", o.Id,
                    NotificationPublisher.Message("depositReminder.customer", ("orderCode", o.OrderCode), ("lockerName", o.LockerName),
                        ("boxNumber", o.BoxNumber), ("minutesLeft", Math.Max(1, (int)Math.Ceiling(left.TotalMinutes)).ToString())));
            }
        }

        // Đồ đã gửi nhưng chưa được lấy về tiệm: nhắc Shipper sau 30 phút, cảnh báo Merchant/Admin khi trễ SLA lấy đồ.
        private async Task RemindCollectionAsync(DateTime now, SystemSetting s)
        {
            var shipperDue = now.AddMinutes(-ShipperCollectReminderMinutes);
            foreach (var o in await OrdersAsync(q => q.Where(x => x.Status == WashOrderStatus.CollectionShipperAssigned
                         && x.ShipperId != null && x.AssignedTaskType == DeliveryTaskType.Collect
                         && x.ShipperAssignedAt != null && x.ShipperAssignedAt <= shipperDue)))
            {
                // A reassignment gets its own reminder, so the key includes the assignment time.
                if (!await ClaimAsync("shipper-collect", $"shipper-collect:{o.Id}:{o.ShipperAssignedAt!.Value.Ticks}", o.Id, now)) continue;
                await _notifications.SendAsync([await _notifications.ShipperUserIdAsync(o.ShipperId)],
                    NotificationType.ShipperCollectReminder, "Nhắc nhở lấy đồ",
                    $"Đơn #{o.OrderCode} đã chờ {ShipperCollectReminderMinutes} phút. Vui lòng đến {o.LockerName}, ô số {o.BoxNumber} để lấy đồ.",
                    "order", o.Id);
            }

            // UC 3.3: deposited orders still waiting for the Admin to pick a Merchant.
            var assignDue = now.AddMinutes(-OrderAssignmentRules.AssignmentOverdueMinutes);
            foreach (var o in await OrdersAsync(q => q.Where(x => x.Status == WashOrderStatus.Deposited
                         && x.MerchantId == null && x.DepositedAt != null && x.DepositedAt <= assignDue)))
            {
                if (!await ClaimAsync("assign-late", $"assign-late:{o.Id}", o.Id, now)) continue;
                await _notifications.SendToAdminsAsync(NotificationType.SlaWarning, "Đơn chờ phân công quá hạn",
                    $"⚠️ Đơn #{o.OrderCode} tại {o.LockerName} đã chờ phân công Merchant hơn {OrderAssignmentRules.AssignmentOverdueMinutes} phút.",
                    "order", o.Id);
            }

            // Collect SLA runs from DepositedAt through shop and Shipper assignment until the goods leave the locker.
            // Uses the stored deadline (opening hours only), so a deposit at night is not reported late before the shop opens.
            foreach (var o in await OrdersAsync(q => q.Where(x => WashOrderStatusFlow.AtDepositLocker.Contains(x.Status)
                         && x.CollectionDeadlineAt != null && x.CollectionDeadlineAt < now)))
            {
                if (!await ClaimAsync("collect-late", $"collect-late:{o.Id}", o.Id, now)) continue;
                var late = $"⚠️ Đơn #{o.OrderCode} đã quá hạn thu gom ({o.CollectionDeadlineAt!.Value.AddHours(7):HH:mm dd/MM}) nhưng chưa được lấy khỏi locker.";
                await _notifications.SendAsync([o.MerchantId], NotificationType.SlaWarning, "Cảnh báo trễ lấy đồ", late, "order", o.Id);
                await _notifications.SendToAdminsAsync(NotificationType.SlaWarning, "Cảnh báo trễ lấy đồ", late, "order", o.Id);
            }
        }

        // Đơn đã thanh toán nhưng chưa trả về locker: nhắc ở nửa SLA trả đồ, cảnh báo khi trễ SLA.
        private async Task RemindReturnAsync(DateTime now, SystemSetting s)
        {
            // Return SLA runs from PaidAt; confirming readiness or (re)assigning the Shipper does not reset it.
            var remindDue = now.AddMinutes(-30);
            foreach (var o in await OrdersAsync(q => q.Where(x => WashOrderStatusFlow.PaidAtMerchant.Contains(x.Status)
                         && x.PaidAt != null && x.PaidAt <= remindDue)))
            {
                var sla = TimeSpan.FromHours(OrderOperationalPolicy.Resolve(o, s).MerchantReturnSlaHours);
                if (o.PaidAt!.Value + sla / 2 > now) continue;
                if (!await ClaimAsync("return-remind", $"return-remind:{o.Id}", o.Id, now)) continue;
                var left = o.PaidAt!.Value + sla - now;
                await _notifications.SendAsync([o.MerchantId], NotificationType.MerchantReturnReminder, "Nhắc nhở trả đồ",
                    $"Đơn #{o.OrderCode} đã giặt xong và thanh toán. Vui lòng trả vào locker trong {Hours(left.TotalHours)} tới.",
                    "order", o.Id);
                if (o.AssignedTaskType == DeliveryTaskType.Return)
                    await _notifications.SendAsync([await _notifications.ShipperUserIdAsync(o.ShipperId)],
                        NotificationType.ShipperReturnReminder, "Nhắc nhở trả đồ",
                        $"Đơn #{o.OrderCode} đã giặt xong. Vui lòng trả vào locker.", "order", o.Id);
            }

            var lateDue = now.AddHours(-1);
            foreach (var o in await OrdersAsync(q => q.Where(x => WashOrderStatusFlow.PaidAtMerchant.Contains(x.Status)
                         && x.PaidAt != null && x.PaidAt <= lateDue)))
            {
                var policy = OrderOperationalPolicy.Resolve(o, s);
                if (o.PaidAt!.Value.AddHours(policy.MerchantReturnSlaHours) > now) continue;
                if (!await ClaimAsync("return-late", $"return-late:{o.Id}", o.Id, now)) continue;
                await _notifications.SendAsync([o.MerchantId], NotificationType.SlaWarning, "Cảnh báo trễ trả đồ",
                    $"⚠️ Đơn #{o.OrderCode} đã quá hạn trả đồ {policy.MerchantReturnSlaHours} giờ.", "order", o.Id);
                await _notifications.SendToAdminsAsync(NotificationType.SlaWarning, "Merchant trễ trả đồ",
                    $"⚠️ Merchant {o.MerchantName ?? "(chưa rõ)"} trễ trả đồ đơn #{o.OrderCode} quá {policy.MerchantReturnSlaHours} giờ.", "order", o.Id);
            }
        }

        // UC 1.2.4 7b: nhắc thanh toán 24 giờ trước hạn; quá 7 ngày chưa thanh toán thì chuyển đơn sang lưu kho.
        private async Task RemindPaymentAsync(DateTime now)
        {
            var remindFrom = now.AddHours(UnpaidOrderStorageMover.ReminderBeforeHours);
            foreach (var o in await OrdersAsync(q => q.Where(x => x.Status == WashOrderStatus.AwaitingPayment
                         && x.PaymentStatus == PaymentStatus.Unpaid && x.PaymentDeadline != null && x.PaymentDeadline <= remindFrom)))
            {
                if (now >= o.PaymentDeadline!.Value)
                {
                    if (await _unpaidStorage.MoveAsync(o.Id, now))
                        _sent["payment-storage"] = _sent.GetValueOrDefault("payment-storage") + 1;
                    else await DeadlineAdminAsync(o, "payment-overdue-admin", NotificationType.SlaWarning, "Quá hạn thanh toán cần điều phối",
                        $"Đơn #{o.OrderCode} quá hạn trả tiền nhưng chưa xác nhận được lưu giữ tại tiệm. Kiểm tra địa chỉ/dữ liệu và điều phối; chưa coi là đã nhập tiệm.", o.PaymentDeadline.Value, now);
                    continue;
                }
                if (await ClaimAsync("payment-remind", $"payment-remind:{o.Id}", o.Id, now))
                    await _notifications.SendAsync([o.CustomerId], NotificationType.AwaitingPayment, "Nhắc nhở thanh toán",
                        $"Đơn #{o.OrderCode} còn {Hours((o.PaymentDeadline.Value - now).TotalHours)} để thanh toán {o.FinalAmount:N0}đ. " +
                        "Quá hạn, đồ sẽ được chuyển sang lưu kho và tính phí lưu kho.", "order", o.Id,
                        NotificationPublisher.Message("paymentReminder.customer", ("orderCode", o.OrderCode),
                            ("amount", o.FinalAmount.ToString("0.##", CultureInfo.InvariantCulture)),
                            ("paymentDeadline", o.PaymentDeadline.Value.ToString("O"))));
            }
        }

        // Đồ đang chờ khách lấy: nhắc ở nửa thời gian miễn phí, báo quá hạn và từng ngày phí phạt, báo cần chuyển kho.
        private async Task RemindPickupAsync(DateTime now, SystemSetting s)
        {
            var orders = await OrdersAsync(q => q.Where(x => x.Status == WashOrderStatus.ReadyToReturn && x.PickupDeadline != null));
            var lockerNames = new Dictionary<Guid, string>();
            var overdueCount = 0;
            foreach (var o in orders)
            {
                var policy = OrderOperationalPolicy.Resolve(o, s);
                var deadline = o.PickupDeadline!.Value;
                var lockerId = o.ReturnLockerId ?? o.LockerId;
                if (!lockerNames.TryGetValue(lockerId, out var lockerName))
                    lockerNames[lockerId] = lockerName = (await _lockerRepo.FindAsync(lockerId))?.Name ?? o.LockerName;
                var place = $"{lockerName}, ô số {o.ReturnBoxNumber ?? o.BoxNumber}";

                if (now < deadline)
                {
                    if (now >= deadline.AddHours(-policy.FreePickupHours / 2.0) &&
                        await ClaimAsync("pickup-remind", $"pickup-remind:{o.Id}", o.Id, now))
                        await _notifications.SendAsync([o.CustomerId], NotificationType.PickupReminder, "Nhắc nhở lấy đồ",
                            $"Đồ của bạn đang chờ tại {place}. Còn {Hours((deadline - now).TotalHours)} để lấy miễn phí.", "order", o.Id,
                            NotificationPublisher.Message("pickupReminder.customer", ("orderCode", o.OrderCode), ("place", place),
                                ("pickupDeadline", deadline.ToString("O"))));
                    continue;
                }

                overdueCount++;
                await DeadlineAdminAsync(o, "pickup-overdue-admin", NotificationType.OverdueFeeApplied, "Đơn quá hạn nhận đồ",
                    $"Đơn #{o.OrderCode} đã hết thời gian nhận miễn phí tại locker; theo dõi phí và điều phối theo hạn chuyển tiệm.", deadline, now);
                var fee = OverdueFeeCalculator.Calculate(deadline, now, policy);
                var chargedDays = (int)Math.Ceiling((now - deadline).TotalHours / 24d);
                // One message per started overdue day (the first one also announces the overdue status).
                if (chargedDays <= 3 && await ClaimAsync("overdue-fee", $"overdue-fee:{o.Id}:{chargedDays}", o.Id, now))
                {
                    var content = chargedDays == 1
                        ? $"Đồ của bạn tại {place} đã quá hạn lấy miễn phí. Phí phạt lưu locker hiện tại: {fee:N0}đ và tăng theo mỗi ngày quá hạn."
                        : $"Phí phạt lưu locker quá hạn: {fee:N0}đ đã được tính cho đơn #{o.OrderCode}. Vui lòng thanh toán và lấy đồ.";
                    await _notifications.SendAsync([o.CustomerId], NotificationType.OverdueFeeApplied,
                        chargedDays == 1 ? "Đồ đã quá hạn lấy" : "Thông báo phí phạt", content, "order", o.Id,
                        NotificationPublisher.Message(chargedDays == 1 ? "overdueFee.firstDay.customer" : "overdueFee.customer",
                            ("orderCode", o.OrderCode), ("place", place), ("overdueDays", chargedDays.ToString()),
                            ("fee", fee.ToString("0.##", CultureInfo.InvariantCulture))));
                }

                if (OverdueFeeCalculator.IsTransferToStorageDue(deadline, now) &&
                    await ClaimAsync("storage-due", $"storage-due:{o.Id}", o.Id, now))
                {
                    var due = $"Đơn #{o.OrderCode} tại {place} đã quá hạn lấy đồ hơn {SystemSetting.StorageTransferAfterHours} giờ. Cần chuyển đồ về kho lưu trữ.";
                    await _notifications.SendToAdminsAsync(NotificationType.StorageTransferDue, "Cần chuyển kho", due, "order", o.Id);
                    await _notifications.SendAsync([o.MerchantId], NotificationType.StorageTransferDue, "Cần chuyển kho", due, "order", o.Id);
                }
            }

            // Daily summary for Admin, keyed by the Vietnamese calendar day.
            var today = (now + VietnamOffset).ToString("yyyy-MM-dd");
            if (overdueCount > 0 && await ClaimAsync("overdue-summary", $"overdue-summary:{today}", null, now))
                await _notifications.SendToAdminsAsync(NotificationType.OverdueSummary, "Cảnh báo đơn tồn đọng",
                    $"Có {overdueCount} đơn hàng đã quá hạn lấy đồ. Vui lòng kiểm tra.");
        }
    }
}
