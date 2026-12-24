using Microsoft.EntityFrameworkCore;
using QLStudy.Domain.Constants;
using QLStudy.Domain.Entities;
using QLStudy.Infrastructure.Data;
using QLStudy.Service.Api.Services.Attendances;

namespace QLStudy.Service.Api.Services.Reports;

public static class SessionAuditReportBuilder
{
    private const string UnassignedTeacherName = "Chưa phân công GV";
    private const int MaxReturnedMissedItems = 120;
    private const int MaxScanDays = 400;

    public sealed record MissedSessionAuditInput(
        ScopedReportScope Scope,
        IReadOnlyList<StudentClass> StudentClasses,
        IReadOnlyDictionary<(int StudentId, int ClassId), List<StudentClassEnrollment>> EnrollmentLookup,
        IReadOnlyList<Attendance> Attendances,
        IReadOnlyDictionary<int, string> TeacherNames);

    public sealed record MissedSessionItemDto(
        int ClassId,
        string ClassName,
        int TeacherId,
        string TeacherName,
        string Date,
        string DayCode,
        string DayLabel,
        string TimeSlots);

    public static object BuildMissedSessions(MissedSessionAuditInput input)
    {
        var (startDate, endDateInclusive) = ResolvePastScanWindow(input.Scope);
        if (endDateInclusive < startDate || input.Scope.Classes.Count == 0)
        {
            return BuildEmptyMissedSessions();
        }

        var recordedClassDates = input.Attendances
            .Select(a => (a.ClassId, DateOnly.FromDateTime(a.Date)))
            .ToHashSet();

        var classesWithStudents = ResolveActiveMonthsByClass(
            input.Scope.Classes,
            input.StudentClasses,
            input.EnrollmentLookup,
            startDate,
            endDateInclusive);

        int totalScheduled = 0;
        int completedScheduled = 0;
        var missedList = new List<MissedSessionItemDto>();

        var scanStart = ClampScanStart(startDate, endDateInclusive);
        for (var day = endDateInclusive; day >= scanStart; day = day.AddDays(-1))
        {
            ScanSingleDate(
                day,
                input,
                classesWithStudents,
                recordedClassDates,
                missedList,
                ref totalScheduled,
                ref completedScheduled);
        }

        var missedCount = totalScheduled - completedScheduled;
        var completionRate = totalScheduled > 0
            ? Math.Round((decimal)completedScheduled / totalScheduled * 100m, 1)
            : 100m;

        return new
        {
            summary = new
            {
                totalScheduledPastSessions = totalScheduled,
                completedScheduledSessions = completedScheduled,
                missedCount,
                completionRate
            },
            items = missedList.Take(MaxReturnedMissedItems).ToList()
        };
    }

    public static async Task<object> BuildTeacherSessionLogAsync(
        QLStudyDbContext context,
        ScopedReportScope scope)
    {
        if (scope.ClassIds.Count == 0)
        {
            return new
            {
                taughtSessions = 0,
                offSessions = 0,
                missedCount = 0,
                recordedSessions = Array.Empty<object>(),
                missedSessions = Array.Empty<object>()
            };
        }

        var teacherNames = await LoadTeacherNamesAsync(context);
        var studentClasses = await context.StudentClasses
            .AsNoTracking()
            .Include(sc => sc.Student)
            .Include(sc => sc.Class)
            .Where(sc => scope.ClassIds.Contains(sc.ClassId))
            .ToListAsync();

        var enrollments = await context.StudentClassEnrollments
            .AsNoTracking()
            .Where(e => scope.ClassIds.Contains(e.ClassId))
            .OrderBy(e => e.Id)
            .ToListAsync();

        var attendances = await context.Attendances
            .AsNoTracking()
            .Where(a => scope.ClassIds.Contains(a.ClassId) &&
                        a.Date >= scope.DateRangeStartUtc &&
                        a.Date < scope.DateRangeEndExclusiveUtc)
            .ToListAsync();

        var enrollmentLookup = enrollments
            .GroupBy(e => (e.StudentId, e.ClassId))
            .ToDictionary(g => g.Key, g => g.ToList());

        var recorded = BuildRecordedSessionRows(scope.Classes, attendances, teacherNames);
        var taughtSessions = recorded.Count(r => r.SessionType == "Normal");
        var offSessions = recorded.Count - taughtSessions;

        var missedPayload = BuildMissedSessions(new MissedSessionAuditInput(
            scope,
            studentClasses,
            enrollmentLookup,
            attendances,
            teacherNames));

        return new
        {
            taughtSessions,
            offSessions,
            recordedSessions = recorded,
            missedAudit = missedPayload
        };
    }

    public static async Task<Dictionary<int, string>> LoadTeacherNamesAsync(QLStudyDbContext context) =>
        await context.Users
            .AsNoTracking()
            .Where(u => u.Role == UserRoles.Teacher || u.Role == UserRoles.Manager)
            .Select(u => new { u.Id, u.FullName })
            .ToDictionaryAsync(u => u.Id, u => u.FullName);

    public static object BuildEmptyMissedSessions() =>
        new
        {
            summary = new
            {
                totalScheduledPastSessions = 0,
                completedScheduledSessions = 0,
                missedCount = 0,
                completionRate = 100m
            },
            items = Array.Empty<object>()
        };

    private sealed record RecordedSessionRowDto(
        string Date,
        string DayLabel,
        int ClassId,
        string ClassName,
        string TeacherName,
        string TimeSlots,
        string SessionType,
        int PresentCount,
        int LateCount,
        int AbsentCount,
        string NoteSummary);

    private static List<RecordedSessionRowDto> BuildRecordedSessionRows(
        IReadOnlyList<Class> classes,
        IReadOnlyList<Attendance> attendances,
        IReadOnlyDictionary<int, string> teacherNames)
    {
        var classById = classes.ToDictionary(c => c.Id);

        return attendances
            .GroupBy(a => (a.ClassId, Day: DateOnly.FromDateTime(a.Date)))
            .OrderByDescending(g => g.Key.Day)
            .ThenBy(g => classById.TryGetValue(g.Key.ClassId, out var c) ? c.Name : string.Empty)
            .Select(group => MapRecordedGroup(group.Key.ClassId, group.Key.Day, group.ToList(), classById, teacherNames))
            .ToList();
    }

    private static RecordedSessionRowDto MapRecordedGroup(
        int classId,
        DateOnly day,
        IReadOnlyList<Attendance> records,
        IReadOnlyDictionary<int, Class> classById,
        IReadOnlyDictionary<int, string> teacherNames)
    {
        classById.TryGetValue(classId, out var cls);
        var (dayCode, dayLabel) = AttendanceRosterResolver.ResolveDayCodeAndLabel(day.DayOfWeek);
        var slots = cls == null
            ? string.Empty
            : string.Join(", ", cls.Schedules.Where(s => s.DayOfWeek == dayCode).Select(s => s.TimeSlot));

        var teacherId = cls?.TeacherId ?? 0;
        var teacherName = teacherId > 0 && teacherNames.TryGetValue(teacherId, out var tName)
            ? tName
            : UnassignedTeacherName;

        var sessionType = ResolveRecordedSessionType(records);
        var notes = records
            .Where(r => !string.IsNullOrWhiteSpace(r.Note))
            .Select(r => r.Note.Trim())
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .Take(2);

        return new RecordedSessionRowDto(
            day.ToString(AuthConstants.IsoDateFormat),
            dayLabel,
            classId,
            cls?.Name ?? $"Lớp #{classId}",
            teacherName,
            slots,
            sessionType,
            records.Count(r => r.Status == AttendanceStatuses.Present),
            records.Count(r => r.Status == AttendanceStatuses.Late),
            records.Count(r => r.Status == AttendanceStatuses.Absent),
            string.Join("; ", notes));
    }

    private static string ResolveRecordedSessionType(IReadOnlyList<Attendance> records)
    {
        if (records.All(r => r.Status == AttendanceStatuses.Holiday))
        {
            return AttendanceStatuses.Holiday;
        }

        if (records.All(r => r.Status == AttendanceStatuses.ClassOff))
        {
            return AttendanceStatuses.ClassOff;
        }

        return "Normal";
    }

    private static void ScanSingleDate(
        DateOnly day,
        MissedSessionAuditInput input,
        IReadOnlyDictionary<int, HashSet<DateOnly>> activeMonthsByClass,
        IReadOnlySet<(int ClassId, DateOnly Day)> recordedClassDates,
        ICollection<MissedSessionItemDto> missedList,
        ref int totalScheduled,
        ref int completedScheduled)
    {
        var (dayCode, dayLabel) = AttendanceRosterResolver.ResolveDayCodeAndLabel(day.DayOfWeek);
        var monthStart = new DateOnly(day.Year, day.Month, 1);

        foreach (var cls in input.Scope.Classes)
        {
            if (cls.Schedules.Count == 0 || !AttendanceRosterResolver.IsClassScheduledOnDate(cls, day, dayCode))
            {
                continue;
            }

            if (!activeMonthsByClass.TryGetValue(cls.Id, out var activeMonths) || !activeMonths.Contains(monthStart))
            {
                continue;
            }

            totalScheduled++;
            if (recordedClassDates.Contains((cls.Id, day)))
            {
                completedScheduled++;
                continue;
            }

            var teacherId = cls.TeacherId ?? 0;
            var teacherName = teacherId > 0 && input.TeacherNames.TryGetValue(teacherId, out var found)
                ? found
                : UnassignedTeacherName;

            var slots = string.Join(
                ", ",
                cls.Schedules.Where(s => s.DayOfWeek == dayCode).Select(s => s.TimeSlot));

            missedList.Add(new MissedSessionItemDto(
                cls.Id,
                cls.Name,
                teacherId,
                teacherName,
                day.ToString(AuthConstants.IsoDateFormat),
                dayCode,
                dayLabel,
                slots));
        }
    }

    private static Dictionary<int, HashSet<DateOnly>> ResolveActiveMonthsByClass(
        IReadOnlyList<Class> classes,
        IReadOnlyList<StudentClass> studentClasses,
        IReadOnlyDictionary<(int StudentId, int ClassId), List<StudentClassEnrollment>> enrollmentLookup,
        DateOnly startDate,
        DateOnly endDate)
    {
        var months = new List<DateOnly>();
        var cursor = new DateOnly(startDate.Year, startDate.Month, 1);
        var endMonth = new DateOnly(endDate.Year, endDate.Month, 1);
        while (cursor <= endMonth)
        {
            months.Add(cursor);
            cursor = cursor.AddMonths(1);
        }

        var rowsByClass = studentClasses
            .Where(sc => sc.Student != null)
            .GroupBy(sc => sc.ClassId)
            .ToDictionary(g => g.Key, g => g.ToList());

        var result = new Dictionary<int, HashSet<DateOnly>>();
        foreach (var cls in classes)
        {
            if (!rowsByClass.TryGetValue(cls.Id, out var rows) || rows.Count == 0)
            {
                continue;
            }

            var activeSet = months
                .Where(m => HasAnyActiveStudentInMonth(cls, rows, enrollmentLookup, m))
                .ToHashSet();

            if (activeSet.Count > 0)
            {
                result[cls.Id] = activeSet;
            }
        }

        return result;
    }

    private static bool HasAnyActiveStudentInMonth(
        Class cls,
        IReadOnlyList<StudentClass> classStudents,
        IReadOnlyDictionary<(int StudentId, int ClassId), List<StudentClassEnrollment>> enrollmentLookup,
        DateOnly monthStart)
    {
        foreach (var sc in classStudents)
        {
            var enrollments = enrollmentLookup.TryGetValue((sc.StudentId, sc.ClassId), out var list) ? list : [];
            var fallback = string.IsNullOrWhiteSpace(sc.StartMonth) ? sc.Student!.StartMonth : sc.StartMonth;

            if (ReportDataContextLoader.IsStudentActiveInMonth(
                    monthStart,
                    cls.StartDate,
                    cls.EndDate,
                    enrollments,
                    fallback))
            {
                return true;
            }
        }

        return false;
    }

    private static (DateOnly Start, DateOnly EndInclusive) ResolvePastScanWindow(ScopedReportScope scope)
    {
        var todayVn = DateOnly.FromDateTime(DateTime.UtcNow.AddHours(7));
        var yesterdayVn = todayVn.AddDays(-1);
        var windowStart = DateOnly.FromDateTime(scope.DateRangeStartUtc);
        var windowEnd = DateOnly.FromDateTime(scope.DateRangeEndExclusiveUtc).AddDays(-1);
        var cappedEnd = windowEnd < yesterdayVn ? windowEnd : yesterdayVn;
        return (windowStart, cappedEnd);
    }

    private static DateOnly ClampScanStart(DateOnly startDate, DateOnly endDate)
    {
        var earliestAllowed = endDate.AddDays(-MaxScanDays);
        return startDate < earliestAllowed ? earliestAllowed : startDate;
    }
}
