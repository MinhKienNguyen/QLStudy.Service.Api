using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using QLStudy.Domain.Constants;
using QLStudy.Domain.Entities;
using QLStudy.Domain.Services;
using QLStudy.Infrastructure.Data;
using QLStudy.Service.Api.Authentication;

namespace QLStudy.API.Controllers;

[ApiController]
[Route("api/[controller]")]
[Authorize]
public class PenaltiesController : BaseApiController
{
    public PenaltiesController(QLStudyDbContext context)
        : base(context)
    {
    }

    public sealed record PenaltyRuleDto(string Name, decimal DefaultAmount, bool IsActive);
    public sealed record StudentPenaltyDto(
        int StudentId,
        int ClassId,
        int PenaltyRuleId,
        string Date,
        decimal Amount,
        string? Note);

    [RequireScreenPermission(ScreenKeys.Penalties, ScreenKeys.Attendance)]
    [HttpGet("rules")]
    public async Task<IActionResult> GetRules()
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

        var rules = await Context.PenaltyRules
            .AsNoTracking()
            .OrderByDescending(r => r.IsActive)
            .ThenBy(r => r.Name)
            .ToListAsync();

        return Ok(rules);
    }

    [Authorize(Roles = UserRoles.Manager)]
    [RequireScreenPermission(ScreenKeys.Penalties)]
    [HttpPost("rules")]
    public async Task<IActionResult> CreateRule([FromBody] PenaltyRuleDto dto)
    {
        var user = await GetCurrentUserAsync();
        if (user == null)
        {
            return Unauthorized();
        }

        if (user.Role != UserRoles.Manager)
        {
            return Forbid();
        }

        var cleanName = dto.Name?.Trim() ?? string.Empty;
        if (cleanName.Length == 0)
        {
            return BadRequest(new { message = "Vui lòng nhập tên lỗi phạt." });
        }

        if (dto.DefaultAmount < 0)
        {
            return BadRequest(new { message = "Số tiền phạt không hợp lệ." });
        }

        var rule = new PenaltyRule
        {
            Name = cleanName,
            DefaultAmount = dto.DefaultAmount,
            IsActive = dto.IsActive
        };

        Context.PenaltyRules.Add(rule);
        await Context.SaveChangesAsync();
        return Ok(rule);
    }

    [Authorize(Roles = UserRoles.Manager)]
    [RequireScreenPermission(ScreenKeys.Penalties)]
    [HttpPut("rules/{id:int}")]
    public async Task<IActionResult> UpdateRule(int id, [FromBody] PenaltyRuleDto dto)
    {
        var user = await GetCurrentUserAsync();
        if (user == null)
        {
            return Unauthorized();
        }

        if (user.Role != UserRoles.Manager)
        {
            return Forbid();
        }

        var rule = await Context.PenaltyRules.FirstOrDefaultAsync(r => r.Id == id);
        if (rule == null)
        {
            return NotFound();
        }

        var cleanName = dto.Name?.Trim() ?? string.Empty;
        if (cleanName.Length == 0)
        {
            return BadRequest(new { message = "Vui lòng nhập tên lỗi phạt." });
        }

        if (dto.DefaultAmount < 0)
        {
            return BadRequest(new { message = "Số tiền phạt không hợp lệ." });
        }

        rule.Name = cleanName;
        rule.DefaultAmount = dto.DefaultAmount;
        rule.IsActive = dto.IsActive;

        await Context.SaveChangesAsync();
        return Ok(rule);
    }

    [Authorize(Roles = UserRoles.Manager)]
    [RequireScreenPermission(ScreenKeys.Penalties)]
    [HttpDelete("rules/{id:int}")]
    public async Task<IActionResult> DeleteRule(int id)
    {
        var user = await GetCurrentUserAsync();
        if (user == null)
        {
            return Unauthorized();
        }

        if (user.Role != UserRoles.Manager)
        {
            return Forbid();
        }

        var rule = await Context.PenaltyRules.FirstOrDefaultAsync(r => r.Id == id);
        if (rule == null)
        {
            return NotFound();
        }

        var inUse = await Context.StudentPenalties.AnyAsync(p => p.PenaltyRuleId == id);
        if (inUse)
        {
            return BadRequest(new { message = "Lỗi phạt này đã được sử dụng, chỉ có thể khóa thay vì xóa." });
        }

        Context.PenaltyRules.Remove(rule);
        await Context.SaveChangesAsync();
        return NoContent();
    }

    [RequireScreenPermission(ScreenKeys.Penalties)]
    [HttpGet]
    public async Task<IActionResult> GetPenalties(int? classId, string? date)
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

        var query = Context.StudentPenalties
            .AsNoTracking()
            .AsQueryable();

        if (classId.HasValue)
        {
            if (!await CanStaffAccessClassAsync(user, classId.Value))
            {
                return Forbid();
            }

            query = query.Where(p => p.ClassId == classId.Value);
        }
        else if (user.Role == UserRoles.Teacher)
        {
            var accessibleClassIds = await ScopeClassesForTeacher(Context.Classes, user)
                .Select(c => c.Id)
                .ToListAsync();

            query = query.Where(p => accessibleClassIds.Contains(p.ClassId));
        }

        if (!string.IsNullOrWhiteSpace(date))
        {
            if (!TryParseUtcDate(date, out var parsedDate))
            {
                return BadRequest(new { message = "Ngày phạt không hợp lệ." });
            }

            var nextDate = parsedDate.AddDays(1);
            query = query.Where(p => p.Date >= parsedDate && p.Date < nextDate);
        }

        var result = await query
            .OrderByDescending(p => p.Date)
            .ThenBy(p => p.Student!.Name)
            .Select(p => new
            {
                p.Id,
                p.StudentId,
                studentName = p.Student!.Name,
                p.ClassId,
                className = p.Class!.Name,
                p.PenaltyRuleId,
                ruleName = p.PenaltyRule!.Name,
                date = p.Date.ToString(AuthConstants.IsoDateFormat),
                p.Amount,
                p.Note
            })
            .ToListAsync();

        return Ok(result);
    }

    [RequireScreenPermission(ScreenKeys.Penalties)]
    [HttpPost]
    public async Task<IActionResult> CreatePenalty([FromBody] StudentPenaltyDto dto)
    {
        var user = await GetCurrentUserAsync();
        if (user == null)
        {
            return Unauthorized();
        }

        if (!await CanStaffAccessClassAsync(user, dto.ClassId))
        {
            return Forbid();
        }

        if (!TryParseUtcDate(dto.Date, out var parsedDate))
        {
            return BadRequest(new { message = "Ngày phạt không hợp lệ." });
        }

        if (dto.Amount < 0)
        {
            return BadRequest(new { message = "Số tiền phạt không hợp lệ." });
        }

        var studentInClass = await Context.StudentClasses
            .AnyAsync(sc => sc.StudentId == dto.StudentId && sc.ClassId == dto.ClassId);

        if (!studentInClass)
        {
            return BadRequest(new { message = "Học sinh không thuộc lớp đã chọn." });
        }

        var ruleExists = await Context.PenaltyRules
            .AnyAsync(r => r.Id == dto.PenaltyRuleId && r.IsActive);

        if (!ruleExists)
        {
            return BadRequest(new { message = "Lỗi phạt không tồn tại hoặc đang bị khóa." });
        }

        var penalty = new StudentPenalty
        {
            StudentId = dto.StudentId,
            ClassId = dto.ClassId,
            PenaltyRuleId = dto.PenaltyRuleId,
            Date = parsedDate,
            Amount = dto.Amount,
            Note = dto.Note?.Trim() ?? string.Empty,
            CreatedAt = DateTime.UtcNow
        };

        Context.StudentPenalties.Add(penalty);
        await Context.SaveChangesAsync();
        return Ok(penalty);
    }

    [RequireScreenPermission(ScreenKeys.Penalties)]
    [HttpDelete("{id:int}")]
    public async Task<IActionResult> DeletePenalty(int id)
    {
        var user = await GetCurrentUserAsync();
        if (user == null)
        {
            return Unauthorized();
        }

        var penalty = await Context.StudentPenalties.FirstOrDefaultAsync(p => p.Id == id);
        if (penalty == null)
        {
            return NotFound();
        }

        if (!await CanStaffAccessClassAsync(user, penalty.ClassId))
        {
            return Forbid();
        }

        Context.StudentPenalties.Remove(penalty);
        await Context.SaveChangesAsync();
        return NoContent();
    }

    [RequireScreenPermission(ScreenKeys.Penalties)]
    [HttpGet("summary")]
    public async Task<IActionResult> GetSummary(
        int semesterId,
        string mode = "week",
        string? from = null,
        string? to = null)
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

        var query = Context.StudentPenalties
            .AsNoTracking()
            .Where(p => p.Class != null && p.Class.SemesterId == semesterId);

        if (user.Role == UserRoles.Teacher)
        {
            var accessibleClassIds = await ScopeClassesForTeacher(Context.Classes, user)
                .Select(c => c.Id)
                .ToListAsync();

            query = query.Where(p => accessibleClassIds.Contains(p.ClassId));
        }

        if (!string.IsNullOrWhiteSpace(from))
        {
            if (!TryParseUtcDate(from, out var fromDate))
            {
                return BadRequest(new { message = "Từ ngày không hợp lệ." });
            }

            query = query.Where(p => p.Date >= fromDate);
        }

        if (!string.IsNullOrWhiteSpace(to))
        {
            if (!TryParseUtcDate(to, out var toDate))
            {
                return BadRequest(new { message = "Đến ngày không hợp lệ." });
            }

            var nextDate = toDate.AddDays(1);
            query = query.Where(p => p.Date < nextDate);
        }

        var items = await query
            .OrderByDescending(p => p.Date)
            .Select(p => new
            {
                p.Id,
                p.Amount,
                date = p.Date,
                studentName = p.Student!.Name,
                className = p.Class!.Name,
                ruleName = p.PenaltyRule!.Name,
                p.Note
            })
            .ToListAsync();

        var isMonthly = mode.Equals("month", StringComparison.OrdinalIgnoreCase);
        var grouped = items
            .GroupBy(p => isMonthly
                ? $"{p.date:yyyy-MM}"
                : $"{p.date.AddDays(-(((int)p.date.DayOfWeek + 6) % 7)):yyyy-MM-dd}")
            .Select(g => new
            {
                period = isMonthly ? $"Tháng {g.Key}" : $"Tuần từ {g.Key}",
                totalAmount = g.Sum(x => x.Amount),
                totalCount = g.Count(),
                students = g.GroupBy(x => x.studentName)
                    .Select(sg => new
                    {
                        studentName = sg.Key,
                        totalAmount = sg.Sum(x => x.Amount),
                        totalCount = sg.Count()
                    })
                    .OrderByDescending(x => x.totalAmount)
                    .ToList(),
                items = g.Select(x => new
                {
                    x.Id,
                    date = x.date.ToString(AuthConstants.IsoDateFormat),
                    x.studentName,
                    x.className,
                    x.ruleName,
                    x.Amount,
                    x.Note
                }).ToList()
            })
            .OrderByDescending(g => g.period)
            .ToList();

        return Ok(grouped);
    }

    private static bool TryParseUtcDate(string? date, out DateTime parsedDate)
    {
        if (AcademicMonthHelper.TryParseIsoDate(date, out parsedDate))
        {
            return true;
        }

        if (!string.IsNullOrWhiteSpace(date) && DateTime.TryParse(date, out var fallback))
        {
            parsedDate = DateTime.SpecifyKind(fallback.Date, DateTimeKind.Utc);
            return true;
        }

        parsedDate = default;
        return false;
    }
}
