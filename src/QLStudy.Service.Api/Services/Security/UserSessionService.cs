using Microsoft.EntityFrameworkCore;
using QLStudy.Application.Common.Caching;
using QLStudy.Domain.Constants;
using QLStudy.Domain.Entities;
using QLStudy.Infrastructure.Data;
using QLStudy.Infrastructure.Identity;

namespace QLStudy.Service.Api.Services.Security;

public sealed record IssuedSessionTokens(
    string SessionKey,
    string AccessToken,
    string? RawRefreshToken);

public sealed record SessionViewDto(
    int Id,
    string DeviceName,
    string IpAddress,
    DateTime CreatedAt,
    DateTime LastActiveAt,
    DateTime ExpiresAt,
    bool IsCurrent);

public sealed class UserSessionService
{
    private readonly QLStudyDbContext _context;
    private readonly IConfiguration _configuration;
    private readonly IAppCacheService _appCache;
    private readonly ISecurityAuditService _auditService;

    public UserSessionService(
        QLStudyDbContext context,
        IConfiguration configuration,
        IAppCacheService appCache,
        ISecurityAuditService auditService)
    {
        _context = context;
        _configuration = configuration;
        _appCache = appCache;
        _auditService = auditService;
    }

    public async Task<IssuedSessionTokens> CreateSessionAsync(
        User user,
        HttpContext httpContext,
        CancellationToken cancellationToken)
    {
        if (user.TokenVersion <= 0)
        {
            user.TokenVersion = 1;
        }

        var now = DateTime.UtcNow;
        await PruneUserSessionsAsync(user.Id, now, cancellationToken);

        var rawRefreshToken = JwtTokenService.GenerateRefreshToken();
        var sessionKey = JwtTokenService.GenerateOpaqueIdentifier();
        var tokenFamily = JwtTokenService.GenerateOpaqueIdentifier();

        var forwarded = httpContext.Request.Headers["X-Forwarded-For"].FirstOrDefault();
        var remoteIp = httpContext.Connection.RemoteIpAddress?.ToString();
        var userAgent = httpContext.Request.Headers.UserAgent.ToString();

        var session = new UserSession
        {
            CenterId = user.CenterId,
            UserId = user.Id,
            SessionKey = sessionKey,
            TokenFamily = tokenFamily,
            RefreshTokenHash = JwtTokenService.HashRefreshToken(rawRefreshToken),
            DeviceName = PhoneAndClientHelper.ParseDeviceName(userAgent),
            IpAddress = PhoneAndClientHelper.ExtractClientIp(forwarded, remoteIp),
            CreatedAt = now,
            LastActiveAt = now,
            ExpiresAt = now.AddDays(AuthConstants.RefreshTokenDays),
            IsRevoked = false
        };

        user.RefreshTokenHash = null;
        user.RefreshTokenExpiresAt = null;

        _context.UserSessions.Add(session);
        await _context.SaveChangesAsync(cancellationToken);
        _appCache.InvalidateUser(user.Id);

        var secretKey = _configuration["Jwt:SecretKey"];
        var accessToken = JwtTokenService.GenerateAccessToken(user, secretKey, sessionKey);
        return new IssuedSessionTokens(sessionKey, accessToken, rawRefreshToken);
    }

    public async Task<IssuedSessionTokens?> RotateRefreshTokenAsync(
        string rawRefreshToken,
        HttpContext httpContext,
        CancellationToken cancellationToken)
    {
        var tokenHash = JwtTokenService.HashRefreshToken(rawRefreshToken);
        var now = DateTime.UtcNow;
        var secretKey = _configuration["Jwt:SecretKey"];

        var activeSession = await _context.UserSessions
            .IgnoreQueryFilters()
            .Include(s => s.User)
            .FirstOrDefaultAsync(
                s => s.RefreshTokenHash == tokenHash && !s.IsRevoked && s.ExpiresAt > now,
                cancellationToken);

        if (activeSession?.User is { Status: EntityStatuses.Active } activeUser)
        {
            var newRawRefresh = JwtTokenService.GenerateRefreshToken();
            var forwarded = httpContext.Request.Headers["X-Forwarded-For"].FirstOrDefault();
            var remoteIp = httpContext.Connection.RemoteIpAddress?.ToString();
            var userAgent = httpContext.Request.Headers.UserAgent.ToString();

            activeSession.PreviousRefreshTokenHash = activeSession.RefreshTokenHash;
            activeSession.RotatedAt = now;
            activeSession.RefreshTokenHash = JwtTokenService.HashRefreshToken(newRawRefresh);
            activeSession.LastActiveAt = now;
            activeSession.ExpiresAt = now.AddDays(AuthConstants.RefreshTokenDays);
            activeSession.IpAddress = PhoneAndClientHelper.ExtractClientIp(forwarded, remoteIp);
            activeSession.DeviceName = PhoneAndClientHelper.ParseDeviceName(userAgent);

            await _context.SaveChangesAsync(cancellationToken);
            _appCache.InvalidateUser(activeUser.Id);

            var targetCenterId = activeUser.IsSuperAdmin ? activeSession.CenterId : activeUser.CenterId;
            var accessToken = JwtTokenService.GenerateAccessToken(
                activeUser,
                secretKey,
                activeSession.SessionKey,
                targetCenterId);
            return new IssuedSessionTokens(activeSession.SessionKey, accessToken, newRawRefresh);
        }

        // Check if token was rotated moments ago (concurrent browser request grace window vs Replay Attack)
        var rotatedSession = await _context.UserSessions
            .IgnoreQueryFilters()
            .Include(s => s.User)
            .FirstOrDefaultAsync(s => s.PreviousRefreshTokenHash == tokenHash, cancellationToken);

        if (rotatedSession?.User != null)
        {
            var withinGrace = !rotatedSession.IsRevoked
                && rotatedSession.ExpiresAt > now
                && rotatedSession.RotatedAt.HasValue
                && (now - rotatedSession.RotatedAt.Value).TotalSeconds <= AuthConstants.RefreshRotationGraceSeconds;

            if (withinGrace && rotatedSession.User.Status == EntityStatuses.Active)
            {
                var graceCenterId = rotatedSession.User.IsSuperAdmin
                    ? rotatedSession.CenterId
                    : rotatedSession.User.CenterId;

                var accessToken = JwtTokenService.GenerateAccessToken(
                    rotatedSession.User,
                    secretKey,
                    rotatedSession.SessionKey,
                    graceCenterId);

                return new IssuedSessionTokens(rotatedSession.SessionKey, accessToken, null);
            }

            await HandleReplayAttackAsync(rotatedSession, now, cancellationToken);
            return null;
        }

        // Backward-compatibility migration for pre-upgrade single-column refresh token
        var legacyUser = await _context.Users
            .IgnoreQueryFilters()
            .FirstOrDefaultAsync(
                u => u.RefreshTokenHash == tokenHash
                    && u.Status == EntityStatuses.Active
                    && u.RefreshTokenExpiresAt != null
                    && u.RefreshTokenExpiresAt > now,
                cancellationToken);

        return legacyUser != null
            ? await CreateSessionAsync(legacyUser, httpContext, cancellationToken)
            : null;
    }

    public async Task<IssuedSessionTokens> SwitchSessionCenterAsync(
        User superAdminUser,
        string? currentSessionKey,
        int targetCenterId,
        HttpContext httpContext,
        CancellationToken cancellationToken)
    {
        if (!string.IsNullOrWhiteSpace(currentSessionKey))
        {
            var session = await _context.UserSessions
                .IgnoreQueryFilters()
                .FirstOrDefaultAsync(
                    s => s.SessionKey == currentSessionKey && s.UserId == superAdminUser.Id && !s.IsRevoked,
                    cancellationToken);

            if (session != null)
            {
                session.CenterId = targetCenterId;
                session.LastActiveAt = DateTime.UtcNow;
                await _context.SaveChangesAsync(cancellationToken);
                _appCache.InvalidateUser(superAdminUser.Id);

                var secretKey = _configuration["Jwt:SecretKey"];
                var accessToken = JwtTokenService.GenerateAccessToken(
                    superAdminUser,
                    secretKey,
                    session.SessionKey,
                    targetCenterId);

                return new IssuedSessionTokens(session.SessionKey, accessToken, null);
            }
        }

        var created = await CreateSessionAsync(superAdminUser, httpContext, cancellationToken);
        var createdSession = await _context.UserSessions
            .IgnoreQueryFilters()
            .FirstOrDefaultAsync(s => s.SessionKey == created.SessionKey, cancellationToken);

        if (createdSession != null)
        {
            createdSession.CenterId = targetCenterId;
            await _context.SaveChangesAsync(cancellationToken);
        }

        var switchedToken = JwtTokenService.GenerateAccessToken(
            superAdminUser,
            _configuration["Jwt:SecretKey"],
            created.SessionKey,
            targetCenterId);

        return new IssuedSessionTokens(created.SessionKey, switchedToken, created.RawRefreshToken);
    }

    public async Task<IReadOnlyList<SessionViewDto>> GetActiveSessionsAsync(
        int userId,
        string? currentSessionKey,
        CancellationToken cancellationToken)
    {
        var now = DateTime.UtcNow;
        var rows = await _context.UserSessions
            .IgnoreQueryFilters()
            .AsNoTracking()
            .Where(s => s.UserId == userId && !s.IsRevoked && s.ExpiresAt > now)
            .OrderByDescending(s => s.LastActiveAt)
            .Select(s => new
            {
                s.Id,
                s.SessionKey,
                s.DeviceName,
                s.IpAddress,
                s.CreatedAt,
                s.LastActiveAt,
                s.ExpiresAt
            })
            .ToListAsync(cancellationToken);

        return rows
            .Select(s => new SessionViewDto(
                s.Id,
                s.DeviceName,
                s.IpAddress,
                s.CreatedAt,
                s.LastActiveAt,
                s.ExpiresAt,
                !string.IsNullOrEmpty(currentSessionKey) && s.SessionKey == currentSessionKey))
            .ToList();
    }

    public async Task<UserSession?> RevokeSingleSessionAsync(
        int userId,
        int sessionId,
        string reason,
        CancellationToken cancellationToken)
    {
        var session = await _context.UserSessions
            .IgnoreQueryFilters()
            .FirstOrDefaultAsync(s => s.Id == sessionId && s.UserId == userId && !s.IsRevoked, cancellationToken);

        if (session == null)
        {
            return null;
        }

        session.IsRevoked = true;
        session.RevokedReason = reason;
        await _context.SaveChangesAsync(cancellationToken);
        _appCache.InvalidateUser(userId);
        return session;
    }

    public async Task<int> RevokeOtherSessionsAsync(
        int userId,
        string? keepSessionKey,
        string reason,
        CancellationToken cancellationToken)
    {
        var sessions = await _context.UserSessions
            .IgnoreQueryFilters()
            .Where(s => s.UserId == userId && !s.IsRevoked && s.SessionKey != (keepSessionKey ?? string.Empty))
            .ToListAsync(cancellationToken);

        if (sessions.Count == 0)
        {
            return 0;
        }

        foreach (var session in sessions)
        {
            session.IsRevoked = true;
            session.RevokedReason = reason;
        }

        await _context.SaveChangesAsync(cancellationToken);
        _appCache.InvalidateUser(userId);
        return sessions.Count;
    }

    public async Task RevokeByRefreshCookieAsync(
        string? rawRefreshToken,
        string? currentSessionKey,
        int? userId,
        CancellationToken cancellationToken)
    {
        UserSession? target = null;

        if (!string.IsNullOrWhiteSpace(currentSessionKey))
        {
            target = await _context.UserSessions
                .IgnoreQueryFilters()
                .FirstOrDefaultAsync(s => s.SessionKey == currentSessionKey, cancellationToken);
        }

        if (target == null && !string.IsNullOrWhiteSpace(rawRefreshToken))
        {
            var hash = JwtTokenService.HashRefreshToken(rawRefreshToken);
            target = await _context.UserSessions
                .IgnoreQueryFilters()
                .FirstOrDefaultAsync(s => s.RefreshTokenHash == hash, cancellationToken);
        }

        if (target != null)
        {
            target.IsRevoked = true;
            target.RevokedReason = "Người dùng đăng xuất";
            await _context.SaveChangesAsync(cancellationToken);
            _appCache.InvalidateUser(target.UserId);
            return;
        }

        if (userId.HasValue)
        {
            _appCache.InvalidateUser(userId.Value);
        }
    }

    public async Task RevokeAllUserSessionsAsync(
        int userId,
        string reason,
        CancellationToken cancellationToken)
    {
        var activeSessions = await _context.UserSessions
            .IgnoreQueryFilters()
            .Where(s => s.UserId == userId && !s.IsRevoked)
            .ToListAsync(cancellationToken);

        foreach (var session in activeSessions)
        {
            session.IsRevoked = true;
            session.RevokedReason = reason;
        }
    }

    private async Task PruneUserSessionsAsync(int userId, DateTime now, CancellationToken cancellationToken)
    {
        var staleThreshold = now.AddDays(-14);
        var allUserSessions = await _context.UserSessions
            .IgnoreQueryFilters()
            .Where(s => s.UserId == userId)
            .OrderByDescending(s => s.LastActiveAt)
            .ToListAsync(cancellationToken);

        var activeList = new List<UserSession>();
        foreach (var s in allUserSessions)
        {
            if ((s.IsRevoked || s.ExpiresAt <= now) && s.LastActiveAt < staleThreshold)
            {
                _context.UserSessions.Remove(s);
                continue;
            }

            if (!s.IsRevoked && s.ExpiresAt > now)
            {
                activeList.Add(s);
            }
        }

        if (activeList.Count < AuthConstants.MaxActiveSessionsPerUser)
        {
            return;
        }

        var excessSessions = activeList.Skip(AuthConstants.MaxActiveSessionsPerUser - 1);
        foreach (var oldSession in excessSessions)
        {
            oldSession.IsRevoked = true;
            oldSession.RevokedReason = $"Tự động thu hồi do vượt quá {AuthConstants.MaxActiveSessionsPerUser} thiết bị";
        }
    }

    private async Task HandleReplayAttackAsync(
        UserSession compromisedSession,
        DateTime now,
        CancellationToken cancellationToken)
    {
        var familySessions = await _context.UserSessions
            .IgnoreQueryFilters()
            .Where(s => s.UserId == compromisedSession.UserId
                && s.TokenFamily == compromisedSession.TokenFamily
                && !s.IsRevoked)
            .ToListAsync(cancellationToken);

        foreach (var s in familySessions)
        {
            s.IsRevoked = true;
            s.RevokedReason = $"Khóa chuỗi phiên lúc {now:HH:mm dd/MM} do phát hiện Token Replay";
        }

        _auditService.Enqueue(new AuditEventPayload(
            SecurityAuditEvents.TokenReplayBlocked,
            $"Phát hiện sử dụng lại Refresh Token cũ trên thiết bị '{compromisedSession.DeviceName}'. "
                + "Đã tự động khóa toàn bộ chuỗi phiên để bảo vệ tài khoản.",
            AuditSeverities.Critical,
            compromisedSession.User?.Email,
            compromisedSession.CenterId,
            compromisedSession.UserId,
            compromisedSession.User?.FullName,
            compromisedSession.User?.Role));

        await _context.SaveChangesAsync(cancellationToken);
        _appCache.InvalidateUser(compromisedSession.UserId);
    }
}
