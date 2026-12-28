using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using QLStudy.Application.Common.Caching;
using QLStudy.Domain.Constants;
using QLStudy.Domain.Entities;
using QLStudy.Infrastructure.Data;
using QLStudy.Infrastructure.Identity;
using QLStudy.Service.Api.Authentication;
using QLStudy.Service.Api.Services.Security;
using QLStudy.Service.Api.Services.Users;

namespace QLStudy.API.Controllers;

[ApiController]
[Route("api/[controller]")]
[Authorize(Roles = UserRoles.Manager)]
[RequireScreenPermission(ScreenKeys.Accounts)]
public class UsersController : BaseApiController
{
    private readonly PasswordHasher<User> _passwordHasher = new();
    private readonly IAppCacheService _appCache;
    private readonly UserSessionService _sessionService;
    private readonly ISecurityAuditService _auditService;

    public UsersController(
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

    public sealed class UserDto
    {
        public int Id { get; set; }
        public string FullName { get; set; } = string.Empty;
        public string Email { get; set; } = string.Empty;
        public string PhoneNumber { get; set; } = string.Empty;
        public string? Password { get; set; }
        public string Role { get; set; } = UserRoles.Teacher;
        public string Status { get; set; } = EntityStatuses.Active;
        public bool? MustChangePassword { get; set; }
        public List<int> SubjectIds { get; set; } = [];
        public int? StudentId { get; set; }
        public List<int> AssociatedStudentIds { get; set; } = [];
    }

    public sealed class PermissionUpdateItem
    {
        public string Role { get; set; } = string.Empty;
        public string ScreenKey { get; set; } = string.Empty;
        public bool IsAllowed { get; set; }
    }

    [HttpGet]
    public async Task<IActionResult> GetUsers(CancellationToken cancellationToken)
    {
        var now = DateTime.UtcNow;
        var users = await Context.Users
            .AsNoTracking()
            .Where(u => u.Role != UserRoles.SystemAdmin && !u.IsSuperAdmin)
            .OrderBy(u => u.FullName)
            .Select(u => new
            {
                u.Id,
                u.FullName,
                u.Email,
                u.PhoneNumber,
                u.Role,
                u.Status,
                u.MustChangePassword,
                u.TwoFactorEnabled,
                u.FailedLoginCount,
                u.LockoutEndAt,
                IsLockedOut = u.LockoutEndAt != null && u.LockoutEndAt > now,
                ActiveSessionCount = u.Sessions.Count(s => !s.IsRevoked && s.ExpiresAt > now),
                SubjectIds = u.UserSubjects.Select(us => us.SubjectId).ToList(),
                Subjects = u.UserSubjects
                    .Where(us => us.Subject != null)
                    .Select(us => us.Subject!.Name)
                    .ToList(),
                u.StudentId,
                StudentName = u.Student != null ? u.Student.Name : null,
                AssociatedStudentIds = u.AssociatedStudents.Select(s => s.Id).ToList(),
                AssociatedStudentNames = u.AssociatedStudents.Select(s => s.Name).ToList()
            })
            .ToListAsync(cancellationToken);

        return Ok(users);
    }

    [HttpGet("{id:int}")]
    public async Task<IActionResult> GetUser(int id, CancellationToken cancellationToken)
    {
        var user = await Context.Users
            .AsNoTracking()
            .Where(u => u.Id == id && u.Role != UserRoles.SystemAdmin && !u.IsSuperAdmin)
            .Select(u => new
            {
                u.Id,
                u.FullName,
                u.Email,
                u.PhoneNumber,
                u.Role,
                u.Status,
                u.MustChangePassword,
                u.TwoFactorEnabled,
                u.StudentId,
                AssociatedStudentIds = u.AssociatedStudents.Select(s => s.Id).ToList(),
                SubjectIds = u.UserSubjects.Select(us => us.SubjectId).ToList()
            })
            .FirstOrDefaultAsync(cancellationToken);

        return user == null ? NotFound() : Ok(user);
    }

    [HttpPost]
    public async Task<IActionResult> CreateUser([FromBody] UserDto dto, CancellationToken cancellationToken)
    {
        var validationError = ValidateUserInput(dto);
        if (validationError != null)
        {
            return BadRequest(new { message = validationError });
        }

        if (!UserRoles.IsManagerAssignable(dto.Role))
        {
            return ForbiddenMessage(
                "Quản lý trung tâm chỉ được tạo tài khoản Giáo viên, Học sinh hoặc Phụ huynh. "
                + "Tài khoản Quản lý / IT Admin do Quản trị Hệ thống cấp phát.");
        }

        var cleanEmail = dto.Email.Trim().ToLowerInvariant();
        if (await Context.Users.AsNoTracking().AnyAsync(u => u.Email == cleanEmail, cancellationToken))
        {
            return BadRequest(new { message = "Email này đã được sử dụng trong trung tâm." });
        }

        var normalizedPhone = PhoneAndClientHelper.NormalizePhone(dto.PhoneNumber);
        if (!string.IsNullOrEmpty(normalizedPhone)
            && await Context.Users.AsNoTracking().AnyAsync(u => u.PhoneNumber == normalizedPhone, cancellationToken))
        {
            return BadRequest(new { message = "Số điện thoại này đã được gắn với một tài khoản khác." });
        }

        var user = new User
        {
            FullName = dto.FullName.Trim(),
            Email = cleanEmail,
            PhoneNumber = normalizedPhone,
            Role = dto.Role,
            Status = NormalizeStatus(dto.Status),
            MustChangePassword = dto.MustChangePassword ?? true,
            TokenVersion = 1
        };

        await BindStudentLinksAsync(user, dto, cancellationToken);

        var rawPassword = string.IsNullOrWhiteSpace(dto.Password) ? "123456" : dto.Password.Trim();
        user.PasswordHash = _passwordHasher.HashPassword(user, rawPassword);

        Context.Users.Add(user);
        _auditService.Enqueue(new AuditEventPayload(
            SecurityAuditEvents.UserCreated,
            $"Tạo tài khoản mới '{user.FullName}' (Vai trò: {user.Role}, Đổi MK lần đầu: {user.MustChangePassword}).",
            AuditSeverities.Info,
            user.Email));

        await Context.SaveChangesAsync(cancellationToken);
        await ReplaceTeacherSubjectsAsync(user.Id, dto, cancellationToken);

        return CreatedAtAction(nameof(GetUser), new { id = user.Id }, new { id = user.Id });
    }

    [HttpPut("{id:int}")]
    public async Task<IActionResult> UpdateUser(
        int id,
        [FromBody] UserDto dto,
        CancellationToken cancellationToken)
    {
        if (dto.Id != 0 && id != dto.Id)
        {
            return BadRequest();
        }

        var validationError = ValidateUserInput(dto);
        if (validationError != null)
        {
            return BadRequest(new { message = validationError });
        }

        var user = await Context.Users
            .Include(u => u.UserSubjects)
            .Include(u => u.AssociatedStudents)
            .FirstOrDefaultAsync(u => u.Id == id, cancellationToken);

        if (user == null || user.Role == UserRoles.SystemAdmin || user.IsSuperAdmin)
        {
            return NotFound();
        }

        if (user.Role == UserRoles.Manager)
        {
            return ForbiddenMessage(
                "Tài khoản Quản lý Trung tâm do IT Admin quản lý. "
                + "Vui lòng dùng mục Bảo mật Tài khoản để tự đổi mật khẩu.");
        }

        if (!UserRoles.IsManagerAssignable(dto.Role))
        {
            return ForbiddenMessage("Quản lý trung tâm chỉ được phân vai trò Giáo viên, Học sinh hoặc Phụ huynh.");
        }

        var cleanEmail = dto.Email.Trim().ToLowerInvariant();
        if (await Context.Users.AsNoTracking().AnyAsync(u => u.Email == cleanEmail && u.Id != id, cancellationToken))
        {
            return BadRequest(new { message = "Email này đã được sử dụng bởi tài khoản khác." });
        }

        var normalizedPhone = PhoneAndClientHelper.NormalizePhone(dto.PhoneNumber);
        if (!string.IsNullOrEmpty(normalizedPhone)
            && await Context.Users.AsNoTracking().AnyAsync(
                u => u.PhoneNumber == normalizedPhone && u.Id != id,
                cancellationToken))
        {
            return BadRequest(new { message = "Số điện thoại này đã được sử dụng bởi tài khoản khác." });
        }

        var nextStatus = NormalizeStatus(dto.Status);
        var hasPasswordReset = !string.IsNullOrWhiteSpace(dto.Password);
        var shouldRevokeSessions = user.Role != dto.Role
            || nextStatus != EntityStatuses.Active
            || hasPasswordReset;

        user.FullName = dto.FullName.Trim();
        user.Email = cleanEmail;
        user.PhoneNumber = normalizedPhone;
        user.Role = dto.Role;
        user.Status = nextStatus;

        if (dto.MustChangePassword.HasValue)
        {
            user.MustChangePassword = dto.MustChangePassword.Value;
        }
        else if (hasPasswordReset)
        {
            user.MustChangePassword = true;
        }

        await BindStudentLinksAsync(user, dto, cancellationToken);

        if (hasPasswordReset)
        {
            user.PasswordHash = _passwordHasher.HashPassword(user, dto.Password!.Trim());
            user.FailedLoginCount = 0;
            user.LockoutEndAt = null;
        }

        if (shouldRevokeSessions)
        {
            user.TokenVersion = Math.Max(1, user.TokenVersion) + 1;
            user.RefreshTokenHash = null;
            user.RefreshTokenExpiresAt = null;
            await _sessionService.RevokeAllUserSessionsAsync(
                user.Id,
                "Quản lý cập nhật quyền/trạng thái hoặc cấp lại mật khẩu",
                cancellationToken);
        }

        Context.UserSubjects.RemoveRange(user.UserSubjects);
        _auditService.Enqueue(new AuditEventPayload(
            SecurityAuditEvents.UserUpdated,
            hasPasswordReset
                ? $"Cập nhật thông tin & cấp lại mật khẩu cho '{user.FullName}' ({user.Role})."
                : $"Cập nhật thông tin tài khoản '{user.FullName}' (Trạng thái: {user.Status}, Vai trò: {user.Role}).",
            hasPasswordReset || nextStatus == EntityStatuses.Locked ? AuditSeverities.Warning : AuditSeverities.Info,
            user.Email));

        await Context.SaveChangesAsync(cancellationToken);
        await ReplaceTeacherSubjectsAsync(user.Id, dto, cancellationToken);
        _appCache.InvalidateUser(user.Id);

        return NoContent();
    }

    [HttpPost("{id:int}/unlock")]
    public async Task<IActionResult> UnlockUser(int id, CancellationToken cancellationToken)
    {
        var user = await Context.Users.FirstOrDefaultAsync(
            u => u.Id == id && u.Role != UserRoles.SystemAdmin && !u.IsSuperAdmin,
            cancellationToken);
        if (user == null)
        {
            return NotFound();
        }

        if (user.Role == UserRoles.Manager)
        {
            return ForbiddenMessage("Vui lòng liên hệ IT Admin để mở khóa tài khoản Quản lý Trung tâm.");
        }

        user.FailedLoginCount = 0;
        user.LockoutEndAt = null;
        if (user.Status == EntityStatuses.Locked)
        {
            user.Status = EntityStatuses.Active;
        }

        _auditService.Enqueue(new AuditEventPayload(
            SecurityAuditEvents.AccountUnlocked,
            $"Quản lý mở khóa đăng nhập cho tài khoản '{user.FullName}'.",
            AuditSeverities.Info,
            user.Email));

        await Context.SaveChangesAsync(cancellationToken);
        _appCache.InvalidateUser(user.Id);
        return Ok(new { message = $"Đã mở khóa tài khoản '{user.FullName}'." });
    }

    [HttpPost("{id:int}/reset-2fa")]
    public async Task<IActionResult> ResetUserTwoFactor(int id, CancellationToken cancellationToken)
    {
        var user = await Context.Users.FirstOrDefaultAsync(
            u => u.Id == id && u.Role != UserRoles.SystemAdmin && !u.IsSuperAdmin,
            cancellationToken);
        if (user == null)
        {
            return NotFound();
        }

        if (user.Role == UserRoles.Manager)
        {
            return ForbiddenMessage("Vui lòng liên hệ IT Admin để đặt lại 2FA cho tài khoản Quản lý Trung tâm.");
        }

        user.TwoFactorEnabled = false;
        user.TwoFactorSecret = null;
        user.TwoFactorRecoveryCodesHash = null;
        user.TokenVersion = Math.Max(1, user.TokenVersion) + 1;

        await _sessionService.RevokeAllUserSessionsAsync(user.Id, "Quản lý đặt lại cấu hình 2FA", cancellationToken);

        _auditService.Enqueue(new AuditEventPayload(
            SecurityAuditEvents.TwoFactorResetByManager,
            $"Quản lý gỡ bỏ xác thực 2 lớp (2FA) cho tài khoản '{user.FullName}'.",
            AuditSeverities.Critical,
            user.Email));

        await Context.SaveChangesAsync(cancellationToken);
        _appCache.InvalidateUser(user.Id);

        return Ok(new { message = $"Đã đặt lại xác thực 2 lớp cho '{user.FullName}'." });
    }

    [HttpDelete("{id:int}")]
    public async Task<IActionResult> DeleteUser(int id, CancellationToken cancellationToken)
    {
        var currentCtx = GetCurrentUserContext();
        if (currentCtx != null && currentCtx.Id == id)
        {
            return BadRequest(new { message = "Bạn không thể tự xóa hoặc khóa tài khoản của chính mình." });
        }

        var user = await Context.Users.FirstOrDefaultAsync(
            u => u.Id == id && u.Role != UserRoles.SystemAdmin && !u.IsSuperAdmin,
            cancellationToken);
        if (user == null)
        {
            return NotFound();
        }

        if (user.Role == UserRoles.Manager)
        {
            return ForbiddenMessage("Quản lý trung tâm không thể xóa tài khoản Quản lý. Vui lòng liên hệ IT Admin.");
        }

        _auditService.Enqueue(new AuditEventPayload(
            SecurityAuditEvents.UserDeleted,
            $"Xóa tài khoản '{user.FullName}' (Vai trò: {user.Role}).",
            AuditSeverities.Critical,
            user.Email));

        var userSessions = await Context.UserSessions
            .Where(s => s.UserId == id)
            .ToListAsync(cancellationToken);
        if (userSessions.Count > 0)
        {
            Context.UserSessions.RemoveRange(userSessions);
        }

        Context.Users.Remove(user);
        await Context.SaveChangesAsync(cancellationToken);
        _appCache.InvalidateUser(id);

        return NoContent();
    }

    [HttpGet("permissions")]
    public async Task<IActionResult> GetPermissions(CancellationToken cancellationToken)
    {
        var permissions = await Context.ScreenPermissions
            .AsNoTracking()
            .OrderBy(p => p.Role)
            .ThenBy(p => p.ScreenKey)
            .ToListAsync(cancellationToken);

        return Ok(permissions);
    }

    [HttpPut("permissions")]
    public async Task<IActionResult> UpdatePermissions(
        [FromBody] List<PermissionUpdateItem> permissions,
        CancellationToken cancellationToken)
    {
        var existingList = await Context.ScreenPermissions.ToListAsync(cancellationToken);
        var existingMap = existingList
            .GroupBy(p => $"{p.Role}:{p.ScreenKey}", StringComparer.OrdinalIgnoreCase)
            .ToDictionary(g => g.Key, g => g.First(), StringComparer.OrdinalIgnoreCase);

        foreach (var item in permissions)
        {
            if (string.IsNullOrWhiteSpace(item.Role) || string.IsNullOrWhiteSpace(item.ScreenKey))
            {
                continue;
            }

            var key = $"{item.Role.Trim()}:{item.ScreenKey.Trim()}";
            if (existingMap.TryGetValue(key, out var existing))
            {
                existing.IsAllowed = item.IsAllowed;
            }
            else
            {
                var created = new ScreenPermission
                {
                    Role = item.Role.Trim(),
                    ScreenKey = item.ScreenKey.Trim(),
                    IsAllowed = item.IsAllowed
                };
                Context.ScreenPermissions.Add(created);
                existingMap[key] = created;
            }
        }

        _auditService.Enqueue(new AuditEventPayload(
            SecurityAuditEvents.PermissionsUpdated,
            "Cập nhật ma trận phân quyền truy cập màn hình của Trung tâm.",
            AuditSeverities.Warning,
            "ScreenPermissions"));

        await Context.SaveChangesAsync(cancellationToken);

        var centerId = GetCurrentUserContext()?.CenterId ?? CurrentTenant.CenterId;
        _appCache.InvalidatePermissions(centerId);

        return NoContent();
    }

    [HttpGet("audit-logs")]
    public async Task<IActionResult> GetSecurityAuditLogs(
        [FromQuery] string? severity = null,
        [FromQuery] string? eventType = null,
        [FromQuery] string? search = null,
        [FromQuery] int limit = 120,
        CancellationToken cancellationToken = default)
    {
        var safeLimit = Math.Clamp(limit, 20, 300);
        IQueryable<SecurityAuditLog> query = Context.SecurityAuditLogs.AsNoTracking();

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

        var logs = await query
            .OrderByDescending(l => l.CreatedAt)
            .ThenByDescending(l => l.Id)
            .Take(safeLimit)
            .ToListAsync(cancellationToken);

        return Ok(logs);
    }

    private static string? ValidateUserInput(UserDto dto)
    {
        if (string.IsNullOrWhiteSpace(dto.FullName))
        {
            return "Vui lòng nhập họ tên người dùng.";
        }

        if (string.IsNullOrWhiteSpace(dto.Email))
        {
            return "Vui lòng nhập địa chỉ Email.";
        }

        if (!UserRoles.IsValid(dto.Role))
        {
            return "Vai trò người dùng không hợp lệ.";
        }

        if (!string.IsNullOrWhiteSpace(dto.Password) && dto.Password.Trim().Length < 6)
        {
            return "Mật khẩu khởi tạo phải có ít nhất 6 ký tự.";
        }

        return null;
    }

    private static string NormalizeStatus(string? status) =>
        status == EntityStatuses.Locked ? EntityStatuses.Locked : EntityStatuses.Active;

    private async Task BindStudentLinksAsync(User user, UserDto dto, CancellationToken cancellationToken)
    {
        user.StudentId = null;
        user.AssociatedStudents.Clear();

        if (dto.Role is not (UserRoles.Parent or UserRoles.Student))
        {
            return;
        }

        var targetIds = dto.AssociatedStudentIds.Distinct().ToList();
        if (dto.StudentId.HasValue && !targetIds.Contains(dto.StudentId.Value))
        {
            targetIds.Insert(0, dto.StudentId.Value);
        }

        if (targetIds.Count == 0)
        {
            return;
        }

        var students = await Context.Students
            .Where(s => targetIds.Contains(s.Id))
            .ToListAsync(cancellationToken);

        foreach (var student in students)
        {
            user.AssociatedStudents.Add(student);
        }

        user.StudentId = students.FirstOrDefault()?.Id;
    }

    private async Task ReplaceTeacherSubjectsAsync(int userId, UserDto dto, CancellationToken cancellationToken)
    {
        if (dto.Role != UserRoles.Teacher || dto.SubjectIds.Count == 0)
        {
            return;
        }

        var validSubjectIds = await Context.Subjects
            .AsNoTracking()
            .Where(s => dto.SubjectIds.Contains(s.Id))
            .Select(s => s.Id)
            .ToListAsync(cancellationToken);

        foreach (var subjectId in validSubjectIds.Distinct())
        {
            Context.UserSubjects.Add(new UserSubject
            {
                UserId = userId,
                SubjectId = subjectId
            });
        }

        if (validSubjectIds.Count > 0)
        {
            await Context.SaveChangesAsync(cancellationToken);
        }
    }

    [HttpPost("auto-provision-family")]
    public async Task<IActionResult> AutoProvisionFamilyAccounts(
        [FromBody] FamilyAccountProvisioningService.AutoProvisionRequest request,
        CancellationToken cancellationToken)
    {
        var userCtx = GetCurrentUserContext();
        if (userCtx == null)
        {
            return Unauthorized();
        }

        if (!request.CreateParents && !request.CreateStudents)
        {
            return BadRequest(new
            {
                message = "Vui lòng chọn tạo ít nhất một loại tài khoản (Phụ huynh hoặc Học sinh)."
            });
        }

        if (string.Equals(request.PasswordMode, "Fixed", StringComparison.OrdinalIgnoreCase)
            && (string.IsNullOrWhiteSpace(request.FixedPassword)
                || request.FixedPassword.Trim().Length < AuthConstants.MinPasswordLength))
        {
            return BadRequest(new
            {
                message = $"Mật khẩu mặc định cố định phải có ít nhất {AuthConstants.MinPasswordLength} ký tự."
            });
        }

        var result = await FamilyAccountProvisioningService.ProvisionAsync(
            Context,
            userCtx.CenterId,
            request,
            cancellationToken);

        _auditService.Enqueue(new AuditEventPayload(
            SecurityAuditEvents.FamilyAccountsProvisioned,
            "Chạy tiện ích khởi tạo hàng loạt tài khoản Phụ huynh / Học sinh từ danh sách SĐT hồ sơ.",
            AuditSeverities.Info,
            $"Center#{userCtx.CenterId}"));

        await Context.SaveChangesAsync(cancellationToken);
        return Ok(result);
    }
}
