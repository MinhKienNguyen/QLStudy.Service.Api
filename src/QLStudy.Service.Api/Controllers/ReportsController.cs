using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using QLStudy.Domain.Constants;
using QLStudy.Domain.Entities;
using QLStudy.Domain.Services;
using QLStudy.Infrastructure.Data;
using QLStudy.Service.Api.Authentication;
using QLStudy.Service.Api.Services.Reports;

namespace QLStudy.API.Controllers;

[ApiController]
[Route("api/[controller]")]
[Authorize]
[RequireScreenPermission(ScreenKeys.Reports)]
public class ReportsController : BaseApiController
{
    private const string SemesterNotFoundMessage = "Học kỳ không tồn tại.";
    private const string UnassignedTeacherLabel = "Chưa phân công GV";
    private const string UnassignedSubjectLabel = "Chưa gán môn";

    public ReportsController(QLStudyDbContext context)
        : base(context)
    {
    }

    public sealed class PaymentStatusQuery
    {
        public int SemesterId { get; set; }
        public int PeriodId { get; set; }
        public int? ClassId { get; set; }
        public int? TeacherId { get; set; }
        public int? SubjectId { get; set; }
    }

    [HttpGet("filter-options")]
    public async Task<IActionResult> GetFilterOptions([FromQuery] int semesterId)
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

        var semesterExists = await Context.Semesters.AsNoTracking().AnyAsync(s => s.Id == semesterId);
        if (!semesterExists)
        {
            return NotFound(new { message = SemesterNotFoundMessage });
        }

        var periods = await Context.TuitionPeriods
            .AsNoTracking()
            .Where(p => p.SemesterId == semesterId)
            .OrderBy(p => p.DisplayOrder)
            .Select(p => new { p.Id, p.SemesterId, p.MonthName, p.DisplayOrder })
            .ToListAsync();

        var classesQuery = user.Role == UserRoles.Teacher
            ? ScopeClassesForTeacher(Context.Classes.AsNoTracking(), user)
            : Context.Classes.AsNoTracking().AsQueryable();

        var scopedClasses = await classesQuery
            .Where(c => c.SemesterId == semesterId)
            .OrderBy(c => c.Name)
            .ToListAsync();

        var teacherLookup = await SessionAuditReportBuilder.LoadTeacherNamesAsync(Context);
        var subjectLookup = await Context.Subjects
            .AsNoTracking()
            .Select(s => new { s.Id, s.Name })
            .ToDictionaryAsync(s => s.Id, s => s.Name);

        var classItems = scopedClasses
            .Select(c => new
            {
                id = c.Id,
                name = c.Name,
                subjectId = c.SubjectId ?? 0,
                subjectName = c.SubjectId.HasValue && subjectLookup.TryGetValue(c.SubjectId.Value, out var sub)
                    ? sub
                    : UnassignedSubjectLabel,
                teacherId = c.TeacherId ?? 0,
                teacherName = c.TeacherId.HasValue && teacherLookup.TryGetValue(c.TeacherId.Value, out var tName)
                    ? tName
                    : UnassignedTeacherLabel
            })
            .ToList();

        var teacherOptions = classItems
            .GroupBy(c => (c.teacherId, c.teacherName))
            .Select(g => new { id = g.Key.teacherId, fullName = g.Key.teacherName })
            .OrderBy(t => t.id == 0 ? 1 : 0)
            .ThenBy(t => t.fullName)
            .ToList();

        var subjectOptions = classItems
            .Where(c => c.subjectId > 0)
            .GroupBy(c => (c.subjectId, c.subjectName))
            .Select(g => new { id = g.Key.subjectId, name = g.Key.subjectName })
            .OrderBy(s => s.name)
            .ToList();

        var canViewFinancials = user.Role == UserRoles.Manager;
        var paymentBankInfo = canViewFinancials
            ? await LoadCenterPaymentBankInfoAsync(user.CenterId)
            : null;

        return Ok(new
        {
            canViewFinancials,
            periods,
            classes = classItems,
            teachers = teacherOptions,
            subjects = subjectOptions,
            paymentBankInfo
        });
    }

    [HttpGet("semesters-summary")]
    public async Task<IActionResult> GetSemestersSummary()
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

        var semesters = await Context.Semesters
            .AsNoTracking()
            .OrderBy(s => s.Id)
            .Select(s => new { s.Id, s.Name })
            .ToListAsync();

        var classesQuery = user.Role == UserRoles.Teacher
            ? ScopeClassesForTeacher(Context.Classes.AsNoTracking(), user)
            : Context.Classes.AsNoTracking().AsQueryable();

        var scopedClasses = await classesQuery
            .Select(c => new { c.Id, c.SemesterId })
            .ToListAsync();

        var classIds = scopedClasses.Select(c => c.Id).ToList();
        var studentLinks = classIds.Count == 0
            ? []
            : await Context.StudentClasses
                .AsNoTracking()
                .Where(sc => classIds.Contains(sc.ClassId))
                .Select(sc => new { sc.ClassId, sc.StudentId })
                .ToListAsync();

        var classSemesterMap = scopedClasses.ToDictionary(c => c.Id, c => c.SemesterId);

        var summary = semesters
            .Select(sem =>
            {
                var semClassCount = scopedClasses.Count(c => c.SemesterId == sem.Id);
                var distinctStudents = studentLinks
                    .Where(sc => classSemesterMap.TryGetValue(sc.ClassId, out var sId) && sId == sem.Id)
                    .Select(sc => sc.StudentId)
                    .Distinct()
                    .Count();

                return new
                {
                    semesterId = sem.Id,
                    semesterName = sem.Name,
                    totalClasses = semClassCount,
                    totalStudents = distinctStudents
                };
            })
            .ToList();

        return Ok(summary);
    }

    [HttpGet("monthly-revenue")]
    public async Task<IActionResult> GetMonthlyRevenue([FromQuery] ReportQueryFilter filter)
    {
        var (scope, errorResult) = await ResolveAuthorizedScopeAsync(filter, requireManager: true);
        if (errorResult != null || scope == null)
        {
            return errorResult ?? NotFound(new { message = SemesterNotFoundMessage });
        }

        var periodIds = scope.SelectedPeriods.Select(p => p.Id).ToList();
        var sumsByPeriod = scope.ClassIds.Count == 0 || periodIds.Count == 0
            ? new Dictionary<int, decimal>()
            : await Context.TuitionPayments
                .AsNoTracking()
                .Where(tp => scope.ClassIds.Contains(tp.ClassId) && periodIds.Contains(tp.TuitionPeriodId))
                .GroupBy(tp => tp.TuitionPeriodId)
                .Select(g => new { PeriodId = g.Key, Total = g.Sum(tp => tp.AmountPaid) })
                .ToDictionaryAsync(x => x.PeriodId, x => x.Total);

        var result = scope.SelectedPeriods
            .Select(p => new
            {
                periodId = p.Id,
                monthName = p.MonthName,
                amount = sumsByPeriod.TryGetValue(p.Id, out var sum) ? sum : 0m
            })
            .ToList();

        return Ok(result);
    }

    [HttpGet("class-revenue")]
    public async Task<IActionResult> GetClassRevenue([FromQuery] ReportQueryFilter filter)
    {
        var (scope, errorResult) = await ResolveAuthorizedScopeAsync(filter, requireManager: true);
        if (errorResult != null || scope == null)
        {
            return errorResult ?? NotFound(new { message = SemesterNotFoundMessage });
        }

        var periodIds = scope.SelectedPeriods.Select(p => p.Id).ToList();
        var revenueByClass = scope.ClassIds.Count == 0 || periodIds.Count == 0
            ? new Dictionary<int, decimal>()
            : await Context.TuitionPayments
                .AsNoTracking()
                .Where(tp => scope.ClassIds.Contains(tp.ClassId) && periodIds.Contains(tp.TuitionPeriodId))
                .GroupBy(tp => tp.ClassId)
                .Select(g => new { ClassId = g.Key, Amount = g.Sum(tp => tp.AmountPaid) })
                .ToDictionaryAsync(x => x.ClassId, x => x.Amount);

        var enrollments = scope.ClassIds.Count == 0
            ? []
            : await Context.StudentClassEnrollments
                .AsNoTracking()
                .Where(e => scope.ClassIds.Contains(e.ClassId))
                .ToListAsync();

        var studentClasses = scope.ClassIds.Count == 0
            ? []
            : await Context.StudentClasses
                .AsNoTracking()
                .Include(sc => sc.Student)
                .Where(sc => scope.ClassIds.Contains(sc.ClassId))
                .ToListAsync();

        var enrollmentLookup = enrollments
            .GroupBy(e => (e.StudentId, e.ClassId))
            .ToDictionary(g => g.Key, g => g.ToList());

        var result = scope.Classes
            .Select(c =>
            {
                var classStudents = studentClasses.Where(sc => sc.ClassId == c.Id);
                var activeCount = CountActiveStudentsInPeriods(
                    c,
                    classStudents,
                    scope.SelectedPeriods,
                    enrollmentLookup);
                var amount = revenueByClass.TryGetValue(c.Id, out var total) ? total : 0m;

                return new
                {
                    classId = c.Id,
                    className = c.Name,
                    studentCount = activeCount,
                    amount
                };
            })
            .ToList();

        return Ok(result);
    }

    [HttpGet("revenue-ledger")]
    public async Task<IActionResult> GetRevenueLedger([FromQuery] ReportQueryFilter filter)
    {
        var (scope, errorResult) = await ResolveAuthorizedScopeAsync(filter, requireManager: true);
        if (errorResult != null || scope == null)
        {
            return errorResult ?? NotFound(new { message = SemesterNotFoundMessage });
        }

        var rows = await FinancialReportBuilder.BuildRevenueLedgerAsync(Context, scope);
        return Ok(rows);
    }

    [HttpGet("payment-status")]
    public async Task<IActionResult> GetPaymentStatus([FromQuery] PaymentStatusQuery query)
    {
        var filter = new ReportQueryFilter
        {
            SemesterId = query.SemesterId,
            FromPeriodId = query.PeriodId,
            ToPeriodId = query.PeriodId,
            ClassId = query.ClassId,
            TeacherId = query.TeacherId,
            SubjectId = query.SubjectId
        };

        var (scope, errorResult) = await ResolveAuthorizedScopeAsync(filter, requireManager: true);
        if (errorResult != null || scope == null)
        {
            return errorResult ?? NotFound(new { message = SemesterNotFoundMessage });
        }

        var period = scope.AllPeriods.FirstOrDefault(p => p.Id == query.PeriodId);
        if (period == null)
        {
            return BadRequest(new { message = "Kỳ thu hoặc học kỳ không hợp lệ." });
        }

        if (scope.ClassIds.Count == 0)
        {
            return Ok(new
            {
                paid = Array.Empty<object>(),
                partial = Array.Empty<object>(),
                unpaid = Array.Empty<object>()
            });
        }

        var studentClasses = await Context.StudentClasses
            .AsNoTracking()
            .Include(sc => sc.Student)
            .Include(sc => sc.Class)
            .Where(sc => scope.ClassIds.Contains(sc.ClassId))
            .OrderBy(sc => sc.Class!.Name)
            .ThenBy(sc => sc.Student!.Name)
            .ToListAsync();

        var allowedStudentIds = studentClasses.Select(sc => sc.StudentId).Distinct().ToList();
        var enrollments = allowedStudentIds.Count == 0
            ? []
            : await Context.StudentClassEnrollments
                .AsNoTracking()
                .Where(e => scope.ClassIds.Contains(e.ClassId) && allowedStudentIds.Contains(e.StudentId))
                .ToListAsync();

        var enrollmentLookup = enrollments
            .GroupBy(e => (e.StudentId, e.ClassId))
            .ToDictionary(g => g.Key, g => g.ToList());

        var payments = await Context.TuitionPayments
            .AsNoTracking()
            .Where(p => p.TuitionPeriodId == query.PeriodId && scope.ClassIds.Contains(p.ClassId))
            .ToListAsync();

        var adjustments = await Context.TuitionAdjustments
            .AsNoTracking()
            .Where(a => a.TuitionPeriodId == query.PeriodId && scope.ClassIds.Contains(a.ClassId))
            .ToListAsync();

        var paymentDict = payments
            .GroupBy(p => (p.StudentId, p.ClassId))
            .ToDictionary(g => g.Key, g => g.Last());

        var adjustmentDict = adjustments
            .GroupBy(a => (a.StudentId, a.ClassId))
            .ToDictionary(g => g.Key, g => g.Last());

        var (paidList, partialList, unpaidList) = ClassifyPaymentStatuses(
            studentClasses,
            period,
            enrollmentLookup,
            paymentDict,
            adjustmentDict);

        return Ok(new
        {
            paid = paidList,
            partial = partialList,
            unpaid = unpaidList
        });
    }

    [HttpGet("financial-analytics")]
    public async Task<IActionResult> GetFinancialAnalytics([FromQuery] ReportQueryFilter filter)
    {
        var (scope, errorResult) = await ResolveAuthorizedScopeAsync(filter, requireManager: true);
        if (errorResult != null || scope == null)
        {
            return errorResult ?? NotFound(new { message = SemesterNotFoundMessage });
        }

        var hasExplicitFilter = filter.FromPeriodId.HasValue || filter.ToPeriodId.HasValue;
        var report = await FinancialReportBuilder.BuildAsync(Context, scope, hasExplicitFilter);
        return Ok(report);
    }

    [HttpGet("enrollment-attendance")]
    public async Task<IActionResult> GetEnrollmentAndAttendanceAnalytics([FromQuery] ReportQueryFilter filter)
    {
        var (scope, errorResult) = await ResolveAuthorizedScopeAsync(filter, requireManager: false);
        if (errorResult != null || scope == null)
        {
            return errorResult ?? NotFound(new { message = SemesterNotFoundMessage });
        }

        var report = await EnrollmentAttendanceReportBuilder.BuildAsync(Context, scope);
        return Ok(report);
    }

    [HttpGet("teacher-academic")]
    public async Task<IActionResult> GetTeacherAndAcademicAnalytics([FromQuery] ReportQueryFilter filter)
    {
        var (scope, errorResult) = await ResolveAuthorizedScopeAsync(filter, requireManager: false);
        if (errorResult != null || scope == null)
        {
            return errorResult ?? NotFound(new { message = SemesterNotFoundMessage });
        }

        var report = await TeacherAcademicReportBuilder.BuildAsync(Context, scope);
        return Ok(report);
    }

    [HttpGet("teacher-session-log")]
    public async Task<IActionResult> GetTeacherSessionLog([FromQuery] ReportQueryFilter filter)
    {
        var (scope, errorResult) = await ResolveAuthorizedScopeAsync(filter, requireManager: false);
        if (errorResult != null || scope == null)
        {
            return errorResult ?? NotFound(new { message = SemesterNotFoundMessage });
        }

        var payload = await SessionAuditReportBuilder.BuildTeacherSessionLogAsync(Context, scope);
        return Ok(payload);
    }

    [HttpGet("student-report-card")]
    public async Task<IActionResult> GetStudentReportCard([FromQuery] StudentReportCardQuery query)
    {
        var filter = new ReportQueryFilter
        {
            SemesterId = query.SemesterId,
            FromPeriodId = query.FromPeriodId,
            ToPeriodId = query.ToPeriodId,
            ClassId = query.ClassId
        };

        var (scope, errorResult) = await ResolveAuthorizedScopeAsync(filter, requireManager: false);
        if (errorResult != null || scope == null)
        {
            return errorResult ?? NotFound(new { message = SemesterNotFoundMessage });
        }

        var card = await StudentReportCardBuilder.BuildAsync(Context, scope, query.StudentId);
        if (card == null)
        {
            return NotFound(new { message = "Không tìm thấy hồ sơ học sinh trong phạm vi lớp được phân quyền." });
        }

        return Ok(card);
    }

    private async Task<object?> LoadCenterPaymentBankInfoAsync(int centerId)
    {
        var center = await Context.Centers
            .IgnoreQueryFilters()
            .AsNoTracking()
            .FirstOrDefaultAsync(c => c.Id == centerId);

        if (center == null)
        {
            return null;
        }

        var hasPayOs = !string.IsNullOrWhiteSpace(center.PayOSClientId)
            && !string.IsNullOrWhiteSpace(center.PayOSApiKey)
            && !string.IsNullOrWhiteSpace(center.PayOSChecksumKey);

        return new
        {
            centerName = center.Name,
            bankName = center.BankName ?? string.Empty,
            bankAccountNumber = center.BankAccountNumber ?? string.Empty,
            bankAccountName = center.BankAccountName ?? string.Empty,
            paymentQrCode = center.PaymentQrCode ?? string.Empty,
            hasPayOsConfigured = hasPayOs
        };
    }

    private async Task<(ScopedReportScope? Scope, IActionResult? ErrorResult)> ResolveAuthorizedScopeAsync(
        ReportQueryFilter filter,
        bool requireManager)
    {
        var user = await GetCurrentUserAsync();
        if (user == null)
        {
            return (null, Unauthorized());
        }

        if (!IsStaffUser(user))
        {
            return (null, Forbid());
        }

        if (requireManager && user.Role != UserRoles.Manager)
        {
            return (null, Forbid());
        }

        var classesQuery = user.Role == UserRoles.Teacher
            ? ScopeClassesForTeacher(Context.Classes.AsNoTracking(), user)
            : Context.Classes.AsNoTracking().AsQueryable();

        var scope = await ReportDataContextLoader.LoadScopeAsync(
            Context,
            user,
            classesQuery,
            filter);

        if (scope == null)
        {
            return (null, NotFound(new { message = SemesterNotFoundMessage }));
        }

        return (scope, null);
    }

    private static int CountActiveStudentsInPeriods(
        Class cls,
        IEnumerable<StudentClass> classStudents,
        IReadOnlyList<TuitionPeriod> periods,
        IReadOnlyDictionary<(int StudentId, int ClassId), List<StudentClassEnrollment>> enrollmentLookup)
    {
        var activeCount = 0;
        foreach (var sc in classStudents)
        {
            var rowEnrollments = enrollmentLookup.TryGetValue((sc.StudentId, sc.ClassId), out var found)
                ? found
                : [];

            var fallbackStart = string.IsNullOrWhiteSpace(sc.StartMonth)
                ? sc.Student!.StartMonth
                : sc.StartMonth;

            var isActive = periods.Any(p =>
                ReportDataContextLoader.IsStudentActiveInPeriod(
                    p,
                    cls.StartDate,
                    cls.EndDate,
                    rowEnrollments,
                    fallbackStart));

            if (isActive)
            {
                activeCount++;
            }
        }

        return activeCount;
    }

    private sealed record PaymentClassificationContext(
        TuitionPeriod Period,
        IReadOnlyDictionary<(int StudentId, int ClassId), List<StudentClassEnrollment>> Enrollments,
        IReadOnlyDictionary<(int StudentId, int ClassId), TuitionPayment> Payments,
        IReadOnlyDictionary<(int StudentId, int ClassId), TuitionAdjustment> Adjustments,
        List<object> Paid,
        List<object> Partial,
        List<object> Unpaid);

    private static (List<object> Paid, List<object> Partial, List<object> Unpaid) ClassifyPaymentStatuses(
        IReadOnlyList<StudentClass> studentClasses,
        TuitionPeriod period,
        IReadOnlyDictionary<(int StudentId, int ClassId), List<StudentClassEnrollment>> enrollmentLookup,
        IReadOnlyDictionary<(int StudentId, int ClassId), TuitionPayment> paymentDict,
        IReadOnlyDictionary<(int StudentId, int ClassId), TuitionAdjustment> adjustmentDict)
    {
        var ctx = new PaymentClassificationContext(
            period,
            enrollmentLookup,
            paymentDict,
            adjustmentDict,
            [],
            [],
            []);

        foreach (var sc in studentClasses)
        {
            ClassifySingleStudentPayment(sc, ctx);
        }

        return (ctx.Paid, ctx.Partial, ctx.Unpaid);
    }

    private static void ClassifySingleStudentPayment(StudentClass sc, PaymentClassificationContext ctx)
    {
        var cls = sc.Class!;
        var student = sc.Student!;
        var key = (sc.StudentId, sc.ClassId);
        var rowEnrollments = ctx.Enrollments.TryGetValue(key, out var found) ? found : [];
        var fallbackStart = string.IsNullOrWhiteSpace(sc.StartMonth) ? student.StartMonth : sc.StartMonth;

        var isActive = ReportDataContextLoader.IsStudentActiveInPeriod(
            ctx.Period,
            cls.StartDate,
            cls.EndDate,
            rowEnrollments,
            fallbackStart);

        if (!isActive)
        {
            return;
        }

        var adjustment = ctx.Adjustments.TryGetValue(key, out var adjVal) ? adjVal : null;
        var amountDue = adjustment == null
            ? cls.TuitionFee
            : TuitionCalculationService.CalculateAdjustedTuition(
                cls.TuitionFee,
                adjustment.AdjustmentType,
                adjustment.AdjustmentValue);

        var amountPaid = ctx.Payments.TryGetValue(key, out var payment) ? payment.AmountPaid : 0m;

        if (amountDue <= 0m)
        {
            ctx.Paid.Add(new
            {
                studentId = sc.StudentId,
                studentName = student.Name,
                classId = sc.ClassId,
                className = cls.Name,
                amountDue,
                amountPaid = 0m,
                notes = string.IsNullOrWhiteSpace(adjustment?.Note) ? "Miễn học phí" : adjustment.Note,
                paidAt = (DateTime?)null,
                adjustmentType = adjustment?.AdjustmentType ?? AdjustmentTypes.Free,
                adjustmentValue = adjustment?.AdjustmentValue ?? 0m,
                adjustmentNote = adjustment?.Note ?? string.Empty,
                isWaived = true
            });
            return;
        }

        if (amountPaid >= amountDue)
        {
            ctx.Paid.Add(new
            {
                studentId = sc.StudentId,
                studentName = student.Name,
                classId = sc.ClassId,
                className = cls.Name,
                amountDue,
                amountPaid,
                notes = payment?.Notes ?? string.Empty,
                paidAt = payment?.PaidAt,
                adjustmentType = adjustment?.AdjustmentType ?? AdjustmentTypes.None,
                adjustmentValue = adjustment?.AdjustmentValue ?? 0m,
                adjustmentNote = adjustment?.Note ?? string.Empty
            });
            return;
        }

        if (amountPaid > 0m)
        {
            ctx.Partial.Add(new
            {
                studentId = sc.StudentId,
                studentName = student.Name,
                classId = sc.ClassId,
                className = cls.Name,
                amountDue,
                amountPaid,
                amountRemaining = amountDue - amountPaid,
                notes = payment?.Notes ?? string.Empty,
                paidAt = payment?.PaidAt,
                adjustmentType = adjustment?.AdjustmentType ?? AdjustmentTypes.None,
                adjustmentValue = adjustment?.AdjustmentValue ?? 0m,
                adjustmentNote = adjustment?.Note ?? string.Empty
            });
            return;
        }

        ctx.Unpaid.Add(new
        {
            studentId = sc.StudentId,
            studentName = student.Name,
            classId = sc.ClassId,
            className = cls.Name,
            amountDue,
            amountRemaining = amountDue,
            adjustmentType = adjustment?.AdjustmentType ?? AdjustmentTypes.None,
            adjustmentValue = adjustment?.AdjustmentValue ?? 0m,
            adjustmentNote = adjustment?.Note ?? string.Empty
        });
    }
}
