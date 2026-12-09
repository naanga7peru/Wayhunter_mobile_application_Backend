using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Wayhunter.Api.Contracts;
using Wayhunter.Infrastructure.Persistence.DbContexts;
using Wayhunter.Infrastructure.Persistence.Repositories;
using Activity = Wayhunter.Infrastructure.Persistence.Repositories.SqlModuleLeaderboardReader.Activity;

namespace Wayhunter.Api.Controllers.Mobile;

[ApiController]
[Authorize]
[Route("api/mobile/leaderboards")]
[ResponseCache(NoStore = true, Location = ResponseCacheLocation.None)]
public sealed class ModuleLeaderboardsController(IConfiguration configuration) : ControllerBase
{
    [HttpGet("{module}")]
    public async Task<ActionResult<IReadOnlyList<SqlModuleLeaderboardReader.Entry>>> Read(
        string module, CancellationToken cancellationToken)
    {
        if (!TrustedIdentityAccessContract.TryResolveUserId(User, out var viewerId))
            return Unauthorized();

        Activity? activity = module switch
        {
            "hunter" => Activity.Hunter,
            "game" => Activity.Game,
            _ => null,
        };
        if (activity is null)
            return NotFound();

        var services = HttpContext.RequestServices;
        var reader = services.GetService<SqlModuleLeaderboardReader>();
        if (reader is null || (activity == Activity.Game &&
            !configuration.GetValue<bool>("Games:EnableSqlPersistence")))
            return StatusCode(StatusCodes.Status503ServiceUnavailable);

        var db = services.GetRequiredService<WayhunterSharedDbContext>();
        var viewer = await db.Users.AsNoTracking()
            .SingleOrDefaultAsync(account => account.UserId == viewerId, cancellationToken);
        if (!TrustedIdentityAccessContract.IsActiveAccountOwner(viewerId, viewer))
            return Forbid();

        return Ok(await reader.ReadAsync(activity.Value, viewerId, cancellationToken));
    }
}
