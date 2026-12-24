using Microsoft.EntityFrameworkCore;
using QLStudy.Domain.Constants;
using QLStudy.Domain.Entities;
using QLStudy.Domain.Services;
using QLStudy.Infrastructure.Data;

namespace QLStudy.Service.Api.Services.Reports;

public sealed class ReportQueryFilter
{
    public int SemesterId { get; set; }
    public int? FromPeriodId { get; set; }
    public int? ToPeriodId { get; set; }
    public int? ClassId { get; set; }
    public int? TeacherId { get; set; }
    public int? SubjectId { get; set; }
}

public sealed class StudentReportCardQuery
{
    public int SemesterId { get; set; }
    public int StudentId { get; set; }
    public int? ClassId { get; set; }
    public int? FromPeriodId { get; set; }
    public int? ToPeriodId { get; set; }
}

public sealed record ScopedReportScope(
    int SemesterId,
    User CurrentUser,
    IReadOnlyList<Class> Classes,
    IReadOnlyList<int> ClassIds,
    IReadOnlyList<TuitionPeriod> AllPeriods,
    IReadOnlyList<TuitionPeriod> SelectedPeriods,
    DateTime DateRangeStartUtc,
    DateTime DateRangeEndExclusiveUtc)
{
    public bool CanViewFinancials => CurrentUser.Role == UserRoles.Manager;
}

public static class ReportDataContextLoader
{
    public static async Task<ScopedReportScope?> LoadScopeAsync(
        QLStudyDbContext context,
        User currentUser,
        IQueryable<Class> scopedClassesQuery,
        ReportQueryFilter filter)
    {
        var semesterExists = await context.Semesters
            .AsNoTracking()
            .AnyAsync(s => s.Id == filter.SemesterId);

        if (!semesterExists)
        {
            return null;
        }

        var filteredClassesQuery = ApplyClassDimensionFilters(scopedClassesQuery, currentUser, filter);
        var classes = await filteredClassesQuery
            .AsNoTracking()
            .Include(c => c.Schedules)
            .Where(c => c.SemesterId == filter.SemesterId)
            .OrderBy(c => c.Name)
            .ToListAsync();

        var allPeriods = await context.TuitionPeriods
            .AsNoTracking()
            .Where(p => p.SemesterId == filter.SemesterId)
            .OrderBy(p => p.DisplayOrder)
            .ToListAsync();

        var selectedPeriods = FilterPeriodsInRange(allPeriods, filter.FromPeriodId, filter.ToPeriodId);
        var (startUtc, endExclusiveUtc) = ResolveUtcDateWindow(selectedPeriods);

        return new ScopedReportScope(
            filter.SemesterId,
            currentUser,
            classes,
            classes.Select(c => c.Id).ToList(),
            allPeriods,
            selectedPeriods,
            startUtc,
            endExclusiveUtc);
    }

    private static IQueryable<Class> ApplyClassDimensionFilters(
        IQueryable<Class> query,
        User currentUser,
        ReportQueryFilter filter)
    {
        if (filter.ClassId.HasValue && filter.ClassId.Value > 0)
        {
            query = query.Where(c => c.Id == filter.ClassId.Value);
        }

        if (filter.SubjectId.HasValue && filter.SubjectId.Value > 0)
        {
            query = query.Where(c => c.SubjectId == filter.SubjectId.Value);
        }

        if (currentUser.Role == UserRoles.Manager && filter.TeacherId.HasValue)
        {
            query = filter.TeacherId.Value == 0
                ? query.Where(c => c.TeacherId == null)
                : query.Where(c => c.TeacherId == filter.TeacherId.Value);
        }

        return query;
    }

    public static bool IsStudentActiveInPeriod(
        TuitionPeriod period,
        DateOnly? classStartDate,
        DateOnly? classEndDate,
        IReadOnlyList<StudentClassEnrollment> enrollments,
        string fallbackStartMonth)
    {
        if (!AcademicMonthHelper.TryParsePeriodStart(period.MonthName, out var targetDate))
        {
            return true;
        }

        return IsStudentActiveInMonth(
            targetDate,
            classStartDate,
            classEndDate,
            enrollments,
            fallbackStartMonth);
    }

    public static bool IsStudentActiveInMonth(
        DateOnly targetMonthStart,
        DateOnly? classStartDate,
        DateOnly? classEndDate,
        IReadOnlyList<StudentClassEnrollment> enrollments,
        string fallbackStartMonth)
    {
        if (enrollments.Count == 0)
        {
            var start = AcademicMonthHelper.ResolveMonthForClassRange(
                fallbackStartMonth,
                classStartDate,
                classEndDate);
            return start == null || targetMonthStart >= start.Value;
        }

        foreach (var enrollment in enrollments)
        {
            if (IsDateWithinEnrollment(targetMonthStart, enrollment, classStartDate, classEndDate))
            {
                return true;
            }
        }

        return false;
    }

    public static IReadOnlyList<TuitionPeriod> ResolveDuePeriodsForAging(
        IReadOnlyList<TuitionPeriod> selectedPeriods,
        bool hasExplicitFilter)
    {
        if (selectedPeriods.Count == 0)
        {
            return [];
        }

        var now = DateTime.UtcNow.AddHours(7);
        var currentMonthStart = new DateOnly(now.Year, now.Month, 1);

        var dueUpToToday = selectedPeriods
            .Where(p =>
                !AcademicMonthHelper.TryParsePeriodStart(p.MonthName, out var start) ||
                start <= currentMonthStart)
            .ToList();

        if (dueUpToToday.Count > 0)
        {
            return dueUpToToday;
        }

        return hasExplicitFilter ? selectedPeriods : [selectedPeriods[0]];
    }

    private static bool IsDateWithinEnrollment(
        DateOnly targetDate,
        StudentClassEnrollment enrollment,
        DateOnly? classStartDate,
        DateOnly? classEndDate)
    {
        var start = AcademicMonthHelper.ResolveMonthForClassRange(
            enrollment.StartMonth,
            classStartDate,
            classEndDate);

        if (start == null || targetDate < start.Value)
        {
            return false;
        }

        if (string.IsNullOrWhiteSpace(enrollment.EndMonth))
        {
            return true;
        }

        var end = AcademicMonthHelper.ResolveMonthForClassRange(
            enrollment.EndMonth,
            classStartDate,
            classEndDate);

        return end == null || targetDate <= end.Value;
    }

    private static List<TuitionPeriod> FilterPeriodsInRange(
        IReadOnlyList<TuitionPeriod> allPeriods,
        int? fromPeriodId,
        int? toPeriodId)
    {
        if (allPeriods.Count == 0)
        {
            return [];
        }

        var fromOrder = fromPeriodId.HasValue
            ? allPeriods.FirstOrDefault(p => p.Id == fromPeriodId.Value)?.DisplayOrder
            : null;

        var toOrder = toPeriodId.HasValue
            ? allPeriods.FirstOrDefault(p => p.Id == toPeriodId.Value)?.DisplayOrder
            : null;

        if (fromOrder.HasValue && toOrder.HasValue && fromOrder.Value > toOrder.Value)
        {
            (fromOrder, toOrder) = (toOrder, fromOrder);
        }

        return allPeriods
            .Where(p => (!fromOrder.HasValue || p.DisplayOrder >= fromOrder.Value) &&
                        (!toOrder.HasValue || p.DisplayOrder <= toOrder.Value))
            .OrderBy(p => p.DisplayOrder)
            .ToList();
    }

    private static (DateTime StartUtc, DateTime EndExclusiveUtc) ResolveUtcDateWindow(
        IReadOnlyList<TuitionPeriod> selectedPeriods)
    {
        DateOnly? minMonth = null;
        DateOnly? maxMonth = null;

        foreach (var period in selectedPeriods)
        {
            if (!AcademicMonthHelper.TryParsePeriodStart(period.MonthName, out var parsed))
            {
                continue;
            }

            if (minMonth == null || parsed < minMonth.Value)
            {
                minMonth = parsed;
            }

            if (maxMonth == null || parsed > maxMonth.Value)
            {
                maxMonth = parsed;
            }
        }

        if (minMonth == null || maxMonth == null)
        {
            var currentYear = DateTime.UtcNow.Year;
            return (
                new DateTime(currentYear - 1, 1, 1, 0, 0, 0, DateTimeKind.Utc),
                new DateTime(currentYear + 2, 1, 1, 0, 0, 0, DateTimeKind.Utc));
        }

        var start = new DateTime(minMonth.Value.Year, minMonth.Value.Month, 1, 0, 0, 0, DateTimeKind.Utc);
        var nextMonth = maxMonth.Value.AddMonths(1);
        var endExclusive = new DateTime(nextMonth.Year, nextMonth.Month, 1, 0, 0, 0, DateTimeKind.Utc);
        return (start, endExclusive);
    }
}
