using Microsoft.EntityFrameworkCore;
using QLStudy.Domain.Constants;
using QLStudy.Domain.Entities;
using QLStudy.Domain.Services;
using QLStudy.Infrastructure.Data;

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
            return BuildEmptyDashboardResponse(student.Name);
        }

        var studentClasses = await context.StudentClasses
            .AsNoTracking()
            .Include(sc => sc.Class)
                .ThenInclude(c => c!.Schedules)
            .Include(sc => sc.Class)
                .ThenInclude(c => c!.Teacher)
            .Where(sc => sc.StudentId == studentId && sc.Class != null && sc.Class.SemesterId == activeSemester.Id)
            .ToListAsync(cancellationToken);

        var schedules = studentClasses
            .SelectMany(sc => sc.Class!.Schedules.Select(sched => new
            {
                className = sc.Class.Name,
                dayOfWeek = sched.DayOfWeek,
                timeSlot = sched.TimeSlot,
                room = sc.Class.Teacher != null ? $"GV: {sc.Class.Teacher.FullName}" : "Theo lịch trung tâm"
            }))
            .ToList();

        var attendanceSummary = await BuildAttendanceSummaryAsync(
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

        var penalties = await LoadStudentPenaltiesAsync(
            context,
            studentId,
            activeSemester.Id,
            cancellationToken);

        var classIds = studentClasses.Select(sc => sc.ClassId).ToList();
        var announcements = await LoadStudentAnnouncementsAsync(context, classIds, cancellationToken);

        return new
        {
            studentName = student.Name,
            schedules,
            tuition = tuitionSummary,
            attendance = attendanceSummary,
            penalties,
            announcements
        };
    }

    private static async Task<object> BuildAttendanceSummaryAsync(
        QLStudyDbContext context,
        int studentId,
        int semesterId,
        CancellationToken cancellationToken)
    {
        var statuses = await context.Attendances
            .AsNoTracking()
            .Where(a => a.StudentId == studentId && a.Class != null && a.Class.SemesterId == semesterId)
            .Select(a => a.Status)
            .ToListAsync(cancellationToken);

        var presentCount = statuses.Count(s => s == AttendanceStatuses.Present);
        var lateCount = statuses.Count(s => s == AttendanceStatuses.Late);
        var absentCount = statuses.Count(s => s == AttendanceStatuses.Absent);
        var total = presentCount + lateCount + absentCount;

        var rate = total == 0 ? 100 : (int)Math.Round((double)(presentCount + lateCount) / total * 100);
        var statusLabel = rate switch
        {
            < 70 => "Cần cố gắng",
            < 90 => "Khá",
            _ => "Xuất sắc"
        };

        return new
        {
            attendanceRate = rate,
            attendanceStatus = statusLabel,
            presentCount,
            lateCount,
            absentCount
        };
    }

    private static async Task<object> BuildStudentTuitionSummaryAsync(
        QLStudyDbContext context,
        Student student,
        int semesterId,
        IReadOnlyList<StudentClass> studentClasses,
        CancellationToken cancellationToken)
    {
        var currentPeriod = await context.TuitionPeriods
            .AsNoTracking()
            .Where(p => p.SemesterId == semesterId)
            .OrderByDescending(p => p.DisplayOrder)
            .FirstOrDefaultAsync(cancellationToken);

        decimal totalDueThousands = 0;
        decimal totalPaidThousands = 0;

        if (currentPeriod != null)
        {
            var adjustments = await context.TuitionAdjustments
                .AsNoTracking()
                .Where(a => a.StudentId == student.Id && a.TuitionPeriodId == currentPeriod.Id)
                .ToListAsync(cancellationToken);

            var adjustmentMap = adjustments
                .GroupBy(a => a.ClassId)
                .ToDictionary(g => g.Key, g => g.Last());

            var payments = await context.TuitionPayments
                .AsNoTracking()
                .Where(p => p.StudentId == student.Id && p.TuitionPeriodId == currentPeriod.Id)
                .ToListAsync(cancellationToken);

            var paymentMap = payments
                .GroupBy(p => p.ClassId)
                .ToDictionary(g => g.Key, g => g.Sum(x => x.AmountPaid));

            foreach (var sc in studentClasses)
            {
                var standardFee = sc.Class!.TuitionFee;
                var adjustedFee = adjustmentMap.TryGetValue(sc.ClassId, out var adj)
                    ? TuitionCalculationService.CalculateAdjustedTuition(
                        standardFee,
                        adj.AdjustmentType,
                        adj.AdjustmentValue)
                    : standardFee;

                totalDueThousands += adjustedFee;
                if (paymentMap.TryGetValue(sc.ClassId, out var paid))
                {
                    totalPaidThousands += paid;
                }
            }
        }

        var fullDueVnd = TuitionCalculationService.NormalizeVndAmount(totalDueThousands);
        var fullPaidVnd = TuitionCalculationService.NormalizeVndAmount(totalPaidThousands);
        var isPaid = fullDueVnd <= 0 || fullPaidVnd >= fullDueVnd;
        var monthLabel = currentPeriod?.MonthName ?? "Chưa mở kỳ thu";

        // Project ONLY payment metadata; never pull LogoUrl or plaintext PayOS secrets into memory
        var centerInfo = await context.Centers
            .AsNoTracking()
            .Where(c => c.Id == student.CenterId)
            .Select(c => new CenterPaymentProjection(
                c.BankName,
                c.BankAccountNumber,
                c.BankAccountName,
                c.PaymentQrCode,
                !string.IsNullOrWhiteSpace(c.PayOSClientId)
                && !string.IsNullOrWhiteSpace(c.PayOSApiKey)
                && !string.IsNullOrWhiteSpace(c.PayOSChecksumKey)))
            .FirstOrDefaultAsync(cancellationToken);

        var qrUrl = BuildSafePaymentQrUrl(
            centerInfo,
            student.Name,
            monthLabel,
            Math.Max(0, fullDueVnd - fullPaidVnd));

        return new
        {
            monthName = monthLabel,
            amountDue = fullDueVnd,
            amountPaid = fullPaidVnd,
            isPaid,
            bankTitle = centerInfo?.BankName ?? string.Empty,
            accountNumber = centerInfo?.BankAccountNumber ?? string.Empty,
            accountName = centerInfo?.BankAccountName ?? string.Empty,
            qrUrl,
            isPayOSConfigured = centerInfo?.IsPayOSConfigured ?? false,
            studentId = student.Id,
            periodId = currentPeriod?.Id ?? 0
        };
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

        if (!string.IsNullOrWhiteSpace(center.PaymentQrCode))
        {
            return center.PaymentQrCode;
        }

        if (string.IsNullOrWhiteSpace(center.BankAccountNumber) || string.IsNullOrWhiteSpace(center.BankName))
        {
            return null;
        }

        var bankCode = ResolveVietQrBankCode(center.BankName);
        if (bankCode == null)
        {
            return null;
        }

        var info = Uri.EscapeDataString($"QLSTUDY {studentName} HP {monthLabel}");
        var escapedAccount = Uri.EscapeDataString(center.BankAccountNumber.Trim());
        return $"https://img.vietqr.io/image/{bankCode}/{escapedAccount}/compact.png?amount={remainingVnd}&addInfo={info}";
    }

    private static string? ResolveVietQrBankCode(string bankName)
    {
        var lower = bankName.ToLowerInvariant();
        return lower switch
        {
            _ when lower.Contains("vietcombank") || lower.Contains("vcb") => "vietcombank",
            _ when lower.Contains("techcombank") || lower.Contains("tcb") => "techcombank",
            _ when lower.Contains("mbbank") || lower.Contains("mb") => "mb",
            _ when lower.Contains("vietinbank") || lower.Contains("ctg") => "vietinbank",
            _ when lower.Contains("acb") => "acb",
            _ when lower.Contains("tpbank") => "tpbank",
            _ when lower.Contains("vpbank") => "vpbank",
            _ when lower.Contains("sacombank") => "sacombank",
            _ when lower.Contains("agribank") => "agribank",
            _ when lower.Contains("bidv") => "bidv",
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

    private static object BuildEmptyDashboardResponse(string studentName) =>
        new
        {
            studentName,
            schedules = Array.Empty<object>(),
            tuition = new { monthName = "N/A", amountDue = 0, amountPaid = 0, isPaid = true },
            attendance = new
            {
                attendanceRate = 100,
                attendanceStatus = "N/A",
                presentCount = 0,
                lateCount = 0,
                absentCount = 0
            },
            penalties = Array.Empty<object>(),
            announcements = Array.Empty<object>()
        };
}
