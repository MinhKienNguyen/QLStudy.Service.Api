using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;
using Microsoft.EntityFrameworkCore;
using QLStudy.Application.Common.Caching;
using QLStudy.Domain.Constants;
using QLStudy.Domain.Entities;
using QLStudy.Infrastructure.Data;
using QLStudy.Infrastructure.Identity;
using QLStudy.Service.Api.Services.Security;

namespace QLStudy.API.Controllers;

[ApiController]
[Route("api/[controller]")]
public class AuthController : BaseApiController
{
    private readonly PasswordHasher<User> _passwordHasher = new();
    private readonly IConfiguration _configuration;
    private readonly IAppCacheService _appCache;
    private readonly ITotpService _totpService;
    private readonly UserSessionService _sessionService;
    private readonly ISecurityAuditService _auditService;

    public AuthController(
        QLStudyDbContext context,
        IConfiguration configuration,
        IAppCacheService appCache,
        ITotpService totpService,
        UserSessionService sessionService,
        ISecurityAuditService auditService)
        : base(context)
    {
        _configuration = configuration;
        _appCache = appCache;
        _totpService = totpService;
        _sessionService = sessionService;
        _auditService = auditService;
    }

    public sealed class LoginRequest
    {
        public string? Identifier { get; set; }
        public string? Email { get; set; }
        public string Password { get; set; } = string.Empty;
        public int? CenterId { get; set; }
        public string? CenterCode { get; set; }
    }

    public sealed class VerifyTwoFactorRequest
    {
        public string ChallengeToken { get; set; } = string.Empty;
        public string Code { get; set; } = string.Empty;
    }

    public sealed class ForgotPasswordRequest
    {
        public string Email { get; set; } = string.Empty;
    }

    public sealed class ChangePasswordRequest
    {
        public string OldPassword { get; set; } = string.Empty;
        public string NewPassword { get; set; } = string.Empty;
        public bool RevokeOtherSessions { get; set; } = true;
    }

    public sealed class EnableTwoFactorRequest
    {
        public string SetupToken { get; set; } = string.Empty;
        public string Code { get; set; } = string.Empty;
    }

    public sealed class PasswordConfirmRequest
    {
        public string Password { get; set; } = string.Empty;
    }

    [AllowAnonymous]
    [EnableRateLimiting("auth")]
    [HttpPost("login")]
    public async Task<IActionResult> Login([FromBody] LoginRequest request, CancellationToken cancellationToken)
    {
        var rawIdentifier = (!string.IsNullOrWhiteSpace(request.Identifier) ? request.Identifier : request.Email)?.Trim()
            ?? string.Empty;

        if (rawIdentifier.Length == 0 || string.IsNullOrEmpty(request.Password))
        {
            return BadRequest(new { message = "Vui lòng nhập đầy đủ Email/Số điện thoại và mật khẩu." });
        }

        var (scopedCenterId, centerResolveError) = await ResolveTargetLoginCenterIdAsync(request, cancellationToken);
        if (centerResolveError != null)
        {
            return BadRequest(new { message = centerResolveError });
        }

        var matchedUsers = await FindUsersByIdentifierAsync(rawIdentifier, scopedCenterId, cancellationToken);
        if (matchedUsers.Count > 1)
        {
            var validCenterChoices = FilterValidMultiCenterUsers(matchedUsers, request.Password);
            if (validCenterChoices.Count > 1)
            {
                return Ok(new
                {
                    requiresCenterSelection = true,
                    availableCenters = validCenterChoices
                        .Select(u => new
                        {
                            centerId = u.CenterId,
                            code = u.Center?.Code ?? "default",
                            name = u.Center?.Name ?? $"Trung tâm #{u.CenterId}",
                            role = u.Role
                        })
                        .ToList()
                });
            }

            if (validCenterChoices.Count == 1)
            {
                matchedUsers = [validCenterChoices[0]];
            }
        }

        var user = matchedUsers.FirstOrDefault();
        if (user == null || user.Status != EntityStatuses.Active)
        {
            await _auditService.RecordAsync(
                new AuditEventPayload(
                    SecurityAuditEvents.LoginFailed,
                    $"Đăng nhập thất bại với tài khoản '{rawIdentifier}' (không tồn tại hoặc đã bị khóa).",
                    AuditSeverities.Warning,
                    rawIdentifier),
                cancellationToken);

            return BadRequest(new { message = "Thông tin đăng nhập không chính xác hoặc tài khoản đã bị khóa." });
        }

        if (!user.IsSuperAdmin && user.Center is { Status: not EntityStatuses.Active })
        {
            return BadRequest(new
            {
                message = $"Trung tâm '{user.Center.Name}' hiện đang tạm ngưng hoạt động. "
                    + "Vui lòng liên hệ Quản trị hệ thống."
            });
        }

        var now = DateTime.UtcNow;
        if (user.LockoutEndAt.HasValue && user.LockoutEndAt.Value > now)
        {
            var remainingMinutes = Math.Max(1, (int)Math.Ceiling((user.LockoutEndAt.Value - now).TotalMinutes));
            return BadRequest(new
            {
                message = $"Tài khoản đang tạm khóa đăng nhập do nhập sai nhiều lần. "
                    + $"Vui lòng thử lại sau {remainingMinutes} phút hoặc liên hệ Quản lý mở khóa."
            });
        }

        var verifyResult = _passwordHasher.VerifyHashedPassword(user, user.PasswordHash, request.Password);
        if (verifyResult == PasswordVerificationResult.Failed)
        {
            return await HandleFailedPasswordAttemptAsync(user, now, cancellationToken);
        }

        user.FailedLoginCount = 0;
        user.LockoutEndAt = null;

        if (user.TwoFactorEnabled && !string.IsNullOrWhiteSpace(user.TwoFactorSecret))
        {
            await Context.SaveChangesAsync(cancellationToken);
            var challengeToken = JwtTokenService.GenerateTwoFactorChallengeToken(user, _configuration["Jwt:SecretKey"]);

            return Ok(new
            {
                requiresTwoFactor = true,
                challengeToken,
                maskedAccount = PhoneAndClientHelper.MaskIdentifier(user.Email, user.PhoneNumber)
            });
        }

        return await CompleteLoginSessionAsync(user, false, null, cancellationToken);
    }

    [AllowAnonymous]
    [EnableRateLimiting("auth")]
    [HttpPost("verify-2fa")]
    public async Task<IActionResult> VerifyTwoFactor(
        [FromBody] VerifyTwoFactorRequest request,
        CancellationToken cancellationToken)
    {
        var claims = JwtTokenService.ValidateTwoFactorChallengeToken(
            request.ChallengeToken,
            _configuration["Jwt:SecretKey"]);

        if (claims == null || string.IsNullOrWhiteSpace(request.Code))
        {
            return BadRequest(new { message = "Phiên xác thực 2 lớp đã hết hạn. Vui lòng đăng nhập lại." });
        }

        var user = await Context.Users
            .IgnoreQueryFilters()
            .Include(u => u.AssociatedStudents)
            .FirstOrDefaultAsync(u => u.Id == claims.Value.UserId && u.CenterId == claims.Value.CenterId, cancellationToken);

        if (user == null || user.Status != EntityStatuses.Active || Math.Max(1, user.TokenVersion) != claims.Value.TokenVersion)
        {
            return Unauthorized(new { message = "Tài khoản không hợp lệ hoặc phiên đã bị hủy." });
        }

        var now = DateTime.UtcNow;
        if (user.LockoutEndAt.HasValue && user.LockoutEndAt.Value > now)
        {
            var mins = Math.Max(1, (int)Math.Ceiling((user.LockoutEndAt.Value - now).TotalMinutes));
            return BadRequest(new { message = $"Tài khoản đang tạm khóa. Vui lòng thử lại sau {mins} phút." });
        }

        var plainSecret = _totpService.UnprotectSecret(user.TwoFactorSecret);
        var isTotpValid = !string.IsNullOrEmpty(plainSecret) && _totpService.VerifyTotpCode(plainSecret, request.Code);
        var usedRecovery = false;

        if (!isTotpValid)
        {
            if (_totpService.TryConsumeRecoveryCode(user.TwoFactorRecoveryCodesHash, request.Code, out var updatedHashes))
            {
                user.TwoFactorRecoveryCodesHash = updatedHashes;
                usedRecovery = true;
            }
            else
            {
                return await HandleFailedTwoFactorAttemptAsync(user, now, cancellationToken);
            }
        }

        user.FailedLoginCount = 0;
        user.LockoutEndAt = null;

        var remainingRecovery = usedRecovery
            ? (int?)_totpService.CountRemainingRecoveryCodes(user.TwoFactorRecoveryCodesHash)
            : null;

        return await CompleteLoginSessionAsync(user, usedRecovery, remainingRecovery, cancellationToken);
    }

    [AllowAnonymous]
    [HttpPost("refresh")]
    public async Task<IActionResult> RefreshSession(CancellationToken cancellationToken)
    {
        if (!Request.Cookies.TryGetValue(AuthConstants.RefreshCookieName, out var rawRefresh)
            || string.IsNullOrWhiteSpace(rawRefresh))
        {
            ClearAuthCookies();
            return Unauthorized(new { message = "Phiên đăng nhập đã hết hạn." });
        }

        var rotated = await _sessionService.RotateRefreshTokenAsync(rawRefresh, HttpContext, cancellationToken);
        if (rotated == null)
        {
            ClearAuthCookies();
            return Unauthorized(new { message = "Phiên làm mới không hợp lệ hoặc đã bị thu hồi." });
        }

        AppendAuthCookies(rotated.AccessToken, rotated.RawRefreshToken);
        return Ok(new { refreshed = true });
    }

    [AllowAnonymous]
    [HttpPost("logout")]
    public async Task<IActionResult> Logout(CancellationToken cancellationToken)
    {
        var userCtx = GetCurrentUserContext();
        var currentSessionKey = GetCurrentSessionKey();
        Request.Cookies.TryGetValue(AuthConstants.RefreshCookieName, out var rawRefresh);

        await _sessionService.RevokeByRefreshCookieAsync(
            rawRefresh,
            currentSessionKey,
            userCtx?.Id,
            cancellationToken);

        if (userCtx != null)
        {
            await _auditService.RecordAsync(
                new AuditEventPayload(
                    SecurityAuditEvents.Logout,
                    "Người dùng đăng xuất khỏi thiết bị hiện tại.",
                    AuditSeverities.Info,
                    userCtx.Email),
                cancellationToken);
        }

        ClearAuthCookies();
        return Ok(new { message = "Đăng xuất thành công." });
    }

    [AllowAnonymous]
    [EnableRateLimiting("auth")]
    [HttpPost("forgot-password")]
    public IActionResult ForgotPassword([FromBody] ForgotPasswordRequest request)
    {
        if (string.IsNullOrWhiteSpace(request.Email))
        {
            return BadRequest(new { message = "Vui lòng nhập Email hoặc Số điện thoại." });
        }

        return Ok(new
        {
            message = "Để đảm bảo an toàn tài khoản, vui lòng liên hệ Quản lý Trung tâm "
                + "để được cấp lại mật khẩu tạm thời (bắt buộc đổi lại ở lần đăng nhập đầu)."
        });
    }

    [Authorize]
    [HttpPost("change-password")]
    public async Task<IActionResult> ChangePassword(
        [FromBody] ChangePasswordRequest request,
        CancellationToken cancellationToken)
    {
        var userCtx = GetCurrentUserContext();
        if (userCtx == null)
        {
            return Unauthorized();
        }

        var strengthError = PhoneAndClientHelper.ValidatePasswordStrength(request.NewPassword);
        if (strengthError != null)
        {
            return BadRequest(new { message = strengthError });
        }

        var user = await Context.Users.FirstOrDefaultAsync(u => u.Id == userCtx.Id, cancellationToken);
        if (user == null)
        {
            return Unauthorized();
        }

        var verifyResult = _passwordHasher.VerifyHashedPassword(
            user,
            user.PasswordHash,
            request.OldPassword ?? string.Empty);

        if (verifyResult == PasswordVerificationResult.Failed)
        {
            return BadRequest(new { message = "Mật khẩu hiện tại không chính xác." });
        }

        if (string.Equals(request.OldPassword, request.NewPassword.Trim(), StringComparison.Ordinal))
        {
            return BadRequest(new { message = "Mật khẩu mới phải khác mật khẩu hiện tại." });
        }

        var wasFirstLoginChange = user.MustChangePassword;
        user.PasswordHash = _passwordHasher.HashPassword(user, request.NewPassword.Trim());
        user.MustChangePassword = false;

        var currentSessionKey = GetCurrentSessionKey();
        if (request.RevokeOtherSessions)
        {
            await _sessionService.RevokeOtherSessionsAsync(
                user.Id,
                currentSessionKey,
                "Thu hồi khi đổi mật khẩu",
                cancellationToken);
        }

        _auditService.Enqueue(new AuditEventPayload(
            SecurityAuditEvents.PasswordChanged,
            wasFirstLoginChange
                ? "Người dùng hoàn tất đổi mật khẩu bắt buộc lần đầu."
                : "Người dùng chủ động thay đổi mật khẩu cá nhân.",
            AuditSeverities.Info,
            user.Email));

        await Context.SaveChangesAsync(cancellationToken);
        _appCache.InvalidateUser(user.Id);

        if (string.IsNullOrWhiteSpace(currentSessionKey))
        {
            var issued = await _sessionService.CreateSessionAsync(user, HttpContext, cancellationToken);
            AppendAuthCookies(issued.AccessToken, issued.RawRefreshToken);
        }

        return Ok(new { message = "Đổi mật khẩu thành công." });
    }

    [Authorize]
    [HttpGet("me")]
    public async Task<IActionResult> Me(CancellationToken cancellationToken)
    {
        var userCtx = GetCurrentUserContext();
        if (userCtx == null)
        {
            return Unauthorized();
        }

        var permissions = await _appCache.GetRolePermissionsAsync(
            userCtx.CenterId,
            userCtx.Role,
            cancellationToken);

        var centerBranding = await LoadCenterBrandingDtoAsync(userCtx.CenterId, cancellationToken);

        return Ok(new
        {
            user = new
            {
                id = userCtx.Id,
                centerId = userCtx.CenterId,
                fullName = userCtx.FullName,
                email = userCtx.Email,
                phoneNumber = userCtx.PhoneNumber,
                role = userCtx.Role,
                isSuperAdmin = userCtx.IsSuperAdmin,
                mustChangePassword = userCtx.MustChangePassword,
                twoFactorEnabled = userCtx.TwoFactorEnabled,
                studentId = userCtx.StudentId,
                associatedStudents = userCtx.AssociatedStudents
                    .Select(s => new { id = s.Id, name = s.Name })
                    .ToList()
            },
            permissions,
            centerBranding
        });
    }

    [Authorize]
    [HttpGet("sessions")]
    public async Task<IActionResult> GetSessions(CancellationToken cancellationToken)
    {
        var userCtx = GetCurrentUserContext();
        if (userCtx == null)
        {
            return Unauthorized();
        }

        var sessions = await _sessionService.GetActiveSessionsAsync(
            userCtx.Id,
            GetCurrentSessionKey(),
            cancellationToken);

        return Ok(sessions);
    }

    [Authorize]
    [HttpDelete("sessions/{sessionId:int}")]
    public async Task<IActionResult> RevokeSession(int sessionId, CancellationToken cancellationToken)
    {
        var userCtx = GetCurrentUserContext();
        if (userCtx == null)
        {
            return Unauthorized();
        }

        var revoked = await _sessionService.RevokeSingleSessionAsync(
            userCtx.Id,
            sessionId,
            "Người dùng thu hồi phiên từ xa",
            cancellationToken);

        if (revoked == null)
        {
            return NotFound(new { message = "Không tìm thấy phiên thiết bị hoặc phiên đã kết thúc." });
        }

        await _auditService.RecordAsync(
            new AuditEventPayload(
                SecurityAuditEvents.SessionRevoked,
                $"Thu hồi phiên đăng nhập của thiết bị '{revoked.DeviceName}' ({revoked.IpAddress}).",
                AuditSeverities.Info,
                userCtx.Email),
            cancellationToken);

        if (revoked.SessionKey == GetCurrentSessionKey())
        {
            ClearAuthCookies();
        }

        return Ok(new { message = "Đã đăng xuất thiết bị được chọn." });
    }

    [Authorize]
    [HttpPost("sessions/revoke-others")]
    public async Task<IActionResult> RevokeOtherSessions(CancellationToken cancellationToken)
    {
        var userCtx = GetCurrentUserContext();
        if (userCtx == null)
        {
            return Unauthorized();
        }

        var count = await _sessionService.RevokeOtherSessionsAsync(
            userCtx.Id,
            GetCurrentSessionKey(),
            "Người dùng đăng xuất tất cả thiết bị khác",
            cancellationToken);

        if (count > 0)
        {
            await _auditService.RecordAsync(
                new AuditEventPayload(
                    SecurityAuditEvents.SessionRevoked,
                    $"Đăng xuất đồng loạt {count} thiết bị khác.",
                    AuditSeverities.Info,
                    userCtx.Email),
                cancellationToken);
        }

        return Ok(new { revokedCount = count, message = $"Đã đăng xuất {count} thiết bị khác." });
    }

    [Authorize]
    [HttpGet("2fa/status")]
    public async Task<IActionResult> GetTwoFactorStatus(CancellationToken cancellationToken)
    {
        var userCtx = GetCurrentUserContext();
        if (userCtx == null)
        {
            return Unauthorized();
        }

        var hashes = await Context.Users
            .AsNoTracking()
            .Where(u => u.Id == userCtx.Id)
            .Select(u => new { u.TwoFactorEnabled, u.TwoFactorRecoveryCodesHash })
            .FirstOrDefaultAsync(cancellationToken);

        if (hashes == null)
        {
            return Unauthorized();
        }

        return Ok(new
        {
            enabled = hashes.TwoFactorEnabled,
            remainingRecoveryCodes = _totpService.CountRemainingRecoveryCodes(hashes.TwoFactorRecoveryCodesHash)
        });
    }

    [Authorize]
    [HttpPost("2fa/setup")]
    public async Task<IActionResult> SetupTwoFactor(CancellationToken cancellationToken)
    {
        var userCtx = GetCurrentUserContext();
        if (userCtx == null)
        {
            return Unauthorized();
        }

        var centerMeta = await _appCache.GetCenterByIdAsync(userCtx.CenterId, cancellationToken);
        var issuer = centerMeta?.Name ?? "QLStudy";
        var plainSecret = _totpService.GenerateSecretBase32();
        var protectedSecret = _totpService.ProtectSecret(plainSecret);
        var otpAuthUri = _totpService.BuildOtpAuthUri(issuer, userCtx.Email, plainSecret);
        var qrCodeDataUrl = _totpService.GenerateSvgQrDataUri(otpAuthUri);

        var setupToken = JwtTokenService.GenerateTwoFactorSetupToken(
            userCtx.Id,
            userCtx.CenterId,
            protectedSecret,
            _configuration["Jwt:SecretKey"]);

        return Ok(new
        {
            secretKey = FormatReadableSecret(plainSecret),
            qrCodeDataUrl,
            setupToken
        });
    }

    [Authorize]
    [HttpPost("2fa/enable")]
    public async Task<IActionResult> EnableTwoFactor(
        [FromBody] EnableTwoFactorRequest request,
        CancellationToken cancellationToken)
    {
        var userCtx = GetCurrentUserContext();
        if (userCtx == null)
        {
            return Unauthorized();
        }

        var setupClaims = JwtTokenService.ValidateTwoFactorSetupToken(
            request.SetupToken,
            _configuration["Jwt:SecretKey"]);

        if (setupClaims == null || setupClaims.Value.UserId != userCtx.Id)
        {
            return BadRequest(new { message = "Phiên thiết lập 2FA đã hết hạn. Vui lòng tạo lại mã QR." });
        }

        var plainSecret = _totpService.UnprotectSecret(setupClaims.Value.EncryptedSecret);
        if (string.IsNullOrEmpty(plainSecret) || !_totpService.VerifyTotpCode(plainSecret, request.Code))
        {
            return BadRequest(new { message = "Mã xác thực 6 số không chính xác. Vui lòng kiểm tra giờ thiết bị." });
        }

        var user = await Context.Users.FirstOrDefaultAsync(u => u.Id == userCtx.Id, cancellationToken);
        if (user == null)
        {
            return Unauthorized();
        }

        var (plainCodes, hashedStorage) = _totpService.GenerateRecoveryCodes(8);
        user.TwoFactorEnabled = true;
        user.TwoFactorSecret = setupClaims.Value.EncryptedSecret;
        user.TwoFactorRecoveryCodesHash = hashedStorage;

        _auditService.Enqueue(new AuditEventPayload(
            SecurityAuditEvents.TwoFactorEnabled,
            "Kích hoạt xác thực 2 lớp (2FA Authenticator).",
            AuditSeverities.Info,
            user.Email));

        await Context.SaveChangesAsync(cancellationToken);
        _appCache.InvalidateUser(user.Id);

        return Ok(new
        {
            enabled = true,
            recoveryCodes = plainCodes,
            message = "Đã kích hoạt bảo mật 2 lớp thành công."
        });
    }

    [Authorize]
    [HttpPost("2fa/disable")]
    public async Task<IActionResult> DisableTwoFactor(
        [FromBody] PasswordConfirmRequest request,
        CancellationToken cancellationToken)
    {
        var userCtx = GetCurrentUserContext();
        if (userCtx == null)
        {
            return Unauthorized();
        }

        var user = await Context.Users.FirstOrDefaultAsync(u => u.Id == userCtx.Id, cancellationToken);
        if (user == null)
        {
            return Unauthorized();
        }

        var verify = _passwordHasher.VerifyHashedPassword(user, user.PasswordHash, request.Password ?? string.Empty);
        if (verify == PasswordVerificationResult.Failed)
        {
            return BadRequest(new { message = "Mật khẩu xác nhận không chính xác." });
        }

        user.TwoFactorEnabled = false;
        user.TwoFactorSecret = null;
        user.TwoFactorRecoveryCodesHash = null;

        _auditService.Enqueue(new AuditEventPayload(
            SecurityAuditEvents.TwoFactorDisabled,
            "Tắt xác thực 2 lớp (2FA) trên tài khoản.",
            AuditSeverities.Warning,
            user.Email));

        await Context.SaveChangesAsync(cancellationToken);
        _appCache.InvalidateUser(user.Id);

        return Ok(new { enabled = false, message = "Đã tắt xác thực 2 lớp." });
    }

    [Authorize]
    [HttpPost("2fa/regenerate-recovery")]
    public async Task<IActionResult> RegenerateRecoveryCodes(
        [FromBody] PasswordConfirmRequest request,
        CancellationToken cancellationToken)
    {
        var userCtx = GetCurrentUserContext();
        if (userCtx == null)
        {
            return Unauthorized();
        }

        var user = await Context.Users.FirstOrDefaultAsync(u => u.Id == userCtx.Id, cancellationToken);
        if (user == null || !user.TwoFactorEnabled)
        {
            return BadRequest(new { message = "Tài khoản chưa kích hoạt bảo mật 2 lớp." });
        }

        var verify = _passwordHasher.VerifyHashedPassword(user, user.PasswordHash, request.Password ?? string.Empty);
        if (verify == PasswordVerificationResult.Failed)
        {
            return BadRequest(new { message = "Mật khẩu xác nhận không chính xác." });
        }

        var (plainCodes, hashedStorage) = _totpService.GenerateRecoveryCodes(8);
        user.TwoFactorRecoveryCodesHash = hashedStorage;

        _auditService.Enqueue(new AuditEventPayload(
            SecurityAuditEvents.TwoFactorRecoveryRegenerated,
            "Tạo lại bộ 8 mã khôi phục dự phòng 2FA mới.",
            AuditSeverities.Warning,
            user.Email));

        await Context.SaveChangesAsync(cancellationToken);
        return Ok(new { recoveryCodes = plainCodes });
    }

    private async Task<(int? CenterId, string? Error)> ResolveTargetLoginCenterIdAsync(
        LoginRequest request,
        CancellationToken cancellationToken)
    {
        if (request.CenterId is > 0)
        {
            return (request.CenterId.Value, null);
        }

        if (!string.IsNullOrWhiteSpace(request.CenterCode))
        {
            var meta = await _appCache.GetCenterByCodeAsync(request.CenterCode.Trim(), cancellationToken);
            if (meta == null)
            {
                return (null, $"Mã trung tâm '{request.CenterCode.Trim()}' không tồn tại.");
            }

            return (meta.Id, null);
        }

        if (CurrentTenant.CenterId > 0)
        {
            return (CurrentTenant.CenterId, null);
        }

        return (null, null);
    }

    private async Task<List<User>> FindUsersByIdentifierAsync(
        string rawIdentifier,
        int? scopedCenterId,
        CancellationToken cancellationToken)
    {
        var baseQuery = Context.Users
            .IgnoreQueryFilters()
            .Include(u => u.Center)
            .Include(u => u.AssociatedStudents)
            .AsQueryable();

        if (scopedCenterId is > 0)
        {
            baseQuery = baseQuery.Where(u => u.CenterId == scopedCenterId.Value);
        }

        if (PhoneAndClientHelper.LooksLikePhoneIdentifier(rawIdentifier))
        {
            var candidates = PhoneAndClientHelper.BuildPhoneLookupCandidates(rawIdentifier);
            return await baseQuery
                .Where(u => candidates.Contains(u.PhoneNumber))
                .OrderBy(u => u.CenterId)
                .ToListAsync(cancellationToken);
        }

        var lowerEmail = rawIdentifier.ToLowerInvariant();
        return await baseQuery
            .Where(u => u.Email == rawIdentifier || u.Email == lowerEmail)
            .OrderBy(u => u.CenterId)
            .ToListAsync(cancellationToken);
    }

    private List<User> FilterValidMultiCenterUsers(List<User> candidates, string password)
    {
        var now = DateTime.UtcNow;
        var matches = new List<User>();

        foreach (var candidate in candidates)
        {
            if (candidate.Status != EntityStatuses.Active)
            {
                continue;
            }

            if (!candidate.IsSuperAdmin && candidate.Center is { Status: not EntityStatuses.Active })
            {
                continue;
            }

            if (candidate.LockoutEndAt.HasValue && candidate.LockoutEndAt.Value > now)
            {
                continue;
            }

            var verify = _passwordHasher.VerifyHashedPassword(candidate, candidate.PasswordHash, password);
            if (verify != PasswordVerificationResult.Failed)
            {
                matches.Add(candidate);
            }
        }

        return matches;
    }

    private async Task<IActionResult> HandleFailedPasswordAttemptAsync(
        User user,
        DateTime now,
        CancellationToken cancellationToken)
    {
        user.FailedLoginCount++;
        if (user.FailedLoginCount >= AuthConstants.MaxFailedLoginAttempts)
        {
            user.LockoutEndAt = now.AddMinutes(AuthConstants.AccountLockoutMinutes);
            user.FailedLoginCount = 0;

            _auditService.Enqueue(new AuditEventPayload(
                SecurityAuditEvents.AccountLocked,
                $"Tự động khóa tạm thời {AuthConstants.AccountLockoutMinutes} phút do nhập sai mật khẩu "
                    + $"{AuthConstants.MaxFailedLoginAttempts} lần liên tiếp.",
                AuditSeverities.Critical,
                user.Email,
                user.CenterId,
                user.Id,
                user.FullName,
                user.Role));

            await Context.SaveChangesAsync(cancellationToken);
            return BadRequest(new
            {
                message = $"Tài khoản đã bị tạm khóa {AuthConstants.AccountLockoutMinutes} phút do nhập sai "
                    + "mật khẩu quá 5 lần liên tiếp."
            });
        }

        var remaining = AuthConstants.MaxFailedLoginAttempts - user.FailedLoginCount;
        _auditService.Enqueue(new AuditEventPayload(
            SecurityAuditEvents.LoginFailed,
            $"Nhập sai mật khẩu (còn {remaining} lần thử trước khi tạm khóa).",
            AuditSeverities.Warning,
            user.Email,
            user.CenterId,
            user.Id,
            user.FullName,
            user.Role));

        await Context.SaveChangesAsync(cancellationToken);
        return BadRequest(new
        {
            message = $"Mật khẩu không chính xác. Còn {remaining} lần thử trước khi tạm khóa "
                + $"{AuthConstants.AccountLockoutMinutes} phút."
        });
    }

    private async Task<IActionResult> HandleFailedTwoFactorAttemptAsync(
        User user,
        DateTime now,
        CancellationToken cancellationToken)
    {
        user.FailedLoginCount++;
        if (user.FailedLoginCount >= AuthConstants.MaxFailedLoginAttempts)
        {
            user.LockoutEndAt = now.AddMinutes(AuthConstants.AccountLockoutMinutes);
            user.FailedLoginCount = 0;

            _auditService.Enqueue(new AuditEventPayload(
                SecurityAuditEvents.AccountLocked,
                $"Khóa tạm thời {AuthConstants.AccountLockoutMinutes} phút do nhập sai mã 2FA 5 lần liên tiếp.",
                AuditSeverities.Critical,
                user.Email,
                user.CenterId,
                user.Id,
                user.FullName,
                user.Role));

            await Context.SaveChangesAsync(cancellationToken);
            return BadRequest(new
            {
                message = $"Tài khoản bị tạm khóa {AuthConstants.AccountLockoutMinutes} phút do nhập sai mã 2FA quá nhiều lần."
            });
        }

        _auditService.Enqueue(new AuditEventPayload(
            SecurityAuditEvents.LoginFailed,
            "Nhập sai mã xác thực 2 lớp (2FA).",
            AuditSeverities.Warning,
            user.Email,
            user.CenterId,
            user.Id,
            user.FullName,
            user.Role));

        await Context.SaveChangesAsync(cancellationToken);
        return BadRequest(new { message = "Mã xác thực 2 lớp hoặc mã khôi phục không chính xác." });
    }

    private async Task<IActionResult> CompleteLoginSessionAsync(
        User user,
        bool usedRecoveryCode,
        int? remainingRecoveryCodes,
        CancellationToken cancellationToken)
    {
        if (usedRecoveryCode)
        {
            _auditService.Enqueue(new AuditEventPayload(
                SecurityAuditEvents.TwoFactorRecoveryUsed,
                $"Đăng nhập bằng mã khôi phục dự phòng 2FA (còn lại {remainingRecoveryCodes ?? 0} mã).",
                AuditSeverities.Warning,
                user.Email,
                user.CenterId,
                user.Id,
                user.FullName,
                user.Role));
        }

        _auditService.Enqueue(new AuditEventPayload(
            SecurityAuditEvents.LoginSuccess,
            user.TwoFactorEnabled
                ? "Đăng nhập thành công (đã xác thực 2 lớp)."
                : "Đăng nhập thành công.",
            AuditSeverities.Info,
            user.Email,
            user.CenterId,
            user.Id,
            user.FullName,
            user.Role));

        var issued = await _sessionService.CreateSessionAsync(user, HttpContext, cancellationToken);
        AppendAuthCookies(issued.AccessToken, issued.RawRefreshToken);

        var permissions = await _appCache.GetRolePermissionsAsync(user.CenterId, user.Role, cancellationToken);
        var centerBranding = await LoadCenterBrandingDtoAsync(user.CenterId, cancellationToken);

        return Ok(new
        {
            requiresTwoFactor = false,
            usedRecoveryCode,
            remainingRecoveryCodes,
            user = MapUserProfile(user),
            permissions,
            centerBranding
        });
    }

    private void AppendAuthCookies(string accessToken, string? rawRefreshToken)
    {
        var accessCookieExpires = DateTimeOffset.UtcNow.AddMinutes(AuthConstants.AccessTokenMinutes);

        Response.Cookies.Append(
            AuthConstants.SessionCookieName,
            accessToken,
            BuildCookieOptions(accessCookieExpires, "/"));

        if (!string.IsNullOrWhiteSpace(rawRefreshToken))
        {
            var refreshCookieExpires = DateTimeOffset.UtcNow.AddDays(AuthConstants.RefreshTokenDays);
            Response.Cookies.Append(
                AuthConstants.RefreshCookieName,
                rawRefreshToken,
                BuildCookieOptions(refreshCookieExpires, "/api/auth"));
        }
    }

    private void ClearAuthCookies()
    {
        Response.Cookies.Delete(AuthConstants.SessionCookieName, BuildCookieOptions(null, "/"));
        Response.Cookies.Delete(AuthConstants.RefreshCookieName, BuildCookieOptions(null, "/api/auth"));
    }

    private CookieOptions BuildCookieOptions(DateTimeOffset? expires, string path) =>
        new()
        {
            HttpOnly = true,
            Secure = Request.IsHttps,
            SameSite = SameSiteMode.Lax,
            Expires = expires,
            Path = path
        };

    private async Task<object?> LoadCenterBrandingDtoAsync(int centerId, CancellationToken cancellationToken)
    {
        var meta = await _appCache.GetCenterByIdAsync(centerId, cancellationToken);
        if (meta == null)
        {
            return null;
        }

        var logoUrl = await Context.Centers
            .IgnoreQueryFilters()
            .AsNoTracking()
            .Where(c => c.Id == centerId)
            .Select(c => c.LogoUrl)
            .FirstOrDefaultAsync(cancellationToken);

        return new
        {
            centerId = meta.Id,
            code = meta.Code,
            name = meta.Name,
            logoUrl,
            logoIcon = meta.LogoIcon,
            uiTemplate = meta.UiTemplate,
            uiColorMode = meta.UiColorMode,
            uiAccentTheme = meta.UiAccentTheme,
            uiBackgroundColor = meta.UiBackgroundColor
        };
    }

    private static object MapUserProfile(User user) =>
        new
        {
            id = user.Id,
            centerId = user.CenterId,
            fullName = user.FullName,
            email = user.Email,
            phoneNumber = user.PhoneNumber,
            role = user.Role,
            isSuperAdmin = user.IsSuperAdmin,
            mustChangePassword = user.MustChangePassword,
            twoFactorEnabled = user.TwoFactorEnabled,
            studentId = user.StudentId,
            associatedStudents = user.AssociatedStudents
                .Select(s => new { id = s.Id, name = s.Name })
                .ToList()
        };

    private static string FormatReadableSecret(string secret)
    {
        var chunks = new List<string>();
        for (var i = 0; i < secret.Length; i += 4)
        {
            var len = Math.Min(4, secret.Length - i);
            chunks.Add(secret.Substring(i, len));
        }

        return string.Join(' ', chunks);
    }
}
