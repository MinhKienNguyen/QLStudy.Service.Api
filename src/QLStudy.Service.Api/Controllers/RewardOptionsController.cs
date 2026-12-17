using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using QLStudy.Domain.Constants;
using QLStudy.Domain.Entities;
using QLStudy.Infrastructure.Data;

namespace QLStudy.API.Controllers;

[ApiController]
[Route("api/[controller]")]
public class RewardOptionsController : BaseApiController
{
    public RewardOptionsController(QLStudyDbContext context)
        : base(context)
    {
    }

    public sealed class RewardOptionInputDto
    {
        public string Name { get; set; } = string.Empty;
    }

    [HttpGet]
    public async Task<ActionResult<IEnumerable<RewardOption>>> GetRewardOptions()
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

        return await Context.RewardOptions
            .OrderBy(r => r.Name)
            .ToListAsync();
    }

    [HttpPost]
    public async Task<ActionResult<RewardOption>> CreateRewardOption([FromBody] RewardOptionInputDto dto)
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
            return BadRequest(new { message = "Tên danh hiệu khen thưởng không được để trống." });
        }

        // Preserve B-Tree index on CenterId without wrapping DB column with .ToLower()
        var existingNames = await Context.RewardOptions
            .Select(r => r.Name)
            .ToListAsync();

        if (existingNames.Any(name => string.Equals(name.Trim(), cleanName, StringComparison.OrdinalIgnoreCase)))
        {
            return BadRequest(new { message = "Danh hiệu khen thưởng này đã tồn tại." });
        }

        var option = new RewardOption
        {
            Name = cleanName
        };

        Context.RewardOptions.Add(option);
        await Context.SaveChangesAsync();

        return Ok(option);
    }

    [HttpDelete("{id:int}")]
    public async Task<IActionResult> DeleteRewardOption(int id)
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

        var option = await Context.RewardOptions.FirstOrDefaultAsync(r => r.Id == id);
        if (option == null)
        {
            return NotFound();
        }

        Context.RewardOptions.Remove(option);
        await Context.SaveChangesAsync();

        return NoContent();
    }
}
