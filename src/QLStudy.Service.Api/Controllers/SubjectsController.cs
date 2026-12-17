using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using QLStudy.Domain.Constants;
using QLStudy.Domain.Entities;
using QLStudy.Infrastructure.Data;

namespace QLStudy.API.Controllers;

[ApiController]
[Route("api/[controller]")]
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
    public async Task<IActionResult> GetSubjects()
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

        var subjects = await Context.Subjects
            .OrderBy(s => s.Name)
            .ToListAsync();

        return Ok(subjects);
    }

    [HttpGet("{id:int}")]
    public async Task<IActionResult> GetSubject(int id)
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

        var subject = await Context.Subjects.FirstOrDefaultAsync(s => s.Id == id);
        return subject == null ? NotFound() : Ok(subject);
    }

    [HttpPost]
    public async Task<IActionResult> CreateSubject([FromBody] SubjectInputDto dto)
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
            return BadRequest(new { message = "Tên môn học không được để trống." });
        }

        var subject = new Subject
        {
            Name = cleanName
        };

        Context.Subjects.Add(subject);
        await Context.SaveChangesAsync();

        return CreatedAtAction(nameof(GetSubject), new { id = subject.Id }, subject);
    }

    [HttpPut("{id:int}")]
    public async Task<IActionResult> UpdateSubject(int id, [FromBody] SubjectInputDto dto)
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

        if (dto.Id != 0 && id != dto.Id)
        {
            return BadRequest();
        }

        var cleanName = dto.Name?.Trim() ?? string.Empty;
        if (cleanName.Length == 0)
        {
            return BadRequest(new { message = "Tên môn học không được để trống." });
        }

        var existing = await Context.Subjects.FirstOrDefaultAsync(s => s.Id == id);
        if (existing == null)
        {
            return NotFound();
        }

        existing.Name = cleanName;
        await Context.SaveChangesAsync();

        return NoContent();
    }

    [HttpDelete("{id:int}")]
    public async Task<IActionResult> DeleteSubject(int id)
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

        var subject = await Context.Subjects.FirstOrDefaultAsync(s => s.Id == id);
        if (subject == null)
        {
            return NotFound();
        }

        var inUseByClass = await Context.Classes.AnyAsync(c => c.SubjectId == id);
        if (inUseByClass)
        {
            return BadRequest(new { message = "Môn học này đang được gán cho lớp học nên không thể xóa." });
        }

        Context.Subjects.Remove(subject);
        await Context.SaveChangesAsync();

        return NoContent();
    }
}
