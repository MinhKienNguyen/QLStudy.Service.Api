using Microsoft.EntityFrameworkCore;
using QLStudy.Domain.Constants;
using QLStudy.Domain.Entities;
using QLStudy.Domain.Services;
using QLStudy.Infrastructure.Data;

namespace QLStudy.Service.Api.Services.Semesters;

public static class SemesterMatrixService
{
    private sealed record MatrixDataContext(
        IReadOnlyList<PeriodDescriptor> Periods,
        IReadOnlyList<StudentClass> StudentClasses,
        IReadOnlyDictionary<(int StudentId, int ClassId), List<StudentClassEnrollment>> EnrollmentLookup,
        IReadOnlyDictionary<(int StudentId, int ClassId, int PeriodId), TuitionAdjustment> AdjustmentLookup,
        IReadOnlyDictionary<(int StudentId, int ClassId), List<TuitionPayment>> PaymentLookup);

    public static async Task<object> BuildTuitionMatrixAsync(
        QLStudyDbContext context,
        int semesterId,
        IReadOnlyList<int>? teacherScopedClassIds,
        CancellationToken cancellationToken = default)
    {
        await EnsureTuitionPeriodsForClassDateRangesAsync(context, semesterId, cancellationToken);
        var data = await LoadMatrixDataAsync(context, semesterId, teacherScopedClassIds, cancellationToken);

        var studentRows = data.StudentClasses
            .Select(sc => BuildTuitionMatrixRow(sc, data))
            .ToList();

        return new
        {
            periods = data.Periods
                .Select(p => new { id = p.Id, monthName = p.MonthName, displayOrder = p.DisplayOrder })
                .ToList(),
            students = studentRows
        };
    }

    public static async Task<object> BuildDashboardSummaryAsync(
        QLStudyDbContext context,
        int semesterId,
        IReadOnlyList<int>? teacherScopedClassIds,
        bool canViewFinancials,
        CancellationToken cancellationToken = default)
    {
        await EnsureTuitionPeriodsForClassDateRangesAsync(context, semesterId, cancellationToken);
        var data = await LoadMatrixDataAsync(context, semesterId, teacherScopedClassIds, cancellationToken);

        var activeRows = new List<(StudentClass Row, HashSet<int> PayablePeriods)>(data.StudentClasses.Count);
        foreach (var sc in data.StudentClasses)
        {
            var rowEnrollments = data.EnrollmentLookup.TryGetValue((sc.StudentId, sc.ClassId), out var found)
                ? found
                : [];

            var currentStatus = ResolveCurrentEnrollmentStatus(rowEnrollments);
            if (currentStatus != EntityStatuses.Active)
            {
                continue;
            }

            var cls = sc.Class!;
            var startMonth = string.IsNullOrWhiteSpace(sc.StartMonth) ? sc.Student!.StartMonth : sc.StartMonth;
            var payableIds = rowEnrollments.Count > 0
                ? AcademicMonthHelper.GetPayablePeriodIdsForEnrollments(
                    data.Periods,
                    cls.StartDate,
                    cls.EndDate,
                    rowEnrollments)
                : AcademicMonthHelper.GetPayablePeriodIds(
                    data.Periods,
                    cls.StartDate,
                    cls.EndDate,
                    startMonth);

            activeRows.Add((sc, payableIds.ToHashSet()));
        }

        var distinctStudents = activeRows.Select(x => x.Row.StudentId).Distinct().Count();
        var classBreakdown = activeRows
            .GroupBy(x => x.Row.Class!.Name)
            .Select(g => new { name = g.Key, count = g.Count() })
            .OrderByDescending(x => x.count)
            .ThenBy(x => x.name)
            .ToList();

        var selectedPeriod = PickDashboardPeriod(data.Periods, activeRows);
        if (selectedPeriod.Id <= 0)
        {
            return new
            {
                totalStudents = distinctStudents,
                totalClasses = classBreakdown.Count,
                latestMonthName = "N/A",
                totalRevenue = 0m,
                paidCount = 0,
                unpaidCount = 0,
                paymentRatio = 0m,
                classBreakdown
            };
        }

        if (!canViewFinancials)
        {
            return new
            {
                totalStudents = distinctStudents,
                totalClasses = classBreakdown.Count,
                latestMonthName = selectedPeriod.MonthName,
                totalRevenue = 0m,
                paidCount = 0,
                unpaidCount = 0,
                paymentRatio = 0m,
                classBreakdown
            };
        }

        var paidCount = 0;
        var unpaidCount = 0;
        foreach (var (sc, payableSet) in activeRows)
        {
            if (!payableSet.Contains(selectedPeriod.Id))
            {
                continue;
            }

            var due = ResolveDueForPeriod(sc, selectedPeriod.Id, data.AdjustmentLookup);
            var paidAmount = ResolvePaidForPeriod(sc.StudentId, sc.ClassId, selectedPeriod.Id, data.PaymentLookup);
            if (due <= 0m || paidAmount > 0m)
            {
                paidCount++;
            }
            else
            {
                unpaidCount++;
            }
        }

        var allowedClassIds = data.StudentClasses.Select(sc => sc.ClassId).Distinct().ToList();
        var periodRevenue = allowedClassIds.Count == 0
            ? 0m
            : await context.TuitionPayments
                .AsNoTracking()
                .Where(tp => tp.TuitionPeriodId == selectedPeriod.Id && allowedClassIds.Contains(tp.ClassId))
                .SumAsync(tp => tp.AmountPaid, cancellationToken);

        var totalPayable = paidCount + unpaidCount;
        var ratio = totalPayable > 0 ? Math.Round((decimal)paidCount / totalPayable * 100m, 1) : 0m;

        return new
        {
            totalStudents = distinctStudents,
            totalClasses = classBreakdown.Count,
            latestMonthName = selectedPeriod.MonthName,
            totalRevenue = periodRevenue,
            paidCount,
            unpaidCount,
            paymentRatio = ratio,
            classBreakdown
        };
    }

    private static async Task<MatrixDataContext> LoadMatrixDataAsync(
        QLStudyDbContext context,
        int semesterId,
        IReadOnlyList<int>? teacherScopedClassIds,
        CancellationToken cancellationToken)
    {
        var periods = await context.TuitionPeriods
            .AsNoTracking()
            .Where(p => p.SemesterId == semesterId)
            .OrderBy(p => p.DisplayOrder)
            .Select(p => new PeriodDescriptor(p.Id, p.MonthName, p.DisplayOrder))
            .ToListAsync(cancellationToken);

        var scQuery = context.StudentClasses
            .AsNoTracking()
            .Include(sc => sc.Student)
            .Include(sc => sc.Class)
            .Where(sc => sc.Class != null && sc.Class.SemesterId == semesterId && sc.Student != null);

        if (teacherScopedClassIds != null)
        {
            scQuery = scQuery.Where(sc => teacherScopedClassIds.Contains(sc.ClassId));
        }

        var studentClasses = await scQuery
            .OrderBy(sc => sc.Class!.Name)
            .ThenBy(sc => sc.Student!.Name)
            .ToListAsync(cancellationToken);

        var allowedClassIds = studentClasses.Select(sc => sc.ClassId).Distinct().ToList();
        var allowedStudentIds = studentClasses.Select(sc => sc.StudentId).Distinct().ToList();
        var periodIds = periods.Select(p => p.Id).ToList();

        var enrollments = allowedClassIds.Count == 0
            ? []
            : await context.StudentClassEnrollments
                .AsNoTracking()
                .Where(e => allowedClassIds.Contains(e.ClassId) && allowedStudentIds.Contains(e.StudentId))
                .ToListAsync(cancellationToken);

        var adjustments = allowedClassIds.Count == 0 || periodIds.Count == 0
            ? []
            : await context.TuitionAdjustments
                .AsNoTracking()
                .Where(a =>
                    periodIds.Contains(a.TuitionPeriodId)
                    && allowedClassIds.Contains(a.ClassId)
                    && allowedStudentIds.Contains(a.StudentId))
                .ToListAsync(cancellationToken);

        // Load ONLY payments belonging to this semester's periods & classes (zero cross-semester bloat)
        var payments = allowedClassIds.Count == 0 || periodIds.Count == 0
            ? []
            : await context.TuitionPayments
                .AsNoTracking()
                .Where(p =>
                    periodIds.Contains(p.TuitionPeriodId)
                    && allowedClassIds.Contains(p.ClassId)
                    && allowedStudentIds.Contains(p.StudentId))
                .OrderBy(p => p.Id)
                .ToListAsync(cancellationToken);

        var enrollmentLookup = enrollments
            .GroupBy(e => (e.StudentId, e.ClassId))
            .ToDictionary(g => g.Key, g => g.OrderBy(e => e.CreatedAt).ToList());

        var adjustmentLookup = adjustments
            .GroupBy(a => (a.StudentId, a.ClassId, a.TuitionPeriodId))
            .ToDictionary(g => g.Key, g => g.Last());

        var paymentLookup = payments
            .GroupBy(p => (p.StudentId, p.ClassId))
            .ToDictionary(g => g.Key, g => g.ToList());

        return new MatrixDataContext(
            periods,
            studentClasses,
            enrollmentLookup,
            adjustmentLookup,
            paymentLookup);
    }

    private static object BuildTuitionMatrixRow(StudentClass sc, MatrixDataContext data)
    {
        var cls = sc.Class!;
        var student = sc.Student!;
        var startMonth = string.IsNullOrWhiteSpace(sc.StartMonth) ? student.StartMonth : sc.StartMonth;
        var classPeriodIds = AcademicMonthHelper.GetClassPeriodIds(data.Periods, cls.StartDate, cls.EndDate);

        var rowEnrollments = data.EnrollmentLookup.TryGetValue((sc.StudentId, sc.ClassId), out var found)
            ? found
            : [];

        var payablePeriodIds = rowEnrollments.Count > 0
            ? AcademicMonthHelper.GetPayablePeriodIdsForEnrollments(
                data.Periods,
                cls.StartDate,
                cls.EndDate,
                rowEnrollments)
            : AcademicMonthHelper.GetPayablePeriodIds(
                data.Periods,
                cls.StartDate,
                cls.EndDate,
                startMonth);

        var amountDueByPeriod = new Dictionary<string, decimal>(payablePeriodIds.Count);
        var rowAdjustments = new Dictionary<string, object>();

        foreach (var periodId in payablePeriodIds)
        {
            if (data.AdjustmentLookup.TryGetValue((sc.StudentId, sc.ClassId, periodId), out var adj))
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

        var rowPayments = data.PaymentLookup.TryGetValue((sc.StudentId, sc.ClassId), out var payList)
            ? payList
            : [];

        var paymentsDict = rowPayments
            .GroupBy(p => p.TuitionPeriodId)
            .ToDictionary(
                g => g.Key.ToString(),
                g =>
                {
                    var latest = g.Last();
                    var joinedNotes = string.Join(
                        "; ",
                        g.Select(p => p.Notes).Where(n => !string.IsNullOrEmpty(n)));
                    return new
                    {
                        amountPaid = latest.AmountPaid,
                        notes = joinedNotes,
                        paidAt = latest.PaidAt
                    };
                });

        var currentStatus = ResolveCurrentEnrollmentStatus(rowEnrollments);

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
            enrollments = rowEnrollments
                .Select(e => new { e.StartMonth, e.EndMonth, e.Status, e.Reason })
                .ToList(),
            amountDueByPeriod,
            adjustments = rowAdjustments,
            payments = paymentsDict
        };
    }

    private static string ResolveCurrentEnrollmentStatus(IReadOnlyList<StudentClassEnrollment> enrollments) =>
        enrollments
            .OrderByDescending(e => e.Status == EntityStatuses.Active)
            .ThenByDescending(e => e.CreatedAt)
            .FirstOrDefault()?.Status ?? EntityStatuses.Active;

    private static decimal ResolveDueForPeriod(
        StudentClass sc,
        int periodId,
        IReadOnlyDictionary<(int StudentId, int ClassId, int PeriodId), TuitionAdjustment> adjustments)
    {
        var baseFee = sc.Class!.TuitionFee;
        if (!adjustments.TryGetValue((sc.StudentId, sc.ClassId, periodId), out var adj))
        {
            return baseFee;
        }

        return TuitionCalculationService.CalculateAdjustedTuition(
            baseFee,
            adj.AdjustmentType,
            adj.AdjustmentValue);
    }

    private static decimal ResolvePaidForPeriod(
        int studentId,
        int classId,
        int periodId,
        IReadOnlyDictionary<(int StudentId, int ClassId), List<TuitionPayment>> paymentLookup)
    {
        if (!paymentLookup.TryGetValue((studentId, classId), out var list))
        {
            return 0m;
        }

        var latest = list.LastOrDefault(p => p.TuitionPeriodId == periodId);
        return latest?.AmountPaid ?? 0m;
    }

    private static PeriodDescriptor PickDashboardPeriod(
        IReadOnlyList<PeriodDescriptor> periods,
        IReadOnlyList<(StudentClass Row, HashSet<int> PayablePeriods)> activeRows)
    {
        if (periods.Count == 0)
        {
            return default;
        }

        var now = DateTime.UtcNow.AddHours(7);
        var currentMonthStart = new DateOnly(now.Year, now.Month, 1);

        var exactMatch = periods.FirstOrDefault(
            p => AcademicMonthHelper.TryParsePeriodStart(p.MonthName, out var start) && start == currentMonthStart);
        if (exactMatch.Id > 0)
        {
            return exactMatch;
        }

        var recentPast = periods
            .LastOrDefault(
                p => AcademicMonthHelper.TryParsePeriodStart(p.MonthName, out var start)
                    && start <= currentMonthStart);
        if (recentPast.Id > 0)
        {
            return recentPast;
        }

        var firstWithPayable = periods.FirstOrDefault(p => activeRows.Any(r => r.PayablePeriods.Contains(p.Id)));
        return firstWithPayable.Id > 0 ? firstWithPayable : periods[0];
    }

    public static async Task EnsureTuitionPeriodsForClassDateRangesAsync(
        QLStudyDbContext context,
        int semesterId,
        CancellationToken cancellationToken = default)
    {
        var rawRanges = await context.Classes
            .AsNoTracking()
            .Where(c => c.SemesterId == semesterId && c.StartDate != null && c.EndDate != null)
            .Select(c => new { Start = c.StartDate!.Value, End = c.EndDate!.Value })
            .ToListAsync(cancellationToken);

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

        var existing = await context.TuitionPeriods
            .Where(p => p.SemesterId == semesterId)
            .ToListAsync(cancellationToken);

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
                context.TuitionPeriods.Add(new TuitionPeriod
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
            await context.SaveChangesAsync(cancellationToken);
        }
    }
}
