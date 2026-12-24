using Microsoft.EntityFrameworkCore;
using QLStudy.Domain.Constants;
using QLStudy.Domain.Entities;
using QLStudy.Domain.Services;
using QLStudy.Infrastructure.Data;

namespace QLStudy.Service.Api.Services.Reports;

public static class FinancialReportBuilder
{
    private const string AgingOneMonth = "1 tháng";
    private const string AgingTwoMonths = "2 tháng";
    private const string AgingThreePlus = ">= 3 tháng";

    private sealed record FinancialSnapshot(
        IReadOnlyList<StudentClass> StudentClasses,
        IReadOnlyDictionary<(int StudentId, int ClassId), List<StudentClassEnrollment>> Enrollments,
        IReadOnlyDictionary<(int StudentId, int ClassId, int PeriodId), TuitionPayment> Payments,
        IReadOnlyDictionary<(int StudentId, int ClassId, int PeriodId), TuitionAdjustment> Adjustments,
        IReadOnlyList<PayOSTransaction> PayOsTransactions);

    public sealed record StudentDebtItemDto(
        int ClassId,
        string ClassName,
        int PeriodId,
        string MonthName,
        decimal AmountDue,
        decimal AmountPaid,
        decimal AmountRemaining);

    private sealed class StudentDebtAccumulator
    {
        public required int StudentId { get; init; }
        public required string StudentName { get; init; }
        public required string PhoneNumber { get; init; }
        public int PrimaryClassId { get; set; }
        public int LatestDuePeriodId { get; set; }
        public HashSet<string> Classes { get; } = new(StringComparer.OrdinalIgnoreCase);
        public List<string> UnpaidPeriods { get; } = [];
        public List<StudentDebtItemDto> DebtItems { get; } = [];
        public HashSet<string> DistinctPeriodNames { get; } = new(StringComparer.OrdinalIgnoreCase);
        public int PartialCount { get; set; }
        public decimal TotalNetDue { get; set; }
        public decimal TotalPaid { get; set; }
        public decimal TotalRemaining { get; set; }
    }

    public static async Task<object> BuildAsync(
        QLStudyDbContext context,
        ScopedReportScope scope,
        bool hasExplicitPeriodFilter)
    {
        if (scope.ClassIds.Count == 0 || scope.SelectedPeriods.Count == 0)
        {
            return BuildEmptyResponse();
        }

        var snapshot = await LoadSnapshotAsync(context, scope);
        var periodBreakdown = BuildPeriodBreakdown(scope.SelectedPeriods, snapshot, out var discountBuckets);
        var duePeriods = ReportDataContextLoader.ResolveDuePeriodsForAging(
            scope.SelectedPeriods,
            hasExplicitPeriodFilter);

        var studentDebts = BuildStudentDebts(duePeriods, snapshot);
        var channelSummary = BuildChannelSummary(scope.SelectedPeriods, snapshot);

        var grossTotal = periodBreakdown.Sum(p => p.GrossExpected);
        var discountTotal = periodBreakdown.Sum(p => p.DiscountTotal);
        var netTotal = periodBreakdown.Sum(p => p.NetExpected);
        var collectedTotal = periodBreakdown.Sum(p => p.CollectedTotal);
        var outstandingTotal = periodBreakdown.Sum(p => p.OutstandingTotal);
        var collectionRate = netTotal > 0 ? Math.Round(collectedTotal / netTotal * 100m, 1) : 0m;

        return new
        {
            summary = new
            {
                grossExpected = grossTotal,
                discountTotal,
                netExpected = netTotal,
                collectedTotal,
                outstandingTotal,
                collectionRate,
                indebtedStudentCount = studentDebts.Count,
                overdueDebtTotal = studentDebts.Sum(d => d.TotalRemaining),
                dueThroughMonth = duePeriods.LastOrDefault()?.MonthName ?? string.Empty
            },
            periodBreakdown,
            discountBreakdown = discountBuckets
                .OrderByDescending(b => b.TotalDiscount)
                .ToList(),
            channelSummary,
            studentDebts
        };
    }

    private static async Task<FinancialSnapshot> LoadSnapshotAsync(
        QLStudyDbContext context,
        ScopedReportScope scope)
    {
        var periodIds = scope.SelectedPeriods.Select(p => p.Id).ToList();

        var studentClasses = await context.StudentClasses
            .AsNoTracking()
            .Include(sc => sc.Student)
            .Include(sc => sc.Class)
            .Where(sc => scope.ClassIds.Contains(sc.ClassId))
            .OrderBy(sc => sc.Student!.Name)
            .ToListAsync();

        var studentIds = studentClasses.Select(sc => sc.StudentId).Distinct().ToList();

        var enrollments = studentIds.Count == 0
            ? []
            : await context.StudentClassEnrollments
                .AsNoTracking()
                .Where(e => scope.ClassIds.Contains(e.ClassId) && studentIds.Contains(e.StudentId))
                .ToListAsync();

        var payments = await context.TuitionPayments
            .AsNoTracking()
            .Where(p => scope.ClassIds.Contains(p.ClassId) && periodIds.Contains(p.TuitionPeriodId))
            .ToListAsync();

        var adjustments = await context.TuitionAdjustments
            .AsNoTracking()
            .Where(a => scope.ClassIds.Contains(a.ClassId) && periodIds.Contains(a.TuitionPeriodId))
            .ToListAsync();

        var payOsList = await context.PayOSTransactions
            .AsNoTracking()
            .Where(t => periodIds.Contains(t.TuitionPeriodId) &&
                        (!t.ClassId.HasValue || scope.ClassIds.Contains(t.ClassId.Value)))
            .ToListAsync();

        var enrollmentLookup = enrollments
            .GroupBy(e => (e.StudentId, e.ClassId))
            .ToDictionary(g => g.Key, g => g.ToList());

        var paymentLookup = payments
            .GroupBy(p => (p.StudentId, p.ClassId, p.TuitionPeriodId))
            .ToDictionary(g => g.Key, g => g.Last());

        var adjustmentLookup = adjustments
            .GroupBy(a => (a.StudentId, a.ClassId, a.TuitionPeriodId))
            .ToDictionary(g => g.Key, g => g.Last());

        return new FinancialSnapshot(
            studentClasses,
            enrollmentLookup,
            paymentLookup,
            adjustmentLookup,
            payOsList);
    }

    public sealed record PeriodFinancialRow(
        int PeriodId,
        string MonthName,
        decimal GrossExpected,
        decimal DiscountTotal,
        decimal NetExpected,
        decimal CollectedTotal,
        decimal OutstandingTotal,
        int PaidCount,
        int PartialCount,
        int UnpaidCount);

    public sealed record DiscountBucketRow(
        string AdjustmentType,
        string Label,
        int Count,
        decimal TotalDiscount);

    private static List<PeriodFinancialRow> BuildPeriodBreakdown(
        IReadOnlyList<TuitionPeriod> periods,
        FinancialSnapshot snapshot,
        out List<DiscountBucketRow> discountRows)
    {
        var rows = new List<PeriodFinancialRow>(periods.Count);
        var discountCounts = new Dictionary<string, (int Count, decimal Amount)>(StringComparer.OrdinalIgnoreCase);

        foreach (var period in periods)
        {
            var row = CalculateSinglePeriodRow(period, snapshot, discountCounts);
            rows.Add(row);
        }

        discountRows = discountCounts
            .Select(kvp => new DiscountBucketRow(
                kvp.Key,
                MapAdjustmentLabel(kvp.Key),
                kvp.Value.Count,
                kvp.Value.Amount))
            .ToList();

        return rows;
    }

    private static PeriodFinancialRow CalculateSinglePeriodRow(
        TuitionPeriod period,
        FinancialSnapshot snapshot,
        IDictionary<string, (int Count, decimal Amount)> discountCounts)
    {
        decimal gross = 0m;
        decimal net = 0m;
        decimal collected = 0m;
        decimal outstanding = 0m;
        int paidCount = 0;
        int partialCount = 0;
        int unpaidCount = 0;

        foreach (var sc in snapshot.StudentClasses)
        {
            if (!IsActiveRow(sc, period, snapshot.Enrollments))
            {
                continue;
            }

            var baseFee = sc.Class!.TuitionFee;
            var due = ResolveNetDue(sc.StudentId, sc.ClassId, period.Id, baseFee, snapshot.Adjustments, out var adj);
            var discount = Math.Max(0m, baseFee - due);

            if (adj != null && discount > 0m)
            {
                AccumulateDiscount(discountCounts, adj.AdjustmentType, discount);
            }

            var paid = snapshot.Payments.TryGetValue((sc.StudentId, sc.ClassId, period.Id), out var pay)
                ? pay.AmountPaid
                : 0m;

            gross += baseFee;
            net += due;
            collected += paid;

            ClassifyRowBalance(due, paid, ref paidCount, ref partialCount, ref unpaidCount, ref outstanding);
        }

        return new PeriodFinancialRow(
            period.Id,
            period.MonthName,
            gross,
            Math.Max(0m, gross - net),
            net,
            collected,
            outstanding,
            paidCount,
            partialCount,
            unpaidCount);
    }

    private static void ClassifyRowBalance(
        decimal due,
        decimal paid,
        ref int paidCount,
        ref int partialCount,
        ref int unpaidCount,
        ref decimal outstanding)
    {
        if (due <= 0m || paid >= due)
        {
            paidCount++;
            return;
        }

        outstanding += due - paid;
        if (paid > 0m)
        {
            partialCount++;
        }
        else
        {
            unpaidCount++;
        }
    }

    public sealed record StudentDebtRow(
        int StudentId,
        string StudentName,
        string PhoneNumber,
        int PrimaryClassId,
        int LatestDuePeriodId,
        string ClassNames,
        string UnpaidPeriods,
        int MonthsOwed,
        int PartialCount,
        string AgingBucket,
        decimal TotalNetDue,
        decimal TotalPaid,
        decimal TotalRemaining,
        IReadOnlyList<StudentDebtItemDto> DebtItems);

    private static List<StudentDebtRow> BuildStudentDebts(
        IReadOnlyList<TuitionPeriod> duePeriods,
        FinancialSnapshot snapshot)
    {
        var map = new Dictionary<int, StudentDebtAccumulator>();

        foreach (var period in duePeriods)
        {
            foreach (var sc in snapshot.StudentClasses)
            {
                AccumulateStudentPeriodDebt(sc, period, snapshot, map);
            }
        }

        return map.Values
            .OrderByDescending(x => x.TotalRemaining)
            .ThenByDescending(x => x.DistinctPeriodNames.Count)
            .ThenBy(x => x.StudentName)
            .Select(x =>
            {
                var monthsOwed = x.DistinctPeriodNames.Count;
                var bucket = monthsOwed switch
                {
                    <= 1 => AgingOneMonth,
                    2 => AgingTwoMonths,
                    _ => AgingThreePlus
                };

                return new StudentDebtRow(
                    x.StudentId,
                    x.StudentName,
                    x.PhoneNumber,
                    x.PrimaryClassId,
                    x.LatestDuePeriodId,
                    string.Join(", ", x.Classes),
                    string.Join(", ", x.UnpaidPeriods.Take(6)),
                    monthsOwed,
                    x.PartialCount,
                    bucket,
                    x.TotalNetDue,
                    x.TotalPaid,
                    x.TotalRemaining,
                    x.DebtItems);
            })
            .ToList();
    }

    private static void AccumulateStudentPeriodDebt(
        StudentClass sc,
        TuitionPeriod period,
        FinancialSnapshot snapshot,
        IDictionary<int, StudentDebtAccumulator> map)
    {
        if (!IsActiveRow(sc, period, snapshot.Enrollments))
        {
            return;
        }

        var due = ResolveNetDue(
            sc.StudentId,
            sc.ClassId,
            period.Id,
            sc.Class!.TuitionFee,
            snapshot.Adjustments,
            out _);

        var paid = snapshot.Payments.TryGetValue((sc.StudentId, sc.ClassId, period.Id), out var pay)
            ? pay.AmountPaid
            : 0m;

        var remaining = due - paid;
        if (remaining <= 0m)
        {
            return;
        }

        if (!map.TryGetValue(sc.StudentId, out var acc))
        {
            acc = new StudentDebtAccumulator
            {
                StudentId = sc.StudentId,
                StudentName = sc.Student!.Name,
                PhoneNumber = sc.Student.PhoneNumber ?? string.Empty
            };
            map[sc.StudentId] = acc;
        }

        if (acc.PrimaryClassId == 0)
        {
            acc.PrimaryClassId = sc.ClassId;
        }

        acc.LatestDuePeriodId = period.Id;
        acc.Classes.Add(sc.Class.Name);
        acc.DistinctPeriodNames.Add(period.MonthName);
        acc.UnpaidPeriods.Add($"{sc.Class.Name} ({period.MonthName})");
        acc.DebtItems.Add(new StudentDebtItemDto(
            sc.ClassId,
            sc.Class.Name,
            period.Id,
            period.MonthName,
            due,
            paid,
            remaining));
        if (paid > 0m)
        {
            acc.PartialCount++;
        }

        acc.TotalNetDue += due;
        acc.TotalPaid += paid;
        acc.TotalRemaining += remaining;
    }

    private static object BuildChannelSummary(
        IReadOnlyList<TuitionPeriod> periods,
        FinancialSnapshot snapshot)
    {
        var periodIdSet = periods.Select(p => p.Id).ToHashSet();
        var allPayments = snapshot.Payments.Values
            .Where(p => periodIdSet.Contains(p.TuitionPeriodId) && p.AmountPaid > 0m)
            .ToList();

        var totalCollectedThousands = allPayments.Sum(p => p.AmountPaid);

        var paidPayOs = snapshot.PayOsTransactions
            .Where(t => t.Status == EntityStatuses.Paid)
            .ToList();

        // PayOSTransaction.Amount may be stored in VND or thousands; normalize to thousands (k)
        var payOsThousands = paidPayOs.Sum(t => t.Amount >= 10000m ? Math.Round(t.Amount / 1000m, 1) : t.Amount);
        if (payOsThousands > totalCollectedThousands)
        {
            payOsThousands = totalCollectedThousands;
        }

        var manualThousands = Math.Max(0m, totalCollectedThousands - payOsThousands);
        var pendingPayOsCount = snapshot.PayOsTransactions.Count(t => t.Status == EntityStatuses.Pending);
        var cancelledPayOsCount = snapshot.PayOsTransactions.Count(t => t.Status == EntityStatuses.Cancelled);

        var recentPayments = allPayments
            .Where(p => p.PaidAt.HasValue)
            .OrderByDescending(p => p.PaidAt)
            .Take(15)
            .Select(p =>
            {
                var studentClass = snapshot.StudentClasses.FirstOrDefault(
                    sc => sc.StudentId == p.StudentId && sc.ClassId == p.ClassId);
                var periodName = periods.FirstOrDefault(per => per.Id == p.TuitionPeriodId)?.MonthName ?? string.Empty;
                var isPayOsNote = p.Notes.Contains("PayOS", StringComparison.OrdinalIgnoreCase);

                return new
                {
                    studentName = studentClass?.Student?.Name ?? $"HS #{p.StudentId}",
                    className = studentClass?.Class?.Name ?? $"Lớp #{p.ClassId}",
                    monthName = periodName,
                    amountPaid = p.AmountPaid,
                    paidAt = p.PaidAt,
                    channel = isPayOsNote ? "PayOS Tự động" : "Thủ công / VietQR",
                    notes = p.Notes
                };
            })
            .ToList();

        return new
        {
            totalTransactions = allPayments.Count,
            payOsPaidCount = paidPayOs.Count,
            payOsAmountThousands = payOsThousands,
            manualCount = Math.Max(0, allPayments.Count - paidPayOs.Count),
            manualAmountThousands = manualThousands,
            payOsPendingCount = pendingPayOsCount,
            payOsCancelledCount = cancelledPayOsCount,
            recentPayments
        };
    }

    private static bool IsActiveRow(
        StudentClass sc,
        TuitionPeriod period,
        IReadOnlyDictionary<(int StudentId, int ClassId), List<StudentClassEnrollment>> enrollments)
    {
        if (sc.Class == null || sc.Student == null)
        {
            return false;
        }

        var list = enrollments.TryGetValue((sc.StudentId, sc.ClassId), out var found) ? found : [];
        var fallback = string.IsNullOrWhiteSpace(sc.StartMonth) ? sc.Student.StartMonth : sc.StartMonth;

        return ReportDataContextLoader.IsStudentActiveInPeriod(
            period,
            sc.Class.StartDate,
            sc.Class.EndDate,
            list,
            fallback);
    }

    private static decimal ResolveNetDue(
        int studentId,
        int classId,
        int periodId,
        decimal standardFee,
        IReadOnlyDictionary<(int StudentId, int ClassId, int PeriodId), TuitionAdjustment> adjustments,
        out TuitionAdjustment? adjustment)
    {
        if (!adjustments.TryGetValue((studentId, classId, periodId), out adjustment))
        {
            return standardFee;
        }

        return TuitionCalculationService.CalculateAdjustedTuition(
            standardFee,
            adjustment.AdjustmentType,
            adjustment.AdjustmentValue);
    }

    private static void AccumulateDiscount(
        IDictionary<string, (int Count, decimal Amount)> buckets,
        string adjustmentType,
        decimal discount)
    {
        if (buckets.TryGetValue(adjustmentType, out var current))
        {
            buckets[adjustmentType] = (current.Count + 1, current.Amount + discount);
        }
        else
        {
            buckets[adjustmentType] = (1, discount);
        }
    }

    private static string MapAdjustmentLabel(string type) =>
        type switch
        {
            AdjustmentTypes.Free => "Miễn học phí 100%",
            AdjustmentTypes.DiscountPercent => "Giảm theo phần trăm (%)",
            AdjustmentTypes.DiscountAmount => "Giảm trừ số tiền trực tiếp",
            AdjustmentTypes.FixedAmount => "Ấn định mức thu ưu đãi",
            _ => "Điều chỉnh khác"
        };

    public static async Task<IReadOnlyList<object>> BuildRevenueLedgerAsync(
        QLStudyDbContext context,
        ScopedReportScope scope)
    {
        if (scope.ClassIds.Count == 0 || scope.SelectedPeriods.Count == 0)
        {
            return Array.Empty<object>();
        }

        var periodIds = scope.SelectedPeriods.Select(p => p.Id).ToList();
        var periodOrder = scope.SelectedPeriods
            .Select((p, idx) => (p.Id, p.MonthName, idx))
            .ToDictionary(x => x.Id, x => (x.MonthName, x.idx));

        var payments = await context.TuitionPayments
            .AsNoTracking()
            .Where(p => scope.ClassIds.Contains(p.ClassId) &&
                        periodIds.Contains(p.TuitionPeriodId) &&
                        p.AmountPaid > 0m)
            .ToListAsync();

        if (payments.Count == 0)
        {
            return Array.Empty<object>();
        }

        var studentIds = payments.Select(p => p.StudentId).Distinct().ToList();
        var studentNames = await context.Students
            .AsNoTracking()
            .Where(s => studentIds.Contains(s.Id))
            .Select(s => new { s.Id, s.Name })
            .ToDictionaryAsync(s => s.Id, s => s.Name);

        var classNames = scope.Classes.ToDictionary(c => c.Id, c => c.Name);

        return payments
            .Select(p =>
            {
                var cName = classNames.TryGetValue(p.ClassId, out var foundCls) ? foundCls : $"Lớp #{p.ClassId}";
                var sName = studentNames.TryGetValue(p.StudentId, out var foundStu) ? foundStu : $"HS #{p.StudentId}";
                var pMeta = periodOrder.TryGetValue(p.TuitionPeriodId, out var foundPer)
                    ? foundPer
                    : (MonthName: string.Empty, idx: 0);

                return new
                {
                    classId = p.ClassId,
                    className = cName,
                    studentId = p.StudentId,
                    studentName = sName,
                    periodId = p.TuitionPeriodId,
                    monthName = pMeta.MonthName,
                    periodOrder = pMeta.idx,
                    amountPaid = p.AmountPaid,
                    paidAt = p.PaidAt,
                    notes = p.Notes ?? string.Empty
                };
            })
            .OrderBy(x => x.className)
            .ThenBy(x => x.studentName)
            .ThenBy(x => x.periodOrder)
            .Cast<object>()
            .ToList();
    }

    private static object BuildEmptyResponse() =>
        new
        {
            summary = new
            {
                grossExpected = 0m,
                discountTotal = 0m,
                netExpected = 0m,
                collectedTotal = 0m,
                outstandingTotal = 0m,
                collectionRate = 0m,
                indebtedStudentCount = 0,
                overdueDebtTotal = 0m,
                dueThroughMonth = string.Empty
            },
            periodBreakdown = Array.Empty<object>(),
            discountBreakdown = Array.Empty<object>(),
            channelSummary = new
            {
                totalTransactions = 0,
                payOsPaidCount = 0,
                payOsAmountThousands = 0m,
                manualCount = 0,
                manualAmountThousands = 0m,
                payOsPendingCount = 0,
                payOsCancelledCount = 0,
                recentPayments = Array.Empty<object>()
            },
            studentDebts = Array.Empty<object>()
        };
}
