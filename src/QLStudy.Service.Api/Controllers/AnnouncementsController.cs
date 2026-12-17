using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using QLStudy.Domain.Constants;
using QLStudy.Domain.Entities;
using QLStudy.Infrastructure.Data;
using QLStudy.Service.Api.Authentication;

namespace QLStudy.API.Controllers;

[ApiController]
[Route("api/[controller]")]
[Authorize]
public class AnnouncementsController : BaseApiController
{
    public AnnouncementsController(QLStudyDbContext context)
        : base(context)
    {
    }

    public sealed class AnnouncementInputDto
    {
        public int Id { get; set; }
        public string Title { get; set; } = string.Empty;
        public string Content { get; set; } = string.Empty;
        public string Type { get; set; } = "Center";
        public int? ClassId { get; set; }
        public DateTime? StartDate { get; set; }
        public DateTime? EndDate { get; set; }
    }

    [HttpGet]
    public async Task<ActionResult<IEnumerable<Announcement>>> GetAnnouncements()
    {
        var user = await GetCurrentUserAsync();
        if (user == null)
        {
            return Unauthorized();
        }

        var query = Context.Announcements.AsNoTracking().AsQueryable();

        if (user.Role == UserRoles.Teacher)
        {
            var accessibleClassIds = await ScopeClassesForTeacher(Context.Classes, user)
                .Select(c => c.Id)
                .ToListAsync();

            query = query.Where(a =>
                a.Type == "Center" || (a.ClassId.HasValue && accessibleClassIds.Contains(a.ClassId.Value)));
        }
        else if (user.Role is UserRoles.Student or UserRoles.Parent)
        {
            var studentIds = GetAccessibleStudentIds(user);
            var enrolledClassIds = await Context.StudentClasses
                .Where(sc => studentIds.Contains(sc.StudentId))
                .Select(sc => sc.ClassId)
                .Distinct()
                .ToListAsync();

            var now = DateTime.UtcNow;
            query = query
                .Where(a => a.StartDate == null || a.StartDate <= now)
                .Where(a => a.EndDate == null || a.EndDate >= now)
                .Where(a => a.Type == "Center" || (a.ClassId.HasValue && enrolledClassIds.Contains(a.ClassId.Value)));
        }

        return await query
            .OrderByDescending(a => a.CreatedAt)
            .ToListAsync();
    }

    [RequireScreenPermission(ScreenKeys.Announcements)]
    [HttpGet("{id:int}")]
    public async Task<ActionResult<Announcement>> GetAnnouncement(int id)
    {
        var user = await GetCurrentUserAsync();
        if (user == null)
        {
            return Unauthorized();
        }

        if (!IsStaffUser(user))
        {
            return Forbid();
        }

        var announcement = await Context.Announcements
            .AsNoTracking()
            .FirstOrDefaultAsync(a => a.Id == id);
        if (announcement == null)
        {
            return NotFound();
        }

        if (user.Role == UserRoles.Teacher
            && announcement.ClassId.HasValue
            && !await CanStaffAccessClassAsync(user, announcement.ClassId.Value))
        {
            return Forbid();
        }

        return announcement;
    }

    [RequireScreenPermission(ScreenKeys.Announcements)]
    [HttpPost]
    public async Task<IActionResult> CreateAnnouncement([FromBody] AnnouncementInputDto dto)
    {
        var user = await GetCurrentUserAsync();
        if (user == null)
        {
            return Unauthorized();
        }

        var authError = await AuthorizeMutationAsync(user, dto.Type, dto.ClassId);
        if (authError != null)
        {
            return authError;
        }

        var validationError = ValidateDto(dto);
        if (validationError != null)
        {
            return BadRequest(new { message = validationError });
        }

        var announcement = new Announcement
        {
            Title = dto.Title.Trim(),
            Content = dto.Content.Trim(),
            Type = NormalizeType(dto.Type),
            ClassId = NormalizeType(dto.Type) == "Class" ? dto.ClassId : null,
            StartDate = dto.StartDate,
            EndDate = dto.EndDate,
            CreatedAt = DateTime.UtcNow
        };

        Context.Announcements.Add(announcement);
        await Context.SaveChangesAsync();

        return CreatedAtAction(nameof(GetAnnouncement), new { id = announcement.Id }, announcement);
    }

    [RequireScreenPermission(ScreenKeys.Announcements)]
    [HttpPut("{id:int}")]
    public async Task<IActionResult> UpdateAnnouncement(int id, [FromBody] AnnouncementInputDto dto)
    {
        var user = await GetCurrentUserAsync();
        if (user == null)
        {
            return Unauthorized();
        }

        if (dto.Id != 0 && id != dto.Id)
        {
            return BadRequest();
        }

        var existing = await Context.Announcements.FirstOrDefaultAsync(a => a.Id == id);
        if (existing == null)
        {
            return NotFound();
        }

        var authError = await AuthorizeMutationAsync(user, dto.Type, dto.ClassId);
        if (authError != null)
        {
            return authError;
        }

        if (user.Role == UserRoles.Teacher && existing.Type == "Center")
        {
            return Forbid();
        }

        var validationError = ValidateDto(dto);
        if (validationError != null)
        {
            return BadRequest(new { message = validationError });
        }

        var normalizedType = NormalizeType(dto.Type);
        existing.Title = dto.Title.Trim();
        existing.Content = dto.Content.Trim();
        existing.Type = normalizedType;
        existing.ClassId = normalizedType == "Class" ? dto.ClassId : null;
        existing.StartDate = dto.StartDate;
        existing.EndDate = dto.EndDate;

        await Context.SaveChangesAsync();
        return NoContent();
    }

    [RequireScreenPermission(ScreenKeys.Announcements)]
    [HttpDelete("{id:int}")]
    public async Task<IActionResult> DeleteAnnouncement(int id)
    {
        var user = await GetCurrentUserAsync();
        if (user == null)
        {
            return Unauthorized();
        }

        var existing = await Context.Announcements.FirstOrDefaultAsync(a => a.Id == id);
        if (existing == null)
        {
            return NotFound();
        }

        if (user.Role == UserRoles.Manager)
        {
            Context.Announcements.Remove(existing);
            await Context.SaveChangesAsync();
            return NoContent();
        }

        if (user.Role == UserRoles.Teacher
            && existing.Type == "Class"
            && existing.ClassId.HasValue
            && await CanStaffAccessClassAsync(user, existing.ClassId.Value))
        {
            Context.Announcements.Remove(existing);
            await Context.SaveChangesAsync();
            return NoContent();
        }

        return Forbid();
    }

    private async Task<IActionResult?> AuthorizeMutationAsync(User user, string? type, int? classId)
    {
        if (user.Role == UserRoles.Manager)
        {
            return null;
        }

        if (user.Role != UserRoles.Teacher)
        {
            return Forbid();
        }

        if (NormalizeType(type) != "Class" || !classId.HasValue)
        {
            return ForbiddenMessage("Giáo viên chỉ được đăng thông báo cho lớp mình phụ trách.");
        }

        return await CanStaffAccessClassAsync(user, classId.Value) ? null : Forbid();
    }

    private static string? ValidateDto(AnnouncementInputDto dto)
    {
        if (string.IsNullOrWhiteSpace(dto.Title))
        {
            return "Vui lòng nhập tiêu đề thông báo.";
        }

        if (string.IsNullOrWhiteSpace(dto.Content))
        {
            return "Vui lòng nhập nội dung thông báo.";
        }

        if (NormalizeType(dto.Type) == "Class" && !dto.ClassId.HasValue)
        {
            return "Vui lòng chọn lớp áp dụng thông báo.";
        }

        return null;
    }

    private static string NormalizeType(string? type) =>
        string.Equals(type?.Trim(), "Class", StringComparison.OrdinalIgnoreCase) ? "Class" : "Center";

    private static List<int> GetAccessibleStudentIds(User user)
    {
        var ids = user.AssociatedStudents.Select(s => s.Id).ToHashSet();
        if (user.StudentId.HasValue)
        {
            ids.Add(user.StudentId.Value);
        }

        return ids.ToList();
    }
}
