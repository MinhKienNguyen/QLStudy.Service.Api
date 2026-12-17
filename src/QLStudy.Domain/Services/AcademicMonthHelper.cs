using System.Globalization;
using QLStudy.Domain.Constants;
using QLStudy.Domain.Entities;

namespace QLStudy.Domain.Services;

public readonly record struct PeriodDescriptor(int Id, string MonthName, int DisplayOrder);

public static class AcademicMonthHelper
{
    public static bool IsReasonableClassDate(DateOnly value) =>
        value.Year >= 2000 && value.Year <= 2100;

    public static int MonthDistance(DateOnly start, DateOnly end) =>
        (end.Year - start.Year) * 12 + end.Month - start.Month;

    public static int ToPeriodOrder(DateOnly periodStart) =>
        periodStart.Year * 100 + periodStart.Month;

    public static string FormatPeriodName(DateOnly periodStart) =>
        $"T{periodStart.Month}/{periodStart.Year}";

    public static DateOnly FirstMonthOnOrAfter(DateOnly baseStart, int month)
    {
        var candidate = new DateOnly(baseStart.Year, month, 1);
        return candidate < baseStart ? candidate.AddYears(1) : candidate;
    }

    public static bool TryParseIsoDate(string? value, out DateTime parsedUtcDate)
    {
        parsedUtcDate = default;
        if (string.IsNullOrWhiteSpace(value))
        {
            return false;
        }

        if (!DateTime.TryParseExact(
                value.Trim(),
                AuthConstants.IsoDateFormat,
                CultureInfo.InvariantCulture,
                DateTimeStyles.None,
                out var date))
        {
            return false;
        }

        parsedUtcDate = DateTime.SpecifyKind(date.Date, DateTimeKind.Utc);
        return true;
    }

    public static bool TryParsePeriodStart(string? value, out DateOnly periodStart)
    {
        periodStart = default;
        if (string.IsNullOrWhiteSpace(value))
        {
            return false;
        }

        var normalized = value.Trim().ToUpperInvariant();
        if (!normalized.StartsWith('T'))
        {
            return false;
        }

        var parts = normalized[1..].Split(['/', '-'], StringSplitOptions.RemoveEmptyEntries);
        if (parts.Length != 2)
        {
            return false;
        }

        if (!int.TryParse(parts[0], out var month) || month < 1 || month > 12)
        {
            return false;
        }

        if (!int.TryParse(parts[1], out var year) || year < 1)
        {
            return false;
        }

        periodStart = new DateOnly(year, month, 1);
        return true;
    }

    public static bool TryParseMonth(string? value, out int month)
    {
        month = 0;
        if (string.IsNullOrWhiteSpace(value))
        {
            return false;
        }

        var normalized = value.Trim().ToUpperInvariant();
        if (normalized.StartsWith('T'))
        {
            normalized = normalized[1..];
        }

        var parts = normalized.Split(['/', '-'], StringSplitOptions.RemoveEmptyEntries);
        if (parts.Length == 0)
        {
            return false;
        }

        return int.TryParse(parts[0], out month) && month >= 1 && month <= 12;
    }

    public static DateOnly? ResolveMonthForClassRange(
        string? monthValue,
        DateOnly? classStartDate,
        DateOnly? classEndDate)
    {
        if (TryParsePeriodStart(monthValue, out var explicitMonth))
        {
            return explicitMonth;
        }

        if (!TryParseMonth(monthValue, out var month))
        {
            return null;
        }

        var baseStart = classStartDate == null
            ? new DateOnly(DateTime.UtcNow.Year, month, 1)
            : new DateOnly(classStartDate.Value.Year, classStartDate.Value.Month, 1);

        var candidate = FirstMonthOnOrAfter(baseStart, month);
        if (classEndDate == null)
        {
            return candidate;
        }

        var classEnd = new DateOnly(classEndDate.Value.Year, classEndDate.Value.Month, 1);
        if (candidate > classEnd && candidate.AddYears(-1) >= baseStart)
        {
            candidate = candidate.AddYears(-1);
        }

        return candidate;
    }

    public static List<int> GetPeriodIdsForDateRange(
        IReadOnlyList<PeriodDescriptor> periods,
        DateOnly start,
        DateOnly end)
    {
        if (end < start || periods.Count == 0)
        {
            return [];
        }

        var periodByDate = new Dictionary<DateOnly, int>();
        foreach (var p in periods)
        {
            if (TryParsePeriodStart(p.MonthName, out var periodStart))
            {
                periodByDate.TryAdd(periodStart, p.Id);
            }
        }

        var result = new List<int>();
        var cursor = start;
        while (cursor <= end)
        {
            if (periodByDate.TryGetValue(cursor, out var periodId))
            {
                result.Add(periodId);
            }

            cursor = cursor.AddMonths(1);
        }

        return result;
    }

    public static List<int> GetClassPeriodIds(
        IReadOnlyList<PeriodDescriptor> periods,
        DateOnly? classStartDate,
        DateOnly? classEndDate)
    {
        if (classStartDate != null && classEndDate != null)
        {
            var start = new DateOnly(classStartDate.Value.Year, classStartDate.Value.Month, 1);
            var end = new DateOnly(classEndDate.Value.Year, classEndDate.Value.Month, 1);
            return GetPeriodIdsForDateRange(periods, start, end);
        }

        return periods
            .OrderBy(p => p.DisplayOrder)
            .Select(p => p.Id)
            .ToList();
    }

    public static List<int> GetPayablePeriodIds(
        IReadOnlyList<PeriodDescriptor> periods,
        DateOnly? classStartDate,
        DateOnly? classEndDate,
        string? studentStartMonth)
    {
        if (classStartDate != null && classEndDate != null)
        {
            var classStart = new DateOnly(classStartDate.Value.Year, classStartDate.Value.Month, 1);
            var classEnd = new DateOnly(classEndDate.Value.Year, classEndDate.Value.Month, 1);
            var effectiveStart = ResolveMonthForClassRange(studentStartMonth, classStartDate, classEndDate)
                ?? classStart;

            if (effectiveStart < classStart)
            {
                effectiveStart = classStart;
            }

            return GetPeriodIdsForDateRange(periods, effectiveStart, classEnd);
        }

        var fallbackMonth = TryParseMonth(studentStartMonth, out var parsedMonth) ? parsedMonth : 1;
        return periods
            .Where(p => TryParseMonth(p.MonthName, out var month) && month >= fallbackMonth)
            .OrderBy(p => p.DisplayOrder)
            .Select(p => p.Id)
            .ToList();
    }

    public static List<int> GetPayablePeriodIdsForEnrollments(
        IReadOnlyList<PeriodDescriptor> periods,
        DateOnly? classStartDate,
        DateOnly? classEndDate,
        IReadOnlyList<StudentClassEnrollment> enrollments)
    {
        if (enrollments.Count == 0 || periods.Count == 0)
        {
            return [];
        }

        var maxPeriodStart = GetMaxPeriodStart(periods);
        var result = new SortedSet<int>();

        foreach (var enrollment in enrollments)
        {
            var start = ResolveMonthForClassRange(enrollment.StartMonth, classStartDate, classEndDate);
            if (start == null)
            {
                continue;
            }

            var end = ResolveEnrollmentEnd(enrollment.EndMonth, classStartDate, classEndDate, maxPeriodStart);
            if (end > maxPeriodStart)
            {
                end = maxPeriodStart;
            }

            foreach (var periodId in GetPeriodIdsForDateRange(periods, start.Value, end))
            {
                result.Add(periodId);
            }
        }

        return result.ToList();
    }

    private static DateOnly GetMaxPeriodStart(IReadOnlyList<PeriodDescriptor> periods)
    {
        var maxDate = new DateOnly(DateTime.UtcNow.Year, DateTime.UtcNow.Month, 1);
        var found = false;

        foreach (var period in periods)
        {
            if (!TryParsePeriodStart(period.MonthName, out var parsed))
            {
                continue;
            }

            if (!found || parsed > maxDate)
            {
                maxDate = parsed;
                found = true;
            }
        }

        return maxDate;
    }

    private static DateOnly ResolveEnrollmentEnd(
        string? enrollmentEndMonth,
        DateOnly? classStartDate,
        DateOnly? classEndDate,
        DateOnly maxPeriodStart)
    {
        var classEnd = classEndDate == null
            ? (DateOnly?)null
            : new DateOnly(classEndDate.Value.Year, classEndDate.Value.Month, 1);

        if (!string.IsNullOrWhiteSpace(enrollmentEndMonth))
        {
            var explicitEnd = ResolveMonthForClassRange(enrollmentEndMonth, classStartDate, classEndDate);
            if (explicitEnd != null)
            {
                return explicitEnd.Value;
            }
        }

        return classEnd ?? maxPeriodStart;
    }
}
