using System;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Threading.Tasks;
using Volo.Abp.Auditing;
using Volo.Abp.Domain.Repositories;
using Volo.Abp.Uow;
using WashGo.Application.Contracts.Features.AuthContracts.Commands;
using WashGo.Application.Contracts.Features.AuthContracts.Results;
using WashGo.Application.Contracts.Features.AuthContracts.Services;
using WashGo.Application.Features.AuditApplication.Services;
using WashGo.Core.Domain.Shared.Bases;
using WashGo.Domain.Entities.Audit;
using WashGo.Domain.Entities.Identity;
using WashGo.Domain.Entities.WashOrder.Interfaces;
using WashGo.Domain.Shared.Enums;
using PasswordHasher = global::BCrypt.Net.BCrypt;
using System.Linq.Expressions;
using WashGo.Application.Contracts.Features.AuthContracts.Queries;

namespace WashGo.Application.Features.AuthApplication.Services
{
    public class AccountSecurityAppService : WashGoAppService, IAccountSecurityAppService
    {
        /// <summary>Wrong current passwords allowed per account in the window before change-password is blocked.</summary>
        private const int MaxFailedChanges = 5;
        private static readonly TimeSpan FailedWindow = TimeSpan.FromMinutes(15);

        private readonly IRepository<User, Guid> _userRepo;
        private readonly IRepository<RefreshToken, Guid> _tokenRepo;
        private readonly IRepository<AuditLog, Guid> _auditRepo;
        private readonly IWashOrderRepository _locks;

        public AccountSecurityAppService(IRepository<User, Guid> userRepo, IRepository<RefreshToken, Guid> tokenRepo,
            IRepository<AuditLog, Guid> auditRepo, IWashOrderRepository locks)
        {
            _userRepo = userRepo;
            _tokenRepo = tokenRepo;
            _auditRepo = auditRepo;
            _locks = locks;
        }

        public async Task<BaseResponse<SecurityStatusDto>> GetStatusAsync(Guid userId, Guid sessionId)
        {
            var user = await _userRepo.FindAsync(userId);
            if (user == null)
                return NotFound<SecurityStatusDto>("Không tìm thấy tài khoản.");
            var now = DateTime.UtcNow;
            return Success(new SecurityStatusDto
            {
                HasPassword = !string.IsNullOrEmpty(user.PasswordHash),
                PasswordChangedAt = Utc(user.PasswordChangedAt),
                LastLoginAt = Utc(user.LastLoginAt),
                GoogleLinked = user.AuthProvider == AuthProvider.Google,
                TwoFactorSupported = false,
                TwoFactorEnabled = false,
                ActiveSessions = await _tokenRepo.CountAsync(x => x.UserId == userId && !x.IsRevoked && x.ExpiryDate > now)
            });
        }

        [DisableAuditing]
        public async Task<BaseResponse<bool>> ChangePasswordAsync(Guid userId, Guid sessionId, ChangePasswordCommand command)
        {
            using var uow = UnitOfWorkManager.Begin(requiresNew: true, isTransactional: true);
            var user = await FindUserForPasswordChangeAsync(userId);
            if (user == null || user.IsDeleted || !user.IsActive)
                return NotFound<bool>("Không tìm thấy tài khoản.");
            var result = await ChangePasswordInUnitOfWorkAsync(user, sessionId, command.CurrentPassword, command.NewPassword,
                revokeOtherSessions: command.RevokeOtherSessions, confirmationMatches: command.NewPassword == command.ConfirmNewPassword);
            await uow.CompleteAsync();
            return result;
        }

        internal async Task<User?> FindUserForPasswordChangeAsync(Guid userId)
        {
            await _locks.AcquireLockAsync($"account-password:{userId:D}");
            return await _userRepo.FindAsync(userId);
        }

        // The caller owns the transaction, including completion on failure to persist the audit attempt.
        internal async Task<BaseResponse<bool>> ChangePasswordInUnitOfWorkAsync(User user, Guid sessionId, string currentPassword,
            string newPassword, bool revokeOtherSessions = true, bool confirmationMatches = true)
        {
            if (string.IsNullOrEmpty(user.PasswordHash))
                return BadRequest<bool>("Tài khoản đăng nhập bằng Google chưa có mật khẩu; hãy dùng Quên mật khẩu để tạo mật khẩu.");

            // Repeated wrong current passwords are counted from the audit trail (survives restarts, shared by all servers).
            var since = DateTime.UtcNow - FailedWindow;
            var failures = await _auditRepo.CountAsync(x => x.ActorId == user.Id && x.Module == "Auth" && x.Action == "ChangePassword" &&
                                                            x.Result == AuditResult.Failed && x.ErrorCode == "WrongCurrentPassword" &&
                                                            x.OccurredAt >= since);
            if (failures >= MaxFailedChanges)
                return new BaseResponse<bool>
                {
                    Succeeded = false, StatusCode = HttpStatusCode.TooManyRequests,
                    Message = $"Bạn đã nhập sai mật khẩu hiện tại quá {MaxFailedChanges} lần. Vui lòng thử lại sau {FailedWindow.TotalMinutes:0} phút."
                };
            if (string.IsNullOrEmpty(currentPassword) || !PasswordHasher.Verify(currentPassword, user.PasswordHash))
            {
                await Audit.LogAsync(new AuditEntry("Auth", "ChangePassword", "User", user.Id.ToString(), user.Email)
                {
                    ActorId = user.Id, Result = AuditResult.Failed, ErrorCode = "WrongCurrentPassword"
                });
                return BadRequest<bool>("Mật khẩu hiện tại không đúng.");
            }
            var passwordError = AuthAppService.ValidatePassword(newPassword);
            if (passwordError != null)
                return BadRequest<bool>(passwordError);
            if (!confirmationMatches)
                return BadRequest<bool>("Xác nhận mật khẩu mới không khớp.");
            if (PasswordHasher.Verify(newPassword, user.PasswordHash))
                return BadRequest<bool>("Mật khẩu mới phải khác mật khẩu hiện tại.");

            var now = DateTime.UtcNow;
            user.PasswordHash = PasswordHasher.HashPassword(newPassword);
            user.PasswordChangedAt = now;
            user.UpdatedAt = now;
            await _userRepo.UpdateAsync(user, autoSave: true);
            var key = await KeyOfAsync(sessionId);
            var revoked = revokeOtherSessions ? await RevokeAsync(user.Id, x => x.Id != sessionId && (x.SessionKey ?? x.Id) != key) : 0;
            await Audit.LogAsync(new AuditEntry("Auth", "ChangePassword", "User", user.Id.ToString(), user.Email)
            {
                ActorId = user.Id, ChangedFields = ["password"], Details = new { revokedOtherSessions = revoked }
            });
            return Success(true, revoked > 0
                ? $"Đổi mật khẩu thành công. Đã đăng xuất {revoked} phiên khác."
                : "Đổi mật khẩu thành công.");
        }

        public async Task<BaseResponse<SessionListDto>> GetSessionsAsync(Guid userId, Guid sessionId,
            SessionListQuery query)
        {
            var page = Math.Max(1, query.Page ?? 1);
            var take = Math.Clamp(query.Take ?? 20, 1, 100);
            var now = DateTime.UtcNow;
            // One active refresh token per logical session; rotation keeps SessionKey.
            var active = (await _tokenRepo.GetQueryableAsync()).Where(x => x.UserId == userId && !x.IsRevoked && x.ExpiryDate > now);
            var total = await AsyncExecuter.CountAsync(active);
            var rows = await AsyncExecuter.ToListAsync(active.OrderByDescending(x => x.CreatedAt).ThenBy(x => x.Id).Skip((page - 1) * take).Take(take));
            var current = await _tokenRepo.FindAsync(sessionId);
            var currentKey = current == null ? (Guid?)null : current.SessionKey ?? current.Id;
            SessionDto Map(RefreshToken x) => new()
            {
                Id = x.SessionKey ?? x.Id,
                StartedAt = Utc(x.StartedAt ?? x.CreatedAt)!.Value,
                LastActiveAt = Utc(x.CreatedAt)!.Value,
                ExpiresAt = Utc(x.ExpiryDate)!.Value,
                UserAgent = x.UserAgent,
                IsCurrent = (x.SessionKey ?? x.Id) == currentKey
            };
            return Success(new SessionListDto
            {
                Total = total, Page = page, Take = take, HasMore = page * take < total,
                Current = current != null && !current.IsRevoked && current.ExpiryDate > now ? Map(current) : null,
                Items = rows.Select(Map).ToList()
            });
        }

        // Keeps the current logical session; access tokens of revoked sessions stop working on the next request.
        public async Task<BaseResponse<RevokeSessionsResultDto>> RevokeOtherSessionsAsync(Guid userId, Guid sessionId)
        {
            var key = await KeyOfAsync(sessionId);
            var revoked = await RevokeAsync(userId, x => x.Id != sessionId && (x.SessionKey ?? x.Id) != key);
            await Audit.LogAsync(new AuditEntry("Auth", "RevokeOtherSessions", "User", userId.ToString(), null)
            {
                Details = new { revoked }
            });
            return Success(new RevokeSessionsResultDto { Revoked = revoked },
                revoked == 0 ? "Không có phiên nào khác đang đăng nhập." : $"Đã đăng xuất {revoked} phiên khác.");
        }

        /// <summary>targetId is the logical session id from the list (an old token id is also accepted).</summary>
        public async Task<BaseResponse<RevokeSessionsResultDto>> RevokeSessionAsync(Guid userId, Guid sessionId, Guid targetId)
        {
            var tokens = await _tokenRepo.GetListAsync(x => x.UserId == userId && (x.Id == targetId || x.SessionKey == targetId));
            if (tokens.Count == 0)
                return NotFound<RevokeSessionsResultDto>("Không tìm thấy phiên đăng nhập.");
            // An old token id resolves to its whole chain, so a refresh in between cannot keep the device signed in.
            var keys = tokens.Select(x => x.SessionKey ?? x.Id).Distinct().ToList();
            var currentKey = await KeyOfAsync(sessionId);
            var revoked = await RevokeAsync(userId, x => keys.Contains(x.SessionKey ?? x.Id) || x.Id == targetId);
            if (revoked > 0)
                await Audit.LogAsync(new AuditEntry("Auth", "RevokeSession", "Session", keys[0].ToString(), null)
                {
                    Details = new { current = keys.Contains(currentKey) }
                });
            return Success(new RevokeSessionsResultDto { Revoked = revoked, Stale = revoked == 0 },
                revoked == 0 ? "Phiên này đã kết thúc trước đó." : keys.Contains(currentKey) ? "Đã đăng xuất phiên hiện tại." : "Đã đăng xuất phiên đã chọn.");
        }

        /// <summary>How long a re-authentication counts as "recent" for sensitive actions (Admin account management).</summary>
        public static readonly TimeSpan ReauthenticationWindow = TimeSpan.FromMinutes(10);

        public async Task<BaseResponse<ReauthenticationDto>> ReauthenticateAsync(Guid userId, Guid sessionId, ReauthenticateCommand command)
        {
            using var uow = UnitOfWorkManager.Begin(requiresNew: true, isTransactional: true);
            var user = await _userRepo.FindAsync(userId);
            var session = await _tokenRepo.FindAsync(sessionId);
            if (user == null || user.IsDeleted || !user.IsActive || session == null || session.UserId != userId || session.IsRevoked)
                return NotFound<ReauthenticationDto>("Không tìm thấy phiên đăng nhập.");
            if (string.IsNullOrEmpty(user.PasswordHash))
                return BadRequest<ReauthenticationDto>("Tài khoản chưa có mật khẩu; hãy dùng Quên mật khẩu để tạo mật khẩu trước.");
            var since = DateTime.UtcNow - FailedWindow;
            var failures = await _auditRepo.CountAsync(x => x.ActorId == userId && x.Module == "Auth" && x.Action == "Reauthenticate" &&
                                                            x.Result == AuditResult.Failed && x.OccurredAt >= since);
            if (failures >= MaxFailedChanges)
                return new BaseResponse<ReauthenticationDto>
                {
                    Succeeded = false, StatusCode = HttpStatusCode.TooManyRequests, Meta = new { code = "TooManyAttempts" },
                    Message = $"Bạn đã nhập sai mật khẩu quá {MaxFailedChanges} lần. Vui lòng thử lại sau {FailedWindow.TotalMinutes:0} phút."
                };
            if (string.IsNullOrEmpty(command.Password) || !PasswordHasher.Verify(command.Password, user.PasswordHash))
            {
                await Audit.LogAsync(new AuditEntry("Auth", "Reauthenticate", "User", user.Id.ToString(), user.Email)
                {
                    Result = AuditResult.Failed, ErrorCode = "WrongPassword"
                });
                await uow.CompleteAsync();
                return new BaseResponse<ReauthenticationDto>
                {
                    Succeeded = false, StatusCode = HttpStatusCode.BadRequest, Meta = new { code = "WrongPassword" },
                    Message = "Mật khẩu không đúng.", Errors = new() { ["password"] = ["Mật khẩu không đúng."] }
                };
            }
            var now = DateTime.UtcNow;
            session.ReauthenticatedAt = now;
            await _tokenRepo.UpdateAsync(session, autoSave: true);
            await Audit.LogAsync(new AuditEntry("Auth", "Reauthenticate", "User", user.Id.ToString(), user.Email) { Details = new { sessionId } });
            await uow.CompleteAsync();
            return Success(new ReauthenticationDto
            {
                ReauthenticatedAt = DateTime.SpecifyKind(now, DateTimeKind.Utc),
                ReauthenticatedUntil = DateTime.SpecifyKind(now + ReauthenticationWindow, DateTimeKind.Utc),
                ValidForSeconds = (int)ReauthenticationWindow.TotalSeconds
            }, "Đã xác thực lại.");
        }

        private async Task<Guid> KeyOfAsync(Guid tokenId)
        {
            var token = await _tokenRepo.FindAsync(tokenId);
            return token?.SessionKey ?? tokenId;
        }

        private async Task<int> RevokeAsync(Guid userId, Expression<Func<RefreshToken, bool>> which)
        {
            var tokens = await AsyncExecuter.ToListAsync((await _tokenRepo.GetQueryableAsync())
                .Where(x => x.UserId == userId && !x.IsRevoked).Where(which));
            foreach (var token in tokens)
                token.IsRevoked = true;
            if (tokens.Count > 0)
                await _tokenRepo.UpdateManyAsync(tokens, autoSave: true);
            return tokens.Select(x => x.SessionKey ?? x.Id).Distinct().Count();
        }

        private static DateTime? Utc(DateTime? value) => value.HasValue ? DateTime.SpecifyKind(value.Value, DateTimeKind.Utc) : null;
    }
}
