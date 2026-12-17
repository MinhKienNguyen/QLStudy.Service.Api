using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using QLStudy.Domain.Constants;
using QLStudy.Domain.Entities;
using QLStudy.Infrastructure.Data;

namespace QLStudy.API.Controllers;

[ApiController]
[Route("api/[controller]")]
public class AuthController : BaseApiController
{
    private const int MinPasswordLength = 6;
    private readonly PasswordHasher<User> _passwordHasher = new();
    private readonly IConfiguration _configuration;

    public AuthController(QLStudyDbContext context, IConfiguration configuration)
        : base(context)
    {
        _configuration = configuration;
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

    [HttpPost("login")]
    public async Task<IActionResult> Login([FromBody] LoginRequest request)
    {
        var cleanEmail = request.Email?.Trim() ?? string.Empty;
        if (cleanEmail.Length == 0 || string.IsNullOrEmpty(request.Password))
        {
            return BadRequest(new { message = "Vui lòng nhập đầy đủ Email và mật khẩu." });
        }

        var user = await Context.Users
            .Include(u => u.Student)
            .Include(u => u.AssociatedStudents)
            .FirstOrDefaultAsync(u => u.Email == cleanEmail);

        if (user == null || user.Status != EntityStatuses.Active)
        {
            return BadRequest(new { message = "Thông tin đăng nhập không chính xác hoặc tài khoản đã bị khóa." });
        }

        var verifyResult = _passwordHasher.VerifyHashedPassword(user, user.PasswordHash, request.Password);
        if (verifyResult == PasswordVerificationResult.Failed)
        {
            return BadRequest(new { message = "Thông tin đăng nhập không chính xác hoặc tài khoản đã bị khóa." });
        }

        var secretKey = _configuration["Jwt:SecretKey"];
        var token = JwtHelper.GenerateToken(user, secretKey);
        AppendSessionCookie(token);

        var permissions = await LoadRolePermissionsAsync(user.Role);
        var centerBranding = await LoadCenterBrandingAsync(user.CenterId);

        return Ok(new
        {
            user = MapUserProfile(user, token),
            permissions,
            centerBranding
        });
    }

    [HttpPost("logout")]
    public IActionResult Logout()
    {
        Response.Cookies.Delete(AuthConstants.SessionCookieName, BuildCookieOptions(null));
        return Ok(new { message = "Đăng xuất thành công." });
    }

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

    [HttpPost("change-password")]
    public async Task<IActionResult> ChangePassword([FromBody] ChangePasswordRequest request)
    {
        var user = await GetCurrentUserAsync();
        if (user == null)
        {
            return Unauthorized();
        }

        if (string.IsNullOrWhiteSpace(request.NewPassword) || request.NewPassword.Trim().Length < MinPasswordLength)
        {
            return BadRequest(new { message = $"Mật khẩu mới phải có ít nhất {MinPasswordLength} ký tự." });
        }

        var verifyResult = _passwordHasher.VerifyHashedPassword(user, user.PasswordHash, request.OldPassword ?? string.Empty);
        if (verifyResult == PasswordVerificationResult.Failed)
        {
            return BadRequest(new { message = "Mật khẩu hiện tại không chính xác." });
        }

        user.PasswordHash = _passwordHasher.HashPassword(user, request.NewPassword);
        await Context.SaveChangesAsync();

        return Ok(new { message = "Đổi mật khẩu thành công." });
    }

    [HttpGet("me")]
    public async Task<IActionResult> Me()
    {
        var user = await GetCurrentUserAsync();
        if (user == null)
        {
            return Unauthorized();
        }

        var permissions = await LoadRolePermissionsAsync(user.Role);
        var centerBranding = await LoadCenterBrandingAsync(user.CenterId);

        return Ok(new
        {
            user = MapUserProfile(user, null),
            permissions,
            centerBranding
        });
    }

    private void AppendSessionCookie(string token)
    {
        var expires = DateTimeOffset.UtcNow.AddDays(7);
        Response.Cookies.Append(AuthConstants.SessionCookieName, token, BuildCookieOptions(expires));
    }

    private CookieOptions BuildCookieOptions(DateTimeOffset? expires) =>
        new()
        {
            HttpOnly = true,
            Secure = Request.IsHttps,
            SameSite = SameSiteMode.Lax,
            Expires = expires,
            Path = "/"
        };

    private async Task<Dictionary<string, bool>> LoadRolePermissionsAsync(string role)
    {
        if (role == UserRoles.Manager)
        {
            return ScreenKeys.All.ToDictionary(key => key, _ => true);
        }

        if (role is UserRoles.Student or UserRoles.Parent)
        {
            return new Dictionary<string, bool>
            {
                [ScreenKeys.Dashboard] = true
            };
        }

        return await Context.ScreenPermissions
            .Where(p => p.Role == role)
            .ToDictionaryAsync(p => p.ScreenKey, p => p.IsAllowed);
    }

    private async Task<object?> LoadCenterBrandingAsync(int centerId)
    {
        var center = await Context.Centers
            .AsNoTracking()
            .FirstOrDefaultAsync(c => c.Id == centerId);

        if (center == null)
        {
            return null;
        }

        return new
        {
            centerId = center.Id,
            code = center.Code,
            name = center.Name,
            logoUrl = center.LogoUrl,
            logoIcon = string.IsNullOrWhiteSpace(center.LogoIcon) ? UiTemplateDefaults.LogoIcon : center.LogoIcon,
            uiTemplate = string.IsNullOrWhiteSpace(center.UiTemplate) ? UiTemplateDefaults.Template : center.UiTemplate,
            uiColorMode = string.IsNullOrWhiteSpace(center.UiColorMode) ? UiTemplateDefaults.ColorMode : center.UiColorMode,
            uiAccentTheme = string.IsNullOrWhiteSpace(center.UiAccentTheme) ? UiTemplateDefaults.AccentTheme : center.UiAccentTheme
        };
    }

    private static object MapUserProfile(User user, string? token) =>
        new
        {
            user.Id,
            user.CenterId,
            user.FullName,
            user.Email,
            user.PhoneNumber,
            user.Role,
            user.StudentId,
            AssociatedStudents = user.AssociatedStudents.Select(s => new { s.Id, s.Name }).ToList(),
            Token = token
        };
}
