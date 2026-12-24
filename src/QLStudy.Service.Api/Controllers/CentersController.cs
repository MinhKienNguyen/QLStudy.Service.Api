using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using QLStudy.Application.Common.Caching;
using QLStudy.Domain.Constants;
using QLStudy.Domain.Entities;
using QLStudy.Infrastructure.Data;
using QLStudy.Service.Api.Authentication;
using QLStudy.Service.Api.Services.Centers;
using QLStudy.Service.Api.Services.Security;

namespace QLStudy.API.Controllers;

[ApiController]
[Route("api/[controller]")]
public class CentersController : BaseApiController
{
    private static readonly HashSet<string> SupportedTemplates = new(StringComparer.OrdinalIgnoreCase)
    {
        "minimal-bento",
        "modern-glass",
        "enterprise-clean",
        "compact-erp"
    };

    private static readonly HashSet<string> SupportedColorModes = new(StringComparer.OrdinalIgnoreCase)
    {
        "dark",
        "light"
    };

    private static readonly HashSet<string> SupportedAccentThemes = new(StringComparer.OrdinalIgnoreCase)
    {
        "indigo",
        "emerald",
        "violet",
        "rose",
        "amber",
        "cyan"
    };

    private readonly IAppCacheService _appCache;
    private readonly UserSessionService _sessionService;
    private readonly ISecurityAuditService _auditService;

    public CentersController(
        QLStudyDbContext context,
        IAppCacheService appCache,
        UserSessionService sessionService,
        ISecurityAuditService auditService)
        : base(context)
    {
        _appCache = appCache;
        _sessionService = sessionService;
        _auditService = auditService;
    }

    public sealed class CenterBrandingModel
    {
        public string? Name { get; set; }
        public string? LogoUrl { get; set; }
        public string? LogoIcon { get; set; }
        public string? UiTemplate { get; set; }
        public string? UiColorMode { get; set; }
        public string? UiAccentTheme { get; set; }
        public string? UiBackgroundColor { get; set; }
    }

    public sealed class PaymentSettingsModel
    {
        public string? BankName { get; set; }
        public string? BankAccountNumber { get; set; }
        public string? BankAccountName { get; set; }
        public string? PaymentQrCode { get; set; }
        public string? PayOSClientId { get; set; }
        public string? PayOSApiKey { get; set; }
        public string? PayOSChecksumKey { get; set; }
    }

    public sealed class UpdateCenterMetaModel
    {
        public string Name { get; set; } = string.Empty;
        public string Code { get; set; } = string.Empty;
        public string? Domain { get; set; }
        public string Status { get; set; } = EntityStatuses.Active;
        public string? LogoUrl { get; set; }
        public string? LogoIcon { get; set; }
        public string? UiTemplate { get; set; }
        public string? UiAccentTheme { get; set; }
        public string? UiBackgroundColor { get; set; }
    }

    private bool IsItAdminContext(AuthenticatedUserContext? userCtx) =>
        userCtx != null && (userCtx.Role == UserRoles.SystemAdmin || userCtx.IsSuperAdmin);

    [Authorize]
    [HttpGet]
    public async Task<IActionResult> GetAllCenters(CancellationToken cancellationToken)
    {
        var userCtx = GetCurrentUserContext();
        if (!IsItAdminContext(userCtx))
        {
            return ForbiddenMessage("Chỉ Quản trị hệ thống (IT Admin) mới có quyền quản lý danh sách Trung tâm.");
        }

        var centers = await Context.Centers
            .IgnoreQueryFilters()
            .AsNoTracking()
            .OrderBy(c => c.Id)
            .Select(c => new
            {
                c.Id,
                c.Code,
                c.Name,
                c.Domain,
                c.Status,
                c.LogoUrl,
                c.LogoIcon,
                c.UiTemplate,
                c.UiColorMode,
                c.UiAccentTheme,
                c.UiBackgroundColor,
                c.CreatedAt
            })
            .ToListAsync(cancellationToken);

        var semCounts = await Context.Semesters
            .IgnoreQueryFilters()
            .AsNoTracking()
            .GroupBy(s => s.CenterId)
            .Select(g => new { CenterId = g.Key, Count = g.Count() })
            .ToDictionaryAsync(x => x.CenterId, x => x.Count, cancellationToken);

        var classCounts = await Context.Classes
            .IgnoreQueryFilters()
            .AsNoTracking()
            .GroupBy(c => c.CenterId)
            .Select(g => new { CenterId = g.Key, Count = g.Count() })
            .ToDictionaryAsync(x => x.CenterId, x => x.Count, cancellationToken);

        var studentCounts = await Context.Students
            .IgnoreQueryFilters()
            .AsNoTracking()
            .GroupBy(s => s.CenterId)
            .Select(g => new { CenterId = g.Key, Count = g.Count() })
            .ToDictionaryAsync(x => x.CenterId, x => x.Count, cancellationToken);

        var managersByCenter = await Context.Users
            .IgnoreQueryFilters()
            .AsNoTracking()
            .Where(u => u.Role == UserRoles.Manager)
            .OrderBy(u => u.Id)
            .Select(u => new { u.CenterId, u.FullName, u.Email })
            .ToListAsync(cancellationToken);

        var userCounts = await Context.Users
            .IgnoreQueryFilters()
            .AsNoTracking()
            .GroupBy(u => u.CenterId)
            .Select(g => new { CenterId = g.Key, Count = g.Count() })
            .ToDictionaryAsync(x => x.CenterId, x => x.Count, cancellationToken);

        var primaryManagerMap = managersByCenter
            .GroupBy(m => m.CenterId)
            .ToDictionary(g => g.Key, g => g.First());

        var result = centers.Select(c =>
        {
            primaryManagerMap.TryGetValue(c.Id, out var mgr);
            return new
            {
                c.Id,
                c.Code,
                c.Name,
                c.Domain,
                c.Status,
                c.LogoUrl,
                c.LogoIcon,
                c.UiTemplate,
                c.UiColorMode,
                c.UiAccentTheme,
                c.UiBackgroundColor,
                c.CreatedAt,
                isCurrent = c.Id == userCtx!.CenterId,
                semesterCount = semCounts.GetValueOrDefault(c.Id, 0),
                classCount = classCounts.GetValueOrDefault(c.Id, 0),
                studentCount = studentCounts.GetValueOrDefault(c.Id, 0),
                userCount = userCounts.GetValueOrDefault(c.Id, 0),
                managerName = mgr?.FullName,
                managerEmail = mgr?.Email
            };
        });

        return Ok(result);
    }

    [Authorize]
    [HttpPost]
    public async Task<IActionResult> CreateCenter(
        [FromBody] ProvisionCenterRequest request,
        CancellationToken cancellationToken)
    {
        var userCtx = GetCurrentUserContext();
        if (!IsItAdminContext(userCtx))
        {
            return ForbiddenMessage("Chỉ Quản trị hệ thống (IT Admin) mới có quyền khởi tạo Trung tâm mới.");
        }

        var (provisioned, error) = await CenterProvisioningService.ProvisionNewCenterAsync(
            Context,
            request,
            cancellationToken);

        if (error != null || provisioned == null)
        {
            return BadRequest(new { message = error ?? "Không thể khởi tạo Trung tâm mới." });
        }

        await _auditService.RecordAsync(
            new AuditEventPayload(
                SecurityAuditEvents.CenterCreated,
                $"Khởi tạo Trung tâm mới '{provisioned.Center.Name}' (Mã: {provisioned.Center.Code}, "
                    + $"Học kỳ: {provisioned.Semester.Name}).",
                AuditSeverities.Warning,
                provisioned.Center.Code),
            cancellationToken);

        return Ok(new
        {
            id = provisioned.Center.Id,
            code = provisioned.Center.Code,
            name = provisioned.Center.Name,
            semesterId = provisioned.Semester.Id,
            managerEmail = provisioned.ManagerUser?.Email,
            message = $"Đã khởi tạo Trung tâm '{provisioned.Center.Name}' thành công."
        });
    }

    [Authorize]
    [HttpPut("{id:int}")]
    public async Task<IActionResult> UpdateCenterMeta(
        int id,
        [FromBody] UpdateCenterMetaModel model,
        CancellationToken cancellationToken)
    {
        var userCtx = GetCurrentUserContext();
        if (!IsItAdminContext(userCtx))
        {
            return ForbiddenMessage("Chỉ Quản trị hệ thống (IT Admin) mới có quyền cập nhật thông tin Trung tâm.");
        }

        var center = await Context.Centers
            .IgnoreQueryFilters()
            .FirstOrDefaultAsync(c => c.Id == id, cancellationToken);

        if (center == null)
        {
            return NotFound(new { message = "Không tìm thấy Trung tâm." });
        }

        var cleanName = model.Name?.Trim() ?? string.Empty;
        var cleanCode = CenterProvisioningService.NormalizeCenterCode(model.Code);
        if (cleanName.Length == 0 || cleanCode.Length < 2)
        {
            return BadRequest(new { message = "Tên và Mã định danh Trung tâm không hợp lệ." });
        }

        var duplicateCode = await Context.Centers
            .IgnoreQueryFilters()
            .AsNoTracking()
            .AnyAsync(c => c.Code == cleanCode && c.Id != id, cancellationToken);

        if (duplicateCode)
        {
            return BadRequest(new { message = $"Mã định danh '{cleanCode}' đã thuộc về Trung tâm khác." });
        }

        var oldCode = center.Code;
        var nextStatus = model.Status == EntityStatuses.Locked ? EntityStatuses.Locked : EntityStatuses.Active;

        center.Name = cleanName;
        center.Code = cleanCode;
        center.Domain = string.IsNullOrWhiteSpace(model.Domain) ? null : model.Domain.Trim().ToLowerInvariant();
        center.Status = nextStatus;
        center.LogoUrl = string.IsNullOrWhiteSpace(model.LogoUrl) ? null : model.LogoUrl.Trim();
        center.UiBackgroundColor = CenterProvisioningService.NormalizeHexColor(model.UiBackgroundColor);

        if (!string.IsNullOrWhiteSpace(model.LogoIcon))
        {
            center.LogoIcon = model.LogoIcon.Trim();
        }

        if (!string.IsNullOrWhiteSpace(model.UiTemplate) && SupportedTemplates.Contains(model.UiTemplate.Trim()))
        {
            center.UiTemplate = model.UiTemplate.Trim().ToLowerInvariant();
        }

        if (!string.IsNullOrWhiteSpace(model.UiAccentTheme) && SupportedAccentThemes.Contains(model.UiAccentTheme.Trim()))
        {
            center.UiAccentTheme = model.UiAccentTheme.Trim().ToLowerInvariant();
        }

        _auditService.Enqueue(new AuditEventPayload(
            SecurityAuditEvents.CenterUpdated,
            $"Cập nhật Trung tâm '{center.Name}' (Mã: {center.Code}, Trạng thái: {center.Status}).",
            nextStatus == EntityStatuses.Locked ? AuditSeverities.Critical : AuditSeverities.Info,
            center.Code));

        await Context.SaveChangesAsync(cancellationToken);
        _appCache.InvalidateCenter(center.Id, oldCode);
        _appCache.InvalidateCenter(center.Id, center.Code);

        return Ok(new { message = $"Đã cập nhật Trung tâm '{center.Name}'." });
    }

    [Authorize]
    [HttpPost("{id:int}/switch")]
    public async Task<IActionResult> SwitchActiveCenter(int id, CancellationToken cancellationToken)
    {
        var userCtx = GetCurrentUserContext();
        if (!IsItAdminContext(userCtx))
        {
            return ForbiddenMessage("Chỉ Quản trị hệ thống (IT Admin) mới có quyền chuyển đổi giữa các Trung tâm.");
        }

        var targetCenter = await Context.Centers
            .IgnoreQueryFilters()
            .AsNoTracking()
            .FirstOrDefaultAsync(c => c.Id == id, cancellationToken);

        if (targetCenter == null)
        {
            return NotFound(new { message = "Trung tâm được chọn không tồn tại." });
        }

        var superAdmin = await Context.Users
            .IgnoreQueryFilters()
            .FirstOrDefaultAsync(u => u.Id == userCtx!.Id, cancellationToken);

        if (superAdmin == null)
        {
            return Unauthorized();
        }

        var issued = await _sessionService.SwitchSessionCenterAsync(
            superAdmin,
            GetCurrentSessionKey(),
            targetCenter.Id,
            HttpContext,
            cancellationToken);

        AppendAccessAndOptionalRefreshCookies(issued.AccessToken, issued.RawRefreshToken);

        await _auditService.RecordAsync(
            new AuditEventPayload(
                SecurityAuditEvents.CenterSwitched,
                $"SuperAdmin chuyển ngữ cảnh quản trị sang '{targetCenter.Name}' (#{targetCenter.Code}).",
                AuditSeverities.Info,
                targetCenter.Code,
                targetCenter.Id),
            cancellationToken);

        var permissions = await _appCache.GetRolePermissionsAsync(targetCenter.Id, userCtx!.Role, cancellationToken);
        return Ok(new
        {
            activeCenterId = targetCenter.Id,
            permissions,
            centerBranding = MapBrandingResponse(targetCenter),
            message = $"Đã chuyển sang làm việc tại: {targetCenter.Name}"
        });
    }

    [AllowAnonymous]
    [HttpGet("branding")]
    public async Task<IActionResult> GetBranding([FromQuery] string? code, CancellationToken cancellationToken)
    {
        var userCtx = GetCurrentUserContext();
        CachedCenterMeta? meta = null;

        if (!string.IsNullOrWhiteSpace(code))
        {
            meta = await _appCache.GetCenterByCodeAsync(code.Trim(), cancellationToken);
        }

        if (meta == null)
        {
            var centerId = userCtx?.CenterId ?? (CurrentTenant.CenterId > 0 ? CurrentTenant.CenterId : 1);
            meta = await _appCache.GetCenterByIdAsync(centerId, cancellationToken);
        }

        if (meta == null)
        {
            return NotFound();
        }

        var logoUrl = await Context.Centers
            .IgnoreQueryFilters()
            .AsNoTracking()
            .Where(c => c.Id == meta.Id)
            .Select(c => c.LogoUrl)
            .FirstOrDefaultAsync(cancellationToken);

        return Ok(new
        {
            centerId = meta.Id,
            code = meta.Code,
            name = meta.Name,
            status = meta.Status,
            logoUrl,
            logoIcon = meta.LogoIcon,
            uiTemplate = meta.UiTemplate,
            uiColorMode = meta.UiColorMode,
            uiAccentTheme = meta.UiAccentTheme,
            uiBackgroundColor = meta.UiBackgroundColor
        });
    }

    [Authorize(Roles = UserRoles.Manager)]
    [HttpPut("branding")]
    public async Task<IActionResult> UpdateBranding(
        [FromBody] CenterBrandingModel model,
        CancellationToken cancellationToken)
    {
        var userCtx = GetCurrentUserContext();
        if (userCtx == null)
        {
            return Unauthorized();
        }

        var center = await Context.Centers
            .IgnoreQueryFilters()
            .FirstOrDefaultAsync(c => c.Id == userCtx.CenterId, cancellationToken);

        if (center == null)
        {
            return NotFound();
        }

        var cleanName = model.Name?.Trim();
        if (!string.IsNullOrWhiteSpace(cleanName))
        {
            center.Name = cleanName;
        }

        center.LogoUrl = string.IsNullOrWhiteSpace(model.LogoUrl) ? null : model.LogoUrl.Trim();

        if (!string.IsNullOrWhiteSpace(model.LogoIcon))
        {
            center.LogoIcon = model.LogoIcon.Trim();
        }

        if (!string.IsNullOrWhiteSpace(model.UiTemplate) && SupportedTemplates.Contains(model.UiTemplate.Trim()))
        {
            center.UiTemplate = model.UiTemplate.Trim().ToLowerInvariant();
        }

        if (!string.IsNullOrWhiteSpace(model.UiColorMode) && SupportedColorModes.Contains(model.UiColorMode.Trim()))
        {
            center.UiColorMode = model.UiColorMode.Trim().ToLowerInvariant();
        }

        if (!string.IsNullOrWhiteSpace(model.UiAccentTheme) && SupportedAccentThemes.Contains(model.UiAccentTheme.Trim()))
        {
            center.UiAccentTheme = model.UiAccentTheme.Trim().ToLowerInvariant();
        }

        center.UiBackgroundColor = CenterProvisioningService.NormalizeHexColor(model.UiBackgroundColor);

        await Context.SaveChangesAsync(cancellationToken);
        _appCache.InvalidateCenter(center.Id, center.Code);

        return Ok(MapBrandingResponse(center));
    }

    [Authorize(Roles = UserRoles.Manager)]
    [RequireScreenPermission(ScreenKeys.PaymentConfig)]
    [HttpGet("payment-settings")]
    public async Task<IActionResult> GetPaymentSettings(CancellationToken cancellationToken)
    {
        var userCtx = GetCurrentUserContext();
        if (userCtx == null)
        {
            return Unauthorized();
        }

        var settings = await Context.Centers
            .IgnoreQueryFilters()
            .AsNoTracking()
            .Where(c => c.Id == userCtx.CenterId)
            .Select(c => new
            {
                c.BankName,
                c.BankAccountNumber,
                c.BankAccountName,
                c.PaymentQrCode,
                c.PayOSClientId,
                HasApiKey = !string.IsNullOrWhiteSpace(c.PayOSApiKey),
                HasChecksum = !string.IsNullOrWhiteSpace(c.PayOSChecksumKey)
            })
            .FirstOrDefaultAsync(cancellationToken);

        if (settings == null)
        {
            return NotFound();
        }

        return Ok(new
        {
            bankName = settings.BankName,
            bankAccountNumber = settings.BankAccountNumber,
            bankAccountName = settings.BankAccountName,
            paymentQrCode = settings.PaymentQrCode,
            payOSClientId = settings.PayOSClientId,
            payOSApiKey = settings.HasApiKey ? AuthConstants.MaskedSecret : string.Empty,
            payOSChecksumKey = settings.HasChecksum ? AuthConstants.MaskedSecret : string.Empty,
            hasPayOSConfigured = !string.IsNullOrWhiteSpace(settings.PayOSClientId)
                && settings.HasApiKey
                && settings.HasChecksum
        });
    }

    [Authorize(Roles = UserRoles.Manager)]
    [RequireScreenPermission(ScreenKeys.PaymentConfig)]
    [HttpPost("payment-settings")]
    public async Task<IActionResult> SavePaymentSettings(
        [FromBody] PaymentSettingsModel model,
        CancellationToken cancellationToken)
    {
        var userCtx = GetCurrentUserContext();
        if (userCtx == null)
        {
            return Unauthorized();
        }

        var center = await Context.Centers
            .IgnoreQueryFilters()
            .FirstOrDefaultAsync(c => c.Id == userCtx.CenterId, cancellationToken);

        if (center == null)
        {
            return NotFound();
        }

        center.BankName = model.BankName?.Trim();
        center.BankAccountNumber = model.BankAccountNumber?.Trim();
        center.BankAccountName = model.BankAccountName?.Trim();
        center.PaymentQrCode = string.IsNullOrWhiteSpace(model.PaymentQrCode) ? null : model.PaymentQrCode.Trim();

        if (model.PayOSClientId != null)
        {
            center.PayOSClientId = string.IsNullOrWhiteSpace(model.PayOSClientId) ? null : model.PayOSClientId.Trim();
        }

        if (model.PayOSApiKey != null && model.PayOSApiKey != AuthConstants.MaskedSecret)
        {
            center.PayOSApiKey = string.IsNullOrWhiteSpace(model.PayOSApiKey) ? null : model.PayOSApiKey.Trim();
        }

        if (model.PayOSChecksumKey != null && model.PayOSChecksumKey != AuthConstants.MaskedSecret)
        {
            var trimmed = model.PayOSChecksumKey.Trim();
            center.PayOSChecksumKey = string.IsNullOrWhiteSpace(trimmed) ? null : trimmed;
        }

        _auditService.Enqueue(new AuditEventPayload(
            SecurityAuditEvents.PaymentConfigUpdated,
            $"Cập nhật cấu hình ngân hàng thụ hưởng ({center.BankName ?? "N/A"} - {center.BankAccountNumber ?? "N/A"}) & PayOS.",
            AuditSeverities.Critical,
            center.BankAccountNumber));

        await Context.SaveChangesAsync(cancellationToken);
        return Ok(new { success = true });
    }

    private void AppendAccessAndOptionalRefreshCookies(string accessToken, string? rawRefreshToken)
    {
        var accessExpires = DateTimeOffset.UtcNow.AddMinutes(AuthConstants.AccessTokenMinutes);
        Response.Cookies.Append(
            AuthConstants.SessionCookieName,
            accessToken,
            new CookieOptions
            {
                HttpOnly = true,
                Secure = Request.IsHttps,
                SameSite = SameSiteMode.Lax,
                Expires = accessExpires,
                Path = "/"
            });

        if (!string.IsNullOrWhiteSpace(rawRefreshToken))
        {
            var refreshExpires = DateTimeOffset.UtcNow.AddDays(AuthConstants.RefreshTokenDays);
            Response.Cookies.Append(
                AuthConstants.RefreshCookieName,
                rawRefreshToken,
                new CookieOptions
                {
                    HttpOnly = true,
                    Secure = Request.IsHttps,
                    SameSite = SameSiteMode.Lax,
                    Expires = refreshExpires,
                    Path = "/api/auth"
                });
        }
    }

    private static object MapBrandingResponse(Center center) =>
        new
        {
            centerId = center.Id,
            code = center.Code,
            name = center.Name,
            status = center.Status,
            logoUrl = center.LogoUrl,
            logoIcon = string.IsNullOrWhiteSpace(center.LogoIcon) ? UiTemplateDefaults.LogoIcon : center.LogoIcon,
            uiTemplate = string.IsNullOrWhiteSpace(center.UiTemplate) ? UiTemplateDefaults.Template : center.UiTemplate,
            uiColorMode = string.IsNullOrWhiteSpace(center.UiColorMode) ? UiTemplateDefaults.ColorMode : center.UiColorMode,
            uiAccentTheme = string.IsNullOrWhiteSpace(center.UiAccentTheme) ? UiTemplateDefaults.AccentTheme : center.UiAccentTheme,
            uiBackgroundColor = center.UiBackgroundColor
        };
}
