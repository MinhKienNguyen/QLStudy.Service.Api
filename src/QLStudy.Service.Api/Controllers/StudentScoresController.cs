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

    public sealed record BatchScoreItemDto(
        int StudentId,
        decimal? Score,
        string? Note);

    public sealed record BatchClassScoreDto(
        int ClassId,
        string Date,
        string TestName,
        decimal MaxScore,
        List<BatchScoreItemDto> Items);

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
                .AnyAsync(
                    sc => sc.StudentId == studentId && accessibleClassIds.Contains(sc.ClassId),
                    cancellationToken);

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
    [HttpGet("class-sheet")]
    public async Task<IActionResult> GetClassScoreSheet(
        [FromQuery] int classId,
        [FromQuery] string? testName = null,
        [FromQuery] string? date = null,
        CancellationToken cancellationToken = default)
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

        var studentLinks = await Context.StudentClasses
            .AsNoTracking()
            .Include(sc => sc.Student)
            .Where(sc => sc.ClassId == classId && sc.Student != null)
            .OrderBy(sc => sc.Student!.Name)
            .ToListAsync(cancellationToken);

        var recentRaw = await Context.StudentScores
            .AsNoTracking()
            .Where(s => s.ClassId == classId)
            .OrderByDescending(s => s.Date)
            .ThenByDescending(s => s.Id)
            .ToListAsync(cancellationToken);

        var recentTests = recentRaw
            .GroupBy(s => (s.TestName, Day: s.Date.ToString(AuthConstants.IsoDateFormat), s.MaxScore))
            .Take(12)
            .Select(g => new
            {
                testName = g.Key.TestName,
                date = g.Key.Day,
                maxScore = g.Key.MaxScore,
                gradedCount = g.Count(),
                averageScore10 = Math.Round(
                    g.Average(x => x.MaxScore > 0 ? x.Score / x.MaxScore * 10m : 0m),
                    2)
            })
            .ToList();

        var cleanTest = testName?.Trim() ?? string.Empty;
        var hasDate = TryResolveUtcDate(date, out var targetDate);
        var matchedMap = new Dictionary<int, StudentScore>();
        if (cleanTest.Length > 0)
        {
            foreach (var row in recentRaw)
            {
                var sameTest = string.Equals(row.TestName, cleanTest, StringComparison.OrdinalIgnoreCase);
                var sameDate = !hasDate || row.Date.Date == targetDate.Date;
                if (sameTest && sameDate && !matchedMap.ContainsKey(row.StudentId))
                {
                    matchedMap[row.StudentId] = row;
                }
            }
        }

        var rows = studentLinks
            .Select(sc =>
            {
                matchedMap.TryGetValue(sc.StudentId, out var found);
                return new
                {
                    studentId = sc.StudentId,
                    studentName = sc.Student!.Name,
                    phoneNumber = sc.Student.PhoneNumber ?? string.Empty,
                    scoreId = found?.Id,
                    score = found?.Score,
                    note = found?.Note ?? string.Empty
                };
            })
            .ToList();

        return Ok(new
        {
            classId,
            students = rows,
            recentTests
        });
    }

    [RequireScreenPermission(ScreenKeys.Students)]
    [HttpPost("batch")]
    public async Task<IActionResult> SaveBatchClassScores(
        [FromBody] BatchClassScoreDto dto,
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

        if (!TryResolveUtcDate(dto.Date, out var parsedDate))
        {
            return BadRequest(new { message = "Ngày kiểm tra không hợp lệ." });
        }

        var cleanTestName = dto.TestName?.Trim() ?? string.Empty;
        if (cleanTestName.Length == 0)
        {
            return BadRequest(new { message = "Vui lòng nhập tên bài kiểm tra." });
        }

        if (dto.MaxScore <= 0 || dto.MaxScore > 1000)
        {
            return BadRequest(new { message = "Thang điểm tối đa không hợp lệ." });
        }

        var enrolledIds = (await Context.StudentClasses
            .AsNoTracking()
            .Where(sc => sc.ClassId == dto.ClassId)
            .Select(sc => sc.StudentId)
            .ToListAsync(cancellationToken)).ToHashSet();

        var nextDay = parsedDate.AddDays(1);
        var existingRows = await Context.StudentScores
            .Where(s => s.ClassId == dto.ClassId && s.Date >= parsedDate && s.Date < nextDay)
            .ToListAsync(cancellationToken);

        var existingByStudent = existingRows
            .Where(s => string.Equals(s.TestName, cleanTestName, StringComparison.OrdinalIgnoreCase))
            .GroupBy(s => s.StudentId)
            .ToDictionary(g => g.Key, g => g.First());

        var savedCount = 0;
        var normalizedList = new List<decimal>();

        foreach (var item in dto.Items ?? [])
        {
            if (!enrolledIds.Contains(item.StudentId) || !item.Score.HasValue)
            {
                continue;
            }

            if (item.Score.Value < 0 || item.Score.Value > dto.MaxScore)
            {
                return BadRequest(new
                {
                    message = $"Điểm nhập ({item.Score.Value}) phải nằm trong khoảng 0 đến {dto.MaxScore}."
                });
            }

            var cleanNote = item.Note?.Trim() ?? string.Empty;
            if (existingByStudent.TryGetValue(item.StudentId, out var existing))
            {
                existing.TestName = cleanTestName;
                existing.Score = item.Score.Value;
                existing.MaxScore = dto.MaxScore;
                existing.Note = cleanNote;
            }
            else
            {
                Context.StudentScores.Add(new StudentScore
                {
                    StudentId = item.StudentId,
                    ClassId = dto.ClassId,
                    Date = parsedDate,
                    TestName = cleanTestName,
                    Score = item.Score.Value,
                    MaxScore = dto.MaxScore,
                    Note = cleanNote,
                    CreatedAt = DateTime.UtcNow
                });
            }

            savedCount++;
            normalizedList.Add(Math.Round(item.Score.Value / dto.MaxScore * 10m, 2));
        }

        if (savedCount == 0)
        {
            return BadRequest(new { message = "Vui lòng nhập điểm cho ít nhất một học sinh trước khi lưu." });
        }

        await Context.SaveChangesAsync(cancellationToken);
        var avg10 = Math.Round(normalizedList.Average(), 2);

        return Ok(new
        {
            savedCount,
            averageScore10 = avg10,
            message = $"Đã lưu điểm bài '{cleanTestName}' cho {savedCount} học sinh (Điểm TB lớp: {avg10:0.00}/10)."
        });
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

        if (!TryResolveUtcDate(dto.Date, out var parsedDate))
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

    private static bool TryResolveUtcDate(string? raw, out DateTime utcDate)
    {
        if (AcademicMonthHelper.TryParseIsoDate(raw, out utcDate))
        {
            return true;
        }

        utcDate = default;
        if (string.IsNullOrWhiteSpace(raw) || !DateTime.TryParse(raw, out var parsed))
        {
            return false;
        }

        utcDate = DateTime.SpecifyKind(parsed.Date, DateTimeKind.Utc);
        return true;
    }
}
