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

    public ReportsController(QLStudyDbContext context)
        : base(context)
    {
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

        var classesQuery = Context.Classes.AsNoTracking().AsQueryable();
        if (user.Role == UserRoles.Teacher)
        {
            classesQuery = ScopeClassesForTeacher(classesQuery, user);
        }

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
                var semClassIds = scopedClasses
                    .Where(c => c.SemesterId == sem.Id)
                    .Select(c => c.Id)
                    .ToHashSet();

                var distinctStudents = studentLinks
                    .Where(sc => classSemesterMap.TryGetValue(sc.ClassId, out var sId) && sId == sem.Id)
                    .Select(sc => sc.StudentId)
                    .Distinct()
                    .Count();

                return new
                {
                    semesterId = sem.Id,
                    semesterName = sem.Name,
                    totalClasses = semClassIds.Count,
                    totalStudents = distinctStudents
                };
            })
            .ToList();

        return Ok(summary);
    }

    [HttpGet("monthly-revenue")]
    public async Task<IActionResult> GetMonthlyRevenue(
        [FromQuery] int semesterId,
        [FromQuery] int? fromPeriodId = null,
        [FromQuery] int? toPeriodId = null)
    {
        var (scope, errorResult) = await ResolveAuthorizedScopeAsync(semesterId, fromPeriodId, toPeriodId);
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
    public async Task<IActionResult> GetClassRevenue(
        [FromQuery] int semesterId,
        [FromQuery] int? fromPeriodId = null,
        [FromQuery] int? toPeriodId = null)
    {
        var (scope, errorResult) = await ResolveAuthorizedScopeAsync(semesterId, fromPeriodId, toPeriodId);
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

    [HttpGet("payment-status")]
    public async Task<IActionResult> GetPaymentStatus([FromQuery] int semesterId, [FromQuery] int periodId)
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

        var period = await Context.TuitionPeriods.AsNoTracking().FirstOrDefaultAsync(p => p.Id == periodId);
        if (period == null || period.SemesterId != semesterId)
        {
            return BadRequest(new { message = "Kỳ thu hoặc học kỳ không hợp lệ." });
        }

        var queryStudentClasses = Context.StudentClasses
            .AsNoTracking()
            .Include(sc => sc.Student)
            .Include(sc => sc.Class)
            .Where(sc => sc.Class != null && sc.Class.SemesterId == semesterId);

        if (user.Role == UserRoles.Teacher)
        {
            var accessibleClassIds = await ScopeClassesForTeacher(Context.Classes, user)
                .Select(c => c.Id)
                .ToListAsync();

            queryStudentClasses = queryStudentClasses.Where(sc => accessibleClassIds.Contains(sc.ClassId));
        }

        var studentClasses = await queryStudentClasses
            .OrderBy(sc => sc.Class!.Name)
            .ThenBy(sc => sc.Student!.Name)
            .ToListAsync();

        var allowedClassIds = studentClasses.Select(sc => sc.ClassId).Distinct().ToList();
        var allowedStudentIds = studentClasses.Select(sc => sc.StudentId).Distinct().ToList();

        var enrollments = allowedClassIds.Count == 0
            ? []
            : await Context.StudentClassEnrollments
                .AsNoTracking()
                .Where(e => allowedClassIds.Contains(e.ClassId) && allowedStudentIds.Contains(e.StudentId))
                .ToListAsync();

        var enrollmentLookup = enrollments
            .GroupBy(e => (e.StudentId, e.ClassId))
            .ToDictionary(g => g.Key, g => g.ToList());

        var payments = allowedClassIds.Count == 0
            ? []
            : await Context.TuitionPayments
                .AsNoTracking()
                .Where(p => p.TuitionPeriodId == periodId && allowedClassIds.Contains(p.ClassId))
                .ToListAsync();

        var adjustments = allowedClassIds.Count == 0
            ? []
            : await Context.TuitionAdjustments
                .AsNoTracking()
                .Where(a => a.TuitionPeriodId == periodId && allowedClassIds.Contains(a.ClassId))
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
    public async Task<IActionResult> GetFinancialAnalytics(
        [FromQuery] int semesterId,
        [FromQuery] int? fromPeriodId = null,
        [FromQuery] int? toPeriodId = null)
    {
        var (scope, errorResult) = await ResolveAuthorizedScopeAsync(semesterId, fromPeriodId, toPeriodId);
        if (errorResult != null || scope == null)
        {
            return errorResult ?? NotFound(new { message = SemesterNotFoundMessage });
        }

        var hasExplicitFilter = fromPeriodId.HasValue || toPeriodId.HasValue;
        var report = await FinancialReportBuilder.BuildAsync(Context, scope, hasExplicitFilter);
        return Ok(report);
    }

    [HttpGet("enrollment-attendance")]
    public async Task<IActionResult> GetEnrollmentAndAttendanceAnalytics(
        [FromQuery] int semesterId,
        [FromQuery] int? fromPeriodId = null,
        [FromQuery] int? toPeriodId = null)
    {
        var (scope, errorResult) = await ResolveAuthorizedScopeAsync(semesterId, fromPeriodId, toPeriodId);
        if (errorResult != null || scope == null)
        {
            return errorResult ?? NotFound(new { message = SemesterNotFoundMessage });
        }

        var report = await EnrollmentAttendanceReportBuilder.BuildAsync(Context, scope);
        return Ok(report);
    }

    [HttpGet("teacher-academic")]
    public async Task<IActionResult> GetTeacherAndAcademicAnalytics(
        [FromQuery] int semesterId,
        [FromQuery] int? fromPeriodId = null,
        [FromQuery] int? toPeriodId = null)
    {
        var (scope, errorResult) = await ResolveAuthorizedScopeAsync(semesterId, fromPeriodId, toPeriodId);
        if (errorResult != null || scope == null)
        {
            return errorResult ?? NotFound(new { message = SemesterNotFoundMessage });
        }

        var report = await TeacherAcademicReportBuilder.BuildAsync(Context, scope);
        return Ok(report);
    }

    private async Task<(ScopedReportScope? Scope, IActionResult? ErrorResult)> ResolveAuthorizedScopeAsync(
        int semesterId,
        int? fromPeriodId,
        int? toPeriodId)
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

        var classesQuery = user.Role == UserRoles.Teacher
            ? ScopeClassesForTeacher(Context.Classes.AsNoTracking(), user)
            : Context.Classes.AsNoTracking().AsQueryable();

        var scope = await ReportDataContextLoader.LoadScopeAsync(
            Context,
            user,
            classesQuery,
            semesterId,
            fromPeriodId,
            toPeriodId);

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
