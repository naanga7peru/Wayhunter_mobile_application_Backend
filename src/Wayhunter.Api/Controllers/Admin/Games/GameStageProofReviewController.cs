using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Wayhunter.Api.Contracts;
using Wayhunter.Api.Authorization;
using Wayhunter.Api.Extensions;
using Wayhunter.Api.Services.Games;
using Wayhunter.Application.Modules.Games.Dtos;
using Wayhunter.Application.Modules.Games.Interfaces;
using Wayhunter.Application.Modules.Games.Services;

namespace Wayhunter.Api.Controllers.Admin.Games;

[ApiController, Authorize(Policy = AdminSafetyServiceCollectionExtensions.Policy),
 Route("api/admin/games/stage-proofs")]
public sealed class GameStageProofReviewController(GetPendingGameStageProofsService pending,
    IGameStageProofDecisionStore decisions, CloudinaryGameProofCaptureVerifier media, TimeProvider clock)
    : ControllerBase
{
    [HttpGet("pending"), AdminBrowserRead(AdminBrowserRead.GameStageProofs)]
    public async Task<IActionResult> Pending(CancellationToken ct) => Ok(await pending.GetAsync(ct));

    [HttpGet("{evidenceId:guid}/media"), AdminBrowserRead(AdminBrowserRead.GameStageProofs)]
    public async Task<IActionResult> Media(Guid evidenceId, IGamePendingStageProofQueryStore store, CancellationToken ct)
    {
        var item = (await store.GetPendingStageProofsAsync(ct)).SingleOrDefault(x => x.EvidenceId == evidenceId);
        if (item is null) return NotFound();
        try { return Ok(new { url = media.CreateAdminPreviewUrl(item.MediaId), expiresAtUtc = clock.GetUtcNow().AddMinutes(10) }); }
        catch (InvalidOperationException) { return StatusCode(503, new { error = "Private proof media is unavailable." }); }
    }

    [HttpPost("{evidenceId:guid}/decision"), AdminBrowserWrite("games.stage-proofs.write")]
    public async Task<IActionResult> Decide(Guid evidenceId, [FromBody] GameProofReviewRequest request,
        IGamePendingStageProofQueryStore store, CancellationToken ct)
    {
        if (!TrustedIdentityAccessContract.TryResolveUserId(User, out var reviewerId)) return Unauthorized();
        if (request.Decision is not ("approve" or "reject")) return BadRequest(new { error = "Decision must be approve or reject." });
        var item = (await store.GetPendingStageProofsAsync(ct)).SingleOrDefault(x => x.EvidenceId == evidenceId);
        if (item is null) return NotFound();
        try
        {
            var result = await decisions.ApplyDecisionAsync(new GameStageProofDecisionCommand(
                Guid.NewGuid(), item.GameId, item.AttemptId, item.EvidenceId, item.StepNumber,
                request.Decision == "approve", request.Reason), reviewerId, clock.GetUtcNow().ToUniversalTime(), ct);
            return Ok(result);
        }
        catch (KeyNotFoundException) { return NotFound(); }
        catch (ArgumentException ex) { return BadRequest(new { error = ex.Message }); }
        catch (UnauthorizedAccessException) { return Forbid(); }
        catch (InvalidOperationException ex) { return Conflict(new { error = ex.Message }); }
    }
}

public sealed record GameProofReviewRequest(string Decision, string? Reason);
