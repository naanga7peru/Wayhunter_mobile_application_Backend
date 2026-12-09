using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Wayhunter.Api.Contracts;
using Wayhunter.Api.Authorization;
using Wayhunter.Api.Extensions;
using Wayhunter.Application.Modules.Games.Dtos;
using Wayhunter.Application.Modules.Games.Services;
using Wayhunter.Infrastructure.Persistence.Repositories.Games;

namespace Wayhunter.Api.Controllers.Admin.Games;

[ApiController]
[Authorize(Policy = AdminSafetyServiceCollectionExtensions.Policy)]
[Route("api/admin/games/reviews")]
public sealed class GameReviewController : ControllerBase
{
    private readonly SqlGameAdminReviewStore _store;
    private readonly GameApprovalService _approvals;
    private readonly GameModerationService _moderation;
    private readonly TimeProvider _clock;

    public GameReviewController(SqlGameAdminReviewStore store, GameApprovalService approvals,
        GameModerationService moderation, TimeProvider clock)
    {
        _store = store;
        _approvals = approvals;
        _moderation = moderation;
        _clock = clock;
    }

    [HttpGet("leaderboard")]
    [AdminBrowserRead(AdminBrowserRead.GameLeaderboard)]
    [ResponseCache(NoStore = true, Location = ResponseCacheLocation.None)]
    public async Task<IActionResult> Leaderboard(
        CancellationToken ct)
    {
        if (!TrustedIdentityAccessContract.TryResolveUserId(User, out var adminId))
            return Unauthorized();

        var configuration = HttpContext.RequestServices
            .GetRequiredService<IConfiguration>();

        if (!configuration.GetValue<bool>("Games:EnableSqlPersistence"))
            return StatusCode(StatusCodes.Status503ServiceUnavailable);

        var db = HttpContext.RequestServices.GetService<
            Wayhunter.Infrastructure.Persistence.DbContexts.WayhunterSharedDbContext>();

        var reader = HttpContext.RequestServices.GetService<
            Wayhunter.Infrastructure.Persistence.Repositories.SqlModuleLeaderboardReader>();

        if (db is null || reader is null ||
            !Microsoft.EntityFrameworkCore.SqlServerDatabaseFacadeExtensions.IsSqlServer(db.Database))
            return StatusCode(StatusCodes.Status503ServiceUnavailable);

        var now = _clock.GetUtcNow();

        var grants = db.Set<
            Wayhunter.Infrastructure.Persistence.Models.IdentitySocial.AdminBrowserReadGrant>();

        var allowed = await Microsoft.EntityFrameworkCore
            .EntityFrameworkQueryableExtensions.AnyAsync(
                grants,
                grant =>
                    grant.UserId == adminId &&
                    grant.Permission == "games.leaderboard.read" &&
                    grant.ResourceType == "module" &&
                    grant.ResourceId == Guid.Empty &&
                    grant.GrantedAtUtc <= now &&
                    grant.RevokedAtUtc == null &&
                    (grant.ExpiresAtUtc == null ||
                     grant.ExpiresAtUtc > now),
                ct);

        if (!allowed)
            return StatusCode(StatusCodes.Status403Forbidden);

        return Ok(await reader.ReadAdminGameLeaderboardAsync(ct));
    }

    [HttpGet("pending"), AdminBrowserRead(AdminBrowserRead.GameQueue)]
    public async Task<IActionResult> Pending(CancellationToken ct) =>
        Ok(await _store.GetPendingAsync(ct));

    [HttpGet("{gameId:guid}/stages/{stepNumber:int}/pictures/{mediaId:guid}/media")]
    [AdminBrowserRead(AdminBrowserRead.GameCreatorPicture)]
    [ResponseCache(NoStore = true, Location = ResponseCacheLocation.None)]
    public async Task<IActionResult> CreatorPictureMedia(
        Guid gameId,
        int stepNumber,
        Guid mediaId,
        [FromServices] Wayhunter.Api.Services.Games.CloudinaryGameProofCaptureVerifier media,
        CancellationToken ct)
    {
        if (gameId == Guid.Empty ||
            mediaId == Guid.Empty ||
            stepNumber <= 0)
            return NotFound();

        var reference = await _store.GetCreatorPictureReferenceAsync(
            gameId, stepNumber, mediaId, ct);

        if (reference is null)
            return NotFound();

        try
        {
            var url = media.CreateAdminPreviewUrl(reference);

            return Ok(new
            {
                url,
                expiresAtUtc = _clock.GetUtcNow().AddMinutes(10)
            });
        }
        catch (InvalidOperationException)
        {
            return StatusCode(503, new
            {
                error = "Private creator picture is unavailable."
            });
        }
    }

    [HttpPost("{gameId:guid}/approve"), AdminBrowserWrite("games.creation-queue.write")]
    public async Task<IActionResult> Approve(Guid gameId, CancellationToken ct)
    {
        if (!TrustedIdentityAccessContract.TryResolveUserId(User, out var adminId))
            return Unauthorized();
        var now = _clock.GetUtcNow().ToUniversalTime();
        try
        {
            var reward = await _approvals.ApproveAsync(new GameApprovalCommand(
                gameId, adminId, Guid.NewGuid().ToString("D"), now,
                Guid.NewGuid(), Guid.NewGuid(), "M5-Game-Creation-v1"), ct);
            return Ok(new { gameId, status = "Published", approvedAtUtc = now,
                expiresAtUtc = now.AddDays(30), creatorRewardEventId = reward.EventId });
        }
        catch (KeyNotFoundException) { return NotFound(); }
        catch (ArgumentException ex) { return BadRequest(new { error = ex.Message }); }
        catch (InvalidOperationException ex) { return Conflict(new { error = ex.Message }); }
    }

    [HttpPost("{gameId:guid}/reject"), AdminBrowserWrite("games.creation-queue.write")]
    public async Task<IActionResult> Reject(Guid gameId, [FromBody] GameReviewRejectionRequest request,
        CancellationToken ct)
    {
        if (!TrustedIdentityAccessContract.TryResolveUserId(User, out var adminId))
            return Unauthorized();
        var now = _clock.GetUtcNow().ToUniversalTime();
        try
        {
            var audit = await _moderation.ModerateAsync(new GameModerationCommand(
                Guid.NewGuid(), gameId, adminId,
                Wayhunter.Domain.Modules.Games.Enums.GameModerationAction.Reject,
                request.Reason, now, Guid.NewGuid()), ct);
            return Ok(audit);
        }
        catch (KeyNotFoundException) { return NotFound(); }
        catch (ArgumentException ex) { return BadRequest(new { error = ex.Message }); }
        catch (InvalidOperationException ex) { return Conflict(new { error = ex.Message }); }
    }
}

public sealed record GameReviewRejectionRequest(string Reason);
