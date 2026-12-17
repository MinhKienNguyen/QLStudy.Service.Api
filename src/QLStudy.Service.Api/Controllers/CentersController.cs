using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using QLStudy.Application.Common.Caching;
using QLStudy.Domain.Constants;
using QLStudy.Domain.Entities;
using QLStudy.Infrastructure.Data;
using QLStudy.Service.Api.Authentication;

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

    public CentersController(QLStudyDbContext context, IAppCacheService appCache)
        : base(context)
    {
        _appCache = appCache;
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

    [AllowAnonymous]
    [HttpGet("branding")]
    public async Task<IActionResult> GetBranding(CancellationToken cancellationToken)
    {
        var userCtx = GetCurrentUserContext();
        var centerId = userCtx?.CenterId ?? (CurrentTenant.CenterId > 0 ? CurrentTenant.CenterId : 1);

        var meta = await _appCache.GetCenterByIdAsync(centerId, cancellationToken);
        if (meta == null)
        {
            return NotFound();
        }

        // Project ONLY LogoUrl instead of SELECT * (prevents loading PaymentQrCode & PayOS secrets)
        var logoUrl = await Context.Centers
            .IgnoreQueryFilters()
            .AsNoTracking()
            .Where(c => c.Id == centerId)
            .Select(c => c.LogoUrl)
            .FirstOrDefaultAsync(cancellationToken);

        return Ok(new
        {
            centerId = meta.Id,
            code = meta.Code,
            name = meta.Name,
            logoUrl,
            logoIcon = meta.LogoIcon,
            uiTemplate = meta.UiTemplate,
            uiColorMode = meta.UiColorMode,
            uiAccentTheme = meta.UiAccentTheme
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

        var center = await Context.Centers.FirstOrDefaultAsync(c => c.Id == userCtx.CenterId, cancellationToken);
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

        var center = await Context.Centers.FirstOrDefaultAsync(c => c.Id == userCtx.CenterId, cancellationToken);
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

        await Context.SaveChangesAsync(cancellationToken);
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
