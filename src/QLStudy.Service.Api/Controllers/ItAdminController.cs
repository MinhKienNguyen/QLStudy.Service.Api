using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using QLStudy.Application.Common.Caching;
using QLStudy.Domain.Constants;
using QLStudy.Domain.Entities;
using QLStudy.Infrastructure.Data;
using QLStudy.Infrastructure.Identity;
using QLStudy.Service.Api.Services.Security;

namespace QLStudy.API.Controllers;

[ApiController]
[Route("api/it-admin")]
[Authorize(Roles = UserRoles.SystemAdmin)]
public class ItAdminController : BaseApiController
{
    private readonly PasswordHasher<User> _passwordHasher = new();
    private readonly IAppCacheService _appCache;
    private readonly UserSessionService _sessionService;
    private readonly ISecurityAuditService _auditService;

    public ItAdminController(
        QLStudyDbContext context,
        IAppCacheService appCache,
        UserSessionService sessionService,
        ISecurityAuditService auditService)
        : base(context)
    {
        _appCache = appCache;
        _sessionService = sessionService;
        _auditService = auditService;
    }

    public sealed class ItAdminUserSaveDto
    {
        public string FullName { get; set; } = string.Empty;
        public string Email { get; set; } = string.Empty;
        public string? PhoneNumber { get; set; }
        public string? Password { get; set; }
        public string Status { get; set; } = EntityStatuses.Active;
        public bool? MustChangePassword { get; set; }
    }

    [HttpGet("overview")]
    public async Task<IActionResult> GetOverview(CancellationToken cancellationToken)
    {
        var sevenDaysAgo = DateTime.UtcNow.AddDays(-7);

        var totalCenters = await Context.Centers.IgnoreQueryFilters().AsNoTracking().CountAsync(cancellationToken);
        var activeCenters = await Context.Centers
            .IgnoreQueryFilters()
            .AsNoTracking()
            .CountAsync(c => c.Status == EntityStatuses.Active, cancellationToken);
        var lockedCenters = totalCenters - activeCenters;

        var totalManagers = await Context.Users
            .IgnoreQueryFilters()
            .AsNoTracking()
            .CountAsync(u => u.Role == UserRoles.Manager, cancellationToken);

        var totalTeachers = await Context.Users
            .IgnoreQueryFilters()
            .AsNoTracking()
            .CountAsync(u => u.Role == UserRoles.Teacher, cancellationToken);

        var totalItAdmins = await Context.Users
            .IgnoreQueryFilters()
            .AsNoTracking()
            .CountAsync(u => u.Role == UserRoles.SystemAdmin, cancellationToken);

        var totalClasses = await Context.Classes.IgnoreQueryFilters().AsNoTracking().CountAsync(cancellationToken);
        var totalStudents = await Context.Students.IgnoreQueryFilters().AsNoTracking().CountAsync(cancellationToken);

        var criticalEvents7d = await Context.SecurityAuditLogs
            .IgnoreQueryFilters()
            .AsNoTracking()
            .CountAsync(l => l.Severity == AuditSeverities.Critical && l.CreatedAt >= sevenDaysAgo, cancellationToken);

        return Ok(new
        {
            totalCenters,
            activeCenters,
            lockedCenters,
            totalManagers,
            totalTeachers,
            totalItAdmins,
            totalClasses,
            totalStudents,
            criticalEvents7d
        });
    }

    [HttpGet("admins")]
    public async Task<IActionResult> GetItAdmins(CancellationToken cancellationToken)
    {
        var now = DateTime.UtcNow;
        var admins = await Context.Users
            .IgnoreQueryFilters()
            .AsNoTracking()
            .Where(u => u.Role == UserRoles.SystemAdmin)
            .OrderBy(u => u.Id)
            .Select(u => new
            {
                u.Id,
                u.FullName,
                u.Email,
                u.PhoneNumber,
                u.Status,
                u.MustChangePassword,
                u.TwoFactorEnabled,
                u.FailedLoginCount,
                u.LockoutEndAt,
                IsLockedOut = u.LockoutEndAt != null && u.LockoutEndAt > now,
                ActiveSessionCount = u.Sessions.Count(s => !s.IsRevoked && s.ExpiresAt > now)
            })
            .ToListAsync(cancellationToken);

        return Ok(admins);
    }

    [HttpPost("admins")]
    public async Task<IActionResult> CreateItAdmin(
        [FromBody] ItAdminUserSaveDto dto,
        CancellationToken cancellationToken)
    {
        var validationError = ValidateAdminDto(dto, requirePassword: true);
        if (validationError != null)
        {
            return BadRequest(new { message = validationError });
        }

        var cleanEmail = dto.Email.Trim().ToLowerInvariant();
        if (await Context.Users.IgnoreQueryFilters().AsNoTracking().AnyAsync(u => u.Email == cleanEmail, cancellationToken))
        {
            return BadRequest(new { message = "Email này đã tồn tại trong hệ thống." });
        }

        var normalizedPhone = PhoneAndClientHelper.NormalizePhone(dto.PhoneNumber);
        var admin = new User
        {
            CenterId = 1,
            FullName = dto.FullName.Trim(),
            Email = cleanEmail,
            PhoneNumber = normalizedPhone,
            Role = UserRoles.SystemAdmin,
            Status = NormalizeStatus(dto.Status),
            IsSuperAdmin = true,
            MustChangePassword = dto.MustChangePassword ?? true,
            TokenVersion = 1
        };
        admin.PasswordHash = _passwordHasher.HashPassword(admin, dto.Password!.Trim());

        Context.Users.Add(admin);
        _auditService.Enqueue(new AuditEventPayload(
            SecurityAuditEvents.ItAdminCreated,
            $"Tạo tài khoản IT Admin mới '{admin.FullName}'.",
            AuditSeverities.Critical,
            admin.Email));

        await Context.SaveChangesAsync(cancellationToken);
        return Ok(new { id = admin.Id, message = $"Đã tạo tài khoản IT Admin '{admin.FullName}'." });
    }

    [HttpPut("admins/{id:int}")]
    public async Task<IActionResult> UpdateItAdmin(
        int id,
        [FromBody] ItAdminUserSaveDto dto,
        CancellationToken cancellationToken)
    {
        var validationError = ValidateAdminDto(dto, requirePassword: false);
        if (validationError != null)
        {
            return BadRequest(new { message = validationError });
        }

        var admin = await Context.Users
            .IgnoreQueryFilters()
            .FirstOrDefaultAsync(u => u.Id == id && u.Role == UserRoles.SystemAdmin, cancellationToken);

        if (admin == null)
        {
            return NotFound(new { message = "Không tìm thấy tài khoản IT Admin." });
        }

        var currentCtx = GetCurrentUserContext();
        var nextStatus = NormalizeStatus(dto.Status);
        if (currentCtx?.Id == id && nextStatus != EntityStatuses.Active)
        {
            return BadRequest(new { message = "Bạn không thể tự khóa tài khoản IT Admin của chính mình." });
        }

        admin.FullName = dto.FullName.Trim();
        admin.PhoneNumber = PhoneAndClientHelper.NormalizePhone(dto.PhoneNumber);
        admin.Status = nextStatus;

        var resetPassword = !string.IsNullOrWhiteSpace(dto.Password);
        if (resetPassword)
        {
            admin.PasswordHash = _passwordHasher.HashPassword(admin, dto.Password!.Trim());
            admin.FailedLoginCount = 0;
            admin.LockoutEndAt = null;
            admin.MustChangePassword = dto.MustChangePassword ?? true;
        }
        else if (dto.MustChangePassword.HasValue)
        {
            admin.MustChangePassword = dto.MustChangePassword.Value;
        }

        if (resetPassword || nextStatus != EntityStatuses.Active)
        {
            admin.TokenVersion = Math.Max(1, admin.TokenVersion) + 1;
            await _sessionService.RevokeAllUserSessionsAsync(
                admin.Id,
                "IT Admin cập nhật trạng thái hoặc cấp lại mật khẩu",
                cancellationToken);
        }

        _auditService.Enqueue(new AuditEventPayload(
            SecurityAuditEvents.ItAdminUpdated,
            resetPassword
                ? $"Cấp lại mật khẩu và cập nhật IT Admin '{admin.FullName}'."
                : $"Cập nhật tài khoản IT Admin '{admin.FullName}' (Trạng thái: {admin.Status}).",
            AuditSeverities.Warning,
            admin.Email));

        await Context.SaveChangesAsync(cancellationToken);
        _appCache.InvalidateUser(admin.Id);
        return Ok(new { message = $"Đã cập nhật tài khoản '{admin.FullName}'." });
    }

    [HttpPost("admins/{id:int}/unlock")]
    public async Task<IActionResult> UnlockItAdmin(int id, CancellationToken cancellationToken)
    {
        return await UnlockTargetUserAsync(id, UserRoles.SystemAdmin, cancellationToken);
    }

    [HttpPost("admins/{id:int}/reset-2fa")]
    public async Task<IActionResult> ResetItAdminTwoFactor(int id, CancellationToken cancellationToken)
    {
        var currentCtx = GetCurrentUserContext();
        if (currentCtx?.Id == id)
        {
            return BadRequest(new { message = "Vui lòng tự tắt 2FA tại mục Bảo mật Tài khoản của bạn." });
        }

        return await ResetTargetTwoFactorAsync(id, UserRoles.SystemAdmin, cancellationToken);
    }

    [HttpDelete("admins/{id:int}")]
    public async Task<IActionResult> DeleteItAdmin(int id, CancellationToken cancellationToken)
    {
        var currentCtx = GetCurrentUserContext();
        if (currentCtx?.Id == id)
        {
            return BadRequest(new { message = "Bạn không thể tự xóa tài khoản IT Admin của chính mình." });
        }

        var totalAdmins = await Context.Users
            .IgnoreQueryFilters()
            .AsNoTracking()
            .CountAsync(u => u.Role == UserRoles.SystemAdmin, cancellationToken);

        if (totalAdmins <= 1)
        {
            return BadRequest(new { message = "Hệ thống phải giữ lại ít nhất 1 tài khoản IT Admin." });
        }

        var admin = await Context.Users
            .IgnoreQueryFilters()
            .FirstOrDefaultAsync(u => u.Id == id && u.Role == UserRoles.SystemAdmin, cancellationToken);

        if (admin == null)
        {
            return NotFound();
        }

        var sessions = await Context.UserSessions
            .IgnoreQueryFilters()
            .Where(s => s.UserId == id)
            .ToListAsync(cancellationToken);
        if (sessions.Count > 0)
        {
            Context.UserSessions.RemoveRange(sessions);
        }

        _auditService.Enqueue(new AuditEventPayload(
            SecurityAuditEvents.UserDeleted,
            $"Xóa tài khoản IT Admin '{admin.FullName}'.",
            AuditSeverities.Critical,
            admin.Email));

        Context.Users.Remove(admin);
        await Context.SaveChangesAsync(cancellationToken);
        _appCache.InvalidateUser(id);
        return NoContent();
    }

    [HttpGet("centers/{centerId:int}/managers")]
    public async Task<IActionResult> GetCenterManagers(int centerId, CancellationToken cancellationToken)
    {
        var now = DateTime.UtcNow;
        var managers = await Context.Users
            .IgnoreQueryFilters()
            .AsNoTracking()
            .Where(u => u.CenterId == centerId && u.Role == UserRoles.Manager)
            .OrderBy(u => u.Id)
            .Select(u => new
            {
                u.Id,
                u.CenterId,
                u.FullName,
                u.Email,
                u.PhoneNumber,
                u.Status,
                u.MustChangePassword,
                u.TwoFactorEnabled,
                u.FailedLoginCount,
                u.LockoutEndAt,
                IsLockedOut = u.LockoutEndAt != null && u.LockoutEndAt > now,
                ActiveSessionCount = u.Sessions.Count(s => !s.IsRevoked && s.ExpiresAt > now)
            })
            .ToListAsync(cancellationToken);

        return Ok(managers);
    }

    [HttpPost("centers/{centerId:int}/managers")]
    public async Task<IActionResult> CreateCenterManager(
        int centerId,
        [FromBody] ItAdminUserSaveDto dto,
        CancellationToken cancellationToken)
    {
        var center = await Context.Centers
            .IgnoreQueryFilters()
            .AsNoTracking()
            .FirstOrDefaultAsync(c => c.Id == centerId, cancellationToken);

        if (center == null)
        {
            return NotFound(new { message = "Trung tâm không tồn tại." });
        }

        var validationError = ValidateAdminDto(dto, requirePassword: true);
        if (validationError != null)
        {
            return BadRequest(new { message = validationError });
        }

        var cleanEmail = dto.Email.Trim().ToLowerInvariant();
        var duplicate = await Context.Users
            .IgnoreQueryFilters()
            .AsNoTracking()
            .AnyAsync(u => u.CenterId == centerId && u.Email == cleanEmail, cancellationToken);

        if (duplicate)
        {
            return BadRequest(new { message = "Email này đã được sử dụng trong Trung tâm này." });
        }

        var manager = new User
        {
            CenterId = centerId,
            FullName = dto.FullName.Trim(),
            Email = cleanEmail,
            PhoneNumber = PhoneAndClientHelper.NormalizePhone(dto.PhoneNumber),
            Role = UserRoles.Manager,
            Status = NormalizeStatus(dto.Status),
            IsSuperAdmin = false,
            MustChangePassword = dto.MustChangePassword ?? true,
            TokenVersion = 1
        };
        manager.PasswordHash = _passwordHasher.HashPassword(manager, dto.Password!.Trim());

        Context.Users.Add(manager);
        _auditService.Enqueue(new AuditEventPayload(
            SecurityAuditEvents.CenterManagerManaged,
            $"IT Admin cấp tài khoản Quản lý '{manager.FullName}' cho trung tâm '{center.Name}'.",
            AuditSeverities.Warning,
            manager.Email,
            centerId));

        await Context.SaveChangesAsync(cancellationToken);
        return Ok(new { id = manager.Id, message = $"Đã tạo tài khoản Quản lý '{manager.FullName}'." });
    }

    [HttpPut("managers/{id:int}")]
    public async Task<IActionResult> UpdateCenterManager(
        int id,
        [FromBody] ItAdminUserSaveDto dto,
        CancellationToken cancellationToken)
    {
        var validationError = ValidateAdminDto(dto, requirePassword: false);
        if (validationError != null)
        {
            return BadRequest(new { message = validationError });
        }

        var manager = await Context.Users
            .IgnoreQueryFilters()
            .FirstOrDefaultAsync(u => u.Id == id && u.Role == UserRoles.Manager, cancellationToken);

        if (manager == null)
        {
            return NotFound(new { message = "Không tìm thấy tài khoản Quản lý trung tâm." });
        }

        manager.FullName = dto.FullName.Trim();
        manager.PhoneNumber = PhoneAndClientHelper.NormalizePhone(dto.PhoneNumber);
        manager.Status = NormalizeStatus(dto.Status);

        var resetPassword = !string.IsNullOrWhiteSpace(dto.Password);
        if (resetPassword)
        {
            manager.PasswordHash = _passwordHasher.HashPassword(manager, dto.Password!.Trim());
            manager.FailedLoginCount = 0;
            manager.LockoutEndAt = null;
            manager.MustChangePassword = dto.MustChangePassword ?? true;
        }
        else if (dto.MustChangePassword.HasValue)
        {
            manager.MustChangePassword = dto.MustChangePassword.Value;
        }

        if (resetPassword || manager.Status != EntityStatuses.Active)
        {
            manager.TokenVersion = Math.Max(1, manager.TokenVersion) + 1;
            await _sessionService.RevokeAllUserSessionsAsync(
                manager.Id,
                "IT Admin cập nhật trạng thái hoặc cấp lại mật khẩu Quản lý",
                cancellationToken);
        }

        _auditService.Enqueue(new AuditEventPayload(
            SecurityAuditEvents.CenterManagerManaged,
            resetPassword
                ? $"IT Admin cấp lại mật khẩu cho Quản lý '{manager.FullName}'."
                : $"IT Admin cập nhật Quản lý '{manager.FullName}' (Trạng thái: {manager.Status}).",
            AuditSeverities.Warning,
            manager.Email,
            manager.CenterId));

        await Context.SaveChangesAsync(cancellationToken);
        _appCache.InvalidateUser(manager.Id);
        return Ok(new { message = $"Đã cập nhật tài khoản Quản lý '{manager.FullName}'." });
    }

    [HttpPost("managers/{id:int}/unlock")]
    public Task<IActionResult> UnlockCenterManager(int id, CancellationToken cancellationToken) =>
        UnlockTargetUserAsync(id, UserRoles.Manager, cancellationToken);

    [HttpPost("managers/{id:int}/reset-2fa")]
    public Task<IActionResult> ResetCenterManagerTwoFactor(int id, CancellationToken cancellationToken) =>
        ResetTargetTwoFactorAsync(id, UserRoles.Manager, cancellationToken);

    [HttpDelete("centers/{centerId:int}")]
    public async Task<IActionResult> DeleteEmptyCenter(int centerId, CancellationToken cancellationToken)
    {
        if (centerId == 1)
        {
            return BadRequest(new { message = "Không thể xóa Trung tâm mặc định (#1) của hệ thống." });
        }

        var center = await Context.Centers
            .IgnoreQueryFilters()
            .FirstOrDefaultAsync(c => c.Id == centerId, cancellationToken);

        if (center == null)
        {
            return NotFound(new { message = "Không tìm thấy Trung tâm." });
        }

        var hasStudents = await Context.Students
            .IgnoreQueryFilters()
            .AsNoTracking()
            .AnyAsync(s => s.CenterId == centerId, cancellationToken);
        var hasClasses = await Context.Classes
            .IgnoreQueryFilters()
            .AsNoTracking()
            .AnyAsync(c => c.CenterId == centerId, cancellationToken);

        if (hasStudents || hasClasses)
        {
            return BadRequest(new
            {
                message = "Không thể xóa Trung tâm đã có dữ liệu lớp học hoặc học sinh. "
                    + "Hãy dùng chức năng Tạm ngưng để bảo toàn dữ liệu."
            });
        }

        var oldCode = center.Code;
        var centerName = center.Name;

        await using var transaction = await Context.Database.BeginTransactionAsync(cancellationToken);

        Context.UserSessions.RemoveRange(
            Context.UserSessions.IgnoreQueryFilters().Where(s => s.CenterId == centerId));
        Context.Users.RemoveRange(
            Context.Users.IgnoreQueryFilters().Where(u => u.CenterId == centerId && u.Role != UserRoles.SystemAdmin));
        Context.TuitionPeriods.RemoveRange(
            Context.TuitionPeriods.IgnoreQueryFilters().Where(p => p.CenterId == centerId));
        Context.Semesters.RemoveRange(
            Context.Semesters.IgnoreQueryFilters().Where(s => s.CenterId == centerId));
        Context.PenaltyRules.RemoveRange(
            Context.PenaltyRules.IgnoreQueryFilters().Where(r => r.CenterId == centerId));
        Context.ScreenPermissions.RemoveRange(
            Context.ScreenPermissions.IgnoreQueryFilters().Where(p => p.CenterId == centerId));
        Context.Subjects.RemoveRange(
            Context.Subjects.IgnoreQueryFilters().Where(s => s.CenterId == centerId));
        Context.Centers.Remove(center);

        await Context.SaveChangesAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);

        _appCache.InvalidateCenter(centerId, oldCode);
        _appCache.InvalidatePermissions(centerId);

        await _auditService.RecordAsync(
            new AuditEventPayload(
                SecurityAuditEvents.CenterDeleted,
                $"IT Admin xóa Trung tâm trống '{centerName}' (Mã: {oldCode}).",
                AuditSeverities.Critical,
                oldCode,
                1),
            cancellationToken);

        return Ok(new { message = $"Đã xóa Trung tâm trống '{centerName}'." });
    }

    [HttpGet("audit-logs")]
    public async Task<IActionResult> GetSystemAuditLogs(
        [FromQuery] int? centerId = null,
        [FromQuery] string? severity = null,
        [FromQuery] string? eventType = null,
        [FromQuery] string? search = null,
        [FromQuery] int limit = 150,
        CancellationToken cancellationToken = default)
    {
        var safeLimit = Math.Clamp(limit, 20, 400);
        IQueryable<SecurityAuditLog> query = Context.SecurityAuditLogs
            .IgnoreQueryFilters()
            .AsNoTracking();

        if (centerId is > 0)
        {
            query = query.Where(l => l.CenterId == centerId.Value);
        }

        if (!string.IsNullOrWhiteSpace(severity) && !string.Equals(severity, "all", StringComparison.OrdinalIgnoreCase))
        {
            var cleanSeverity = severity.Trim();
            query = query.Where(l => l.Severity == cleanSeverity);
        }

        if (!string.IsNullOrWhiteSpace(eventType) && !string.Equals(eventType, "all", StringComparison.OrdinalIgnoreCase))
        {
            var cleanEvent = eventType.Trim();
            query = query.Where(l => l.EventType == cleanEvent);
        }

        if (!string.IsNullOrWhiteSpace(search))
        {
            var cleanSearch = search.Trim();
            query = query.Where(l =>
                l.ActorName.Contains(cleanSearch)
                || l.Description.Contains(cleanSearch)
                || (l.TargetDisplay != null && l.TargetDisplay.Contains(cleanSearch))
                || (l.IpAddress != null && l.IpAddress.Contains(cleanSearch)));
        }

        var centerMap = await Context.Centers
            .IgnoreQueryFilters()
            .AsNoTracking()
            .ToDictionaryAsync(c => c.Id, c => c.Name, cancellationToken);

        var logs = await query
            .OrderByDescending(l => l.CreatedAt)
            .ThenByDescending(l => l.Id)
            .Take(safeLimit)
            .ToListAsync(cancellationToken);

        var result = logs.Select(l => new
        {
            l.Id,
            l.CenterId,
            CenterName = centerMap.GetValueOrDefault(l.CenterId, $"Trung tâm #{l.CenterId}"),
            l.ActorUserId,
            l.ActorName,
            l.ActorRole,
            l.EventType,
            l.Severity,
            l.TargetDisplay,
            l.Description,
            l.IpAddress,
            l.DeviceInfo,
            l.CreatedAt
        });

        return Ok(result);
    }

    private async Task<IActionResult> UnlockTargetUserAsync(
        int id,
        string requiredRole,
        CancellationToken cancellationToken)
    {
        var user = await Context.Users
            .IgnoreQueryFilters()
            .FirstOrDefaultAsync(u => u.Id == id && u.Role == requiredRole, cancellationToken);

        if (user == null)
        {
            return NotFound();
        }

        user.FailedLoginCount = 0;
        user.LockoutEndAt = null;
        if (user.Status == EntityStatuses.Locked)
        {
            user.Status = EntityStatuses.Active;
        }

        _auditService.Enqueue(new AuditEventPayload(
            SecurityAuditEvents.AccountUnlocked,
            $"IT Admin mở khóa đăng nhập cho tài khoản '{user.FullName}' ({requiredRole}).",
            AuditSeverities.Info,
            user.Email,
            user.CenterId));

        await Context.SaveChangesAsync(cancellationToken);
        _appCache.InvalidateUser(user.Id);
        return Ok(new { message = $"Đã mở khóa tài khoản '{user.FullName}'." });
    }

    private async Task<IActionResult> ResetTargetTwoFactorAsync(
        int id,
        string requiredRole,
        CancellationToken cancellationToken)
    {
        var user = await Context.Users
            .IgnoreQueryFilters()
            .FirstOrDefaultAsync(u => u.Id == id && u.Role == requiredRole, cancellationToken);

        if (user == null)
        {
            return NotFound();
        }

        user.TwoFactorEnabled = false;
        user.TwoFactorSecret = null;
        user.TwoFactorRecoveryCodesHash = null;
        user.TokenVersion = Math.Max(1, user.TokenVersion) + 1;

        await _sessionService.RevokeAllUserSessionsAsync(user.Id, "IT Admin đặt lại 2FA", cancellationToken);

        _auditService.Enqueue(new AuditEventPayload(
            SecurityAuditEvents.TwoFactorResetByManager,
            $"IT Admin gỡ bỏ 2FA cho tài khoản '{user.FullName}' ({requiredRole}).",
            AuditSeverities.Critical,
            user.Email,
            user.CenterId));

        await Context.SaveChangesAsync(cancellationToken);
        _appCache.InvalidateUser(user.Id);
        return Ok(new { message = $"Đã đặt lại 2FA cho '{user.FullName}'." });
    }

    private static string? ValidateAdminDto(ItAdminUserSaveDto dto, bool requirePassword)
    {
        if (string.IsNullOrWhiteSpace(dto.FullName))
        {
            return "Vui lòng nhập họ và tên.";
        }

        if (string.IsNullOrWhiteSpace(dto.Email) || !dto.Email.Contains('@'))
        {
            return "Vui lòng nhập địa chỉ Email hợp lệ.";
        }

        if (requirePassword && string.IsNullOrWhiteSpace(dto.Password))
        {
            return "Vui lòng nhập mật khẩu khởi tạo.";
        }

        if (!string.IsNullOrWhiteSpace(dto.Password) && dto.Password.Trim().Length < 6)
        {
            return "Mật khẩu phải có ít nhất 6 ký tự.";
        }

        return null;
    }

    private static string NormalizeStatus(string? status) =>
        status == EntityStatuses.Locked ? EntityStatuses.Locked : EntityStatuses.Active;
}
