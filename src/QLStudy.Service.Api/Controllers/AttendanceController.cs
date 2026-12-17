using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using QLStudy.Domain.Constants;
using QLStudy.Domain.Services;
using QLStudy.Infrastructure.Data;
using QLStudy.Service.Api.Authentication;
using QLStudy.Service.Api.Services.Attendances;

namespace QLStudy.API.Controllers;

[ApiController]
[Route("api/[controller]")]
[Authorize]
[RequireScreenPermission(ScreenKeys.Attendance)]
public class AttendanceController : BaseApiController
{
    private const string InvalidDateMessage = "Định dạng ngày không hợp lệ. Vui lòng sử dụng yyyy-MM-dd.";

    public AttendanceController(QLStudyDbContext context)
        : base(context)
    {
    }

    [HttpGet("daily-overview")]
    public async Task<ActionResult<DailyAttendanceOverviewResponse>> GetDailyOverview(
        [FromQuery] int semesterId,
        [FromQuery] string date,
        CancellationToken cancellationToken)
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

        if (!TryParseUtcDate(date, out var parsedDate))
        {
            return BadRequest(new { message = InvalidDateMessage });
        }

        var semesterExists = await Context.Semesters.AnyAsync(s => s.Id == semesterId, cancellationToken);
        if (!semesterExists)
        {
            return NotFound(new { message = "Học kỳ không tồn tại." });
        }

        var scopedQuery = user.Role == UserRoles.Teacher
            ? ScopeClassesForTeacher(Context.Classes, user)
            : Context.Classes.AsQueryable();

        var overview = await AttendanceWorkflowService.BuildDailyOverviewAsync(
            Context,
            scopedQuery,
            semesterId,
            parsedDate,
            cancellationToken);

        return Ok(overview);
    }

    [HttpGet]
    public async Task<ActionResult<IEnumerable<AttendanceItemResponse>>> GetAttendance(
        [FromQuery] int classId,
        [FromQuery] string date,
        CancellationToken cancellationToken)
    {
        var user = await GetCurrentUserAsync();
        if (user == null)
        {
            return Unauthorized();
        }

        if (!await CanStaffAccessClassAsync(user, classId))
        {
            return ForbiddenMessage("Bạn không có quyền truy cập lớp học này.");
        }

        if (!TryParseUtcDate(date, out var parsedDate))
        {
            return BadRequest(new { message = InvalidDateMessage });
        }

        var records = await AttendanceWorkflowService.GetClassAttendanceAsync(
            Context,
            classId,
            parsedDate,
            cancellationToken);

        return Ok(records);
    }

    [HttpPost]
    public async Task<IActionResult> SaveAttendance(
        [FromQuery] int classId,
        [FromQuery] string date,
        [FromBody] List<SaveAttendanceItemRequest> dtos,
        CancellationToken cancellationToken)
    {
        var user = await GetCurrentUserAsync();
        if (user == null)
        {
            return Unauthorized();
        }

        if (!await CanStaffAccessClassAsync(user, classId))
        {
            return ForbiddenMessage("Bạn không có quyền điểm danh lớp học này.");
        }

        if (!TryParseUtcDate(date, out var parsedDate))
        {
            return BadRequest(new { message = InvalidDateMessage });
        }

        var result = await AttendanceWorkflowService.SaveClassAttendanceAsync(
            Context,
            classId,
            parsedDate,
            dtos,
            cancellationToken);

        if (!result.IsSuccess)
        {
            return ForbiddenMessage(result.Message);
        }

        return Ok(new
        {
            message = result.Message,
            savedCount = result.SavedCount,
            penaltiesSyncedCount = result.PenaltiesSyncedCount
        });
    }

    [HttpPost("quick-complete")]
    public async Task<IActionResult> QuickComplete(
        [FromBody] QuickCompleteAttendanceRequest request,
        CancellationToken cancellationToken)
    {
        var user = await GetCurrentUserAsync();
        if (user == null)
        {
            return Unauthorized();
        }

        if (!await CanStaffAccessClassAsync(user, request.ClassId))
        {
            return ForbiddenMessage("Bạn không có quyền điểm danh lớp học này.");
        }

        if (!TryParseUtcDate(request.Date, out var parsedDate))
        {
            return BadRequest(new { message = InvalidDateMessage });
        }

        var result = await AttendanceWorkflowService.QuickCompleteClassAsync(
            Context,
            request.ClassId,
            parsedDate,
            cancellationToken);

        if (!result.IsSuccess)
        {
            return BadRequest(new { message = result.Message });
        }

        return Ok(new
        {
            message = $"Đã chốt đủ sĩ số ({result.SavedCount} học sinh).",
            savedCount = result.SavedCount
        });
    }

    [HttpPost("bulk-session-status")]
    public async Task<IActionResult> BulkApplySessionStatus(
        [FromBody] BulkSessionStatusRequest request,
        CancellationToken cancellationToken)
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

        if (!TryParseUtcDate(request.Date, out var parsedDate))
        {
            return BadRequest(new { message = InvalidDateMessage });
        }

        var result = await AttendanceWorkflowService.ApplyBulkSessionStatusAsync(
            Context,
            request,
            parsedDate,
            cancellationToken);

        if (!result.IsSuccess)
        {
            return BadRequest(new { message = result.Message });
        }

        return Ok(new
        {
            message = result.Message,
            updatedClasses = result.UpdatedClasses,
            updatedRecords = result.UpdatedRecords
        });
    }

    [HttpGet("history")]
    public async Task<IActionResult> GetHistory([FromQuery] int classId, CancellationToken cancellationToken)
    {
        var user = await GetCurrentUserAsync();
        if (user == null)
        {
            return Unauthorized();
        }

        if (!await CanStaffAccessClassAsync(user, classId))
        {
            return ForbiddenMessage("Bạn không có quyền xem lịch sử điểm danh lớp học này.");
        }

        // Group directly in SQL instead of loading every student row across the entire semester into RAM
        var groupedByDate = await Context.Attendances
            .AsNoTracking()
            .Where(a => a.ClassId == classId)
            .GroupBy(a => a.Date)
            .Select(g => new
            {
                Date = g.Key,
                Total = g.Count(),
                HolidayCount = g.Count(x => x.Status == AttendanceStatuses.Holiday),
                ClassOffCount = g.Count(x => x.Status == AttendanceStatuses.ClassOff)
            })
            .ToListAsync(cancellationToken);

        var result = groupedByDate
            .GroupBy(g => g.Date.Date)
            .Select(day =>
            {
                var total = day.Sum(x => x.Total);
                var holidays = day.Sum(x => x.HolidayCount);
                var classOffs = day.Sum(x => x.ClassOffCount);

                var status = total > 0 && holidays == total
                    ? AttendanceStatuses.Holiday
                    : total > 0 && classOffs == total
                        ? AttendanceStatuses.ClassOff
                        : "Normal";

                return new
                {
                    date = day.Key.ToString(AuthConstants.IsoDateFormat),
                    status
                };
            })
            .OrderByDescending(x => x.date)
            .ToList();

        return Ok(result);
    }

    [HttpDelete]
    public async Task<IActionResult> DeleteAttendance(
        [FromQuery] int classId,
        [FromQuery] string date,
        CancellationToken cancellationToken)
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

        if (!TryParseUtcDate(date, out var parsedDate))
        {
            return BadRequest(new { message = InvalidDateMessage });
        }

        var nextDate = parsedDate.AddDays(1);
        var records = await Context.Attendances
            .Where(a => a.ClassId == classId && a.Date >= parsedDate && a.Date < nextDate)
            .ToListAsync(cancellationToken);

        if (records.Count == 0)
        {
            return NotFound();
        }

        Context.Attendances.RemoveRange(records);
        await Context.SaveChangesAsync(cancellationToken);

        return NoContent();
    }

    private static bool TryParseUtcDate(string? date, out DateTime parsedDate)
    {
        if (AcademicMonthHelper.TryParseIsoDate(date, out parsedDate))
        {
            return true;
        }

        if (!string.IsNullOrWhiteSpace(date) && DateTime.TryParse(date, out var fallback))
        {
            parsedDate = DateTime.SpecifyKind(fallback.Date, DateTimeKind.Utc);
            return true;
        }

        parsedDate = default;
        return false;
    }
}
