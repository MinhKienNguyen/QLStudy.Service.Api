using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using QLStudy.Domain.Constants;
using QLStudy.Domain.Entities;
using QLStudy.Infrastructure.Data;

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

    public CentersController(QLStudyDbContext context)
        : base(context)
    {
    }

    public sealed class CenterBrandingModel
    {
        public string? Name { get; set; }
        public string? LogoUrl { get; set; }
        public string? LogoIcon { get; set; }
        public string? UiTemplate { get; set; }
        public string? UiColorMode { get; set; }
        public string? UiAccentTheme { get; set; }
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

    [HttpGet("branding")]
    public async Task<IActionResult> GetBranding()
    {
        var user = await GetCurrentUserAsync();
        var centerId = user?.CenterId ?? (CurrentTenant.CenterId > 0 ? CurrentTenant.CenterId : 1);
        var center = await Context.Centers
            .AsNoTracking()
            .FirstOrDefaultAsync(c => c.Id == centerId);

        if (center == null)
        {
            return NotFound();
        }

        return Ok(MapBrandingResponse(center));
    }

    [HttpPut("branding")]
    public async Task<IActionResult> UpdateBranding([FromBody] CenterBrandingModel model)
    {
        var user = await GetCurrentUserAsync();
        if (user == null)
        {
            return Unauthorized();
        }

        if (user.Role != UserRoles.Manager)
        {
            return ForbiddenMessage("Chỉ Quản lý Trung tâm mới có quyền thay đổi giao diện và nhận diện thương hiệu.");
        }

        var center = await Context.Centers.FirstOrDefaultAsync(c => c.Id == user.CenterId);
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

        await Context.SaveChangesAsync();
        return Ok(MapBrandingResponse(center));
    }

    [HttpGet("payment-settings")]
    public async Task<IActionResult> GetPaymentSettings()
    {
        var user = await GetCurrentUserAsync();
        if (user == null)
        {
            return Unauthorized();
        }

        if (user.Role != UserRoles.Manager)
        {
            return ForbiddenMessage("Chỉ Quản lý Trung tâm mới có quyền xem cấu hình thanh toán.");
        }

        var center = await Context.Centers
            .AsNoTracking()
            .FirstOrDefaultAsync(c => c.Id == user.CenterId);

        if (center == null)
        {
            return NotFound();
        }

        return Ok(new
        {
            bankName = center.BankName,
            bankAccountNumber = center.BankAccountNumber,
            bankAccountName = center.BankAccountName,
            paymentQrCode = center.PaymentQrCode,
            payOSClientId = center.PayOSClientId,
            payOSApiKey = string.IsNullOrWhiteSpace(center.PayOSApiKey) ? string.Empty : AuthConstants.MaskedSecret,
            payOSChecksumKey = string.IsNullOrWhiteSpace(center.PayOSChecksumKey) ? string.Empty : AuthConstants.MaskedSecret,
            hasPayOSConfigured = !string.IsNullOrWhiteSpace(center.PayOSClientId)
                && !string.IsNullOrWhiteSpace(center.PayOSApiKey)
                && !string.IsNullOrWhiteSpace(center.PayOSChecksumKey)
        });
    }

    [HttpPost("payment-settings")]
    public async Task<IActionResult> SavePaymentSettings([FromBody] PaymentSettingsModel model)
    {
        var user = await GetCurrentUserAsync();
        if (user == null)
        {
            return Unauthorized();
        }

        if (user.Role != UserRoles.Manager)
        {
            return ForbiddenMessage("Chỉ Quản lý Trung tâm mới có quyền cập nhật cấu hình thanh toán.");
        }

        var center = await Context.Centers.FirstOrDefaultAsync(c => c.Id == user.CenterId);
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
            center.PayOSChecksumKey = string.IsNullOrWhiteSpace(model.PayOSChecksumKey) ? null : model.PayOSChecksumKey.Trim();
        }

        await Context.SaveChangesAsync();
        return Ok(new { success = true });
    }

    private static object MapBrandingResponse(Center center) =>
        new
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
