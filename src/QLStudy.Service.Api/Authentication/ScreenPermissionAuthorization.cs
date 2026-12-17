using Microsoft.AspNetCore.Authorization;
using Microsoft.Extensions.Options;
using QLStudy.Application.Common.Caching;
using QLStudy.Domain.Constants;

namespace QLStudy.Service.Api.Authentication;

[AttributeUsage(AttributeTargets.Class | AttributeTargets.Method, AllowMultiple = true)]
public sealed class RequireScreenPermissionAttribute : AuthorizeAttribute
{
    public const string PolicyPrefix = "ScreenPerm:";

    public RequireScreenPermissionAttribute(params string[] screenKeys)
    {
        if (screenKeys == null || screenKeys.Length == 0)
        {
            throw new ArgumentException("At least one screen key must be specified.", nameof(screenKeys));
        }

        Policy = $"{PolicyPrefix}{string.Join(',', screenKeys)}";
    }
}

public sealed class ScreenPermissionRequirement : IAuthorizationRequirement
{
    public ScreenPermissionRequirement(IReadOnlyList<string> screenKeys)
    {
        ScreenKeys = screenKeys;
    }

    public IReadOnlyList<string> ScreenKeys { get; }
}

public sealed class ScreenPermissionPolicyProvider : DefaultAuthorizationPolicyProvider
{
    public ScreenPermissionPolicyProvider(IOptions<AuthorizationOptions> options)
        : base(options)
    {
    }

    public override Task<AuthorizationPolicy?> GetPolicyAsync(string policyName)
    {
        if (policyName.StartsWith(RequireScreenPermissionAttribute.PolicyPrefix, StringComparison.Ordinal))
        {
            var rawKeys = policyName[RequireScreenPermissionAttribute.PolicyPrefix.Length..];
            var keys = rawKeys
                .Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
                .ToList();

            var policy = new AuthorizationPolicyBuilder(QlStudyJwtAuthenticationHandler.SchemeName)
                .RequireAuthenticatedUser()
                .AddRequirements(new ScreenPermissionRequirement(keys))
                .Build();

            return Task.FromResult<AuthorizationPolicy?>(policy);
        }

        return base.GetPolicyAsync(policyName);
    }
}

public sealed class ScreenPermissionAuthorizationHandler : AuthorizationHandler<ScreenPermissionRequirement>
{
    private readonly IHttpContextAccessor _httpContextAccessor;
    private readonly IAppCacheService _appCache;

    public ScreenPermissionAuthorizationHandler(
        IHttpContextAccessor httpContextAccessor,
        IAppCacheService appCache)
    {
        _httpContextAccessor = httpContextAccessor;
        _appCache = appCache;
    }

    protected override async Task HandleRequirementAsync(
        AuthorizationHandlerContext context,
        ScreenPermissionRequirement requirement)
    {
        var httpContext = _httpContextAccessor.HttpContext;
        if (httpContext == null)
        {
            return;
        }

        if (!httpContext.Items.TryGetValue(
                QlStudyJwtAuthenticationHandler.CachedUserContextItemKey,
                out var rawCtx)
            || rawCtx is not AuthenticatedUserContext userCtx)
        {
            return;
        }

        if (userCtx.Role == UserRoles.Manager)
        {
            context.Succeed(requirement);
            return;
        }

        var permissions = await _appCache.GetRolePermissionsAsync(
            userCtx.CenterId,
            userCtx.Role,
            httpContext.RequestAborted);

        var isAllowed = requirement.ScreenKeys.Any(
            key => permissions.TryGetValue(key, out var allowed) && allowed);

        if (isAllowed)
        {
            context.Succeed(requirement);
        }
    }
}
