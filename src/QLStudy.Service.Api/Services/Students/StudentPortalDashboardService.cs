using Microsoft.EntityFrameworkCore;
using QLStudy.Domain.Constants;
using QLStudy.Domain.Entities;
using QLStudy.Domain.Services;
using QLStudy.Infrastructure.Data;
using QLStudy.Service.Api.Services.Reports;

namespace QLStudy.Service.Api.Services.Students;

public static class StudentPortalDashboardService
{
    private sealed record CenterPaymentProjection(
        string? BankName,
        string? BankAccountNumber,
        string? BankAccountName,
        string? PaymentQrCode,
        bool IsPayOSConfigured);

    public static async Task<object?> BuildAsync(
        QLStudyDbContext context,
        int studentId,
        CancellationToken cancellationToken = default)
    {
        var student = await context.Students
            .AsNoTracking()
            .FirstOrDefaultAsync(s => s.Id == studentId, cancellationToken);

        if (student == null)
        {
            return null;
        }

        var activeSemester = await context.Semesters
                .AsNoTracking()
                .FirstOrDefaultAsync(s => s.IsActive, cancellationToken)
            ?? await context.Semesters
                .AsNoTracking()
                .OrderByDescending(s => s.Id)
                .FirstOrDefaultAsync(cancellationToken);

        if (activeSemester == null)
        {
            return BuildEmptyDashboardResponse(student.Id, student.Name);
        }

        var studentClasses = await context.StudentClasses
            .AsNoTracking()
            .Include(sc => sc.Class)
                .ThenInclude(c => c!.Schedules)
            .Include(sc => sc.Class)
                .ThenInclude(c => c!.Teacher)
            .Include(sc => sc.Class)
                .ThenInclude(c => c!.Subject)
            .Where(sc => sc.StudentId == studentId && sc.Class != null && sc.Class.SemesterId == activeSemester.Id)
            .ToListAsync(cancellationToken);

        var enrolledClasses = studentClasses
            .Select(sc => new
            {
                classId = sc.ClassId,
                className = sc.Class!.Name,
                subjectName = sc.Class.Subject?.Name ?? string.Empty,
                teacherName = sc.Class.Teacher?.FullName ?? string.Empty
            })
            .OrderBy(c => c.className)
            .ToList();

        var schedules = studentClasses
            .SelectMany(sc => sc.Class!.Schedules.Select(sched => new
            {
                classId = sc.ClassId,
                className = sc.Class.Name,
                dayOfWeek = sched.DayOfWeek,
                timeSlot = sched.TimeSlot,
                room = !string.IsNullOrWhiteSpace(sched.Room)
                    ? $"Phòng {sched.Room}"
                    : (sc.Class.Teacher != null ? $"GV: {sc.Class.Teacher.FullName}" : "Theo lịch trung tâm"),
                roomCode = sched.Room ?? string.Empty,
                teacherName = sc.Class.Teacher?.FullName ?? string.Empty
            }))
            .ToList();

        var classIds = studentClasses.Select(sc => sc.ClassId).Distinct().ToList();

        var (attendanceSummary, attendanceHistory) = await BuildAttendanceDataAsync(
            context,
            studentId,
            activeSemester.Id,
            cancellationToken);

        var tuitionSummary = await BuildStudentTuitionSummaryAsync(
            context,
            student,
            activeSemester.Id,
            studentClasses,
            cancellationToken);

        var (academicSummary, scores, rewards) = await LoadAcademicAndRewardsAsync(
            context,
            studentId,
            classIds,
            cancellationToken);

        var penalties = await LoadStudentPenaltiesAsync(
            context,
            studentId,
            activeSemester.Id,
            cancellationToken);

        var announcements = await LoadStudentAnnouncementsAsync(context, classIds, cancellationToken);
        var lessonLogs = await LoadRecentLessonLogsAsync(context, classIds, cancellationToken);
        var leaveRequests = await LoadStudentLeaveRequestsAsync(context, studentId, classIds, cancellationToken);

        return new
        {
            studentId = student.Id,
            studentName = student.Name,
            semesterId = activeSemester.Id,
            semesterName = activeSemester.Name,
            enrolledClasses,
            schedules,
            tuition = tuitionSummary,
            attendance = attendanceSummary,
            attendanceHistory,
            academicSummary,
            scores,
            rewards,
            lessonLogs,
            leaveRequests,
            penalties,
            announcements
        };
    }

    private static async Task<(object Summary, object History)> BuildAttendanceDataAsync(
        QLStudyDbContext context,
        int studentId,
        int semesterId,
        CancellationToken cancellationToken)
    {
        var records = await context.Attendances
            .AsNoTracking()
            .Where(a => a.StudentId == studentId && a.Class != null && a.Class.SemesterId == semesterId)
            .OrderByDescending(a => a.Date)
            .Select(a => new
            {
                a.ClassId,
                className = a.Class!.Name,
                a.Date,
                a.Status,
                a.Note
            })
            .ToListAsync(cancellationToken);

        var presentCount = records.Count(r => r.Status == AttendanceStatuses.Present);
        var lateCount = records.Count(r => r.Status == AttendanceStatuses.Late);
        var absentCount = records.Count(r => r.Status == AttendanceStatuses.Absent);
        var total = presentCount + lateCount + absentCount;

        var rate = total == 0 ? 100 : (int)Math.Round((double)(presentCount + lateCount) / total * 100);
        var statusLabel = rate switch
        {
            < 70 => "Cần cố gắng",
            < 90 => "Khá",
            _ => "Xuất sắc"
        };

        var summary = new
        {
            attendanceRate = rate,
            attendanceStatus = statusLabel,
            presentCount,
            lateCount,
            absentCount,
            totalSessions = total
        };

        var history = records
            .Take(60)
            .Select(r => new
            {
                r.ClassId,
                r.className,
                date = r.Date.ToString(AuthConstants.IsoDateFormat),
                status = r.Status,
                note = r.Note ?? string.Empty
            })
            .ToList();

        return (summary, history);
    }

    private static async Task<(object Summary, object Scores, object Rewards)> LoadAcademicAndRewardsAsync(
        QLStudyDbContext context,
        int studentId,
        List<int> classIds,
        CancellationToken cancellationToken)
    {
        var rewards = await context.StudentRewards
            .AsNoTracking()
            .Where(sr => sr.StudentId == studentId && sr.RewardOption != null)
            .Select(sr => sr.RewardOption!.Name)
            .ToListAsync(cancellationToken);

        if (classIds.Count == 0)
        {
            return (
                new { testCount = 0, averageScore10 = 0m, highestScore10 = 0m, trendDelta10 = 0m },
                Array.Empty<object>(),
                rewards);
        }

        var rawScores = await context.StudentScores
            .AsNoTracking()
            .Where(s => s.StudentId == studentId && classIds.Contains(s.ClassId))
            .OrderByDescending(s => s.Date)
            .ThenByDescending(s => s.Id)
            .Select(s => new
            {
                s.Id,
                s.ClassId,
                className = s.Class != null ? s.Class.Name : string.Empty,
                s.Date,
                s.TestName,
                s.Score,
                s.MaxScore,
                s.Note
            })
            .ToListAsync(cancellationToken);

        var testNames = rawScores.Select(s => s.TestName).Distinct().ToList();
        var classPeers = testNames.Count == 0
            ? []
            : await context.StudentScores
                .AsNoTracking()
                .Where(s => classIds.Contains(s.ClassId) && testNames.Contains(s.TestName))
                .Select(s => new { s.ClassId, s.TestName, s.Score, s.MaxScore })
                .ToListAsync(cancellationToken);

        var classAvgLookup = classPeers
            .GroupBy(x => (x.ClassId, x.TestName))
            .ToDictionary(
                g => g.Key,
                g => Math.Round(g.Average(x => Normalize10(x.Score, x.MaxScore)), 2));

        var mapped = rawScores
            .Select(s =>
            {
                var norm10 = Normalize10(s.Score, s.MaxScore);
                var clsAvg = classAvgLookup.TryGetValue((s.ClassId, s.TestName), out var avg) ? avg : norm10;
                return new
                {
                    id = s.Id,
                    classId = s.ClassId,
                    className = s.className,
                    date = s.Date.ToString(AuthConstants.IsoDateFormat),
                    testName = s.TestName,
                    score = s.Score,
                    maxScore = s.MaxScore,
                    score10 = norm10,
                    classAverage10 = clsAvg,
                    note = s.Note ?? string.Empty
                };
            })
            .ToList();

        var count = mapped.Count;
        var avg10 = count > 0 ? Math.Round(mapped.Average(x => x.score10), 2) : 0m;
        var high10 = count > 0 ? mapped.Max(x => x.score10) : 0m;
        var trend = count >= 2 ? Math.Round(mapped[0].score10 - mapped[1].score10, 2) : 0m;

        var summary = new
        {
            testCount = count,
            averageScore10 = avg10,
            highestScore10 = high10,
            trendDelta10 = trend
        };

        return (summary, mapped, rewards);
    }

    private static async Task<object> BuildStudentTuitionSummaryAsync(
        QLStudyDbContext context,
        Student student,
        int semesterId,
        IReadOnlyList<StudentClass> studentClasses,
        CancellationToken cancellationToken)
    {
        var allPeriods = await context.TuitionPeriods
            .AsNoTracking()
            .Where(p => p.SemesterId == semesterId)
            .OrderBy(p => p.DisplayOrder)
            .ToListAsync(cancellationToken);

        var duePeriods = ReportDataContextLoader.ResolveDuePeriodsForAging(allPeriods, hasExplicitFilter: false);
        var currentPeriod = ResolveCurrentDisplayPeriod(allPeriods, duePeriods);

        var enrollments = await context.StudentClassEnrollments
            .AsNoTracking()
            .Where(e => e.StudentId == student.Id)
            .OrderBy(e => e.Id)
            .ToListAsync(cancellationToken);

        var enrollmentLookup = enrollments
            .GroupBy(e => (e.StudentId, e.ClassId))
            .ToDictionary(g => g.Key, g => g.ToList());

        var periodIds = allPeriods.Select(p => p.Id).ToList();
        var adjustments = periodIds.Count == 0
            ? []
            : await context.TuitionAdjustments
                .AsNoTracking()
                .Where(a => a.StudentId == student.Id && periodIds.Contains(a.TuitionPeriodId))
                .ToListAsync(cancellationToken);

        var payments = periodIds.Count == 0
            ? []
            : await context.TuitionPayments
                .AsNoTracking()
                .Where(p => p.StudentId == student.Id && periodIds.Contains(p.TuitionPeriodId))
                .ToListAsync(cancellationToken);

        var confirmations = periodIds.Count == 0
            ? []
            : await context.TuitionTransferConfirmations
                .AsNoTracking()
                .Where(t => t.StudentId == student.Id && periodIds.Contains(t.TuitionPeriodId))
                .OrderByDescending(t => t.CreatedAt)
                .Take(15)
                .ToListAsync(cancellationToken);

        return await AssembleWalletResponseAsync(
            context,
            student,
            allPeriods,
            duePeriods,
            currentPeriod,
            studentClasses,
            enrollmentLookup,
            adjustments,
            payments,
            confirmations,
            cancellationToken);
    }

    private sealed record UnpaidItemDto(
        int PeriodId,
        string MonthName,
        int ClassId,
        string ClassName,
        long AmountDueVnd,
        long DiscountVnd,
        long AmountPaidVnd,
        long RemainingVnd);

    private static async Task<object> AssembleWalletResponseAsync(
        QLStudyDbContext context,
        Student student,
        IReadOnlyList<TuitionPeriod> allPeriods,
        IReadOnlyList<TuitionPeriod> duePeriods,
        TuitionPeriod? currentPeriod,
        IReadOnlyList<StudentClass> studentClasses,
        IReadOnlyDictionary<(int StudentId, int ClassId), List<StudentClassEnrollment>> enrollmentLookup,
        IReadOnlyList<TuitionAdjustment> adjustments,
        IReadOnlyList<TuitionPayment> payments,
        IReadOnlyList<TuitionTransferConfirmation> confirmations,
        CancellationToken cancellationToken)
    {
        var adjMap = adjustments
            .GroupBy(a => (a.ClassId, a.TuitionPeriodId))
            .ToDictionary(g => g.Key, g => g.Last());

        var payMap = payments
            .GroupBy(p => (p.ClassId, p.TuitionPeriodId))
            .ToDictionary(g => g.Key, g => g.Last());

        var overdueItems = new List<UnpaidItemDto>();
        foreach (var per in duePeriods)
        {
            CollectPeriodUnpaidItems(student, per, studentClasses, enrollmentLookup, adjMap, payMap, overdueItems);
        }

        long currentDueVnd = 0;
        long currentPaidVnd = 0;
        if (currentPeriod != null)
        {
            CalculateSinglePeriodTotals(
                student,
                currentPeriod,
                studentClasses,
                enrollmentLookup,
                adjMap,
                payMap,
                out currentDueVnd,
                out currentPaidVnd);
        }

        var cumulativeRemainingVnd = overdueItems.Sum(x => x.RemainingVnd);
        var displayDueVnd = cumulativeRemainingVnd > 0 ? cumulativeRemainingVnd : currentDueVnd;
        var displayPaidVnd = cumulativeRemainingVnd > 0 ? 0L : currentPaidVnd;
        var isPaid = cumulativeRemainingVnd <= 0 && (currentDueVnd <= 0 || currentPaidVnd >= currentDueVnd);
        var monthLabel = currentPeriod?.MonthName ?? "Chưa mở kỳ thu";

        var centerInfo = await LoadCenterPaymentMetadataAsync(context, student.CenterId, cancellationToken);
        var qrTargetPeriod = overdueItems.Count > 0
            ? string.Join(" ", overdueItems.Select(i => i.MonthName).Distinct())
            : monthLabel;
        var qrUrl = BuildSafePaymentQrUrl(centerInfo, student.Name, qrTargetPeriod, Math.Max(0, cumulativeRemainingVnd));

        var periodNameMap = allPeriods.ToDictionary(p => p.Id, p => p.MonthName);
        var classNameMap = studentClasses.ToDictionary(sc => sc.ClassId, sc => sc.Class!.Name);

        var paidReceipts = payments
            .Where(p => p.AmountPaid > 0)
            .OrderByDescending(p => p.PaidAt ?? DateTime.MinValue)
            .ThenByDescending(p => p.TuitionPeriodId)
            .Select(p => new
            {
                periodId = p.TuitionPeriodId,
                monthName = periodNameMap.TryGetValue(p.TuitionPeriodId, out var m) ? m : string.Empty,
                classId = p.ClassId,
                className = classNameMap.TryGetValue(p.ClassId, out var c) ? c : $"Lớp #{p.ClassId}",
                amountPaidVnd = TuitionCalculationService.NormalizeVndAmount(p.AmountPaid),
                paidAt = p.PaidAt,
                notes = p.Notes ?? string.Empty
            })
            .ToList();

        var confirmationRows = confirmations
            .Select(t => new
            {
                id = t.Id,
                periodId = t.TuitionPeriodId,
                monthName = periodNameMap.TryGetValue(t.TuitionPeriodId, out var m) ? m : string.Empty,
                classId = t.ClassId,
                className = t.ClassId.HasValue && classNameMap.TryGetValue(t.ClassId.Value, out var c)
                    ? c
                    : "Gộp các lớp trong kỳ",
                amountVnd = TuitionCalculationService.NormalizeVndAmount(t.AmountThousands),
                transferNote = t.TransferNote,
                status = t.Status,
                reviewNote = t.ReviewNote ?? string.Empty,
                createdAt = t.CreatedAt,
                reviewedAt = t.ReviewedAt
            })
            .ToList();

        var firstUnpaid = overdueItems.FirstOrDefault();

        return new
        {
            monthName = monthLabel,
            amountDue = displayDueVnd,
            amountPaid = displayPaidVnd,
            currentMonthDueVnd = currentDueVnd,
            currentMonthPaidVnd = currentPaidVnd,
            cumulativeRemainingVnd,
            isPaid,
            overdueItems,
            paidReceipts,
            transferConfirmations = confirmationRows,
            bankTitle = centerInfo?.BankName ?? string.Empty,
            accountNumber = centerInfo?.BankAccountNumber ?? string.Empty,
            accountName = centerInfo?.BankAccountName ?? string.Empty,
            qrUrl,
            isPayOSConfigured = centerInfo?.IsPayOSConfigured ?? false,
            studentId = student.Id,
            periodId = firstUnpaid?.PeriodId ?? currentPeriod?.Id ?? 0,
            primaryClassId = firstUnpaid?.ClassId
        };
    }

    private static TuitionPeriod? ResolveCurrentDisplayPeriod(
        IReadOnlyList<TuitionPeriod> allPeriods,
        IReadOnlyList<TuitionPeriod> duePeriods)
    {
        if (allPeriods.Count == 0)
        {
            return null;
        }

        var nowVn = DateTime.UtcNow.AddHours(7);
        var thisMonth = new DateOnly(nowVn.Year, nowVn.Month, 1);
        var exact = allPeriods.FirstOrDefault(
            p => AcademicMonthHelper.TryParsePeriodStart(p.MonthName, out var start) && start == thisMonth);

        return exact ?? duePeriods.LastOrDefault() ?? allPeriods[0];
    }

    private static void CollectPeriodUnpaidItems(
        Student student,
        TuitionPeriod period,
        IReadOnlyList<StudentClass> studentClasses,
        IReadOnlyDictionary<(int StudentId, int ClassId), List<StudentClassEnrollment>> enrollmentLookup,
        IReadOnlyDictionary<(int ClassId, int PeriodId), TuitionAdjustment> adjMap,
        IReadOnlyDictionary<(int ClassId, int PeriodId), TuitionPayment> payMap,
        ICollection<UnpaidItemDto> target)
    {
        foreach (var sc in studentClasses)
        {
            var enrollments = enrollmentLookup.TryGetValue((student.Id, sc.ClassId), out var list) ? list : [];
            var fallbackStart = string.IsNullOrWhiteSpace(sc.StartMonth) ? student.StartMonth : sc.StartMonth;
            if (!ReportDataContextLoader.IsStudentActiveInPeriod(
                    period,
                    sc.Class!.StartDate,
                    sc.Class.EndDate,
                    enrollments,
                    fallbackStart))
            {
                continue;
            }

            var baseFee = sc.Class.TuitionFee;
            var netFee = adjMap.TryGetValue((sc.ClassId, period.Id), out var adj)
                ? TuitionCalculationService.CalculateAdjustedTuition(baseFee, adj.AdjustmentType, adj.AdjustmentValue)
                : baseFee;
            var paidK = payMap.TryGetValue((sc.ClassId, period.Id), out var pay) ? pay.AmountPaid : 0m;

            var dueVnd = TuitionCalculationService.NormalizeVndAmount(netFee);
            var discountVnd = TuitionCalculationService.NormalizeVndAmount(Math.Max(0m, baseFee - netFee));
            var paidVnd = TuitionCalculationService.NormalizeVndAmount(paidK);
            var remVnd = dueVnd - paidVnd;

            if (remVnd > 0)
            {
                target.Add(new UnpaidItemDto(
                    period.Id,
                    period.MonthName,
                    sc.ClassId,
                    sc.Class.Name,
                    dueVnd,
                    discountVnd,
                    paidVnd,
                    remVnd));
            }
        }
    }

    private static void CalculateSinglePeriodTotals(
        Student student,
        TuitionPeriod period,
        IReadOnlyList<StudentClass> studentClasses,
        IReadOnlyDictionary<(int StudentId, int ClassId), List<StudentClassEnrollment>> enrollmentLookup,
        IReadOnlyDictionary<(int ClassId, int PeriodId), TuitionAdjustment> adjMap,
        IReadOnlyDictionary<(int ClassId, int PeriodId), TuitionPayment> payMap,
        out long dueVnd,
        out long paidVnd)
    {
        decimal dueK = 0m;
        decimal paidK = 0m;

        foreach (var sc in studentClasses)
        {
            var enrollments = enrollmentLookup.TryGetValue((student.Id, sc.ClassId), out var list) ? list : [];
            var fallbackStart = string.IsNullOrWhiteSpace(sc.StartMonth) ? student.StartMonth : sc.StartMonth;
            if (!ReportDataContextLoader.IsStudentActiveInPeriod(
                    period,
                    sc.Class!.StartDate,
                    sc.Class.EndDate,
                    enrollments,
                    fallbackStart))
            {
                continue;
            }

            var baseFee = sc.Class.TuitionFee;
            var netFee = adjMap.TryGetValue((sc.ClassId, period.Id), out var adj)
                ? TuitionCalculationService.CalculateAdjustedTuition(baseFee, adj.AdjustmentType, adj.AdjustmentValue)
                : baseFee;

            dueK += netFee;
            if (payMap.TryGetValue((sc.ClassId, period.Id), out var pay))
            {
                paidK += pay.AmountPaid;
            }
        }

        dueVnd = TuitionCalculationService.NormalizeVndAmount(dueK);
        paidVnd = TuitionCalculationService.NormalizeVndAmount(paidK);
    }

    private static async Task<CenterPaymentProjection?> LoadCenterPaymentMetadataAsync(
        QLStudyDbContext context,
        int centerId,
        CancellationToken cancellationToken) =>
        await context.Centers
            .IgnoreQueryFilters()
            .AsNoTracking()
            .Where(c => c.Id == centerId)
            .Select(c => new CenterPaymentProjection(
                c.BankName,
                c.BankAccountNumber,
                c.BankAccountName,
                c.PaymentQrCode,
                !string.IsNullOrWhiteSpace(c.PayOSClientId)
                && !string.IsNullOrWhiteSpace(c.PayOSApiKey)
                && !string.IsNullOrWhiteSpace(c.PayOSChecksumKey)))
            .FirstOrDefaultAsync(cancellationToken);

    private static async Task<object> LoadRecentLessonLogsAsync(
        QLStudyDbContext context,
        List<int> classIds,
        CancellationToken cancellationToken)
    {
        if (classIds.Count == 0)
        {
            return Array.Empty<object>();
        }

        var classes = await context.Classes
            .AsNoTracking()
            .Where(c => classIds.Contains(c.Id))
            .Select(c => new { c.Id, c.Name })
            .ToDictionaryAsync(c => c.Id, c => c.Name, cancellationToken);

        var logs = await context.ClassLessonLogs
            .AsNoTracking()
            .Where(l => classIds.Contains(l.ClassId))
            .OrderByDescending(l => l.SessionDate)
            .ThenByDescending(l => l.UpdatedAt)
            .Take(30)
            .ToListAsync(cancellationToken);

        return logs
            .Select(l => new
            {
                id = l.Id,
                classId = l.ClassId,
                className = classes.TryGetValue(l.ClassId, out var cName) ? cName : $"Lớp #{l.ClassId}",
                date = l.SessionDate.ToString(AuthConstants.IsoDateFormat),
                topic = l.Topic,
                homework = l.Homework,
                materialUrl = l.MaterialUrl ?? string.Empty,
                updatedByName = l.UpdatedByName
            })
            .ToList();
    }

    private static async Task<object> LoadStudentLeaveRequestsAsync(
        QLStudyDbContext context,
        int studentId,
        List<int> classIds,
        CancellationToken cancellationToken)
    {
        var classes = classIds.Count == 0
            ? new Dictionary<int, string>()
            : await context.Classes
                .AsNoTracking()
                .Where(c => classIds.Contains(c.Id))
                .Select(c => new { c.Id, c.Name })
                .ToDictionaryAsync(c => c.Id, c => c.Name, cancellationToken);

        var list = await context.LeaveRequests
            .AsNoTracking()
            .Where(r => r.StudentId == studentId)
            .OrderByDescending(r => r.LeaveDate)
            .ThenByDescending(r => r.CreatedAt)
            .Take(25)
            .ToListAsync(cancellationToken);

        return list
            .Select(r => new
            {
                id = r.Id,
                classId = r.ClassId,
                className = classes.TryGetValue(r.ClassId, out var cName) ? cName : $"Lớp #{r.ClassId}",
                leaveDate = r.LeaveDate.ToString(AuthConstants.IsoDateFormat),
                reason = r.Reason,
                status = r.Status,
                reviewedByName = r.ReviewedByName ?? string.Empty,
                reviewNote = r.ReviewNote ?? string.Empty,
                createdAt = r.CreatedAt
            })
            .ToList();
    }

    private static string? BuildSafePaymentQrUrl(
        CenterPaymentProjection? center,
        string studentName,
        string monthLabel,
        long remainingVnd)
    {
        if (center == null)
        {
            return null;
        }

        if (!string.IsNullOrWhiteSpace(center.BankAccountNumber) && !string.IsNullOrWhiteSpace(center.BankName))
        {
            var bankCode = ResolveVietQrBankCode(center.BankName);
            if (bankCode != null)
            {
                var info = Uri.EscapeDataString($"QLSTUDY {studentName} HP {monthLabel}");
                var escapedAccount = Uri.EscapeDataString(center.BankAccountNumber.Trim());
                return $"https://img.vietqr.io/image/{bankCode}-{escapedAccount}-compact2.png"
                    + $"?amount={remainingVnd}&addInfo={info}";
            }
        }

        return !string.IsNullOrWhiteSpace(center.PaymentQrCode) ? center.PaymentQrCode : null;
    }

    private static string? ResolveVietQrBankCode(string bankName)
    {
        var lower = bankName.ToLowerInvariant();
        return lower switch
        {
            _ when lower.Contains("vietcombank") || lower.Contains("vcb") => "VCB",
            _ when lower.Contains("techcombank") || lower.Contains("tcb") => "TCB",
            _ when lower.Contains("mbbank") || lower.Contains("mb") => "MB",
            _ when lower.Contains("vietinbank") || lower.Contains("ctg") || lower.Contains("icb") => "ICB",
            _ when lower.Contains("acb") => "ACB",
            _ when lower.Contains("tpbank") || lower.Contains("tpb") => "TPB",
            _ when lower.Contains("vpbank") || lower.Contains("vpb") => "VPB",
            _ when lower.Contains("sacombank") || lower.Contains("stb") => "STB",
            _ when lower.Contains("agribank") || lower.Contains("vba") => "VBA",
            _ when lower.Contains("bidv") => "BIDV",
            _ when lower.Contains("vib") => "VIB",
            _ when lower.Contains("hdbank") || lower.Contains("hdb") => "HDB",
            _ when lower.Contains("msb") => "MSB",
            _ when lower.Contains("ocb") => "OCB",
            _ when lower.Contains("shb") => "SHB",
            _ when lower.Contains("lpbank") || lower.Contains("lpb") => "LPB",
            _ => null
        };
    }

    private static async Task<object> LoadStudentPenaltiesAsync(
        QLStudyDbContext context,
        int studentId,
        int semesterId,
        CancellationToken cancellationToken)
    {
        var raw = await context.StudentPenalties
            .AsNoTracking()
            .Where(p => p.StudentId == studentId && p.Class != null && p.Class.SemesterId == semesterId)
            .OrderByDescending(p => p.Date)
            .Select(p => new
            {
                className = p.Class!.Name,
                ruleName = p.PenaltyRule!.Name,
                p.Date,
                p.Amount,
                p.Note
            })
            .ToListAsync(cancellationToken);

        return raw
            .Select(p => new
            {
                p.className,
                p.ruleName,
                date = p.Date.ToString(AuthConstants.IsoDateFormat),
                amount = TuitionCalculationService.NormalizeVndAmount(p.Amount),
                note = p.Note
            })
            .ToList();
    }

    private static async Task<object> LoadStudentAnnouncementsAsync(
        QLStudyDbContext context,
        List<int> classIds,
        CancellationToken cancellationToken)
    {
        var now = DateTime.UtcNow;
        return await context.Announcements
            .AsNoTracking()
            .Where(a => a.StartDate == null || a.StartDate <= now)
            .Where(a => a.EndDate == null || a.EndDate >= now)
            .Where(a => a.Type == "Center" || (a.Type == "Class" && a.ClassId.HasValue && classIds.Contains(a.ClassId.Value)))
            .OrderByDescending(a => a.CreatedAt)
            .Select(a => new
            {
                title = a.Title,
                content = a.Content,
                type = a.Type,
                className = a.Class != null ? a.Class.Name : null,
                createdAt = a.CreatedAt
            })
            .ToListAsync(cancellationToken);
    }

    private static decimal Normalize10(decimal score, decimal maxScore) =>
        maxScore > 0m ? Math.Round(score / maxScore * 10m, 2) : 0m;

    private static object BuildEmptyDashboardResponse(int studentId, string studentName) =>
        new
        {
            studentId,
            studentName,
            semesterId = 0,
            semesterName = string.Empty,
            enrolledClasses = Array.Empty<object>(),
            schedules = Array.Empty<object>(),
            tuition = new
            {
                monthName = "N/A",
                amountDue = 0,
                amountPaid = 0,
                cumulativeRemainingVnd = 0,
                isPaid = true,
                overdueItems = Array.Empty<object>(),
                paidReceipts = Array.Empty<object>(),
                transferConfirmations = Array.Empty<object>()
            },
            attendance = new
            {
                attendanceRate = 100,
                attendanceStatus = "N/A",
                presentCount = 0,
                lateCount = 0,
                absentCount = 0,
                totalSessions = 0
            },
            attendanceHistory = Array.Empty<object>(),
            academicSummary = new { testCount = 0, averageScore10 = 0m, highestScore10 = 0m, trendDelta10 = 0m },
            scores = Array.Empty<object>(),
            rewards = Array.Empty<object>(),
            lessonLogs = Array.Empty<object>(),
            leaveRequests = Array.Empty<object>(),
            penalties = Array.Empty<object>(),
            announcements = Array.Empty<object>()
        };
}
