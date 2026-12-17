using System.Net;
using QLStudy.Application.Common.Caching;
using QLStudy.Application.Common.Tenancy;
using QLStudy.Domain.Constants;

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
                var userCenter = await appCache.GetCenterByIdAsync(claimCenterId, context.RequestAborted);
                if (userCenter == null)
                {
                    context.Response.StatusCode = StatusCodes.Status403Forbidden;
                    await context.Response.WriteAsJsonAsync(
                        new { message = "Trung tâm của tài khoản không còn hoạt động." },
                        context.RequestAborted);
                    return;
                }

                if (!string.IsNullOrWhiteSpace(requestedCode)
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
            if (center != null)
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
