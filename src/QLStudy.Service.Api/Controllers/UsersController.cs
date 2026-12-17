using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using QLStudy.Application.Common.Caching;
using QLStudy.Domain.Constants;
using QLStudy.Domain.Entities;
using QLStudy.Infrastructure.Data;
using QLStudy.Service.Api.Authentication;

namespace QLStudy.API.Controllers;

[ApiController]
[Route("api/[controller]")]
[Authorize(Roles = UserRoles.Manager)]
[RequireScreenPermission(ScreenKeys.Accounts)]
public class UsersController : BaseApiController
{
    private readonly PasswordHasher<User> _passwordHasher = new();
    private readonly IAppCacheService _appCache;

    public UsersController(QLStudyDbContext context, IAppCacheService appCache)
        : base(context)
    {
        _appCache = appCache;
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
        var users = await Context.Users
            .AsNoTracking()
            .OrderBy(u => u.FullName)
            .Select(u => new
            {
                u.Id,
                u.FullName,
                u.Email,
                u.PhoneNumber,
                u.Role,
                u.Status,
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
            .Where(u => u.Id == id)
            .Select(u => new
            {
                u.Id,
                u.FullName,
                u.Email,
                u.PhoneNumber,
                u.Role,
                u.Status,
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

        var cleanEmail = dto.Email.Trim();
        if (await Context.Users.AsNoTracking().AnyAsync(u => u.Email == cleanEmail, cancellationToken))
        {
            return BadRequest(new { message = "Email này đã được sử dụng trong trung tâm." });
        }

        var user = new User
        {
            FullName = dto.FullName.Trim(),
            Email = cleanEmail,
            PhoneNumber = dto.PhoneNumber?.Trim() ?? string.Empty,
            Role = dto.Role,
            Status = NormalizeStatus(dto.Status),
            TokenVersion = 1
        };

        await BindStudentLinksAsync(user, dto, cancellationToken);

        var rawPassword = string.IsNullOrWhiteSpace(dto.Password) ? "123456" : dto.Password;
        user.PasswordHash = _passwordHasher.HashPassword(user, rawPassword);

        Context.Users.Add(user);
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

        if (user == null)
        {
            return NotFound();
        }

        var cleanEmail = dto.Email.Trim();
        if (await Context.Users.AsNoTracking().AnyAsync(u => u.Email == cleanEmail && u.Id != id, cancellationToken))
        {
            return BadRequest(new { message = "Email này đã được sử dụng bởi tài khoản khác." });
        }

        var nextStatus = NormalizeStatus(dto.Status);
        var shouldRevokeSessions = user.Role != dto.Role
            || nextStatus != EntityStatuses.Active
            || !string.IsNullOrWhiteSpace(dto.Password);

        user.FullName = dto.FullName.Trim();
        user.Email = cleanEmail;
        user.PhoneNumber = dto.PhoneNumber?.Trim() ?? string.Empty;
        user.Role = dto.Role;
        user.Status = nextStatus;

        await BindStudentLinksAsync(user, dto, cancellationToken);

        if (!string.IsNullOrWhiteSpace(dto.Password))
        {
            user.PasswordHash = _passwordHasher.HashPassword(user, dto.Password);
        }

        if (shouldRevokeSessions)
        {
            user.TokenVersion = Math.Max(1, user.TokenVersion) + 1;
            user.RefreshTokenHash = null;
            user.RefreshTokenExpiresAt = null;
        }

        Context.UserSubjects.RemoveRange(user.UserSubjects);
        await Context.SaveChangesAsync(cancellationToken);

        await ReplaceTeacherSubjectsAsync(user.Id, dto, cancellationToken);
        _appCache.InvalidateUser(user.Id);

        return NoContent();
    }

    [HttpDelete("{id:int}")]
    public async Task<IActionResult> DeleteUser(int id, CancellationToken cancellationToken)
    {
        var currentCtx = GetCurrentUserContext();
        if (currentCtx != null && currentCtx.Id == id)
        {
            return BadRequest(new { message = "Bạn không thể tự xóa hoặc khóa tài khoản của chính mình." });
        }

        var user = await Context.Users.FirstOrDefaultAsync(u => u.Id == id, cancellationToken);
        if (user == null)
        {
            return NotFound();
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

        await Context.SaveChangesAsync(cancellationToken);

        var centerId = GetCurrentUserContext()?.CenterId ?? CurrentTenant.CenterId;
        _appCache.InvalidatePermissions(centerId);

        return NoContent();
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
}
