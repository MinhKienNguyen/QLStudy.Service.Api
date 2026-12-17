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

namespace QLStudy.API.Controllers;

[ApiController]
[Route("api/[controller]")]
public class AuthController : BaseApiController
{
    private const int MinPasswordLength = 6;
    private readonly PasswordHasher<User> _passwordHasher = new();
    private readonly IConfiguration _configuration;
    private readonly IAppCacheService _appCache;

    public AuthController(
        QLStudyDbContext context,
        IConfiguration configuration,
        IAppCacheService appCache)
        : base(context)
    {
        _configuration = configuration;
        _appCache = appCache;
    }

    public sealed class LoginRequest
    {
        public string Email { get; set; } = string.Empty;
        public string Password { get; set; } = string.Empty;
    }

    public sealed class ForgotPasswordRequest
    {
        public string Email { get; set; } = string.Empty;
    }

    public sealed class ChangePasswordRequest
    {
        public string OldPassword { get; set; } = string.Empty;
        public string NewPassword { get; set; } = string.Empty;
    }

    [AllowAnonymous]
    [EnableRateLimiting("auth")]
    [HttpPost("login")]
    public async Task<IActionResult> Login([FromBody] LoginRequest request, CancellationToken cancellationToken)
    {
        var cleanEmail = request.Email?.Trim() ?? string.Empty;
        if (cleanEmail.Length == 0 || string.IsNullOrEmpty(request.Password))
        {
            return BadRequest(new { message = "Vui lòng nhập đầy đủ Email và mật khẩu." });
        }

        var user = await Context.Users
            .Include(u => u.AssociatedStudents)
            .FirstOrDefaultAsync(u => u.Email == cleanEmail, cancellationToken);

        if (user == null || user.Status != EntityStatuses.Active)
        {
            return BadRequest(new { message = "Thông tin đăng nhập không chính xác hoặc tài khoản đã bị khóa." });
        }

        var verifyResult = _passwordHasher.VerifyHashedPassword(user, user.PasswordHash, request.Password);
        if (verifyResult == PasswordVerificationResult.Failed)
        {
            return BadRequest(new { message = "Thông tin đăng nhập không chính xác hoặc tài khoản đã bị khóa." });
        }

        await IssueAndPersistTokensAsync(user, cancellationToken);
        _appCache.InvalidateUser(user.Id);

        var permissions = await _appCache.GetRolePermissionsAsync(user.CenterId, user.Role, cancellationToken);
        var centerBranding = await LoadCenterBrandingDtoAsync(user.CenterId, cancellationToken);

        return Ok(new
        {
            user = MapUserProfile(user),
            permissions,
            centerBranding
        });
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

        var refreshHash = JwtTokenService.HashRefreshToken(rawRefresh);
        var now = DateTime.UtcNow;

        var user = await Context.Users
            .IgnoreQueryFilters()
            .FirstOrDefaultAsync(
                u => u.RefreshTokenHash == refreshHash
                    && u.Status == EntityStatuses.Active
                    && u.RefreshTokenExpiresAt != null
                    && u.RefreshTokenExpiresAt > now,
                cancellationToken);

        if (user == null)
        {
            ClearAuthCookies();
            return Unauthorized(new { message = "Phiên làm mới không hợp lệ hoặc đã hết hạn." });
        }

        await IssueAndPersistTokensAsync(user, cancellationToken);
        _appCache.InvalidateUser(user.Id);

        return Ok(new { refreshed = true });
    }

    [AllowAnonymous]
    [HttpPost("logout")]
    public async Task<IActionResult> Logout(CancellationToken cancellationToken)
    {
        var userCtx = GetCurrentUserContext();
        if (userCtx != null)
        {
            var trackedUser = await Context.Users
                .IgnoreQueryFilters()
                .FirstOrDefaultAsync(u => u.Id == userCtx.Id, cancellationToken);

            if (trackedUser != null)
            {
                trackedUser.RefreshTokenHash = null;
                trackedUser.RefreshTokenExpiresAt = null;
                trackedUser.TokenVersion = Math.Max(1, trackedUser.TokenVersion) + 1;
                await Context.SaveChangesAsync(cancellationToken);
            }

            _appCache.InvalidateUser(userCtx.Id);
        }
        else if (Request.Cookies.TryGetValue(AuthConstants.RefreshCookieName, out var rawRefresh)
                 && !string.IsNullOrWhiteSpace(rawRefresh))
        {
            var refreshHash = JwtTokenService.HashRefreshToken(rawRefresh);
            var trackedUser = await Context.Users
                .IgnoreQueryFilters()
                .FirstOrDefaultAsync(u => u.RefreshTokenHash == refreshHash, cancellationToken);

            if (trackedUser != null)
            {
                trackedUser.RefreshTokenHash = null;
                trackedUser.RefreshTokenExpiresAt = null;
                trackedUser.TokenVersion = Math.Max(1, trackedUser.TokenVersion) + 1;
                await Context.SaveChangesAsync(cancellationToken);
                _appCache.InvalidateUser(trackedUser.Id);
            }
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
            return BadRequest(new { message = "Vui lòng nhập địa chỉ Email." });
        }

        return Ok(new
        {
            message = "Để đảm bảo an toàn tài khoản, vui lòng liên hệ Quản lý Trung tâm "
                + "để được cấp lại mật khẩu mới."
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

        if (string.IsNullOrWhiteSpace(request.NewPassword) || request.NewPassword.Trim().Length < MinPasswordLength)
        {
            return BadRequest(new { message = $"Mật khẩu mới phải có ít nhất {MinPasswordLength} ký tự." });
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

        user.PasswordHash = _passwordHasher.HashPassword(user, request.NewPassword);
        user.TokenVersion = Math.Max(1, user.TokenVersion) + 1;

        await IssueAndPersistTokensAsync(user, cancellationToken);
        _appCache.InvalidateUser(user.Id);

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
                studentId = userCtx.StudentId,
                associatedStudents = userCtx.AssociatedStudents
                    .Select(s => new { id = s.Id, name = s.Name })
                    .ToList()
            },
            permissions,
            centerBranding
        });
    }

    private async Task IssueAndPersistTokensAsync(User user, CancellationToken cancellationToken)
    {
        if (user.TokenVersion <= 0)
        {
            user.TokenVersion = 1;
        }

        var secretKey = _configuration["Jwt:SecretKey"];
        var accessToken = JwtTokenService.GenerateAccessToken(user, secretKey);
        var rawRefreshToken = JwtTokenService.GenerateRefreshToken();

        user.RefreshTokenHash = JwtTokenService.HashRefreshToken(rawRefreshToken);
        user.RefreshTokenExpiresAt = DateTime.UtcNow.AddDays(AuthConstants.RefreshTokenDays);

        await Context.SaveChangesAsync(cancellationToken);

        AppendAuthCookies(accessToken, rawRefreshToken);
    }

    private void AppendAuthCookies(string accessToken, string rawRefreshToken)
    {
        var accessCookieExpires = DateTimeOffset.UtcNow.AddMinutes(AuthConstants.AccessTokenMinutes);
        var refreshCookieExpires = DateTimeOffset.UtcNow.AddDays(AuthConstants.RefreshTokenDays);

        Response.Cookies.Append(
            AuthConstants.SessionCookieName,
            accessToken,
            BuildCookieOptions(accessCookieExpires, "/"));

        Response.Cookies.Append(
            AuthConstants.RefreshCookieName,
            rawRefreshToken,
            BuildCookieOptions(refreshCookieExpires, "/api/auth"));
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
            uiAccentTheme = meta.UiAccentTheme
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
            studentId = user.StudentId,
            associatedStudents = user.AssociatedStudents
                .Select(s => new { id = s.Id, name = s.Name })
                .ToList()
        };
}
