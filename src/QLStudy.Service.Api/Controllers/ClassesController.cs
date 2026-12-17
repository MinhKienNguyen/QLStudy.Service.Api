using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using QLStudy.Domain.Constants;
using QLStudy.Domain.Entities;
using QLStudy.Domain.Services;
using QLStudy.Infrastructure.Data;
using QLStudy.Service.Api.Authentication;

namespace QLStudy.API.Controllers;

[ApiController]
[Route("api/[controller]")]
[Authorize]
public class ClassesController : BaseApiController
{
    public ClassesController(QLStudyDbContext context)
        : base(context)
    {
    }

    [HttpGet]
    public async Task<ActionResult<IEnumerable<Class>>> GetClasses(int? semesterId)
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

        var query = Context.Classes
            .AsNoTracking()
            .Include(c => c.Schedules)
            .AsQueryable();

        if (user.Role == UserRoles.Teacher)
        {
            query = ScopeClassesForTeacher(query, user);
        }

        if (semesterId.HasValue)
        {
            query = query.Where(c => c.SemesterId == semesterId.Value);
        }

        return await query
            .OrderBy(c => c.Name)
            .ToListAsync();
    }

    [HttpGet("{id:int}")]
    public async Task<ActionResult<Class>> GetClass(int id)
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

        var cls = await Context.Classes
            .AsNoTracking()
            .Include(c => c.Schedules)
            .FirstOrDefaultAsync(c => c.Id == id);

        if (cls == null)
        {
            return NotFound();
        }

        if (user.Role == UserRoles.Teacher && !CanTeacherAccessClass(user, cls, GetTeacherSubjectIds(user)))
        {
            return Forbid();
        }

        return cls;
    }

    [Authorize(Roles = UserRoles.Manager)]
    [RequireScreenPermission(ScreenKeys.Classes)]
    [HttpPost]
    public async Task<ActionResult<Class>> CreateClass([FromBody] Class cls)
    {
        var user = await GetCurrentUserAsync();
        if (user == null)
        {
            return Unauthorized();
        }

        if (user.Role != UserRoles.Manager)
        {
            return Forbid();
        }

        var validationError = await ValidateClassInputAsync(cls);
        if (validationError != null)
        {
            return BadRequest(new { message = validationError });
        }

        var newClass = new Class
        {
            Name = cls.Name.Trim(),
            SemesterId = cls.SemesterId,
            SubjectId = cls.SubjectId,
            TeacherId = cls.TeacherId,
            StartDate = cls.StartDate,
            EndDate = cls.EndDate,
            TuitionFee = Math.Max(0, cls.TuitionFee)
        };

        Context.Classes.Add(newClass);
        await Context.SaveChangesAsync();

        return CreatedAtAction(nameof(GetClass), new { id = newClass.Id }, newClass);
    }

    [Authorize(Roles = UserRoles.Manager)]
    [RequireScreenPermission(ScreenKeys.Classes)]
    [HttpPut("{id:int}")]
    public async Task<IActionResult> UpdateClass(int id, [FromBody] Class cls)
    {
        var user = await GetCurrentUserAsync();
        if (user == null)
        {
            return Unauthorized();
        }

        if (user.Role != UserRoles.Manager)
        {
            return Forbid();
        }

        if (cls.Id != 0 && id != cls.Id)
        {
            return BadRequest();
        }

        var existing = await Context.Classes.FirstOrDefaultAsync(c => c.Id == id);
        if (existing == null)
        {
            return NotFound();
        }

        var validationError = await ValidateClassInputAsync(cls);
        if (validationError != null)
        {
            return BadRequest(new { message = validationError });
        }

        existing.Name = cls.Name.Trim();
        existing.SemesterId = cls.SemesterId;
        existing.SubjectId = cls.SubjectId;
        existing.TeacherId = cls.TeacherId;
        existing.StartDate = cls.StartDate;
        existing.EndDate = cls.EndDate;
        existing.TuitionFee = Math.Max(0, cls.TuitionFee);

        await Context.SaveChangesAsync();
        return NoContent();
    }

    [Authorize(Roles = UserRoles.Manager)]
    [RequireScreenPermission(ScreenKeys.Classes)]
    [HttpDelete("{id:int}")]
    public async Task<IActionResult> DeleteClass(int id)
    {
        var user = await GetCurrentUserAsync();
        if (user == null)
        {
            return Unauthorized();
        }

        if (user.Role != UserRoles.Manager)
        {
            return Forbid();
        }

        var cls = await Context.Classes.FirstOrDefaultAsync(c => c.Id == id);
        if (cls == null)
        {
            return NotFound();
        }

        var hasStudents = await Context.StudentClasses.AnyAsync(sc => sc.ClassId == id);
        if (hasStudents)
        {
            return BadRequest(new { message = "Lớp học đã có học sinh nên không thể xóa." });
        }

        Context.Classes.Remove(cls);
        await Context.SaveChangesAsync();

        return NoContent();
    }

    [Authorize(Roles = UserRoles.Manager)]
    [RequireScreenPermission(ScreenKeys.Classes)]
    [HttpPost("{classId:int}/schedules")]
    public async Task<IActionResult> SetSchedules(int classId, [FromBody] List<ClassSchedule> newSchedules)
    {
        var user = await GetCurrentUserAsync();
        if (user == null)
        {
            return Unauthorized();
        }

        if (user.Role != UserRoles.Manager)
        {
            return Forbid();
        }

        var cls = await Context.Classes
            .Include(c => c.Schedules)
            .FirstOrDefaultAsync(c => c.Id == classId);

        if (cls == null)
        {
            return NotFound();
        }

        var scheduleError = ValidateScheduleConflicts(cls, newSchedules);
        if (scheduleError != null)
        {
            return BadRequest(new { message = scheduleError });
        }

        Context.ClassSchedules.RemoveRange(cls.Schedules);

        foreach (var sched in newSchedules)
        {
            Context.ClassSchedules.Add(new ClassSchedule
            {
                ClassId = classId,
                DayOfWeek = sched.DayOfWeek.Trim(),
                TimeSlot = sched.TimeSlot.Trim()
            });
        }

        await Context.SaveChangesAsync();

        var saved = await Context.ClassSchedules
            .Where(cs => cs.ClassId == classId)
            .ToListAsync();

        return Ok(saved);
    }

    private async Task<string?> ValidateClassInputAsync(Class cls)
    {
        if (string.IsNullOrWhiteSpace(cls.Name))
        {
            return "Vui lòng nhập tên lớp học.";
        }

        if (!cls.TeacherId.HasValue)
        {
            return "Vui lòng chọn giáo viên phụ trách lớp.";
        }

        if (!cls.SubjectId.HasValue)
        {
            return "Vui lòng chọn môn học cho lớp.";
        }

        var teacher = await Context.Users
            .Include(u => u.UserSubjects)
            .FirstOrDefaultAsync(u =>
                u.Id == cls.TeacherId.Value
                && u.Role == UserRoles.Teacher
                && u.Status == EntityStatuses.Active);

        if (teacher == null)
        {
            return "Giáo viên không tồn tại hoặc đang bị khóa.";
        }

        if (!teacher.UserSubjects.Any(us => us.SubjectId == cls.SubjectId.Value))
        {
            return "Môn học đã chọn không thuộc phạm vi môn của giáo viên này.";
        }

        return ValidateClassDateRange(cls.StartDate, cls.EndDate);
    }

    private static string? ValidateClassDateRange(DateOnly? startDate, DateOnly? endDate)
    {
        if (startDate != null && !AcademicMonthHelper.IsReasonableClassDate(startDate.Value))
        {
            return "Ngày bắt đầu lớp học không hợp lệ (năm từ 2000 đến 2100).";
        }

        if (endDate != null && !AcademicMonthHelper.IsReasonableClassDate(endDate.Value))
        {
            return "Ngày kết thúc lớp học không hợp lệ (năm từ 2000 đến 2100).";
        }

        if (startDate != null && endDate != null && endDate < startDate)
        {
            return "Ngày kết thúc lớp học phải lớn hơn hoặc bằng ngày bắt đầu.";
        }

        if (startDate != null && endDate != null && AcademicMonthHelper.MonthDistance(startDate.Value, endDate.Value) > 36)
        {
            return "Thời gian lớp học không được vượt quá 36 tháng.";
        }

        return null;
    }

    private static string? ValidateScheduleConflicts(Class cls, IReadOnlyList<ClassSchedule> newSchedules)
    {
        if (cls.TeacherId == null)
        {
            return "Lớp chưa được gán giáo viên phụ trách.";
        }

        var parsedSlots = new List<(string Day, TimeOnly Start, TimeOnly End)>(newSchedules.Count);
        foreach (var item in newSchedules)
        {
            if (!TryParseTimeSlot(item.TimeSlot, out var start, out var end))
            {
                return "Giờ học phải có định dạng HH:mm-HH:mm.";
            }

            if (start >= end)
            {
                return "Giờ kết thúc phải lớn hơn giờ bắt đầu.";
            }

            if (parsedSlots.Any(existing =>
                    existing.Day == item.DayOfWeek && existing.Start < end && start < existing.End))
            {
                return $"Các ca học mới bị trùng giờ vào {item.DayOfWeek}.";
            }

            parsedSlots.Add((item.DayOfWeek, start, end));
        }

        return null;
    }

    private static bool TryParseTimeSlot(string? timeSlot, out TimeOnly start, out TimeOnly end)
    {
        start = default;
        end = default;
        if (string.IsNullOrWhiteSpace(timeSlot))
        {
            return false;
        }

        var parts = timeSlot.Split('-', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries);
        return parts.Length == 2
            && TimeOnly.TryParse(parts[0], out start)
            && TimeOnly.TryParse(parts[1], out end);
    }
}
