using System.Globalization;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using QLStudy.Domain.Constants;
using QLStudy.Domain.Entities;
using QLStudy.Domain.Services;
using QLStudy.Infrastructure.Data;
using QLStudy.Service.Api.Authentication;
using QLStudy.Service.Api.Services.Reports;
using QLStudy.Service.Api.Services.Security;

namespace QLStudy.API.Controllers;

[ApiController]
[Route("api/student-portal")]
[Authorize]
public class StudentPortalActionsController : BaseApiController
{
    private const int MaxReceiptDataUrlLength = 750_000;
    private const string InvalidDateMessage = "Ngày không hợp lệ (định dạng yyyy-MM-dd).";

    private readonly ISecurityAuditService _auditService;

    public StudentPortalActionsController(
        QLStudyDbContext context,
        ISecurityAuditService auditService)
        : base(context)
    {
        _auditService = auditService;
    }

    public sealed record SubmitLeaveRequestDto(
        int StudentId,
        int ClassId,
        string LeaveDate,
        string Reason);

    public sealed record ReviewLeaveRequestDto(
        string Status,
        string? ReviewNote);

    public sealed record SaveLessonLogDto(
        int ClassId,
        string Date,
        string Topic,
        string Homework,
        string? MaterialUrl,
        string? TeacherNotes);

    public sealed record SubmitTransferConfirmationDto(
        int StudentId,
        int? ClassId,
        int TuitionPeriodId,
        decimal AmountVnd,
        string TransferNote,
        string? ReceiptImageDataUrl);

    public sealed record ReviewTransferConfirmationDto(
        string Status,
        string? ReviewNote);

    [HttpPost("leave-requests")]
    public async Task<IActionResult> SubmitLeaveRequest(
        [FromBody] SubmitLeaveRequestDto dto,
        CancellationToken cancellationToken)
    {
        var user = await GetCurrentUserAsync();
        if (user == null)
        {
            return Unauthorized();
        }

        if (!await CanAccessStudentForPortalActionAsync(user, dto.StudentId, cancellationToken))
        {
            return Forbid();
        }

        if (!TryParseUtcDate(dto.LeaveDate, out var leaveDateUtc))
        {
            return BadRequest(new { message = InvalidDateMessage });
        }

        var cleanReason = dto.Reason?.Trim() ?? string.Empty;
        if (cleanReason.Length < 2)
        {
            return BadRequest(new { message = "Vui lòng nhập lý do xin nghỉ phép." });
        }

        var enrolled = await Context.StudentClasses
            .AsNoTracking()
            .AnyAsync(sc => sc.StudentId == dto.StudentId && sc.ClassId == dto.ClassId, cancellationToken);
        if (!enrolled)
        {
            return BadRequest(new { message = "Học sinh không thuộc lớp học đã chọn." });
        }

        var nextDay = leaveDateUtc.AddDays(1);
        var existing = await Context.LeaveRequests
            .FirstOrDefaultAsync(
                r => r.StudentId == dto.StudentId
                     && r.ClassId == dto.ClassId
                     && r.LeaveDate >= leaveDateUtc
                     && r.LeaveDate < nextDay,
                cancellationToken);

        if (existing != null)
        {
            existing.Reason = cleanReason;
            existing.Status = EntityStatuses.Pending;
            existing.RequestedByUserId = user.Id;
            existing.RequestedByName = user.FullName;
            existing.CreatedAt = DateTime.UtcNow;
        }
        else
        {
            existing = new LeaveRequest
            {
                StudentId = dto.StudentId,
                ClassId = dto.ClassId,
                LeaveDate = leaveDateUtc,
                Reason = cleanReason,
                Status = EntityStatuses.Pending,
                RequestedByUserId = user.Id,
                RequestedByName = user.FullName,
                CreatedAt = DateTime.UtcNow
            };
            Context.LeaveRequests.Add(existing);
        }

        await Context.SaveChangesAsync(cancellationToken);
        return Ok(new { id = existing.Id, message = "Đã gửi đơn xin nghỉ phép tới Giáo viên phụ trách lớp." });
    }

    [HttpDelete("leave-requests/{id:int}")]
    public async Task<IActionResult> CancelLeaveRequest(int id, CancellationToken cancellationToken)
    {
        var user = await GetCurrentUserAsync();
        if (user == null)
        {
            return Unauthorized();
        }

        var item = await Context.LeaveRequests.FirstOrDefaultAsync(r => r.Id == id, cancellationToken);
        if (item == null)
        {
            return NotFound();
        }

        if (!await CanAccessStudentForPortalActionAsync(user, item.StudentId, cancellationToken))
        {
            return Forbid();
        }

        if (item.Status != EntityStatuses.Pending && user.Role != UserRoles.Manager)
        {
            return BadRequest(new { message = "Đơn xin phép đã được giáo viên xử lý nên không thể hủy." });
        }

        Context.LeaveRequests.Remove(item);
        await Context.SaveChangesAsync(cancellationToken);
        return NoContent();
    }

    [RequireScreenPermission(ScreenKeys.Attendance)]
    [HttpGet("class-session-context")]
    public async Task<IActionResult> GetClassSessionContext(
        [FromQuery] int classId,
        [FromQuery] string date,
        CancellationToken cancellationToken)
    {
        var user = await GetCurrentUserAsync();
        if (user == null)
        {
            return Unauthorized();
        }

        if (!await CanStaffAccessClassAsync(user, classId, cancellationToken))
        {
            return Forbid();
        }

        if (!TryParseUtcDate(date, out var parsedDate))
        {
            return BadRequest(new { message = InvalidDateMessage });
        }

        var nextDay = parsedDate.AddDays(1);
        var lessonLog = await Context.ClassLessonLogs
            .AsNoTracking()
            .FirstOrDefaultAsync(
                l => l.ClassId == classId && l.SessionDate >= parsedDate && l.SessionDate < nextDay,
                cancellationToken);

        var rawLeaves = await Context.LeaveRequests
            .AsNoTracking()
            .Where(r => r.ClassId == classId && r.LeaveDate >= parsedDate && r.LeaveDate < nextDay)
            .OrderByDescending(r => r.CreatedAt)
            .ToListAsync(cancellationToken);

        var studentIds = rawLeaves.Select(r => r.StudentId).Distinct().ToList();
        var studentNames = studentIds.Count == 0
            ? new Dictionary<int, string>()
            : await Context.Students
                .AsNoTracking()
                .Where(s => studentIds.Contains(s.Id))
                .Select(s => new { s.Id, s.Name })
                .ToDictionaryAsync(s => s.Id, s => s.Name, cancellationToken);

        var leaves = rawLeaves
            .Select(r => new
            {
                id = r.Id,
                studentId = r.StudentId,
                studentName = studentNames.TryGetValue(r.StudentId, out var sName) ? sName : $"HS #{r.StudentId}",
                reason = r.Reason,
                status = r.Status,
                requestedByName = r.RequestedByName,
                reviewNote = r.ReviewNote ?? string.Empty
            })
            .ToList();

        return Ok(new
        {
            lessonLog = lessonLog == null
                ? null
                : new
                {
                    id = lessonLog.Id,
                    topic = lessonLog.Topic,
                    homework = lessonLog.Homework,
                    materialUrl = lessonLog.MaterialUrl ?? string.Empty,
                    teacherNotes = lessonLog.TeacherNotes ?? string.Empty,
                    updatedByName = lessonLog.UpdatedByName,
                    updatedAt = lessonLog.UpdatedAt
                },
            leaveRequests = leaves
        });
    }

    [RequireScreenPermission(ScreenKeys.Attendance)]
    [HttpPut("lesson-log")]
    public async Task<IActionResult> SaveLessonLog(
        [FromBody] SaveLessonLogDto dto,
        CancellationToken cancellationToken)
    {
        var user = await GetCurrentUserAsync();
        if (user == null)
        {
            return Unauthorized();
        }

        if (!await CanStaffAccessClassAsync(user, dto.ClassId, cancellationToken))
        {
            return Forbid();
        }

        if (!TryParseUtcDate(dto.Date, out var parsedDate))
        {
            return BadRequest(new { message = InvalidDateMessage });
        }

        var nextDay = parsedDate.AddDays(1);
        var existing = await Context.ClassLessonLogs
            .FirstOrDefaultAsync(
                l => l.ClassId == dto.ClassId && l.SessionDate >= parsedDate && l.SessionDate < nextDay,
                cancellationToken);

        var topic = dto.Topic?.Trim() ?? string.Empty;
        var homework = dto.Homework?.Trim() ?? string.Empty;
        var materialUrl = string.IsNullOrWhiteSpace(dto.MaterialUrl) ? null : dto.MaterialUrl.Trim();
        var notes = string.IsNullOrWhiteSpace(dto.TeacherNotes) ? null : dto.TeacherNotes.Trim();

        if (topic.Length == 0 && homework.Length == 0 && materialUrl == null && notes == null)
        {
            if (existing != null)
            {
                Context.ClassLessonLogs.Remove(existing);
                await Context.SaveChangesAsync(cancellationToken);
            }

            return Ok(new { message = "Đã xóa sổ đầu bài của ca học này." });
        }

        if (existing == null)
        {
            existing = new ClassLessonLog
            {
                ClassId = dto.ClassId,
                SessionDate = parsedDate
            };
            Context.ClassLessonLogs.Add(existing);
        }

        existing.Topic = topic;
        existing.Homework = homework;
        existing.MaterialUrl = materialUrl;
        existing.TeacherNotes = notes;
        existing.UpdatedByName = user.FullName;
        existing.UpdatedAt = DateTime.UtcNow;

        await Context.SaveChangesAsync(cancellationToken);
        return Ok(new
        {
            id = existing.Id,
            message = "Đã lưu Sổ đầu bài & đồng bộ BTVN sang cổng Học sinh / Phụ huynh."
        });
    }

    [RequireScreenPermission(ScreenKeys.Attendance)]
    [HttpPost("leave-requests/{id:int}/review")]
    public async Task<IActionResult> ReviewLeaveRequest(
        int id,
        [FromBody] ReviewLeaveRequestDto dto,
        CancellationToken cancellationToken)
    {
        var user = await GetCurrentUserAsync();
        if (user == null)
        {
            return Unauthorized();
        }

        var item = await Context.LeaveRequests.FirstOrDefaultAsync(r => r.Id == id, cancellationToken);
        if (item == null)
        {
            return NotFound();
        }

        if (!await CanStaffAccessClassAsync(user, item.ClassId, cancellationToken))
        {
            return Forbid();
        }

        var status = dto.Status == EntityStatuses.Rejected
            ? EntityStatuses.Rejected
            : EntityStatuses.Approved;

        item.Status = status;
        item.ReviewedByName = user.FullName;
        item.ReviewNote = string.IsNullOrWhiteSpace(dto.ReviewNote) ? null : dto.ReviewNote.Trim();
        item.ReviewedAt = DateTime.UtcNow;

        await Context.SaveChangesAsync(cancellationToken);
        return Ok(new { message = "Đã cập nhật trạng thái đơn xin nghỉ phép.", status });
    }

    [HttpPost("transfer-confirmations")]
    public async Task<IActionResult> SubmitTransferConfirmation(
        [FromBody] SubmitTransferConfirmationDto dto,
        CancellationToken cancellationToken)
    {
        var user = await GetCurrentUserAsync();
        if (user == null)
        {
            return Unauthorized();
        }

        if (!await CanAccessStudentForPortalActionAsync(user, dto.StudentId, cancellationToken))
        {
            return Forbid();
        }

        if (dto.AmountVnd < 1000)
        {
            return BadRequest(new { message = "Số tiền xác nhận chuyển khoản tối thiểu là 1.000đ." });
        }

        if (!string.IsNullOrEmpty(dto.ReceiptImageDataUrl) && dto.ReceiptImageDataUrl.Length > MaxReceiptDataUrlLength)
        {
            return BadRequest(new { message = "Ảnh biên lai đính kèm không được vượt quá 512KB." });
        }

        var periodExists = await Context.TuitionPeriods
            .AsNoTracking()
            .AnyAsync(p => p.Id == dto.TuitionPeriodId, cancellationToken);
        if (!periodExists)
        {
            return BadRequest(new { message = "Kỳ học phí không tồn tại." });
        }

        var amountThousands = Math.Round(dto.AmountVnd / 1000m, 1);
        var item = new TuitionTransferConfirmation
        {
            StudentId = dto.StudentId,
            ClassId = dto.ClassId is > 0 ? dto.ClassId : null,
            TuitionPeriodId = dto.TuitionPeriodId,
            AmountThousands = amountThousands,
            TransferNote = dto.TransferNote?.Trim() ?? string.Empty,
            ReceiptImageDataUrl = string.IsNullOrWhiteSpace(dto.ReceiptImageDataUrl)
                ? null
                : dto.ReceiptImageDataUrl.Trim(),
            Status = EntityStatuses.Pending,
            SubmittedByName = user.FullName,
            CreatedAt = DateTime.UtcNow
        };

        Context.TuitionTransferConfirmations.Add(item);
        await Context.SaveChangesAsync(cancellationToken);

        return Ok(new
        {
            id = item.Id,
            message = "Đã gửi thông báo chuyển khoản tới Quản lý trung tâm để đối soát và gạch nợ."
        });
    }

    [Authorize(Roles = UserRoles.Manager)]
    [RequireScreenPermission(ScreenKeys.Tuition)]
    [HttpGet("transfer-confirmations")]
    public async Task<IActionResult> GetTransferConfirmations(
        [FromQuery] string status = "Pending",
        [FromQuery] int? semesterId = null,
        CancellationToken cancellationToken = default)
    {
        var query = Context.TuitionTransferConfirmations.AsNoTracking().AsQueryable();
        if (!string.Equals(status, "all", StringComparison.OrdinalIgnoreCase))
        {
            query = query.Where(t => t.Status == status);
        }

        if (semesterId.HasValue && semesterId.Value > 0)
        {
            var periodIds = await Context.TuitionPeriods
                .AsNoTracking()
                .Where(p => p.SemesterId == semesterId.Value)
                .Select(p => p.Id)
                .ToListAsync(cancellationToken);
            query = query.Where(t => periodIds.Contains(t.TuitionPeriodId));
        }

        var items = await query
            .OrderBy(t => t.Status == EntityStatuses.Pending ? 0 : 1)
            .ThenByDescending(t => t.CreatedAt)
            .Take(100)
            .ToListAsync(cancellationToken);

        var studentIds = items.Select(i => i.StudentId).Distinct().ToList();
        var students = studentIds.Count == 0
            ? new Dictionary<int, (string Name, string Phone)>()
            : await Context.Students
                .AsNoTracking()
                .Where(s => studentIds.Contains(s.Id))
                .Select(s => new { s.Id, s.Name, Phone = s.PhoneNumber ?? string.Empty })
                .ToDictionaryAsync(s => s.Id, s => (s.Name, s.Phone), cancellationToken);

        var periods = await Context.TuitionPeriods
            .AsNoTracking()
            .Select(p => new { p.Id, p.MonthName })
            .ToDictionaryAsync(p => p.Id, p => p.MonthName, cancellationToken);

        var classes = await Context.Classes
            .AsNoTracking()
            .Select(c => new { c.Id, c.Name })
            .ToDictionaryAsync(c => c.Id, c => c.Name, cancellationToken);

        var pendingTotal = await Context.TuitionTransferConfirmations
            .AsNoTracking()
            .CountAsync(t => t.Status == EntityStatuses.Pending, cancellationToken);

        var rows = items
            .Select(t =>
            {
                var stu = students.TryGetValue(t.StudentId, out var foundStu)
                    ? foundStu
                    : (Name: $"HS #{t.StudentId}", Phone: string.Empty);
                var clsName = t.ClassId.HasValue && classes.TryGetValue(t.ClassId.Value, out var foundCls)
                    ? foundCls
                    : "Gộp các lớp trong kỳ";
                var month = periods.TryGetValue(t.TuitionPeriodId, out var m) ? m : $"Kỳ #{t.TuitionPeriodId}";

                return new
                {
                    id = t.Id,
                    studentId = t.StudentId,
                    studentName = stu.Name,
                    phoneNumber = stu.Phone,
                    classId = t.ClassId,
                    className = clsName,
                    tuitionPeriodId = t.TuitionPeriodId,
                    monthName = month,
                    amountThousands = t.AmountThousands,
                    amountVnd = TuitionCalculationService.NormalizeVndAmount(t.AmountThousands),
                    transferNote = t.TransferNote,
                    receiptImageDataUrl = t.ReceiptImageDataUrl,
                    status = t.Status,
                    submittedByName = t.SubmittedByName,
                    reviewedByName = t.ReviewedByName,
                    reviewNote = t.ReviewNote,
                    createdAt = t.CreatedAt,
                    reviewedAt = t.ReviewedAt
                };
            })
            .ToList();

        return Ok(new { pendingCount = pendingTotal, items = rows });
    }

    [Authorize(Roles = UserRoles.Manager)]
    [RequireScreenPermission(ScreenKeys.Tuition)]
    [HttpPost("transfer-confirmations/{id:int}/review")]
    public async Task<IActionResult> ReviewTransferConfirmation(
        int id,
        [FromBody] ReviewTransferConfirmationDto dto,
        CancellationToken cancellationToken)
    {
        var user = await GetCurrentUserAsync();
        if (user == null)
        {
            return Unauthorized();
        }

        var item = await Context.TuitionTransferConfirmations
            .FirstOrDefaultAsync(t => t.Id == id, cancellationToken);
        if (item == null)
        {
            return NotFound();
        }

        if (item.Status != EntityStatuses.Pending)
        {
            return BadRequest(new { message = "Yêu cầu đối soát này đã được xử lý trước đó." });
        }

        var isApprove = !string.Equals(dto.Status, EntityStatuses.Rejected, StringComparison.OrdinalIgnoreCase);
        item.Status = isApprove ? EntityStatuses.Approved : EntityStatuses.Rejected;
        item.ReviewedByName = user.FullName;
        item.ReviewNote = string.IsNullOrWhiteSpace(dto.ReviewNote) ? null : dto.ReviewNote.Trim();
        item.ReviewedAt = DateTime.UtcNow;

        if (isApprove)
        {
            await ApplyApprovedTransferToPaymentsAsync(item, cancellationToken);
        }

        _auditService.Enqueue(new AuditEventPayload(
            SecurityAuditEvents.TransferConfirmationReviewed,
            $"{(isApprove ? "Duyệt gạch nợ" : "Từ chối")} xác nhận CK #{item.Id} "
            + $"({item.AmountThousands:N0}k • HS #{item.StudentId}).",
            AuditSeverities.Info,
            $"Transfer#{item.Id}"));

        await Context.SaveChangesAsync(cancellationToken);

        var msg = isApprove
            ? "Đã duyệt chuyển khoản và tự động gạch nợ vào Sổ thu học phí!"
            : "Đã từ chối xác nhận chuyển khoản.";
        return Ok(new { message = msg, status = item.Status });
    }

    private async Task ApplyApprovedTransferToPaymentsAsync(
        TuitionTransferConfirmation item,
        CancellationToken cancellationToken)
    {
        var noteTag = string.IsNullOrWhiteSpace(item.TransferNote)
            ? $"Duyệt CK VietQR #{item.Id}"
            : $"VietQR: {item.TransferNote}";

        if (item.ClassId is > 0)
        {
            await CreditSingleClassPaymentAsync(
                item.StudentId,
                item.ClassId.Value,
                item.TuitionPeriodId,
                item.AmountThousands,
                noteTag,
                cancellationToken);
            return;
        }

        var period = await Context.TuitionPeriods
            .AsNoTracking()
            .FirstOrDefaultAsync(p => p.Id == item.TuitionPeriodId, cancellationToken);
        if (period == null)
        {
            return;
        }

        var studentClasses = await Context.StudentClasses
            .AsNoTracking()
            .Include(sc => sc.Student)
            .Include(sc => sc.Class)
            .Where(sc => sc.StudentId == item.StudentId && sc.Class != null && sc.Class.SemesterId == period.SemesterId)
            .OrderBy(sc => sc.ClassId)
            .ToListAsync(cancellationToken);

        if (studentClasses.Count == 0)
        {
            return;
        }

        var remainingPool = item.AmountThousands;
        for (var i = 0; i < studentClasses.Count && remainingPool > 0m; i++)
        {
            var sc = studentClasses[i];
            var netDue = await ResolveClassPeriodRemainingAsync(sc, period, cancellationToken);
            var isLast = i == studentClasses.Count - 1;
            var toCredit = isLast ? remainingPool : Math.Min(remainingPool, Math.Max(0m, netDue));
            if (toCredit <= 0m)
            {
                continue;
            }

            await CreditSingleClassPaymentAsync(
                item.StudentId,
                sc.ClassId,
                period.Id,
                toCredit,
                noteTag,
                cancellationToken);
            remainingPool -= toCredit;
        }
    }

    private async Task<decimal> ResolveClassPeriodRemainingAsync(
        StudentClass sc,
        TuitionPeriod period,
        CancellationToken cancellationToken)
    {
        var enrollments = await Context.StudentClassEnrollments
            .AsNoTracking()
            .Where(e => e.StudentId == sc.StudentId && e.ClassId == sc.ClassId)
            .OrderBy(e => e.Id)
            .ToListAsync(cancellationToken);

        var fallback = string.IsNullOrWhiteSpace(sc.StartMonth) ? sc.Student!.StartMonth : sc.StartMonth;
        if (!ReportDataContextLoader.IsStudentActiveInPeriod(
                period,
                sc.Class!.StartDate,
                sc.Class.EndDate,
                enrollments,
                fallback))
        {
            return 0m;
        }

        var adj = await Context.TuitionAdjustments
            .AsNoTracking()
            .Where(a => a.StudentId == sc.StudentId
                        && a.ClassId == sc.ClassId
                        && a.TuitionPeriodId == period.Id)
            .OrderByDescending(a => a.Id)
            .FirstOrDefaultAsync(cancellationToken);

        var due = adj == null
            ? sc.Class.TuitionFee
            : TuitionCalculationService.CalculateAdjustedTuition(
                sc.Class.TuitionFee,
                adj.AdjustmentType,
                adj.AdjustmentValue);

        var paid = await Context.TuitionPayments
            .AsNoTracking()
            .Where(p => p.StudentId == sc.StudentId
                        && p.ClassId == sc.ClassId
                        && p.TuitionPeriodId == period.Id)
            .SumAsync(p => p.AmountPaid, cancellationToken);

        return Math.Max(0m, due - paid);
    }

    private async Task CreditSingleClassPaymentAsync(
        int studentId,
        int classId,
        int periodId,
        decimal addThousands,
        string noteTag,
        CancellationToken cancellationToken)
    {
        var existing = await Context.TuitionPayments
            .FirstOrDefaultAsync(
                p => p.StudentId == studentId && p.ClassId == classId && p.TuitionPeriodId == periodId,
                cancellationToken);

        if (existing != null)
        {
            existing.AmountPaid += addThousands;
            existing.PaidAt = DateTime.UtcNow;
            existing.Notes = string.IsNullOrWhiteSpace(existing.Notes)
                ? noteTag
                : $"{existing.Notes}; {noteTag}";
            return;
        }

        Context.TuitionPayments.Add(new TuitionPayment
        {
            StudentId = studentId,
            ClassId = classId,
            TuitionPeriodId = periodId,
            AmountPaid = addThousands,
            Notes = noteTag,
            PaidAt = DateTime.UtcNow
        });
    }

    private async Task<bool> CanAccessStudentForPortalActionAsync(
        User user,
        int studentId,
        CancellationToken cancellationToken)
    {
        if (user.Role == UserRoles.Manager)
        {
            return await Context.Students.AsNoTracking().AnyAsync(s => s.Id == studentId, cancellationToken);
        }

        return CanStudentOrParentAccessStudent(user, studentId);
    }

    private static bool TryParseUtcDate(string? raw, out DateTime utcDate)
    {
        utcDate = default;
        if (string.IsNullOrWhiteSpace(raw)
            || !DateTime.TryParseExact(
                raw.Trim(),
                AuthConstants.IsoDateFormat,
                CultureInfo.InvariantCulture,
                DateTimeStyles.None,
                out var parsed))
        {
            return false;
        }

        utcDate = DateTime.SpecifyKind(parsed.Date, DateTimeKind.Utc);
        return true;
    }
}
