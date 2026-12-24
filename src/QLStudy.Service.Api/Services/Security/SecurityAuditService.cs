using QLStudy.Application.Common.Caching;
using QLStudy.Application.Common.Tenancy;
using QLStudy.Domain.Constants;
using QLStudy.Domain.Entities;
using QLStudy.Infrastructure.Data;
using QLStudy.Infrastructure.Identity;
using QLStudy.Service.Api.Authentication;

namespace QLStudy.Service.Api.Services.Security;

public sealed record AuditEventPayload(
    string EventType,
    string Description,
    string Severity = AuditSeverities.Info,
    string? TargetDisplay = null,
    int? OverrideCenterId = null,
    int? OverrideActorId = null,
    string? OverrideActorName = null,
    string? OverrideActorRole = null);

public interface ISecurityAuditService
{
    void Enqueue(AuditEventPayload payload);

    Task RecordAsync(AuditEventPayload payload, CancellationToken cancellationToken = default);
}

public sealed class SecurityAuditService : ISecurityAuditService
{
    private readonly QLStudyDbContext _context;
    private readonly IHttpContextAccessor _httpContextAccessor;
    private readonly ICurrentTenant _currentTenant;

    public SecurityAuditService(
        QLStudyDbContext context,
        IHttpContextAccessor httpContextAccessor,
        ICurrentTenant currentTenant)
    {
        _context = context;
        _httpContextAccessor = httpContextAccessor;
        _currentTenant = currentTenant;
    }

    public void Enqueue(AuditEventPayload payload)
    {
        var entry = BuildAuditEntity(payload);
        _context.SecurityAuditLogs.Add(entry);
    }

    public async Task RecordAsync(AuditEventPayload payload, CancellationToken cancellationToken = default)
    {
        Enqueue(payload);
        await _context.SaveChangesAsync(cancellationToken);
    }

    private SecurityAuditLog BuildAuditEntity(AuditEventPayload payload)
    {
        var httpCtx = _httpContextAccessor.HttpContext;
        var userCtx = httpCtx?.Items.TryGetValue(
            QlStudyJwtAuthenticationHandler.CachedUserContextItemKey,
            out var raw) == true
            ? raw as AuthenticatedUserContext
            : null;

        var centerId = payload.OverrideCenterId
            ?? userCtx?.CenterId
            ?? (_currentTenant.CenterId > 0 ? _currentTenant.CenterId : 1);

        var actorId = payload.OverrideActorId ?? userCtx?.Id;
        var actorName = !string.IsNullOrWhiteSpace(payload.OverrideActorName)
            ? payload.OverrideActorName
            : (userCtx?.FullName ?? "Khách / Chưa đăng nhập");

        var actorRole = !string.IsNullOrWhiteSpace(payload.OverrideActorRole)
            ? payload.OverrideActorRole
            : (userCtx?.Role ?? "Anonymous");

        var forwarded = httpCtx?.Request.Headers["X-Forwarded-For"].FirstOrDefault();
        var remoteIp = httpCtx?.Connection.RemoteIpAddress?.ToString();
        var userAgent = httpCtx?.Request.Headers.UserAgent.ToString();

        return new SecurityAuditLog
        {
            CenterId = centerId,
            ActorUserId = actorId,
            ActorName = Truncate(actorName, 120),
            ActorRole = Truncate(actorRole, 40),
            EventType = Truncate(payload.EventType, 60),
            Severity = payload.Severity,
            TargetDisplay = payload.TargetDisplay == null ? null : Truncate(payload.TargetDisplay, 160),
            Description = Truncate(payload.Description, 500),
            IpAddress = PhoneAndClientHelper.ExtractClientIp(forwarded, remoteIp),
            DeviceInfo = PhoneAndClientHelper.ParseDeviceName(userAgent),
            CreatedAt = DateTime.UtcNow
        };
    }

    private static string Truncate(string value, int maxLength) =>
        value.Length <= maxLength ? value : value[..maxLength];
}
