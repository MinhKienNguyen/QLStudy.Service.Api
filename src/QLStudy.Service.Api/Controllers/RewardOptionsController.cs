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
    public async Task<ActionResult<IEnumerable<RewardOption>>> GetRewardOptions(CancellationToken cancellationToken)
    {
        var user = await GetCurrentUserAsync();
        if (user == null || !IsStaffUser(user))
        {
            return Forbid();
        }

        return await Context.RewardOptions
            .AsNoTracking()
            .OrderBy(r => r.Name)
            .ToListAsync(cancellationToken);
    }

    [Authorize(Roles = UserRoles.Manager)]
    [RequireScreenPermission(ScreenKeys.Students)]
    [HttpPost]
    public async Task<ActionResult<RewardOption>> CreateRewardOption(
        [FromBody] RewardOptionInputDto dto,
        CancellationToken cancellationToken)
    {
        var cleanName = dto.Name?.Trim() ?? string.Empty;
        if (cleanName.Length == 0)
        {
            return BadRequest(new { message = "Tên danh hiệu khen thưởng không được để trống." });
        }

        var existingNames = await Context.RewardOptions
            .AsNoTracking()
            .Select(r => r.Name)
            .ToListAsync(cancellationToken);

        if (existingNames.Any(name => string.Equals(name.Trim(), cleanName, StringComparison.OrdinalIgnoreCase)))
        {
            return BadRequest(new { message = "Danh hiệu khen thưởng này đã tồn tại." });
        }

        var option = new RewardOption { Name = cleanName };
        Context.RewardOptions.Add(option);
        await Context.SaveChangesAsync(cancellationToken);

        return Ok(option);
    }

    [Authorize(Roles = UserRoles.Manager)]
    [RequireScreenPermission(ScreenKeys.Students)]
    [HttpDelete("{id:int}")]
    public async Task<IActionResult> DeleteRewardOption(int id, CancellationToken cancellationToken)
    {
        var option = await Context.RewardOptions.FirstOrDefaultAsync(r => r.Id == id, cancellationToken);
        if (option == null)
        {
            return NotFound();
        }

        Context.RewardOptions.Remove(option);
        await Context.SaveChangesAsync(cancellationToken);

        return NoContent();
    }
}
