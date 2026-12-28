using System.Globalization;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using QLStudy.Domain.Constants;
using QLStudy.Domain.Entities;
using QLStudy.Infrastructure.Data;
using QLStudy.Service.Api.Authentication;
using QLStudy.Service.Api.Services.Security;
using QLStudy.Service.Api.Services.Users;

namespace QLStudy.API.Controllers;

[ApiController]
[Route("api/[controller]")]
[Authorize]
[RequireScreenPermission(ScreenKeys.Admissions)]
public class AdmissionsController : BaseApiController
{
    private readonly ISecurityAuditService _auditService;

    public AdmissionsController(
        QLStudyDbContext context,
        ISecurityAuditService auditService)
        : base(context)
    {
        _auditService = auditService;
    }

    public sealed class AdmissionLeadSaveDto
    {
        public string StudentName { get; set; } = string.Empty;
        public string PhoneNumber { get; set; } = string.Empty;
        public string? ParentName { get; set; }
        public string? GradeOrNote { get; set; }
        public int? TargetSubjectId { get; set; }
        public int? TrialClassId { get; set; }
        public string? TrialDate { get; set; }
        public string Status { get; set; } = AdmissionStatuses.New;
        public string? TeacherFeedback { get; set; }
    }

    public sealed class ConvertLeadDto
    {
        public List<int> ClassIds { get; set; } = [];
        public string StartMonth { get; set; } = string.Empty;
        public string? Email { get; set; }
        public bool CreateParentAccount { get; set; } = true;
    }

    [HttpGet]
    public async Task<IActionResult> GetLeads(
        [FromQuery] string status = "all",
        [FromQuery] string? search = null,
        CancellationToken cancellationToken = default)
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

        var allLeads = await Context.AdmissionLeads
            .AsNoTracking()
            .OrderByDescending(l => l.UpdatedAt)
            .ThenByDescending(l => l.Id)
            .ToListAsync(cancellationToken);

        var subjects = await Context.Subjects
            .AsNoTracking()
            .Select(s => new { s.Id, s.Name })
            .ToDictionaryAsync(s => s.Id, s => s.Name, cancellationToken);

        var classes = await Context.Classes
            .AsNoTracking()
            .Select(c => new { c.Id, c.Name })
            .ToDictionaryAsync(c => c.Id, c => c.Name, cancellationToken);

        var summary = new
        {
            totalCount = allLeads.Count,
            newCount = allLeads.Count(l => l.Status == AdmissionStatuses.New),
            trialScheduledCount = allLeads.Count(l => l.Status == AdmissionStatuses.TrialScheduled),
            trialCompletedCount = allLeads.Count(l => l.Status == AdmissionStatuses.TrialCompleted),
            convertedCount = allLeads.Count(l => l.Status == AdmissionStatuses.Converted),
            droppedCount = allLeads.Count(l => l.Status == AdmissionStatuses.Dropped)
        };

        var filtered = allLeads.AsEnumerable();
        if (!string.Equals(status, "all", StringComparison.OrdinalIgnoreCase)
            && AdmissionStatuses.IsValid(status))
        {
            filtered = filtered.Where(l => l.Status == status);
        }

        var cleanSearch = search?.Trim() ?? string.Empty;
        if (cleanSearch.Length > 0)
        {
            filtered = filtered.Where(l =>
                l.StudentName.Contains(cleanSearch, StringComparison.OrdinalIgnoreCase)
                || l.PhoneNumber.Contains(cleanSearch, StringComparison.OrdinalIgnoreCase)
                || (l.ParentName != null && l.ParentName.Contains(cleanSearch, StringComparison.OrdinalIgnoreCase)));
        }

        var items = filtered
            .Select(l => new
            {
                id = l.Id,
                studentName = l.StudentName,
                phoneNumber = l.PhoneNumber,
                parentName = l.ParentName ?? string.Empty,
                gradeOrNote = l.GradeOrNote ?? string.Empty,
                targetSubjectId = l.TargetSubjectId,
                targetSubjectName = l.TargetSubjectId.HasValue
                    && subjects.TryGetValue(l.TargetSubjectId.Value, out var sub)
                    ? sub
                    : string.Empty,
                trialClassId = l.TrialClassId,
                trialClassName = l.TrialClassId.HasValue
                    && classes.TryGetValue(l.TrialClassId.Value, out var cls)
                    ? cls
                    : string.Empty,
                trialDate = l.TrialDate?.ToString(AuthConstants.IsoDateFormat) ?? string.Empty,
                status = l.Status,
                teacherFeedback = l.TeacherFeedback ?? string.Empty,
                convertedStudentId = l.ConvertedStudentId,
                createdAt = l.CreatedAt,
                updatedAt = l.UpdatedAt
            })
            .ToList();

        return Ok(new { summary, items });
    }

    [HttpPost]
    public async Task<IActionResult> CreateLead(
        [FromBody] AdmissionLeadSaveDto dto,
        CancellationToken cancellationToken)
    {
        var user = await GetCurrentUserAsync();
        if (user == null || !IsStaffUser(user))
        {
            return Forbid();
        }

        var cleanName = dto.StudentName?.Trim() ?? string.Empty;
        var cleanPhone = dto.PhoneNumber?.Trim() ?? string.Empty;
        if (cleanName.Length == 0 || cleanPhone.Length == 0)
        {
            return BadRequest(new { message = "Vui lòng nhập họ tên học sinh và số điện thoại liên hệ." });
        }

        var trialDateUtc = ParseOptionalUtcDate(dto.TrialDate);
        var resolvedStatus = AdmissionStatuses.IsValid(dto.Status) ? dto.Status : AdmissionStatuses.New;
        if (resolvedStatus == AdmissionStatuses.New && (dto.TrialClassId is > 0 || trialDateUtc.HasValue))
        {
            resolvedStatus = AdmissionStatuses.TrialScheduled;
        }

        var lead = new AdmissionLead
        {
            StudentName = cleanName,
            PhoneNumber = cleanPhone,
            ParentName = NullIfBlank(dto.ParentName),
            GradeOrNote = NullIfBlank(dto.GradeOrNote),
            TargetSubjectId = dto.TargetSubjectId is > 0 ? dto.TargetSubjectId : null,
            TrialClassId = dto.TrialClassId is > 0 ? dto.TrialClassId : null,
            TrialDate = trialDateUtc,
            Status = resolvedStatus,
            TeacherFeedback = NullIfBlank(dto.TeacherFeedback),
            CreatedAt = DateTime.UtcNow,
            UpdatedAt = DateTime.UtcNow
        };

        Context.AdmissionLeads.Add(lead);
        await Context.SaveChangesAsync(cancellationToken);

        return Ok(new { id = lead.Id, message = "Đã thêm hồ sơ tư vấn & học thử mới." });
    }

    [HttpPut("{id:int}")]
    public async Task<IActionResult> UpdateLead(
        int id,
        [FromBody] AdmissionLeadSaveDto dto,
        CancellationToken cancellationToken)
    {
        var user = await GetCurrentUserAsync();
        if (user == null || !IsStaffUser(user))
        {
            return Forbid();
        }

        var lead = await Context.AdmissionLeads.FirstOrDefaultAsync(l => l.Id == id, cancellationToken);
        if (lead == null)
        {
            return NotFound();
        }

        var cleanName = dto.StudentName?.Trim() ?? string.Empty;
        var cleanPhone = dto.PhoneNumber?.Trim() ?? string.Empty;
        if (cleanName.Length == 0 || cleanPhone.Length == 0)
        {
            return BadRequest(new { message = "Vui lòng nhập họ tên học sinh và số điện thoại liên hệ." });
        }

        lead.StudentName = cleanName;
        lead.PhoneNumber = cleanPhone;
        lead.ParentName = NullIfBlank(dto.ParentName);
        lead.GradeOrNote = NullIfBlank(dto.GradeOrNote);
        lead.TargetSubjectId = dto.TargetSubjectId is > 0 ? dto.TargetSubjectId : null;
        lead.TrialClassId = dto.TrialClassId is > 0 ? dto.TrialClassId : null;
        lead.TrialDate = ParseOptionalUtcDate(dto.TrialDate);
        if (AdmissionStatuses.IsValid(dto.Status))
        {
            lead.Status = dto.Status;
        }

        lead.TeacherFeedback = NullIfBlank(dto.TeacherFeedback);
        lead.UpdatedAt = DateTime.UtcNow;

        await Context.SaveChangesAsync(cancellationToken);
        return Ok(new { message = "Đã cập nhật hồ sơ tuyển sinh / học thử." });
    }

    [Authorize(Roles = UserRoles.Manager)]
    [HttpDelete("{id:int}")]
    public async Task<IActionResult> DeleteLead(int id, CancellationToken cancellationToken)
    {
        var lead = await Context.AdmissionLeads.FirstOrDefaultAsync(l => l.Id == id, cancellationToken);
        if (lead == null)
        {
            return NotFound();
        }

        Context.AdmissionLeads.Remove(lead);
        await Context.SaveChangesAsync(cancellationToken);
        return NoContent();
    }

    [Authorize(Roles = UserRoles.Manager)]
    [HttpPost("{id:int}/convert")]
    public async Task<IActionResult> ConvertToOfficialStudent(
        int id,
        [FromBody] ConvertLeadDto dto,
        CancellationToken cancellationToken)
    {
        var userCtx = GetCurrentUserContext();
        if (userCtx == null)
        {
            return Unauthorized();
        }

        var lead = await Context.AdmissionLeads.FirstOrDefaultAsync(l => l.Id == id, cancellationToken);
        if (lead == null)
        {
            return NotFound();
        }

        if (lead.ConvertedStudentId.HasValue)
        {
            return BadRequest(new { message = "Hồ sơ này đã được chuyển thành học sinh chính thức trước đó." });
        }

        var classIds = (dto.ClassIds ?? []).Where(c => c > 0).Distinct().ToList();
        if (classIds.Count == 0 && lead.TrialClassId is > 0)
        {
            classIds.Add(lead.TrialClassId.Value);
        }

        if (classIds.Count == 0)
        {
            return BadRequest(new { message = "Vui lòng chọn ít nhất một lớp học chính thức để xếp lớp." });
        }

        var validClassIds = await Context.Classes
            .AsNoTracking()
            .Where(c => classIds.Contains(c.Id))
            .Select(c => c.Id)
            .ToListAsync(cancellationToken);

        if (validClassIds.Count == 0)
        {
            return BadRequest(new { message = "Lớp học đã chọn không hợp lệ." });
        }

        var nowVn = DateTime.UtcNow.AddHours(7);
        var startMonth = string.IsNullOrWhiteSpace(dto.StartMonth)
            ? $"T{nowVn.Month}"
            : dto.StartMonth.Trim().ToUpperInvariant();

        var student = new Student
        {
            Name = lead.StudentName,
            PhoneNumber = lead.PhoneNumber,
            Email = NullIfBlank(dto.Email),
            StartMonth = startMonth
        };

        Context.Students.Add(student);
        await Context.SaveChangesAsync(cancellationToken);

        foreach (var clsId in validClassIds)
        {
            Context.StudentClasses.Add(new StudentClass
            {
                StudentId = student.Id,
                ClassId = clsId,
                StartMonth = startMonth
            });

            Context.StudentClassEnrollments.Add(new StudentClassEnrollment
            {
                StudentId = student.Id,
                ClassId = clsId,
                StartMonth = startMonth,
                Status = EntityStatuses.Active,
                Reason = "Chuyển từ danh sách học thử / tuyển sinh"
            });
        }

        lead.Status = AdmissionStatuses.Converted;
        lead.ConvertedStudentId = student.Id;
        lead.UpdatedAt = DateTime.UtcNow;

        _auditService.Enqueue(new AuditEventPayload(
            SecurityAuditEvents.AdmissionLeadConverted,
            $"Chuyển học sinh học thử '{student.Name}' thành Học sinh chính thức (#{student.Id}).",
            AuditSeverities.Info,
            student.Name));

        await Context.SaveChangesAsync(cancellationToken);

        if (dto.CreateParentAccount)
        {
            await FamilyAccountProvisioningService.ProvisionAsync(
                Context,
                userCtx.CenterId,
                new FamilyAccountProvisioningService.AutoProvisionRequest
                {
                    CreateParents = true,
                    CreateStudents = false,
                    PasswordMode = "Phone"
                },
                cancellationToken);
        }

        return Ok(new
        {
            studentId = student.Id,
            message = $"Đã chuyển '{student.Name}' thành Học sinh chính thức và xếp vào {validClassIds.Count} lớp!"
        });
    }

    private static DateTime? ParseOptionalUtcDate(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw))
        {
            return null;
        }

        if (DateTime.TryParseExact(
                raw.Trim(),
                AuthConstants.IsoDateFormat,
                CultureInfo.InvariantCulture,
                DateTimeStyles.None,
                out var parsed))
        {
            return DateTime.SpecifyKind(parsed.Date, DateTimeKind.Utc);
        }

        return null;
    }

    private static string? NullIfBlank(string? value) =>
        string.IsNullOrWhiteSpace(value) ? null : value.Trim();
}
