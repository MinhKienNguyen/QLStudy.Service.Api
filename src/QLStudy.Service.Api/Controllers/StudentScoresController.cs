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
public class StudentScoresController : BaseApiController
{
    public StudentScoresController(QLStudyDbContext context)
        : base(context)
    {
    }

    public sealed record StudentScoreDto(
        int StudentId,
        int ClassId,
        string Date,
        string TestName,
        decimal Score,
        decimal MaxScore,
        string? Note);

    [HttpGet]
    public async Task<IActionResult> GetScores(int studentId, CancellationToken cancellationToken)
    {
        var user = await GetCurrentUserAsync();
        if (user == null)
        {
            return Unauthorized();
        }

        var query = Context.StudentScores
            .AsNoTracking()
            .Where(s => s.StudentId == studentId);

        if (user.Role is UserRoles.Student or UserRoles.Parent)
        {
            if (!CanStudentOrParentAccessStudent(user, studentId))
            {
                return Forbid();
            }
        }
        else if (user.Role == UserRoles.Teacher)
        {
            var accessibleClassIds = await ScopeClassesForTeacher(Context.Classes.AsNoTracking(), user)
                .Select(c => c.Id)
                .ToListAsync(cancellationToken);

            var sharesClass = await Context.StudentClasses
                .AsNoTracking()
                .AnyAsync(sc => sc.StudentId == studentId && accessibleClassIds.Contains(sc.ClassId), cancellationToken);

            if (!sharesClass)
            {
                return Forbid();
            }

            query = query.Where(s => accessibleClassIds.Contains(s.ClassId));
        }

        var scores = await query
            .OrderByDescending(s => s.Date)
            .ThenByDescending(s => s.Id)
            .Select(s => new
            {
                s.Id,
                s.StudentId,
                s.ClassId,
                className = s.Class != null ? s.Class.Name : string.Empty,
                date = s.Date.ToString(AuthConstants.IsoDateFormat),
                s.TestName,
                s.Score,
                s.MaxScore,
                s.Note
            })
            .ToListAsync(cancellationToken);

        return Ok(scores);
    }

    [RequireScreenPermission(ScreenKeys.Students)]
    [HttpPost]
    public async Task<IActionResult> CreateScore(
        [FromBody] StudentScoreDto dto,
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

        if (!AcademicMonthHelper.TryParseIsoDate(dto.Date, out var parsedDate)
            && !TryParseFlexibleUtcDate(dto.Date, out parsedDate))
        {
            return BadRequest(new { message = "Ngày kiểm tra không hợp lệ." });
        }

        var testName = dto.TestName?.Trim() ?? string.Empty;
        if (testName.Length == 0)
        {
            return BadRequest(new { message = "Vui lòng nhập tên bài kiểm tra." });
        }

        if (dto.MaxScore <= 0 || dto.Score < 0 || dto.Score > dto.MaxScore)
        {
            return BadRequest(new { message = "Điểm kiểm tra không hợp lệ." });
        }

        var studentInClass = await Context.StudentClasses
            .AsNoTracking()
            .AnyAsync(sc => sc.StudentId == dto.StudentId && sc.ClassId == dto.ClassId, cancellationToken);

        if (!studentInClass)
        {
            return BadRequest(new { message = "Học sinh không thuộc lớp đã chọn." });
        }

        var score = new StudentScore
        {
            StudentId = dto.StudentId,
            ClassId = dto.ClassId,
            Date = parsedDate,
            TestName = testName,
            Score = dto.Score,
            MaxScore = dto.MaxScore,
            Note = dto.Note?.Trim() ?? string.Empty,
            CreatedAt = DateTime.UtcNow
        };

        Context.StudentScores.Add(score);
        await Context.SaveChangesAsync(cancellationToken);

        return Ok(score);
    }

    [Authorize(Roles = UserRoles.Manager)]
    [RequireScreenPermission(ScreenKeys.Students)]
    [HttpDelete("{id:int}")]
    public async Task<IActionResult> DeleteScore(int id, CancellationToken cancellationToken)
    {
        var score = await Context.StudentScores.FirstOrDefaultAsync(s => s.Id == id, cancellationToken);
        if (score == null)
        {
            return NotFound();
        }

        Context.StudentScores.Remove(score);
        await Context.SaveChangesAsync(cancellationToken);

        return NoContent();
    }

    private static bool TryParseFlexibleUtcDate(string? raw, out DateTime utcDate)
    {
        utcDate = default;
        if (string.IsNullOrWhiteSpace(raw) || !DateTime.TryParse(raw, out var parsed))
        {
            return false;
        }

        utcDate = DateTime.SpecifyKind(parsed.Date, DateTimeKind.Utc);
        return true;
    }
}
