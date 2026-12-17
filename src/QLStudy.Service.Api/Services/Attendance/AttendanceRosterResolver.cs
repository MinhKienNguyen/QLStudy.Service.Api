using Microsoft.EntityFrameworkCore;
using QLStudy.Domain.Constants;
using QLStudy.Domain.Entities;
using QLStudy.Domain.Services;
using QLStudy.Infrastructure.Data;

namespace QLStudy.Service.Api.Services.Attendances;

internal sealed record ClassRosterContext(
    IReadOnlyList<StudentClass> StudentClasses,
    IReadOnlyDictionary<(int StudentId, int ClassId), List<StudentClassEnrollment>> EnrollmentLookup,
    DateTime TargetDateUtc);

internal static class AttendanceRosterResolver
{
    public static async Task<ClassRosterContext> LoadRosterContextAsync(
        QLStudyDbContext context,
        IReadOnlyList<int> classIds,
        DateTime targetDateUtc,
        CancellationToken cancellationToken)
    {
        if (classIds.Count == 0)
        {
            return new ClassRosterContext(
                [],
                new Dictionary<(int, int), List<StudentClassEnrollment>>(),
                targetDateUtc);
        }

        var studentClasses = await context.StudentClasses
            .AsNoTracking()
            .Include(sc => sc.Student)
            .Include(sc => sc.Class)
            .Where(sc => classIds.Contains(sc.ClassId) && sc.Student != null && sc.Class != null)
            .ToListAsync(cancellationToken);

        var enrollments = await context.StudentClassEnrollments
            .AsNoTracking()
            .Where(e => classIds.Contains(e.ClassId))
            .OrderBy(e => e.Id)
            .ToListAsync(cancellationToken);

        var lookup = enrollments
            .GroupBy(e => (e.StudentId, e.ClassId))
            .ToDictionary(g => g.Key, g => g.ToList());

        return new ClassRosterContext(studentClasses, lookup, targetDateUtc);
    }

    public static List<Student> ResolveActiveStudentsForClass(int classId, ClassRosterContext ctx)
    {
        var result = new List<Student>();
        var seen = new HashSet<int>();

        foreach (var sc in ctx.StudentClasses.Where(x => x.ClassId == classId))
        {
            if (!seen.Add(sc.StudentId))
            {
                continue;
            }

            if (IsStudentActiveOnDate(sc, ctx.EnrollmentLookup, ctx.TargetDateUtc))
            {
                result.Add(sc.Student!);
            }
        }

        return result;
    }

    public static bool IsClassScheduledOnDate(Class cls, DateOnly targetDate, string dayCode)
    {
        if (cls.StartDate.HasValue && cls.StartDate.Value > targetDate)
        {
            return false;
        }

        if (cls.EndDate.HasValue && cls.EndDate.Value < targetDate)
        {
            return false;
        }

        return cls.Schedules.Any(s => s.DayOfWeek == dayCode);
    }

    public static (string DayCode, string DayLabel) ResolveDayCodeAndLabel(DayOfWeek dayOfWeek) =>
        dayOfWeek switch
        {
            DayOfWeek.Monday => ("T2", "Thứ 2"),
            DayOfWeek.Tuesday => ("T3", "Thứ 3"),
            DayOfWeek.Wednesday => ("T4", "Thứ 4"),
            DayOfWeek.Thursday => ("T5", "Thứ 5"),
            DayOfWeek.Friday => ("T6", "Thứ 6"),
            DayOfWeek.Saturday => ("T7", "Thứ 7"),
            _ => ("CN", "Chủ Nhật")
        };

    public static int GetEarliestSlotMinutes(IReadOnlyList<string> slots) =>
        slots.Count == 0 ? int.MaxValue : slots.Min(ParseSlotStartMinutes);

    public static int ParseSlotStartMinutes(string timeSlot)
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

    private static bool IsStudentActiveOnDate(
        StudentClass sc,
        IReadOnlyDictionary<(int StudentId, int ClassId), List<StudentClassEnrollment>> enrollmentLookup,
        DateTime targetDateUtc)
    {
        var cls = sc.Class!;
        var targetMonth = new DateOnly(targetDateUtc.Year, targetDateUtc.Month, 1);

        if (cls.EndDate.HasValue &&
            targetMonth > new DateOnly(cls.EndDate.Value.Year, cls.EndDate.Value.Month, 1))
        {
            return false;
        }

        if (!enrollmentLookup.TryGetValue((sc.StudentId, sc.ClassId), out var list) || list.Count == 0)
        {
            var fallbackRaw = string.IsNullOrWhiteSpace(sc.StartMonth) ? sc.Student!.StartMonth : sc.StartMonth;
            var fallbackStart = AcademicMonthHelper.ResolveMonthForClassRange(
                fallbackRaw,
                cls.StartDate,
                cls.EndDate);
            return fallbackStart == null || targetMonth >= fallbackStart.Value;
        }

        return list.Any(e =>
            e.Status == EntityStatuses.Active &&
            IsMonthWithinEnrollment(e, targetMonth, cls.StartDate, cls.EndDate));
    }

    private static bool IsMonthWithinEnrollment(
        StudentClassEnrollment enrollment,
        DateOnly targetMonth,
        DateOnly? classStartDate,
        DateOnly? classEndDate)
    {
        var start = AcademicMonthHelper.ResolveMonthForClassRange(
            enrollment.StartMonth,
            classStartDate,
            classEndDate);

        if (start == null || targetMonth < start.Value)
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

        return end == null || targetMonth <= end.Value;
    }
}
