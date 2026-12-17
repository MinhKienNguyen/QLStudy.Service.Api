using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using QLStudy.Domain.Constants;
using QLStudy.Domain.Entities;
using QLStudy.Domain.Services;
using QLStudy.Infrastructure.Data;

namespace QLStudy.API.Controllers;

[ApiController]
[Route("api/[controller]")]
public class SemestersController : BaseApiController
{
    private static readonly string[] OrderedDayCodes = ["T2", "T3", "T4", "T5", "T6", "T7", "CN"];

    public SemestersController(QLStudyDbContext context)
        : base(context)
    {
    }

    [HttpGet]
    public async Task<ActionResult<IEnumerable<Semester>>> GetSemesters()
    {
        var user = await GetCurrentUserAsync();
        if (user == null)
        {
            return Unauthorized();
        }

        return await Context.Semesters
            .OrderBy(s => s.Id)
            .ToListAsync();
    }

    [HttpGet("{id:int}/schedule")]
    public async Task<IActionResult> GetSchedule(int id)
    {
        var user = await GetCurrentUserAsync();
        if (user == null)
        {
            return Unauthorized();
        }

        var semesterExists = await Context.Semesters.AnyAsync(s => s.Id == id);
        if (!semesterExists)
        {
            return NotFound();
        }

        var schedules = await LoadScopedSchedulesAsync(id, user);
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
                        teacherName = s.Class.Teacher?.FullName
                    })
                    .ToList();
            }

            grid.Add(row);
        }

        return Ok(grid);
    }

    [HttpGet("{id:int}/tuition-matrix")]
    public async Task<IActionResult> GetTuitionMatrix(int id)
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

        var semester = await Context.Semesters.FirstOrDefaultAsync(s => s.Id == id);
        if (semester == null)
        {
            return NotFound();
        }

        await EnsureTuitionPeriodsForClassDateRangesAsync(id);

        var periods = await Context.TuitionPeriods
            .Where(p => p.SemesterId == id)
            .OrderBy(p => p.DisplayOrder)
            .Select(p => new PeriodDescriptor(p.Id, p.MonthName, p.DisplayOrder))
            .ToListAsync();

        var scQuery = Context.StudentClasses
            .Include(sc => sc.Student)
                .ThenInclude(s => s!.Payments)
                    .ThenInclude(p => p.TuitionPeriod)
            .Include(sc => sc.Class)
            .Where(sc => sc.Class != null && sc.Class.SemesterId == id);

        if (user.Role == UserRoles.Teacher)
        {
            var accessibleClassIds = await ScopeClassesForTeacher(Context.Classes, user)
                .Select(c => c.Id)
                .ToListAsync();

            scQuery = scQuery.Where(sc => accessibleClassIds.Contains(sc.ClassId));
        }

        var studentClasses = await scQuery
            .OrderBy(sc => sc.Class!.Name)
            .ThenBy(sc => sc.Student!.Name)
            .ToListAsync();

        var allowedClassIds = studentClasses.Select(sc => sc.ClassId).Distinct().ToList();
        var allowedStudentIds = studentClasses.Select(sc => sc.StudentId).Distinct().ToList();

        var enrollments = await Context.StudentClassEnrollments
            .Where(e => allowedClassIds.Contains(e.ClassId) && allowedStudentIds.Contains(e.StudentId))
            .ToListAsync();

        var enrollmentLookup = enrollments
            .GroupBy(e => (e.StudentId, e.ClassId))
            .ToDictionary(g => g.Key, g => g.OrderBy(e => e.CreatedAt).ToList());

        var adjustments = await Context.TuitionAdjustments
            .Include(a => a.TuitionPeriod)
            .Where(a =>
                a.TuitionPeriod != null
                && a.TuitionPeriod.SemesterId == id
                && allowedClassIds.Contains(a.ClassId)
                && allowedStudentIds.Contains(a.StudentId))
            .ToListAsync();

        var adjustmentLookup = adjustments
            .GroupBy(a => (a.StudentId, a.ClassId, a.TuitionPeriodId))
            .ToDictionary(g => g.Key, g => g.Last());

        var studentRows = studentClasses
            .Select(sc => BuildTuitionMatrixRow(sc, id, periods, enrollmentLookup, adjustmentLookup))
            .ToList();

        return Ok(new
        {
            periods = periods.Select(p => new { id = p.Id, monthName = p.MonthName, displayOrder = p.DisplayOrder }),
            students = studentRows
        });
    }

    private async Task<List<ClassSchedule>> LoadScopedSchedulesAsync(int semesterId, User user)
    {
        var query = Context.ClassSchedules
            .Include(cs => cs.Class)
                .ThenInclude(c => c!.Teacher)
            .Where(cs => cs.Class != null && cs.Class.SemesterId == semesterId);

        if (user.Role == UserRoles.Teacher)
        {
            var accessibleClassIds = await ScopeClassesForTeacher(Context.Classes, user)
                .Select(c => c.Id)
                .ToListAsync();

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
                .Where(sc => studentIds.Contains(sc.StudentId))
                .Select(sc => sc.ClassId)
                .Distinct()
                .ToListAsync();

            query = query.Where(cs => enrolledClassIds.Contains(cs.ClassId));
        }

        return await query.ToListAsync();
    }

    private static object BuildTuitionMatrixRow(
        StudentClass sc,
        int semesterId,
        IReadOnlyList<PeriodDescriptor> periods,
        IReadOnlyDictionary<(int StudentId, int ClassId), List<StudentClassEnrollment>> enrollmentLookup,
        IReadOnlyDictionary<(int StudentId, int ClassId, int PeriodId), TuitionAdjustment> adjustmentLookup)
    {
        var cls = sc.Class!;
        var student = sc.Student!;
        var startMonth = string.IsNullOrWhiteSpace(sc.StartMonth) ? student.StartMonth : sc.StartMonth;
        var classPeriodIds = AcademicMonthHelper.GetClassPeriodIds(periods, cls.StartDate, cls.EndDate);

        var rowEnrollments = enrollmentLookup.TryGetValue((sc.StudentId, sc.ClassId), out var found)
            ? found
            : [];

        var payablePeriodIds = rowEnrollments.Count > 0
            ? AcademicMonthHelper.GetPayablePeriodIdsForEnrollments(periods, cls.StartDate, cls.EndDate, rowEnrollments)
            : AcademicMonthHelper.GetPayablePeriodIds(periods, cls.StartDate, cls.EndDate, startMonth);

        var amountDueByPeriod = new Dictionary<string, decimal>(payablePeriodIds.Count);
        var rowAdjustments = new Dictionary<string, object>();

        foreach (var periodId in payablePeriodIds)
        {
            if (adjustmentLookup.TryGetValue((sc.StudentId, sc.ClassId, periodId), out var adj))
            {
                var adjustedDue = TuitionCalculationService.CalculateAdjustedTuition(
                    cls.TuitionFee,
                    adj.AdjustmentType,
                    adj.AdjustmentValue);

                amountDueByPeriod[periodId.ToString()] = adjustedDue;
                rowAdjustments[periodId.ToString()] = new
                {
                    adjustmentType = adj.AdjustmentType,
                    adjustmentValue = adj.AdjustmentValue,
                    note = adj.Note,
                    amountDue = adjustedDue
                };
            }
            else
            {
                amountDueByPeriod[periodId.ToString()] = cls.TuitionFee;
            }
        }

        var payments = student.Payments
            .Where(p => p.ClassId == sc.ClassId && p.TuitionPeriod?.SemesterId == semesterId)
            .GroupBy(p => p.TuitionPeriodId)
            .ToDictionary(
                g => g.Key.ToString(),
                g =>
                {
                    var latest = g.Last();
                    return new
                    {
                        amountPaid = latest.AmountPaid,
                        notes = string.Join("; ", g.Select(p => p.Notes).Where(n => !string.IsNullOrEmpty(n))),
                        paidAt = latest.PaidAt
                    };
                });

        var currentStatus = rowEnrollments
            .OrderByDescending(e => e.Status == EntityStatuses.Active)
            .ThenByDescending(e => e.CreatedAt)
            .FirstOrDefault()?.Status ?? EntityStatuses.Active;

        return new
        {
            studentId = sc.StudentId,
            studentName = student.Name,
            classId = sc.ClassId,
            className = cls.Name,
            classTuitionFee = cls.TuitionFee,
            startMonth,
            classPeriodIds,
            payablePeriodIds,
            enrollmentStatus = currentStatus,
            enrollments = rowEnrollments.Select(e => new { e.StartMonth, e.EndMonth, e.Status, e.Reason }).ToList(),
            amountDueByPeriod,
            adjustments = rowAdjustments,
            payments
        };
    }

    private async Task EnsureTuitionPeriodsForClassDateRangesAsync(int semesterId)
    {
        var rawRanges = await Context.Classes
            .Where(c => c.SemesterId == semesterId && c.StartDate != null && c.EndDate != null)
            .Select(c => new { Start = c.StartDate!.Value, End = c.EndDate!.Value })
            .ToListAsync();

        var validRanges = rawRanges
            .Where(r => AcademicMonthHelper.IsReasonableClassDate(r.Start)
                && AcademicMonthHelper.IsReasonableClassDate(r.End)
                && r.End >= r.Start
                && AcademicMonthHelper.MonthDistance(r.Start, r.End) <= 36)
            .ToList();

        if (validRanges.Count == 0)
        {
            return;
        }

        var baseStart = validRanges
            .Select(r => new DateOnly(r.Start.Year, r.Start.Month, 1))
            .Min();

        var monthStarts = new SortedSet<DateOnly>();
        foreach (var range in validRanges)
        {
            var cursor = new DateOnly(range.Start.Year, range.Start.Month, 1);
            var end = new DateOnly(range.End.Year, range.End.Month, 1);
            while (cursor <= end)
            {
                monthStarts.Add(cursor);
                cursor = cursor.AddMonths(1);
            }
        }

        var existing = await Context.TuitionPeriods
            .Where(p => p.SemesterId == semesterId)
            .ToListAsync();

        var changed = false;
        foreach (var period in existing)
        {
            if (AcademicMonthHelper.TryParseMonth(period.MonthName, out var legacyMonth)
                && !AcademicMonthHelper.TryParsePeriodStart(period.MonthName, out _))
            {
                var inferredDate = AcademicMonthHelper.FirstMonthOnOrAfter(baseStart, legacyMonth);
                period.MonthName = AcademicMonthHelper.FormatPeriodName(inferredDate);
                period.DisplayOrder = AcademicMonthHelper.ToPeriodOrder(inferredDate);
                changed = true;
            }
        }

        var existingNames = existing.Select(p => p.MonthName).ToHashSet(StringComparer.OrdinalIgnoreCase);
        foreach (var monthStart in monthStarts)
        {
            var monthName = AcademicMonthHelper.FormatPeriodName(monthStart);
            if (existingNames.Add(monthName))
            {
                Context.TuitionPeriods.Add(new TuitionPeriod
                {
                    SemesterId = semesterId,
                    MonthName = monthName,
                    DisplayOrder = AcademicMonthHelper.ToPeriodOrder(monthStart)
                });
                changed = true;
            }
        }

        if (changed)
        {
            await Context.SaveChangesAsync();
        }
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
