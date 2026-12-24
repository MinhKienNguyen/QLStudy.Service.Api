using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using QLStudy.Domain.Constants;
using QLStudy.Domain.Entities;
using QLStudy.Domain.Services;
using QLStudy.Infrastructure.Data;
using QLStudy.Service.Api.Authentication;
using QLStudy.Service.Api.Services.Security;

namespace QLStudy.API.Controllers;

[ApiController]
[Route("api/[controller]")]
[Authorize]
[RequireScreenPermission(ScreenKeys.Tuition)]
public class TuitionController : BaseApiController
{
    private readonly ISecurityAuditService _auditService;

    public TuitionController(QLStudyDbContext context, ISecurityAuditService auditService)
        : base(context)
    {
        _auditService = auditService;
    }

    public sealed record PaymentUpdateDto(
        int StudentId,
        int ClassId,
        int PeriodId,
        decimal Amount,
        string? Notes);

    public sealed record TuitionAdjustmentDto(
        int StudentId,
        int ClassId,
        int PeriodId,
        string AdjustmentType,
        decimal AdjustmentValue,
        string? Note);

    [HttpPost("payment")]
    public async Task<IActionResult> SavePayment([FromBody] PaymentUpdateDto dto)
    {
        var user = await GetCurrentUserAsync();
        if (user == null)
        {
            return Unauthorized();
        }

        if (!await CanStaffAccessClassAsync(user, dto.ClassId))
        {
            return ForbiddenMessage("Bạn không có quyền cập nhật học phí của lớp học này.");
        }

        var validationError = await ValidateTuitionTargetAsync(dto.StudentId, dto.ClassId, dto.PeriodId);
        if (validationError != null)
        {
            return BadRequest(new { message = validationError });
        }

        var existingPayments = await Context.TuitionPayments
            .Where(p =>
                p.StudentId == dto.StudentId
                && p.ClassId == dto.ClassId
                && p.TuitionPeriodId == dto.PeriodId)
            .ToListAsync();

        var cleanNotes = dto.Notes?.Trim() ?? string.Empty;
        if (dto.Amount <= 0)
        {
            if (existingPayments.Count > 0)
            {
                var oldPaid = existingPayments.Sum(p => p.AmountPaid);
                _auditService.Enqueue(new AuditEventPayload(
                    SecurityAuditEvents.TuitionModified,
                    $"Xóa khoản đã thu {oldPaid:N0}k của học sinh #{dto.StudentId} (Lớp #{dto.ClassId}, Kỳ #{dto.PeriodId}).",
                    AuditSeverities.Warning,
                    $"Student#{dto.StudentId}"));

                Context.TuitionPayments.RemoveRange(existingPayments);
                await Context.SaveChangesAsync();
            }

            return Ok(new
            {
                message = "Đã xóa ghi nhận đóng học phí.",
                amountPaid = 0m,
                notes = string.Empty,
                paidAt = (DateTime?)null
            });
        }

        var primary = existingPayments.FirstOrDefault();
        if (existingPayments.Count > 1)
        {
            Context.TuitionPayments.RemoveRange(existingPayments.Skip(1));
        }

        var now = DateTime.UtcNow;
        if (primary != null)
        {
            if (dto.Amount < primary.AmountPaid)
            {
                _auditService.Enqueue(new AuditEventPayload(
                    SecurityAuditEvents.TuitionModified,
                    $"Giảm số tiền đã thu từ {primary.AmountPaid:N0}k xuống {dto.Amount:N0}k "
                        + $"(HS #{dto.StudentId}, Lớp #{dto.ClassId}, Kỳ #{dto.PeriodId}).",
                    AuditSeverities.Warning,
                    $"Student#{dto.StudentId}"));
            }

            primary.AmountPaid = dto.Amount;
            primary.Notes = cleanNotes;
            primary.PaidAt = now;
        }
        else
        {
            primary = new TuitionPayment
            {
                StudentId = dto.StudentId,
                ClassId = dto.ClassId,
                TuitionPeriodId = dto.PeriodId,
                AmountPaid = dto.Amount,
                Notes = cleanNotes,
                PaidAt = now
            };
            Context.TuitionPayments.Add(primary);
        }

        await Context.SaveChangesAsync();

        return Ok(new
        {
            message = "Cập nhật học phí thành công.",
            amountPaid = primary.AmountPaid,
            notes = primary.Notes,
            paidAt = primary.PaidAt
        });
    }

    [HttpPost("adjustment")]
    public async Task<IActionResult> SaveAdjustment([FromBody] TuitionAdjustmentDto dto)
    {
        var user = await GetCurrentUserAsync();
        if (user == null)
        {
            return Unauthorized();
        }

        if (!await CanStaffAccessClassAsync(user, dto.ClassId))
        {
            return ForbiddenMessage("Bạn không có quyền cập nhật miễn giảm học phí của lớp học này.");
        }

        var targetClass = await Context.Classes.FirstOrDefaultAsync(c => c.Id == dto.ClassId);
        if (targetClass == null)
        {
            return BadRequest(new { message = "Lớp học không tồn tại." });
        }

        var validationError = await ValidateTuitionTargetAsync(dto.StudentId, dto.ClassId, dto.PeriodId);
        if (validationError != null)
        {
            return BadRequest(new { message = validationError });
        }

        if (!AdjustmentTypes.IsValid(dto.AdjustmentType))
        {
            return BadRequest(new { message = "Loại điều chỉnh học phí không hợp lệ." });
        }

        var existing = await Context.TuitionAdjustments
            .FirstOrDefaultAsync(a =>
                a.StudentId == dto.StudentId
                && a.ClassId == dto.ClassId
                && a.TuitionPeriodId == dto.PeriodId);

        if (dto.AdjustmentType == AdjustmentTypes.None)
        {
            if (existing != null)
            {
                Context.TuitionAdjustments.Remove(existing);
                await Context.SaveChangesAsync();
            }

            return Ok(BuildAdjustmentResponse(
                dto.StudentId,
                dto.ClassId,
                dto.PeriodId,
                AdjustmentTypes.None,
                0,
                string.Empty,
                targetClass.TuitionFee));
        }

        var cleanValue = dto.AdjustmentType == AdjustmentTypes.Free ? 0 : Math.Max(0, dto.AdjustmentValue);
        var cleanNote = dto.Note?.Trim() ?? string.Empty;

        if (existing == null)
        {
            existing = new TuitionAdjustment
            {
                StudentId = dto.StudentId,
                ClassId = dto.ClassId,
                TuitionPeriodId = dto.PeriodId,
                CreatedAt = DateTime.UtcNow
            };
            Context.TuitionAdjustments.Add(existing);
        }

        existing.AdjustmentType = dto.AdjustmentType;
        existing.AdjustmentValue = cleanValue;
        existing.Note = cleanNote;
        existing.UpdatedAt = DateTime.UtcNow;

        await Context.SaveChangesAsync();

        var amountDue = TuitionCalculationService.CalculateAdjustedTuition(
            targetClass.TuitionFee,
            existing.AdjustmentType,
            existing.AdjustmentValue);

        return Ok(BuildAdjustmentResponse(
            dto.StudentId,
            dto.ClassId,
            dto.PeriodId,
            existing.AdjustmentType,
            existing.AdjustmentValue,
            existing.Note,
            amountDue));
    }

    [HttpDelete("adjustment")]
    public async Task<IActionResult> DeleteAdjustment(
        [FromQuery] int studentId,
        [FromQuery] int classId,
        [FromQuery] int periodId)
    {
        var user = await GetCurrentUserAsync();
        if (user == null)
        {
            return Unauthorized();
        }

        if (!await CanStaffAccessClassAsync(user, classId))
        {
            return ForbiddenMessage("Bạn không có quyền cập nhật miễn giảm học phí của lớp học này.");
        }

        var targetClass = await Context.Classes.FirstOrDefaultAsync(c => c.Id == classId);
        if (targetClass == null)
        {
            return BadRequest(new { message = "Lớp học không tồn tại." });
        }

        var existing = await Context.TuitionAdjustments
            .FirstOrDefaultAsync(a =>
                a.StudentId == studentId
                && a.ClassId == classId
                && a.TuitionPeriodId == periodId);

        if (existing != null)
        {
            Context.TuitionAdjustments.Remove(existing);
            await Context.SaveChangesAsync();
        }

        return Ok(BuildAdjustmentResponse(
            studentId,
            classId,
            periodId,
            AdjustmentTypes.None,
            0,
            string.Empty,
            targetClass.TuitionFee));
    }

    private async Task<string?> ValidateTuitionTargetAsync(int studentId, int classId, int periodId)
    {
        if (!await Context.Students.AnyAsync(s => s.Id == studentId))
        {
            return "Học sinh không tồn tại.";
        }

        if (!await Context.TuitionPeriods.AnyAsync(p => p.Id == periodId))
        {
            return "Kỳ thu học phí không tồn tại.";
        }

        var enrolled = await Context.StudentClasses
            .AnyAsync(sc => sc.StudentId == studentId && sc.ClassId == classId);

        return enrolled ? null : "Học sinh không thuộc lớp học này.";
    }

    private static object BuildAdjustmentResponse(
        int studentId,
        int classId,
        int periodId,
        string adjustmentType,
        decimal adjustmentValue,
        string note,
        decimal amountDue) =>
        new
        {
            studentId,
            classId,
            periodId,
            adjustmentType,
            adjustmentValue,
            note,
            amountDue
        };
}
