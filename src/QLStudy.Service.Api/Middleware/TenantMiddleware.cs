using System.Net;
using QLStudy.Application.Common.Caching;
using QLStudy.Application.Common.Tenancy;
using QLStudy.Domain.Constants;
using QLStudy.Service.Api.Authentication;

namespace QLStudy.Service.Api.Middleware;

public sealed class TenantMiddleware
{
    private readonly RequestDelegate _next;

    public TenantMiddleware(RequestDelegate next)
    {
        _next = next;
    }

    public async Task InvokeAsync(
        HttpContext context,
        IAppCacheService appCache,
        ICurrentTenant currentTenant)
    {
        var requestedCode = ResolveRequestedCenterCode(context);

        // Authenticated requests MUST strictly lock to the signed JWT center_id claim
        if (context.User.Identity?.IsAuthenticated == true)
        {
            var centerIdClaim = context.User.FindFirst(AuthConstants.CenterIdClaim)?.Value;
            if (int.TryParse(centerIdClaim, out var claimCenterId) && claimCenterId > 0)
            {
                var userCtx = context.Items.TryGetValue(
                    QlStudyJwtAuthenticationHandler.CachedUserContextItemKey,
                    out var rawCtx)
                    ? rawCtx as AuthenticatedUserContext
                    : null;

                var isItAdmin = userCtx?.Role == UserRoles.SystemAdmin || userCtx?.IsSuperAdmin == true;
                var userCenter = await appCache.GetCenterByIdAsync(claimCenterId, context.RequestAborted);
                if (userCenter == null || (userCenter.Status != EntityStatuses.Active && !isItAdmin))
                {
                    context.Response.StatusCode = StatusCodes.Status403Forbidden;
                    await context.Response.WriteAsJsonAsync(
                        new { message = "Trung tâm hiện đang tạm ngưng hoạt động hoặc không tồn tại." },
                        context.RequestAborted);
                    return;
                }

                if (!isItAdmin
                    && !string.IsNullOrWhiteSpace(requestedCode)
                    && !string.Equals(requestedCode.Trim(), userCenter.Code, StringComparison.OrdinalIgnoreCase))
                {
                    context.Response.StatusCode = StatusCodes.Status403Forbidden;
                    await context.Response.WriteAsJsonAsync(
                        new { message = "Không được phép chuyển đổi trái phép sang trung tâm khác." },
                        context.RequestAborted);
                    return;
                }

                currentTenant.SetTenant(userCenter.Id, userCenter.Code);
                await _next(context);
                return;
            }
        }

        // Anonymous requests (Login, Public Branding) may resolve tenant by header or subdomain
        if (!string.IsNullOrWhiteSpace(requestedCode))
        {
            var center = await appCache.GetCenterByCodeAsync(requestedCode, context.RequestAborted);
            if (center != null && center.Status == EntityStatuses.Active)
            {
                currentTenant.SetTenant(center.Id, center.Code);
            }
        }

        await _next(context);
    }

    private static string? ResolveRequestedCenterCode(HttpContext context)
    {
        var headerCode = context.Request.Headers[AuthConstants.CenterCodeHeader].FirstOrDefault();
        if (!string.IsNullOrWhiteSpace(headerCode))
        {
            return headerCode.Trim();
        }

        var host = context.Request.Host.Host;
        if (string.IsNullOrWhiteSpace(host)
            || host.Contains("localhost", StringComparison.OrdinalIgnoreCase)
            || IPAddress.TryParse(host, out _))
        {
            return null;
        }

        var parts = host.Split('.', StringSplitOptions.RemoveEmptyEntries);
        if (parts.Length <= 2)
        {
            return null;
        }

        var subdomain = parts[0];
        return subdomain.Equals("www", StringComparison.OrdinalIgnoreCase) ? null : subdomain;
    }
}
