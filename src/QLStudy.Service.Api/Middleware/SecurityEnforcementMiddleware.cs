using QLStudy.Application.Common.Caching;
using QLStudy.Domain.Constants;
using QLStudy.Service.Api.Authentication;

namespace QLStudy.Service.Api.Middleware;

public sealed class SecurityEnforcementMiddleware
{
    private readonly RequestDelegate _next;
    private readonly HashSet<string> _allowedOrigins;

    public SecurityEnforcementMiddleware(RequestDelegate next, IConfiguration configuration)
    {
        _next = next;
        var configured = configuration.GetSection("Cors:AllowedOrigins").Get<string[]>()
            ?? ["http://localhost:4200", "http://localhost:4300"];

        _allowedOrigins = configured
            .Select(o => o.Trim().TrimEnd('/'))
            .ToHashSet(StringComparer.OrdinalIgnoreCase);
    }

    public async Task InvokeAsync(HttpContext context)
    {
        var path = context.Request.Path.Value ?? string.Empty;

        if (RequiresCsrfCheck(context.Request.Method, path) && !IsValidCsrfRequest(context))
        {
            context.Response.StatusCode = StatusCodes.Status403Forbidden;
            await context.Response.WriteAsJsonAsync(
                new { message = "Yêu cầu bị từ chối bởi cơ chế bảo vệ chống giả mạo yêu cầu (CSRF)." },
                context.RequestAborted);
            return;
        }

        if (IsBlockedByMustChangePassword(context, path))
        {
            context.Response.StatusCode = StatusCodes.Status403Forbidden;
            await context.Response.WriteAsJsonAsync(
                new
                {
                    code = "MUST_CHANGE_PASSWORD",
                    message = "Tài khoản yêu cầu đổi mật khẩu lần đầu trước khi sử dụng hệ thống."
                },
                context.RequestAborted);
            return;
        }

        await _next(context);
    }

    private static bool RequiresCsrfCheck(string method, string path)
    {
        if (!path.StartsWith("/api/", StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        if (path.StartsWith("/api/payos/webhook", StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        return HttpMethods.IsPost(method)
            || HttpMethods.IsPut(method)
            || HttpMethods.IsPatch(method)
            || HttpMethods.IsDelete(method);
    }

    private bool IsValidCsrfRequest(HttpContext context)
    {
        var csrfHeader = context.Request.Headers[AuthConstants.CsrfHeaderName].FirstOrDefault();
        if (!string.Equals(csrfHeader, AuthConstants.CsrfHeaderValue, StringComparison.Ordinal))
        {
            return false;
        }

        var origin = context.Request.Headers.Origin.FirstOrDefault()?.Trim().TrimEnd('/');
        if (string.IsNullOrEmpty(origin))
        {
            return true;
        }

        if (_allowedOrigins.Contains(origin))
        {
            return true;
        }

        var selfOrigin = $"{context.Request.Scheme}://{context.Request.Host}".TrimEnd('/');
        return string.Equals(origin, selfOrigin, StringComparison.OrdinalIgnoreCase);
    }

    private static bool IsBlockedByMustChangePassword(HttpContext context, string path)
    {
        if (!path.StartsWith("/api/", StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        if (path.StartsWith("/api/auth/", StringComparison.OrdinalIgnoreCase)
            || path.StartsWith("/api/centers/branding", StringComparison.OrdinalIgnoreCase)
            || path.StartsWith("/api/study-cards/public/", StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        if (!context.Items.TryGetValue(QlStudyJwtAuthenticationHandler.CachedUserContextItemKey, out var raw)
            || raw is not AuthenticatedUserContext userCtx)
        {
            return false;
        }

        return userCtx.MustChangePassword;
    }
}
