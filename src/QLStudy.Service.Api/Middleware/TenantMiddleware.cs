using System.Net;
using Microsoft.EntityFrameworkCore;
using QLStudy.Application.Common.Tenancy;
using QLStudy.Domain.Constants;
using QLStudy.Infrastructure.Data;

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
        QLStudyDbContext dbContext,
        ICurrentTenant currentTenant)
    {
        var centerCode = ResolveRequestedCenterCode(context);
        if (!string.IsNullOrWhiteSpace(centerCode))
        {
            var normalizedCode = centerCode.Trim();
            var center = await dbContext.Centers
                .IgnoreQueryFilters()
                .AsNoTracking()
                .FirstOrDefaultAsync(c => c.Code == normalizedCode && c.Status == EntityStatuses.Active);

            if (center != null)
            {
                currentTenant.SetTenant(center.Id, center.Code);
                await _next(context);
                return;
            }
        }

        var centerIdClaim = context.User.FindFirst(AuthConstants.CenterIdClaim)?.Value;
        if (int.TryParse(centerIdClaim, out var claimCenterId) && claimCenterId > 0)
        {
            var userCenter = await dbContext.Centers
                .IgnoreQueryFilters()
                .AsNoTracking()
                .FirstOrDefaultAsync(c => c.Id == claimCenterId && c.Status == EntityStatuses.Active);

            if (userCenter != null)
            {
                currentTenant.SetTenant(userCenter.Id, userCenter.Code);
            }
        }

        await _next(context);
    }

    private static string? ResolveRequestedCenterCode(HttpContext context)
    {
        var headerCode = context.Request.Headers[AuthConstants.CenterCodeHeader].FirstOrDefault();
        if (!string.IsNullOrWhiteSpace(headerCode))
        {
            return headerCode;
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
