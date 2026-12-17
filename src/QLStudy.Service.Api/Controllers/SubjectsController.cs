using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using QLStudy.Domain.Constants;
using QLStudy.Domain.Entities;
using QLStudy.Infrastructure.Data;
using QLStudy.Service.Api.Authentication;

namespace QLStudy.API.Controllers;

[ApiController]
[Route("api/[controller]")]
[Authorize]
public class SubjectsController : BaseApiController
{
    public SubjectsController(QLStudyDbContext context)
        : base(context)
    {
    }

    public sealed class SubjectInputDto
    {
        public int Id { get; set; }
        public string Name { get; set; } = string.Empty;
    }

    [HttpGet]
    public async Task<IActionResult> GetSubjects(CancellationToken cancellationToken)
    {
        var user = await GetCurrentUserAsync();
        if (user == null || !IsStaffUser(user))
        {
            return Forbid();
        }

        var subjects = await Context.Subjects
            .AsNoTracking()
            .OrderBy(s => s.Name)
            .ToListAsync(cancellationToken);

        return Ok(subjects);
    }

    [HttpGet("{id:int}")]
    public async Task<IActionResult> GetSubject(int id, CancellationToken cancellationToken)
    {
        var user = await GetCurrentUserAsync();
        if (user == null || !IsStaffUser(user))
        {
            return Forbid();
        }

        var subject = await Context.Subjects
            .AsNoTracking()
            .FirstOrDefaultAsync(s => s.Id == id, cancellationToken);

        return subject == null ? NotFound() : Ok(subject);
    }

    [Authorize(Roles = UserRoles.Manager)]
    [RequireScreenPermission(ScreenKeys.Subjects)]
    [HttpPost]
    public async Task<IActionResult> CreateSubject(
        [FromBody] SubjectInputDto dto,
        CancellationToken cancellationToken)
    {
        var cleanName = dto.Name?.Trim() ?? string.Empty;
        if (cleanName.Length == 0)
        {
            return BadRequest(new { message = "Tên môn học không được để trống." });
        }

        var subject = new Subject { Name = cleanName };
        Context.Subjects.Add(subject);
        await Context.SaveChangesAsync(cancellationToken);

        return CreatedAtAction(nameof(GetSubject), new { id = subject.Id }, subject);
    }

    [Authorize(Roles = UserRoles.Manager)]
    [RequireScreenPermission(ScreenKeys.Subjects)]
    [HttpPut("{id:int}")]
    public async Task<IActionResult> UpdateSubject(
        int id,
        [FromBody] SubjectInputDto dto,
        CancellationToken cancellationToken)
    {
        if (dto.Id != 0 && id != dto.Id)
        {
            return BadRequest();
        }

        var cleanName = dto.Name?.Trim() ?? string.Empty;
        if (cleanName.Length == 0)
        {
            return BadRequest(new { message = "Tên môn học không được để trống." });
        }

        var existing = await Context.Subjects.FirstOrDefaultAsync(s => s.Id == id, cancellationToken);
        if (existing == null)
        {
            return NotFound();
        }

        existing.Name = cleanName;
        await Context.SaveChangesAsync(cancellationToken);

        return NoContent();
    }

    [Authorize(Roles = UserRoles.Manager)]
    [RequireScreenPermission(ScreenKeys.Subjects)]
    [HttpDelete("{id:int}")]
    public async Task<IActionResult> DeleteSubject(int id, CancellationToken cancellationToken)
    {
        var subject = await Context.Subjects.FirstOrDefaultAsync(s => s.Id == id, cancellationToken);
        if (subject == null)
        {
            return NotFound();
        }

        var inUseByClass = await Context.Classes
            .AsNoTracking()
            .AnyAsync(c => c.SubjectId == id, cancellationToken);

        if (inUseByClass)
        {
            return BadRequest(new { message = "Môn học này đang được gán cho lớp học nên không thể xóa." });
        }

        Context.Subjects.Remove(subject);
        await Context.SaveChangesAsync(cancellationToken);

        return NoContent();
    }
}
