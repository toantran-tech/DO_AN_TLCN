using WashGo.Application.Features.AuditApplication.Services;
using WashGo.Application.Features.AccountApplication.Services;
using System;
using System.Collections.Generic;
using System.IdentityModel.Tokens.Jwt;
using System.Linq;
using System.Net;
using System.Net.Mail;
using System.Security.Claims;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using Google.Apis.Auth;
using Microsoft.Extensions.Configuration;
using Microsoft.IdentityModel.Tokens;
using Volo.Abp.Domain.Repositories;
using Volo.Abp.Uow;
using WashGo.Application.Contracts.Features.AuthContracts.Commands;
using WashGo.Application.Contracts.Features.AuthContracts.Results;
using WashGo.Application.Contracts.Features.AuthContracts.Services;
using WashGo.Application.Features.PolicyApplication.Services;
using WashGo.Core.Domain.Common;
using WashGo.Core.Domain.Shared.Bases;
using WashGo.Domain.Entities.Identity;
using WashGo.Domain.Entities.Identity.Interfaces;
using WashGo.Domain.Entities.Partner;
using WashGo.Domain.Shared.Enums;
using WashGo.Domain.Shared.Validation;
using Microsoft.AspNetCore.Http;
using PasswordHasher = global::BCrypt.Net.BCrypt;
using Volo.Abp.Auditing;

namespace WashGo.Application.Features.AuthApplication.Services
{
    [DisableAuditing]
    public class AuthAppService : WashGoAppService, IAuthAppService
    {
        private const string VerifiedRegistrationPrefix = "verified-register:";
        private const string VerifiedPasswordResetPrefix = "verified-reset:";
        private readonly IRepository<User, Guid> _userRepo;
        private readonly IRepository<Role, Guid> _roleRepo;
        private readonly IRepository<RefreshToken, Guid> _refreshTokenRepo;
        private readonly IOtpCodeRepository _otpRepo;
        private readonly IRepository<Customer, Guid> _customerRepo;
        private readonly IConfiguration _configuration;
        private readonly IAuthEmailSender _authEmailSender;
        private readonly TermsPolicyProvider _terms;

        public AuthAppService(
            IRepository<User, Guid> userRepo,
            IRepository<Role, Guid> roleRepo,
            IRepository<RefreshToken, Guid> refreshTokenRepo,
            IOtpCodeRepository otpRepo,
            IRepository<Customer, Guid> customerRepo,
            IConfiguration configuration,
            IAuthEmailSender authEmailSender,
            TermsPolicyProvider terms)
        {
            _userRepo = userRepo;
            _roleRepo = roleRepo;
            _refreshTokenRepo = refreshTokenRepo;
            _otpRepo = otpRepo;
            _customerRepo = customerRepo;
            _configuration = configuration;
            _authEmailSender = authEmailSender;
            _terms = terms;
        }

        public async Task<BaseResponse<AuthResponseDto>> LoginAsync(LoginCommand command)
        {
            if (!IsValidEmail(command.Email) || string.IsNullOrWhiteSpace(command.Password))
            {
                return AuthFailure<AuthResponseDto>(InvalidCredentialsCode, InvalidCredentials);
            }

            var email = command.Email.Trim().ToLowerInvariant();
            // Soft-deleted accounts never sign in; their email may already belong to a new account.
            var user = await _userRepo.FirstOrDefaultAsync(u => u.Email.ToLower() == email && !u.IsDeleted);
            if (user == null)
            {
                // Only someone who proves the password of a deleted account learns that it was deleted.
                if (await DeletedAccountWithPasswordAsync(email, command.Password) is { } deleted)
                {
                    await AuditLoginFailedAsync(command.Email, deleted, AccountDeletedCode);
                    return await AccessDeniedAsync<AuthResponseDto>(deleted, DeletedMessage);
                }
                await AuditLoginFailedAsync(command.Email, user, "InvalidCredentials");
                return AuthFailure<AuthResponseDto>(InvalidCredentialsCode, InvalidCredentials);
            }

            bool isPasswordValid = false;
            if (!string.IsNullOrWhiteSpace(user.PasswordHash))
            {
                isPasswordValid = PasswordHasher.Verify(command.Password, user.PasswordHash);
            }

            // Spec order: credentials (4a), then locked account (5a), then role of the portal (6a).
            if (!isPasswordValid)
            {
                await AuditLoginFailedAsync(command.Email, user, "InvalidCredentials");
                return AuthFailure<AuthResponseDto>(InvalidCredentialsCode, InvalidCredentials);
            }

            var role = await _roleRepo.FindAsync(user.RoleId);
            var roleName = role?.Name ?? "Customer";

            if (!user.IsActive)
            {
                await AuditLoginFailedAsync(command.Email, user, "AccountLocked");
                return await AccessDeniedAsync<AuthResponseDto>(user, LockedMessage(roleName));
            }

            if (!string.IsNullOrWhiteSpace(command.Portal) &&
                !string.Equals(command.Portal.Trim(), roleName, StringComparison.OrdinalIgnoreCase))
            {
                await Audit.LogAsync(new AuditEntry("Auth", "Login", "User", user.Id.ToString(), user.Email)
                {
                    Result = AuditResult.Denied, ErrorCode = "WrongPortal",
                    ActorId = user.Id, ActorName = user.FullName, ActorRole = roleName, Details = new { portal = command.Portal.Trim() }
                });
                return BadRequest<AuthResponseDto>("Bạn không có quyền truy cập trang này.");
            }

            // Update last login
            var firstLogin = user.LastLoginAt == null;
            user.LastLoginAt = DateTime.UtcNow;
            await _userRepo.UpdateAsync(user, autoSave: true);

            var (refreshToken, sessionId) = await GenerateAndSaveRefreshTokenAsync(user.Id);
            var (accessToken, expiresAt) = GenerateJwtToken(user, roleName, sessionId);

            var result = new AuthResponseDto
            {
                AccessToken = accessToken,
                RefreshToken = refreshToken,
                ExpiresAt = expiresAt,
                User = new AuthUserDto
                {
                    Id = user.Id,
                    Email = user.Email,
                    FullName = user.FullName,
                    Phone = user.Phone,
                    Role = roleName,
                    Avatar = user.Avatar,
                    FirstLogin = firstLogin || user.RequiresPasswordChange,
                    RequiresPasswordChange = user.RequiresPasswordChange
                }
            };
            await FillTermsAsync(result.User);
            await Audit.LogAsync(new AuditEntry("Auth", "Login", "User", user.Id.ToString(), user.Email)
            {
                ActorId = user.Id, ActorName = user.FullName, ActorRole = roleName, Details = new { sessionId, portal = command.Portal }
            });

            return Success(result, "Đăng nhập thành công!");
        }

        // A failed sign-in has no signed-in actor: the attempted account (if it exists) is the actor.
        private Task AuditLoginFailedAsync(string email, User? user, string code) =>
            Audit.LogAsync(new AuditEntry("Auth", "Login", "User", user?.Id.ToString(), email.Trim().ToLowerInvariant())
            {
                Result = AuditResult.Failed, ErrorCode = code,
                ActorId = user?.Id, ActorName = user?.FullName ?? email.Trim().ToLowerInvariant(), ActorRole = user == null ? "Anonymous" : "User"
            });

        private const string InvalidCredentials = "Email hoặc mật khẩu không đúng.";
        private const string InvalidCredentialsCode = "InvalidCredentials";
        private const string AccountLockedCode = "AccountLocked";
        private const string AccountDeletedCode = "AccountDeleted";
        private const string DeletedMessage = "Tài khoản này đã bị xóa. Vui lòng liên hệ Admin.";
        private const string InvalidRefresh = "Refresh token không hợp lệ hoặc đã hết hạn.";

        /// <summary>Sign-in failure with a stable meta.code (InvalidCredentials, AccountLocked, AccountDeleted, InvalidRefreshToken).</summary>
        private static BaseResponse<T> AuthFailure<T>(string code, string message) => new()
        {
            Succeeded = false, StatusCode = HttpStatusCode.BadRequest, Message = message, Meta = new { code }
        };

        /// <summary>
        /// Locked/deleted answer for a caller who proved the account (password, Google, valid refresh token):
        /// meta.accountAccessReason is the lock or delete reason meant for the owner, or null.
        /// </summary>
        private async Task<BaseResponse<T>> AccessDeniedAsync<T>(User user, string message) => new()
        {
            Succeeded = false, StatusCode = HttpStatusCode.BadRequest, Message = message,
            Meta = new
            {
                code = user.IsDeleted ? AccountDeletedCode : AccountLockedCode,
                accountAccessReason = await LazyServiceProvider.LazyGetRequiredService<AccountAccessReasonReader>().ReasonAsync(user)
            }
        };

        /// <summary>The most recent soft-deleted accounts with this email whose password matches (never an active account).</summary>
        private async Task<User?> DeletedAccountWithPasswordAsync(string email, string password)
        {
            var deleted = (await _userRepo.GetListAsync(u => u.Email.ToLower() == email && u.IsDeleted))
                .OrderByDescending(u => u.DeletedAt).Take(3);
            return deleted.FirstOrDefault(u => !string.IsNullOrEmpty(u.PasswordHash) && PasswordHasher.Verify(password, u.PasswordHash));
        }

        // Shippers are managed by their Merchant, everyone else by the Admin (UC 1.1.2, 2.1.1, 4.1.1 5a).
        private static string LockedMessage(string roleName) => roleName == "Shipper"
            ? "Tài khoản của bạn đã bị khóa. Vui lòng liên hệ Merchant."
            : "Tài khoản của bạn đã bị khóa. Vui lòng liên hệ Admin.";

        public Task<BaseResponse<AuthResponseDto>> GoogleLoginAsync(GoogleLoginCommand command)
        {
            return GoogleLoginInternalAsync(command, allowCustomerRegistration: true);
        }

        public Task<BaseResponse<AuthResponseDto>> GoogleAdminLoginAsync(GoogleLoginCommand command)
        {
            return GoogleLoginInternalAsync(command, allowCustomerRegistration: false);
        }

        private async Task<BaseResponse<AuthResponseDto>> GoogleLoginInternalAsync(
            GoogleLoginCommand command,
            bool allowCustomerRegistration)
        {
            var (payload, errorMessage) = await ValidateGoogleIdTokenAsync(command.IdToken);
            if (payload == null)
            {
                return BadRequest<AuthResponseDto>(errorMessage!);
            }

            var email = payload.Email.Trim().ToLowerInvariant();
            // A deleted account keeps its Google subject for history but is never signed in or relinked.
            var user = await _userRepo.FirstOrDefaultAsync(u =>
                u.AuthProvider == AuthProvider.Google && u.ProviderId == payload.Subject && !u.IsDeleted);

            if (user == null)
            {
                if (!allowCustomerRegistration)
                {
                    // The Google identity is verified: a back-office account deleted with this Google link is reported as such.
                    var deletedLink = (await _userRepo.GetListAsync(u => u.AuthProvider == AuthProvider.Google && u.ProviderId == payload.Subject && u.IsDeleted))
                        .OrderByDescending(u => u.DeletedAt).FirstOrDefault();
                    if (deletedLink != null)
                        return await AccessDeniedAsync<AuthResponseDto>(deletedLink, DeletedMessage);
                    return BadRequest<AuthResponseDto>(
                        "Tài khoản quản trị này chưa được liên kết Google. Vui lòng đăng nhập bằng mật khẩu trước.");
                }

                var existingEmailUser = await _userRepo.FirstOrDefaultAsync(u => u.Email.ToLower() == email && !u.IsDeleted);
                if (existingEmailUser != null)
                {
                    var existingRole = await _roleRepo.FindAsync(existingEmailUser.RoleId);
                    if (!string.Equals(existingRole?.Name, "Customer", StringComparison.OrdinalIgnoreCase))
                        return BadRequest<AuthResponseDto>("Tài khoản này không thuộc Customer. Vui lòng dùng cổng quản trị.");
                    if (!existingEmailUser.IsActive)
                        return await AccessDeniedAsync<AuthResponseDto>(existingEmailUser, LockedMessage("Customer"));
                    if (existingEmailUser.AuthProvider == AuthProvider.Google &&
                        existingEmailUser.ProviderId != payload.Subject)
                        return BadRequest<AuthResponseDto>("Email này đã liên kết với tài khoản Google khác.");

                    // Google has verified ownership of this email, so reuse the existing Customer.
                    existingEmailUser.AuthProvider = AuthProvider.Google;
                    existingEmailUser.ProviderId = payload.Subject;
                    existingEmailUser.Avatar ??= payload.Picture;
                    user = existingEmailUser;
                }
                else
                {
                    var customerRole = await _roleRepo.FirstOrDefaultAsync(r => r.Name == "Customer");
                    if (customerRole == null)
                        return BadRequest<AuthResponseDto>("Không tìm thấy vai trò Customer trong hệ thống.");

                    user = new User(Guid.NewGuid())
                    {
                        RoleId = customerRole.Id,
                        Email = email,
                        FullName = string.IsNullOrWhiteSpace(payload.Name) ? email : payload.Name.Trim(),
                        Avatar = payload.Picture,
                        AuthProvider = AuthProvider.Google,
                        ProviderId = payload.Subject,
                        IsActive = true,
                        CreatedAt = DateTime.UtcNow,
                        UpdatedAt = DateTime.UtcNow
                    };

                    await _userRepo.InsertAsync(user, autoSave: true);

                    var customer = new Customer(user.Id)
                    {
                        LoyaltyPoints = 0,
                        TotalOrders = 0,
                        TotalSpent = 0,
                        CreatedAt = DateTime.UtcNow,
                        UpdatedAt = DateTime.UtcNow
                    };
                    await _customerRepo.InsertAsync(customer, autoSave: true);
                }
            }

            var role = await _roleRepo.FindAsync(user.RoleId);
            if (role == null)
                return BadRequest<AuthResponseDto>("Tài khoản không có vai trò hợp lệ.");
            var roleName = role.Name;
            if (!user.IsActive)
            {
                await AuditLoginFailedAsync(user.Email, user, "AccountLocked");
                return await AccessDeniedAsync<AuthResponseDto>(user, LockedMessage(roleName));
            }
            if (allowCustomerRegistration && !roleName.Equals("Customer", StringComparison.OrdinalIgnoreCase))
                return BadRequest<AuthResponseDto>("Tài khoản này không thuộc Customer. Vui lòng dùng cổng quản trị.");
            if (!allowCustomerRegistration && roleName.Equals("Customer", StringComparison.OrdinalIgnoreCase))
                return BadRequest<AuthResponseDto>("Tài khoản Customer không thể đăng nhập vào trang quản trị.");

            var firstLogin = user.LastLoginAt == null;
            user.LastLoginAt = DateTime.UtcNow;
            user.UpdatedAt = DateTime.UtcNow;
            await _userRepo.UpdateAsync(user, autoSave: true);

            var (refreshToken, sessionId) = await GenerateAndSaveRefreshTokenAsync(user.Id);
            var (accessToken, expiresAt) = GenerateJwtToken(user, roleName, sessionId);

            var googleUser = new AuthUserDto
            {
                Id = user.Id,
                Email = user.Email,
                FullName = user.FullName,
                Phone = user.Phone,
                Role = roleName,
                Avatar = user.Avatar,
                FirstLogin = firstLogin || user.RequiresPasswordChange,
                RequiresPasswordChange = user.RequiresPasswordChange
            };
            await FillTermsAsync(googleUser);
            return Success(new AuthResponseDto
            {
                AccessToken = accessToken,
                RefreshToken = refreshToken,
                ExpiresAt = expiresAt,
                User = googleUser
            }, "Đăng nhập bằng Google thành công!");
        }

        public async Task<BaseResponse<bool>> LinkGoogleAsync(Guid userId, LinkGoogleCommand command)
        {
            var user = await _userRepo.FindAsync(userId);
            if (user == null || user.IsDeleted || !user.IsActive)
            {
                return BadRequest<bool>("Tài khoản không tồn tại hoặc đã bị khóa.");
            }

            if (string.IsNullOrWhiteSpace(user.PasswordHash) ||
                string.IsNullOrWhiteSpace(command.CurrentPassword) ||
                !PasswordHasher.Verify(command.CurrentPassword, user.PasswordHash))
            {
                return BadRequest<bool>("Mật khẩu xác nhận không chính xác.");
            }

            var (payload, errorMessage) = await ValidateGoogleIdTokenAsync(command.IdToken);
            if (payload == null)
            {
                return BadRequest<bool>(errorMessage!);
            }

            var linkedUser = await _userRepo.FirstOrDefaultAsync(u =>
                u.AuthProvider == AuthProvider.Google && u.ProviderId == payload.Subject && !u.IsDeleted);
            if (linkedUser != null && linkedUser.Id != user.Id)
            {
                return BadRequest<bool>("Tài khoản Google này đã được liên kết với một tài khoản WashGo khác.");
            }

            var identityChanged = user.AuthProvider != AuthProvider.Google || user.ProviderId != payload.Subject;
            user.AuthProvider = AuthProvider.Google;
            user.ProviderId = payload.Subject;
            user.UpdatedAt = DateTime.UtcNow;
            await _userRepo.UpdateAsync(user, autoSave: true);

            // Notify only after a successful commit; SMTP failure must not undo the link.
            if (identityChanged)
            {
                var email = user.Email;
                var fullName = user.FullName;
                var googleEmail = payload.Email;
                if (UnitOfWorkManager.Current is { } uow)
                    uow.OnCompleted(async () => { await _authEmailSender.SendGoogleLinkedAsync(email, fullName, googleEmail); });
                else
                    await _authEmailSender.SendGoogleLinkedAsync(email, fullName, googleEmail);
            }

            return Success(true, "Đã liên kết Google. Lần sau bạn có thể đăng nhập bằng Google.");
        }

        public async Task<BaseResponse<AuthResponseDto>> RefreshTokenAsync(RefreshTokenCommand command)
        {
            if (string.IsNullOrWhiteSpace(command.RefreshToken))
            {
                return AuthFailure<AuthResponseDto>("InvalidRefreshToken", InvalidRefresh);
            }

            // An unknown, revoked or expired token says nothing about the account behind it.
            var tokenHash = HashRefreshToken(command.RefreshToken);
            var storedToken = await _refreshTokenRepo.FirstOrDefaultAsync(t => t.Token == tokenHash);
            if (storedToken == null || storedToken.IsRevoked || storedToken.ExpiryDate <= DateTime.UtcNow)
            {
                return AuthFailure<AuthResponseDto>("InvalidRefreshToken", InvalidRefresh);
            }

            // A still-valid token proves the earlier sign-in, so the account state may be reported.
            var user = await _userRepo.FindAsync(storedToken.UserId);
            if (user == null)
                return AuthFailure<AuthResponseDto>("InvalidRefreshToken", InvalidRefresh);
            if (user.IsDeleted)
                return await AccessDeniedAsync<AuthResponseDto>(user, DeletedMessage);
            if (!user.IsActive)
                return await AccessDeniedAsync<AuthResponseDto>(user, LockedMessage((await _roleRepo.FindAsync(user.RoleId))?.Name ?? "Customer"));

            // Revoke old token
            storedToken.IsRevoked = true;
            await _refreshTokenRepo.UpdateAsync(storedToken, autoSave: true);

            var role = await _roleRepo.FindAsync(user.RoleId);
            var roleName = role?.Name ?? "Customer";

            var (newRefreshToken, sessionId) = await GenerateAndSaveRefreshTokenAsync(user.Id, storedToken.StartedAt ?? storedToken.CreatedAt, storedToken.SessionKey ?? storedToken.Id, storedToken.ReauthenticatedAt);
            var (accessToken, expiresAt) = GenerateJwtToken(user, roleName, sessionId);

            var result = new AuthResponseDto
            {
                AccessToken = accessToken,
                RefreshToken = newRefreshToken,
                ExpiresAt = expiresAt,
                User = new AuthUserDto
                {
                    Id = user.Id,
                    Email = user.Email,
                    FullName = user.FullName,
                    Phone = user.Phone,
                    Role = roleName,
                    Avatar = user.Avatar,
                    FirstLogin = user.RequiresPasswordChange,
                    RequiresPasswordChange = user.RequiresPasswordChange
                }
            };
            await FillTermsAsync(result.User);

            return Success(result, "Làm mới phiên đăng nhập thành công!");
        }

        public async Task<BaseResponse<bool>> LogoutAsync(Guid userId, Guid sessionId, LogoutCommand command)
        {
            var currentSession = await _refreshTokenRepo.FindAsync(sessionId);
            if (currentSession != null && currentSession.UserId == userId && !currentSession.IsRevoked)
            {
                currentSession.IsRevoked = true;
                await _refreshTokenRepo.UpdateAsync(currentSession, autoSave: true);
            }

            if (!string.IsNullOrWhiteSpace(command.RefreshToken))
            {
                var tokenHash = HashRefreshToken(command.RefreshToken);
                var storedToken = await _refreshTokenRepo.FirstOrDefaultAsync(t =>
                    t.Token == tokenHash && t.UserId == userId);
                if (storedToken != null && !storedToken.IsRevoked)
                {
                    storedToken.IsRevoked = true;
                    await _refreshTokenRepo.UpdateAsync(storedToken, autoSave: true);
                }
            }

            await Audit.LogAsync(new AuditEntry("Auth", "Logout", "User", userId.ToString(), null) { ActorId = userId, Details = new { sessionId } });
            return Success(true, "Đăng xuất thành công!");
        }

        public async Task<BaseResponse<RegisterResultDto>> RegisterAsync(RegisterCommand command)
        {
            if (!IsValidEmail(command.Email))
            {
                return BadRequest<RegisterResultDto>("Email không đúng định dạng.");
            }

            var passwordError = ValidatePassword(command.Password);
            if (passwordError != null)
            {
                return BadRequest<RegisterResultDto>(passwordError);
            }
            if (command.Password != command.ConfirmPassword)
            {
                return BadRequest<RegisterResultDto>("Xác nhận mật khẩu không khớp.");
            }

            if (string.IsNullOrWhiteSpace(command.FullName) || command.FullName.Trim().Length is < 2 or > 100)
            {
                return BadRequest<RegisterResultDto>("Họ tên phải có từ 2 đến 100 ký tự.");
            }

            if (!PhoneRules.IsValid(command.Phone))
            {
                return BadRequest<RegisterResultDto>("Vui lòng nhập số điện thoại hợp lệ.");
            }

            if (string.IsNullOrWhiteSpace(command.VerificationToken))
            {
                return BadRequest<RegisterResultDto>("Vui lòng xác minh email trước khi đăng ký.");
            }

            var email = command.Email.Trim().ToLowerInvariant();
            // Same identity lock as back-office account creation: two sign-ups with one email serialise here and the
            // partial unique index (accounts not soft-deleted) is the final guard.
            var identity = LazyServiceProvider.LazyGetRequiredService<AccountIdentityGuard>();
            using var uow = UnitOfWorkManager.Begin(requiresNew: true, isTransactional: true);
            await identity.LockEmailAsync(email);
            if (await identity.EmailInUseAsync(email))
            {
                var taken = BadRequest<RegisterResultDto>($"Email '{command.Email}' đã được đăng ký.");
                taken.Errors = new() { ["email"] = [taken.Message!] };
                return taken;
            }

            var activeOtps = await _otpRepo.GetListAsync(o =>
                o.Email.ToLower() == email &&
                o.Purpose == OtpPurpose.Register &&
                !o.IsUsed &&
                o.ExpiryDate > DateTime.UtcNow);
            var validOtp = activeOtps.OrderByDescending(o => o.CreatedAt).FirstOrDefault();

            if (validOtp == null || !validOtp.CodeHash.StartsWith(VerifiedRegistrationPrefix, StringComparison.Ordinal))
            {
                return BadRequest<RegisterResultDto>("Email chưa được xác minh hoặc phiên xác minh đã hết hạn.");
            }

            if (!PasswordHasher.Verify(command.VerificationToken, validOtp.CodeHash[VerifiedRegistrationPrefix.Length..]))
            {
                return BadRequest<RegisterResultDto>("Phiên xác minh email không hợp lệ.");
            }

            // Public registration can only create Customer accounts. Merchant, Shipper
            // and Admin accounts must be provisioned by an authorized back-office flow.
            var role = await _roleRepo.FirstOrDefaultAsync(r => r.Name == "Customer");

            if (role == null)
            {
                return BadRequest<RegisterResultDto>("Không tìm thấy vai trò phù hợp trong hệ thống.");
            }

            validOtp.IsUsed = true;
            validOtp.UsedAt = DateTime.UtcNow;
            await _otpRepo.UpdateAsync(validOtp, autoSave: true);

            var passwordHash = PasswordHasher.HashPassword(command.Password);
            var userId = Guid.NewGuid();

            var user = new User(userId)
            {
                RoleId = role.Id,
                Email = email,
                PasswordHash = passwordHash,
                FullName = command.FullName.Trim(),
                Phone = command.Phone?.Trim(),
                AuthProvider = AuthProvider.Local,
                IsActive = true,
                CreatedAt = DateTime.UtcNow,
                UpdatedAt = DateTime.UtcNow
            };

            try
            {
                await _userRepo.InsertAsync(user, autoSave: true);

                // Public registration only creates Customers: create the Customer profile in the same transaction.
                var customer = new Customer(userId)
                {
                    LoyaltyPoints = 0,
                    TotalOrders = 0,
                    TotalSpent = 0,
                    CreatedAt = DateTime.UtcNow,
                    UpdatedAt = DateTime.UtcNow
                };
                await _customerRepo.InsertAsync(customer, autoSave: true);
                await uow.CompleteAsync();
            }
            catch (Exception error) when (identity.Classify(error) != null)
            {
                return AccountIdentityGuard.EmailConflict<RegisterResultDto>();
            }
            return Created(new RegisterResultDto { Id = user.Id, Email = user.Email },
                "Đăng ký tài khoản thành công! Vui lòng đăng nhập.");
        }

        public async Task<BaseResponse<bool>> SendOtpAsync(SendOtpCommand command)
        {
            if (!IsValidEmail(command.Email))
            {
                return BadRequest<bool>("Email không đúng định dạng.");
            }

            if (command.Purpose != OtpPurpose.ForgotPassword && command.Purpose != OtpPurpose.Register)
            {
                return BadRequest<bool>("Loại OTP này hiện chưa được hỗ trợ.");
            }

            if (command.Purpose == OtpPurpose.Register)
            {
                if (string.IsNullOrWhiteSpace(command.FullName) || command.FullName.Trim().Length is < 2 or > 100)
                    return BadRequest<bool>("Họ tên phải có từ 2 đến 100 ký tự.");
                if (!PhoneRules.IsValid(command.Phone))
                    return BadRequest<bool>("Vui lòng nhập số điện thoại hợp lệ.");
                var passwordError = ValidatePassword(command.Password);
                if (passwordError != null)
                    return BadRequest<bool>(passwordError);
                if (command.Password != command.ConfirmPassword)
                    return BadRequest<bool>("Xác nhận mật khẩu không khớp.");
            }

            var email = command.Email.Trim().ToLowerInvariant();
            var user = await _userRepo.FirstOrDefaultAsync(u => u.Email.ToLower() == email && !u.IsDeleted);

            if (command.Purpose == OtpPurpose.Register)
            {
                if (user != null)
                {
                    return BadRequest<bool>($"Email '{command.Email}' đã được đăng ký trong hệ thống.");
                }
            }
            else if (command.Purpose == OtpPurpose.ForgotPassword)
            {
                if (user == null)
                {
                    return BadRequest<bool>($"Email '{command.Email}' chưa được đăng ký trong hệ thống.");
                }
            }

            var activeOtps = await _otpRepo.GetListAsync(o =>
                o.Email.ToLower() == email &&
                o.Purpose == command.Purpose &&
                !o.IsUsed &&
                o.ExpiryDate > DateTime.UtcNow);

            if (activeOtps.Any(o => o.CreatedAt > DateTime.UtcNow.AddSeconds(-60)))
            {
                return BadRequest<bool>("Vui lòng chờ 60 giây trước khi yêu cầu mã OTP mới.");
            }

            foreach (var activeOtp in activeOtps)
            {
                activeOtp.IsUsed = true;
                activeOtp.UsedAt = DateTime.UtcNow;
                await _otpRepo.UpdateAsync(activeOtp, autoSave: true);
            }

            var randomCode = RandomNumberGenerator.GetInt32(100000, 999999).ToString();
            var codeHash = PasswordHasher.HashPassword(randomCode);

            if (!await _authEmailSender.SendOtpAsync(email, randomCode, command.Purpose))
            {
                return BadRequest<bool>("Không thể gửi mã OTP lúc này. Vui lòng thử lại sau.");
            }

            var otp = new OtpCode
            {
                UserId = user?.Id,
                Email = email,
                CodeHash = codeHash,
                Purpose = command.Purpose,
                ExpiryDate = DateTime.UtcNow.AddMinutes(5),
                IsUsed = false,
                AttemptCount = 0,
                MaxAttempts = 5,
                CreatedAt = DateTime.UtcNow
            };

            await _otpRepo.InsertAsync(otp, autoSave: true);

            var successMsg = command.Purpose == OtpPurpose.Register
                ? "Mã xác thực OTP đã được gửi về email của bạn. Vui lòng kiểm tra hộp thư."
                : "Mã xác thực đặt lại mật khẩu đã được gửi về email của bạn. Vui lòng kiểm tra hộp thư.";

            return Success(true, successMsg);
        }

        public async Task<BaseResponse<VerifyOtpResultDto>> VerifyOtpAsync(VerifyOtpCommand command)
        {
            if (!IsValidEmail(command.Email) || string.IsNullOrWhiteSpace(command.Code) || command.Code.Length != 6)
            {
                return BadRequest<VerifyOtpResultDto>("Mã OTP không hợp lệ hoặc đã hết hạn.");
            }

            if (command.Purpose != OtpPurpose.ForgotPassword && command.Purpose != OtpPurpose.Register)
            {
                return BadRequest<VerifyOtpResultDto>("Loại OTP này hiện chưa được hỗ trợ.");
            }

            using var uow = UnitOfWorkManager.Begin(requiresNew: true, isTransactional: true);
            var email = command.Email.Trim().ToLowerInvariant();
            var validOtp = await _otpRepo.GetLatestActiveForUpdateAsync(email, command.Purpose);

            if (validOtp == null)
            {
                return BadRequest<VerifyOtpResultDto>("Mã OTP không hợp lệ hoặc đã hết hạn.");
            }

            if (validOtp.CodeHash.StartsWith(VerifiedRegistrationPrefix, StringComparison.Ordinal) ||
                validOtp.CodeHash.StartsWith(VerifiedPasswordResetPrefix, StringComparison.Ordinal))
            {
                return BadRequest<VerifyOtpResultDto>("Mã OTP đã được xác minh.");
            }

            if (validOtp.AttemptCount >= validOtp.MaxAttempts)
            {
                return BadRequest<VerifyOtpResultDto>("Bạn đã nhập sai mã OTP quá số lần quy định.");
            }

            bool isValid = PasswordHasher.Verify(command.Code, validOtp.CodeHash);
            if (!isValid)
            {
                validOtp.AttemptCount++;
                await _otpRepo.UpdateAsync(validOtp, autoSave: true);
                // Persist failed attempts even though the API returns a validation error.
                await uow.CompleteAsync();
                return BadRequest<VerifyOtpResultDto>($"Mã OTP không chính xác. Còn lại {validOtp.MaxAttempts - validOtp.AttemptCount} lần thử.");
            }

            var verificationToken = Convert.ToHexString(RandomNumberGenerator.GetBytes(32));
            var prefix = command.Purpose == OtpPurpose.Register
                ? VerifiedRegistrationPrefix : VerifiedPasswordResetPrefix;
            validOtp.CodeHash = prefix + PasswordHasher.HashPassword(verificationToken);
            validOtp.ExpiryDate = DateTime.UtcNow.AddMinutes(10);
            await _otpRepo.UpdateAsync(validOtp, autoSave: true);
            await uow.CompleteAsync();
            return Success(new VerifyOtpResultDto
            {
                Verified = true,
                VerificationToken = verificationToken,
                ExpiresAt = validOtp.ExpiryDate
            }, command.Purpose == OtpPurpose.Register
                ? "Xác minh email thành công!"
                : "Xác minh OTP thành công! Vui lòng nhập mật khẩu mới.");
        }

        public async Task<BaseResponse<bool>> ResetPasswordAsync(ResetPasswordCommand command)
        {
            if (!IsValidEmail(command.Email) || command.VerificationToken?.Length != 64)
                return BadRequest<bool>("Vui lòng xác minh OTP trước khi đặt lại mật khẩu.");

            var passwordError = ValidatePassword(command.NewPassword);
            if (passwordError != null)
            {
                return BadRequest<bool>(passwordError);
            }
            if (command.NewPassword != command.ConfirmNewPassword)
            {
                return BadRequest<bool>("Xác nhận mật khẩu mới không khớp.");
            }

            using var uow = UnitOfWorkManager.Begin(requiresNew: true, isTransactional: true);
            var email = command.Email.Trim().ToLowerInvariant();
            var validOtp = await _otpRepo.GetLatestActiveForUpdateAsync(email, OtpPurpose.ForgotPassword);
            if (validOtp == null ||
                !validOtp.CodeHash.StartsWith(VerifiedPasswordResetPrefix, StringComparison.Ordinal) ||
                !PasswordHasher.Verify(command.VerificationToken, validOtp.CodeHash[VerifiedPasswordResetPrefix.Length..]))
                return BadRequest<bool>("Phiên đặt lại mật khẩu không hợp lệ hoặc đã hết hạn. Vui lòng yêu cầu OTP mới.");

            var user = await _userRepo.FirstOrDefaultAsync(u => u.Email.ToLower() == email && !u.IsDeleted);
            if (user == null)
            {
                return NotFound<bool>("Không tìm thấy thông tin tài khoản người dùng.");
            }
            // The reset challenge belongs to the account it was issued for: after a soft delete and a new
            // registration with the same email, an old challenge must not reset the new account.
            if (validOtp.UserId != user.Id)
                return BadRequest<bool>("Phiên đặt lại mật khẩu không hợp lệ hoặc đã hết hạn. Vui lòng yêu cầu OTP mới.");

            user.PasswordHash = PasswordHasher.HashPassword(command.NewPassword);
            user.UpdatedAt = DateTime.UtcNow;
            user.PasswordChangedAt = DateTime.UtcNow;
            // The issued temporary password is gone once a reset commits (same transaction as the new hash).
            user.RequiresPasswordChange = false;

            validOtp.IsUsed = true;
            validOtp.UsedAt = DateTime.UtcNow;
            await _otpRepo.UpdateAsync(validOtp, autoSave: true);
            await _userRepo.UpdateAsync(user, autoSave: true);
            await RevokeAllRefreshTokensAsync(user.Id);
            await Audit.LogAsync(new AuditEntry("Auth", "ResetPassword", "User", user.Id.ToString(), user.Email)
            {
                ActorId = user.Id, ActorName = user.FullName, ActorRole = "User", ChangedFields = ["password"]
            });
            await uow.CompleteAsync();
            return Success(true, "Đặt lại mật khẩu thành công! Vui lòng đăng nhập bằng mật khẩu mới.");
        }

        public async Task<BaseResponse<AuthUserDto>> GetCurrentUserAsync(Guid userId)
        {
            var user = await _userRepo.FindAsync(userId);
            if (user == null || user.IsDeleted)
            {
                return NotFound<AuthUserDto>("Không tìm thấy thông tin người dùng.");
            }

            var role = await _roleRepo.FindAsync(user.RoleId);
            var result = new AuthUserDto
            {
                Id = user.Id,
                Email = user.Email,
                FullName = user.FullName,
                Phone = user.Phone,
                Role = role?.Name ?? "Customer",
                Avatar = user.Avatar,
                FirstLogin = user.RequiresPasswordChange,
                RequiresPasswordChange = user.RequiresPasswordChange
            };
            await FillTermsAsync(result);

            return Success(result);
        }

        // Terms acceptance is stored per account, so every device gets the same answer.
        private async Task FillTermsAsync(AuthUserDto user)
        {
            (user.RequiresTermsAcceptance, user.TermsVersion) = await _terms.RequirementAsync(user.Id, user.Role);
        }

        private (string token, DateTime expiresAt) GenerateJwtToken(User user, string roleName, Guid sessionId)
        {
            var secretKey = _configuration["Jwt:SecretKey"];
            if (string.IsNullOrWhiteSpace(secretKey))
            {
                throw new InvalidOperationException("JWT secret key is not configured.");
            }
            var issuer = _configuration["Jwt:Issuer"] ?? "WashGoBackend";
            var audience = _configuration["Jwt:Audience"] ?? "WashGoClients";
            var expMinutes = int.TryParse(_configuration["Jwt:AccessTokenExpirationMinutes"], out var m) ? m : 120;

            var key = new SymmetricSecurityKey(Encoding.UTF8.GetBytes(secretKey));
            var credentials = new SigningCredentials(key, SecurityAlgorithms.HmacSha256);
            var expiresAt = DateTime.UtcNow.AddMinutes(expMinutes);

            var claims = new List<Claim>
            {
                new Claim(ClaimTypes.NameIdentifier, user.Id.ToString()),
                new Claim(JwtRegisteredClaimNames.Sub, user.Id.ToString()),
                new Claim(ClaimTypes.Email, user.Email),
                new Claim(JwtRegisteredClaimNames.Email, user.Email),
                new Claim(ClaimTypes.Name, user.FullName),
                new Claim(ClaimTypes.Role, roleName),
                new Claim("role", roleName),
                new Claim(JwtRegisteredClaimNames.Jti, Guid.NewGuid().ToString()),
                new Claim("session_id", sessionId.ToString())
            };

            var token = new JwtSecurityToken(
                issuer: issuer,
                audience: audience,
                claims: claims,
                expires: expiresAt,
                signingCredentials: credentials);

            return (new JwtSecurityTokenHandler().WriteToken(token), expiresAt);
        }

        private async Task<(string token, Guid sessionId)> GenerateAndSaveRefreshTokenAsync(Guid userId, DateTime? startedAt = null, Guid? sessionKey = null, DateTime? reauthenticatedAt = null)
        {
            var userAgent = LazyServiceProvider.LazyGetService<IHttpContextAccessor>()?
                .HttpContext?.Request.Headers.UserAgent.ToString();
            var randomBytes = new byte[64];
            using var rng = RandomNumberGenerator.Create();
            rng.GetBytes(randomBytes);
            var refreshTokenString = Convert.ToBase64String(randomBytes);

            var expDays = int.TryParse(_configuration["Jwt:RefreshTokenExpirationDays"], out var d) ? d : 30;

            var tokenId = Guid.NewGuid();
            var entity = new RefreshToken(tokenId)
            {
                UserId = userId,
                SessionKey = sessionKey ?? tokenId,
                Token = HashRefreshToken(refreshTokenString),
                ExpiryDate = DateTime.UtcNow.AddDays(expDays),
                IsRevoked = false,
                CreatedAt = DateTime.UtcNow,
                StartedAt = startedAt ?? DateTime.UtcNow,
                ReauthenticatedAt = reauthenticatedAt,
                UserAgent = string.IsNullOrWhiteSpace(userAgent) ? null : userAgent.Length <= 300 ? userAgent : userAgent[..300]
            };

            await _refreshTokenRepo.InsertAsync(entity, autoSave: true);
            return (refreshTokenString, entity.Id);
        }

        private async Task RevokeAllRefreshTokensAsync(Guid userId)
        {
            var activeTokens = await _refreshTokenRepo.GetListAsync(t => t.UserId == userId && !t.IsRevoked);
            foreach (var token in activeTokens)
            {
                token.IsRevoked = true;
                await _refreshTokenRepo.UpdateAsync(token, autoSave: true);
            }
        }

        private async Task<(GoogleJsonWebSignature.Payload? Payload, string? ErrorMessage)> ValidateGoogleIdTokenAsync(string idToken)
        {
            if (string.IsNullOrWhiteSpace(idToken))
            {
                return (null, "Google ID token không hợp lệ.");
            }

            var googleClientId = _configuration["Google:ClientId"];
            if (string.IsNullOrWhiteSpace(googleClientId))
            {
                return (null, "Google Sign-In chưa được cấu hình trên máy chủ.");
            }

            try
            {
                var payload = await GoogleJsonWebSignature.ValidateAsync(
                    idToken,
                    new GoogleJsonWebSignature.ValidationSettings
                    {
                        Audience = new[] { googleClientId }
                    });

                if (string.IsNullOrWhiteSpace(payload.Subject) ||
                    !payload.EmailVerified ||
                    !IsValidEmail(payload.Email))
                {
                    return (null, "Tài khoản Google chưa xác thực email hợp lệ.");
                }

                return (payload, null);
            }
            catch
            {
                return (null, "Google ID token không hợp lệ hoặc đã hết hạn.");
            }
        }

        private static string HashRefreshToken(string token)
        {
            return Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(token)));
        }

        internal static string? ValidatePassword(string? password)
        {
            if (string.IsNullOrWhiteSpace(password) || password.Length < 8 || password.Length > 128)
            {
                return "Mật khẩu phải có từ 8 đến 128 ký tự.";
            }

            if (!password.Any(char.IsUpper) || !password.Any(char.IsLower) || !password.Any(char.IsDigit))
            {
                return "Mật khẩu phải có chữ hoa, chữ thường và chữ số.";
            }

            return null;
        }

        private static bool IsValidEmail(string? email)
        {
            if (string.IsNullOrWhiteSpace(email) || email.Length > 100)
            {
                return false;
            }

            try
            {
                var address = new MailAddress(email.Trim());
                return string.Equals(address.Address, email.Trim(), StringComparison.OrdinalIgnoreCase);
            }
            catch (FormatException)
            {
                return false;
            }
        }

    }
}
