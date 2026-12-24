using System.Security.Claims;
using System.Text.Encodings.Web;
using Microsoft.AspNetCore.Authentication;
using Microsoft.Extensions.Options;
using QLStudy.Application.Common.Caching;
using QLStudy.Domain.Constants;
using QLStudy.Infrastructure.Identity;

namespace QLStudy.Service.Api.Authentication;

public sealed class QlStudyJwtAuthenticationHandler : AuthenticationHandler<AuthenticationSchemeOptions>
{
    public const string SchemeName = "QlStudyJwt";
    public const string CachedUserContextItemKey = "__qlstudy_user_ctx";
    public const string CurrentSessionKeyItemKey = "__qlstudy_session_key";

    private readonly IConfiguration _configuration;
    private readonly IAppCacheService _appCache;

    public QlStudyJwtAuthenticationHandler(
        IOptionsMonitor<AuthenticationSchemeOptions> options,
        ILoggerFactory logger,
        UrlEncoder encoder,
        IConfiguration configuration,
        IAppCacheService appCache)
        : base(options, logger, encoder)
    {
        _configuration = configuration;
        _appCache = appCache;
    }

    protected override async Task<AuthenticateResult> HandleAuthenticateAsync()
    {
        var token = ExtractTokenFromRequest();
        if (string.IsNullOrWhiteSpace(token))
        {
            return AuthenticateResult.NoResult();
        }

        var secretKey = _configuration["Jwt:SecretKey"];
        var principal = JwtTokenService.ValidateAccessToken(token, secretKey);
        if (principal == null)
        {
            return AuthenticateResult.Fail("Invalid or expired session token.");
        }

        var idClaim = principal.FindFirst(ClaimTypes.NameIdentifier) ?? principal.FindFirst("sub");
        if (idClaim == null || !int.TryParse(idClaim.Value, out var userId) || userId <= 0)
        {
            return AuthenticateResult.Fail("Invalid user identifier claim.");
        }

        var userCtx = await _appCache.GetUserContextAsync(userId, Context.RequestAborted);
        if (userCtx == null || userCtx.Status != EntityStatuses.Active)
        {
            return AuthenticateResult.Fail("Account is inactive or not found.");
        }

        var verClaim = principal.FindFirst(AuthConstants.TokenVersionClaim)?.Value;
        var tokenVersion = int.TryParse(verClaim, out var parsedVer) ? parsedVer : 1;
        if (tokenVersion != userCtx.TokenVersion)
        {
            return AuthenticateResult.Fail("Session token has been revoked.");
        }

        var sessionKey = principal.FindFirst(AuthConstants.SessionKeyClaim)?.Value;
        if (!string.IsNullOrWhiteSpace(sessionKey) && !userCtx.ActiveSessionKeys.Contains(sessionKey))
        {
            return AuthenticateResult.Fail("Device session has been revoked.");
        }

        var centerClaimStr = principal.FindFirst(AuthConstants.CenterIdClaim)?.Value;
        var claimCenterId = int.TryParse(centerClaimStr, out var parsedCenter) ? parsedCenter : userCtx.CenterId;

        if (!userCtx.IsSuperAdmin && claimCenterId != userCtx.CenterId)
        {
            return AuthenticateResult.Fail("Cross-tenant token claim mismatch.");
        }

        var effectiveUserCtx = userCtx.IsSuperAdmin && claimCenterId > 0 && claimCenterId != userCtx.CenterId
            ? userCtx with { CenterId = claimCenterId }
            : userCtx;

        Context.Items[CachedUserContextItemKey] = effectiveUserCtx;
        if (!string.IsNullOrWhiteSpace(sessionKey))
        {
            Context.Items[CurrentSessionKeyItemKey] = sessionKey;
        }

        var ticket = new AuthenticationTicket(principal, SchemeName);
        return AuthenticateResult.Success(ticket);
    }

    private string? ExtractTokenFromRequest()
    {
        if (Request.Cookies.TryGetValue(AuthConstants.SessionCookieName, out var cookieToken)
            && !string.IsNullOrWhiteSpace(cookieToken))
        {
            return cookieToken.Trim();
        }

        var authHeader = Request.Headers.Authorization.ToString();
        if (!string.IsNullOrWhiteSpace(authHeader)
            && authHeader.StartsWith("Bearer ", StringComparison.OrdinalIgnoreCase))
        {
            return authHeader["Bearer ".Length..].Trim();
        }

        return null;
    }
}
