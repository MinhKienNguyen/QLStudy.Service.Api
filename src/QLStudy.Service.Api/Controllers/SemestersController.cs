using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using QLStudy.Application.Common.Caching;
using QLStudy.Domain.Constants;
using QLStudy.Domain.Entities;
using QLStudy.Infrastructure.Data;
using QLStudy.Service.Api.Authentication;
using QLStudy.Service.Api.Services.Centers;
using QLStudy.Service.Api.Services.Security;
using QLStudy.Service.Api.Services.Semesters;

namespace QLStudy.API.Controllers;

[ApiController]
[Route("api/[controller]")]
[Authorize]
public class SemestersController : BaseApiController
{
    private static readonly string[] OrderedDayCodes = ["T2", "T3", "T4", "T5", "T6", "T7", "CN"];
    private readonly IAppCacheService _appCache;
    private readonly ISecurityAuditService _auditService;

    public SemestersController(
        QLStudyDbContext context,
        IAppCacheService appCache,
        ISecurityAuditService auditService)
        : base(context)
    {
        _appCache = appCache;
        _auditService = auditService;
    }

    [HttpGet]
    public async Task<ActionResult<IEnumerable<Semester>>> GetSemesters(CancellationToken cancellationToken)
    {
        return await Context.Semesters
            .AsNoTracking()
            .OrderBy(s => s.Id)
            .ToListAsync(cancellationToken);
    }

    [Authorize(Roles = UserRoles.Manager)]
    [HttpPost]
    public async Task<IActionResult> CreateSemester(
        [FromBody] CreateSemesterRequest request,
        CancellationToken cancellationToken)
    {
        var userCtx = GetCurrentUserContext();
        if (userCtx == null)
        {
            return Unauthorized();
        }

        var (semester, error) = await CenterProvisioningService.CreateSemesterWithPeriodsAsync(
            Context,
            userCtx.CenterId,
            request,
            cancellationToken);

        if (error != null || semester == null)
        {
            return BadRequest(new { message = error ?? "Không thể tạo Học kỳ mới." });
        }

        await _auditService.RecordAsync(
            new AuditEventPayload(
                SecurityAuditEvents.SemesterCreated,
                $"Tạo Học kỳ mới '{semester.Name}' ({request.MonthCount} tháng, Bắt đầu T{request.StartMonth}/{request.StartYear}).",
                AuditSeverities.Info,
                semester.Name),
            cancellationToken);

        return Ok(semester);
    }

    [Authorize(Roles = UserRoles.Manager)]
    [HttpPut("{id:int}/activate")]
    public async Task<IActionResult> SetActiveSemester(int id, CancellationToken cancellationToken)
    {
        var allSemesters = await Context.Semesters.ToListAsync(cancellationToken);
        var target = allSemesters.FirstOrDefault(s => s.Id == id);
        if (target == null)
        {
            return NotFound(new { message = "Không tìm thấy Học kỳ." });
        }

        foreach (var sem in allSemesters)
        {
            sem.IsActive = sem.Id == id;
        }

        await Context.SaveChangesAsync(cancellationToken);
        return Ok(new { message = $"Đã đặt '{target.Name}' làm học kỳ mặc định." });
    }

    [Authorize(Roles = UserRoles.Manager)]
    [HttpDelete("{id:int}")]
    public async Task<IActionResult> DeleteSemester(int id, CancellationToken cancellationToken)
    {
        var semester = await Context.Semesters.FirstOrDefaultAsync(s => s.Id == id, cancellationToken);
        if (semester == null)
        {
            return NotFound(new { message = "Không tìm thấy Học kỳ." });
        }

        var totalCount = await Context.Semesters.AsNoTracking().CountAsync(cancellationToken);
        if (totalCount <= 1)
        {
            return BadRequest(new { message = "Trung tâm cần giữ lại ít nhất 1 học kỳ hoạt động." });
        }

        var hasClasses = await Context.Classes.AsNoTracking().AnyAsync(c => c.SemesterId == id, cancellationToken);
        if (hasClasses)
        {
            return BadRequest(new { message = "Không thể xóa Học kỳ đã có lớp học. Vui lòng xóa lớp trước." });
        }

        var periods = await Context.TuitionPeriods
            .Where(p => p.SemesterId == id)
            .ToListAsync(cancellationToken);
        if (periods.Count > 0)
        {
            Context.TuitionPeriods.RemoveRange(periods);
        }

        Context.Semesters.Remove(semester);
        if (semester.IsActive)
        {
            var nextActive = await Context.Semesters
                .Where(s => s.Id != id)
                .OrderByDescending(s => s.Id)
                .FirstOrDefaultAsync(cancellationToken);
            if (nextActive != null)
            {
                nextActive.IsActive = true;
            }
        }

        await Context.SaveChangesAsync(cancellationToken);
        return NoContent();
    }

    [RequireScreenPermission(ScreenKeys.Dashboard)]
    [HttpGet("{id:int}/dashboard-summary")]
    public async Task<IActionResult> GetDashboardSummary(int id, CancellationToken cancellationToken)
    {
        var user = await GetCurrentUserAsync();
        if (user == null || !IsStaffUser(user))
        {
            return Forbid();
        }

        var semesterExists = await Context.Semesters
            .AsNoTracking()
            .AnyAsync(s => s.Id == id, cancellationToken);
        if (!semesterExists)
        {
            return NotFound();
        }

        IReadOnlyList<int>? teacherScopedClassIds = null;
        var canViewFinancials = true;

        if (user.Role == UserRoles.Teacher)
        {
            teacherScopedClassIds = await ScopeClassesForTeacher(Context.Classes.AsNoTracking(), user)
                .Select(c => c.Id)
                .ToListAsync(cancellationToken);

            var perms = await _appCache.GetRolePermissionsAsync(user.CenterId, user.Role, cancellationToken);
            var hasTuition = perms.TryGetValue(ScreenKeys.Tuition, out var tAllowed) && tAllowed;
            var hasReports = perms.TryGetValue(ScreenKeys.Reports, out var rAllowed) && rAllowed;
            canViewFinancials = hasTuition || hasReports;
        }

        var summary = await SemesterMatrixService.BuildDashboardSummaryAsync(
            Context,
            id,
            teacherScopedClassIds,
            canViewFinancials,
            cancellationToken);

        return Ok(summary);
    }

    [RequireScreenPermission(ScreenKeys.Schedule, ScreenKeys.Dashboard)]
    [HttpGet("{id:int}/schedule")]
    public async Task<IActionResult> GetSchedule(int id, CancellationToken cancellationToken)
    {
        var user = await GetCurrentUserAsync();
        if (user == null)
        {
            return Unauthorized();
        }

        var semesterExists = await Context.Semesters
            .AsNoTracking()
            .AnyAsync(s => s.Id == id, cancellationToken);
        if (!semesterExists)
        {
            return NotFound();
        }

        var schedules = await LoadScopedSchedulesAsync(id, user, cancellationToken);
        var timeSlots = schedules
            .Select(s => s.TimeSlot)
            .Distinct()
            .OrderBy(GetTimeSlotSortValue)
            .ToList();

        var today = DateOnly.FromDateTime(DateTime.Today);
        var diff = (7 + (today.DayOfWeek - DayOfWeek.Monday)) % 7;
        var monday = today.AddDays(-diff);

        var dayDates = OrderedDayCodes
            .Select((code, index) => (code, date: monday.AddDays(index)))
            .ToDictionary(x => x.code, x => x.date);

        var grid = new List<Dictionary<string, object?>>(timeSlots.Count);
        foreach (var slot in timeSlots)
        {
            var row = new Dictionary<string, object?>
            {
                ["timeSlot"] = slot
            };

            foreach (var day in OrderedDayCodes)
            {
                var targetDate = dayDates[day];
                row[day] = schedules
                    .Where(s => s.TimeSlot == slot && s.DayOfWeek == day && s.Class != null)
                    .Where(s => (s.Class!.StartDate == null || s.Class.StartDate <= targetDate)
                        && (s.Class.EndDate == null || s.Class.EndDate >= today))
                    .OrderBy(s => s.Class!.Name)
                    .Select(s => new
                    {
                        classId = s.ClassId,
                        className = s.Class!.Name,
                        teacherName = s.Class.Teacher?.FullName,
                        room = s.Room
                    })
                    .ToList();
            }

            grid.Add(row);
        }

        return Ok(grid);
    }

    [RequireScreenPermission(ScreenKeys.Tuition)]
    [HttpGet("{id:int}/tuition-matrix")]
    public async Task<IActionResult> GetTuitionMatrix(int id, CancellationToken cancellationToken)
    {
        var user = await GetCurrentUserAsync();
        if (user == null || !IsStaffUser(user))
        {
            return Forbid();
        }

        var semesterExists = await Context.Semesters
            .AsNoTracking()
            .AnyAsync(s => s.Id == id, cancellationToken);
        if (!semesterExists)
        {
            return NotFound();
        }

        IReadOnlyList<int>? teacherScopedClassIds = null;
        if (user.Role == UserRoles.Teacher)
        {
            teacherScopedClassIds = await ScopeClassesForTeacher(Context.Classes.AsNoTracking(), user)
                .Select(c => c.Id)
                .ToListAsync(cancellationToken);
        }

        var matrix = await SemesterMatrixService.BuildTuitionMatrixAsync(
            Context,
            id,
            teacherScopedClassIds,
            cancellationToken);

        return Ok(matrix);
    }

    private async Task<List<ClassSchedule>> LoadScopedSchedulesAsync(
        int semesterId,
        User user,
        CancellationToken cancellationToken)
    {
        var query = Context.ClassSchedules
            .AsNoTracking()
            .Include(cs => cs.Class)
                .ThenInclude(c => c!.Teacher)
            .Where(cs => cs.Class != null && cs.Class.SemesterId == semesterId);

        if (user.Role == UserRoles.Teacher)
        {
            var accessibleClassIds = await ScopeClassesForTeacher(Context.Classes.AsNoTracking(), user)
                .Select(c => c.Id)
                .ToListAsync(cancellationToken);

            query = query.Where(cs => accessibleClassIds.Contains(cs.ClassId));
        }
        else if (user.Role is UserRoles.Student or UserRoles.Parent)
        {
            var studentIds = user.AssociatedStudents.Select(s => s.Id).ToHashSet();
            if (user.StudentId.HasValue)
            {
                studentIds.Add(user.StudentId.Value);
            }

            var enrolledClassIds = await Context.StudentClasses
                .AsNoTracking()
                .Where(sc => studentIds.Contains(sc.StudentId))
                .Select(sc => sc.ClassId)
                .Distinct()
                .ToListAsync(cancellationToken);

            query = query.Where(cs => enrolledClassIds.Contains(cs.ClassId));
        }

        return await query.ToListAsync(cancellationToken);
    }

    private static int GetTimeSlotSortValue(string timeSlot)
    {
        var parts = timeSlot.Split('-', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries);
        if (parts.Length == 0)
        {
            return int.MaxValue;
        }

        var normalized = parts[0].Replace("h", ":", StringComparison.OrdinalIgnoreCase);
        if (normalized.EndsWith(':'))
        {
            normalized += "00";
        }

        return TimeOnly.TryParse(normalized, out var start)
            ? start.Hour * 60 + start.Minute
            : int.MaxValue;
    }
}
