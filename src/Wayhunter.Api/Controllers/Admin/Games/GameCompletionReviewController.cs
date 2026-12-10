using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Wayhunter.Api.Contracts;
using Wayhunter.Api.Authorization;
using Wayhunter.Api.Extensions;
using Wayhunter.Api.Services.Games;
using Wayhunter.Application.Modules.Games.Dtos;
using Wayhunter.Application.Modules.Games.Interfaces;

namespace Wayhunter.Api.Controllers.Admin.Games;

[ApiController]
[Authorize(Policy = AdminSafetyServiceCollectionExtensions.Policy)]
[Route("api/admin/games/completions")]
public sealed class GameCompletionReviewController(
    TimeProvider clock,
    IHostEnvironment environment,
    IConfiguration configuration) : ControllerBase
{
    private bool DevelopmentWritesEnabled =>
        environment.IsDevelopment() &&
        configuration.GetValue<bool>(
            "Games:EnableSqlPersistence") &&
        configuration.GetValue<bool>(
            "Games:EnableSqlAttemptWriter");

    private bool ProductionWritesEnabled =>
        GamesServiceCollectionExtensions
            .IsProductionCompletionReviewEnabled(
                configuration,
                environment);

    private bool ReviewReadsEnabled =>
        DevelopmentWritesEnabled ||
        (environment.IsProduction() &&
         configuration.GetValue<bool>(
             "Games:EnableSqlPersistence") &&
         configuration.GetValue<bool>(
             "Games:EnableAdminReviewReads"));

    private IActionResult ReviewUnavailable() =>
        StatusCode(503, new
        {
            error = "Game review service is unavailable."
        });

    [HttpGet("pending")]
    [AdminBrowserRead(AdminBrowserRead.GameCompletions)]
    public async Task<IActionResult> Pending(
        CancellationToken ct)
    {
        if (!ReviewReadsEnabled)
            return ReviewUnavailable();

        var pending = HttpContext.RequestServices
            .GetService<IGamePendingCompletionQueryStore>();

        if (pending is null)
            return ReviewUnavailable();

        return Ok(
            await pending.GetPendingCompletionsAsync(ct));
    }

    [HttpGet("{completionId:guid}/evidence/{evidenceId:guid}/media")]
    [AdminBrowserRead(AdminBrowserRead.GameCompletions)]
    public async Task<IActionResult> Media(
        Guid completionId,
        Guid evidenceId,
        CancellationToken ct)
    {
        if (!ReviewReadsEnabled)
            return ReviewUnavailable();

        var pending = HttpContext.RequestServices
            .GetService<IGamePendingCompletionQueryStore>();

        var media = HttpContext.RequestServices
            .GetService<CloudinaryGameProofCaptureVerifier>();

        if (pending is null || media is null)
            return ReviewUnavailable();

        var item =
            (await pending.GetPendingCompletionsAsync(ct))
            .SingleOrDefault(x =>
                x.CompletionResultId == completionId);

        var proof = item?.Evidence.SingleOrDefault(x =>
            x.EvidenceId == evidenceId);

        if (proof is null)
            return NotFound();

        try
        {
            return Ok(new
            {
                url = media.CreateAdminPreviewUrl(proof.MediaId),
                expiresAtUtc = clock.GetUtcNow().AddMinutes(10)
            });
        }
        catch (InvalidOperationException)
        {
            return StatusCode(503, new
            {
                error = "Private proof media is unavailable."
            });
        }
    }

    [HttpPost("{completionId:guid}/decision")]
    [AdminBrowserWrite("games.completions.write")]
    public async Task<IActionResult> Decide(
        Guid completionId,
        [FromBody] GameCompletionReviewRequest request,
        CancellationToken ct)
    {
        // Explicitly enabled environments only.
        if (!DevelopmentWritesEnabled &&
            !ProductionWritesEnabled)
        {
            return ReviewUnavailable();
        }

        // Preserve trusted Admin identity.
        if (!TrustedIdentityAccessContract.TryResolveUserId(
                User, out var reviewerId))
        {
            return Unauthorized();
        }

        if (request.Decision is not ("approve" or "reject"))
        {
            return BadRequest(new
            {
                error = "Decision must be approve or reject."
            });
        }

        var pending = HttpContext.RequestServices
            .GetService<IGamePendingCompletionQueryStore>();

        var decisions = HttpContext.RequestServices
            .GetService<IGameCompletionDecisionStore>();

        if (pending is null || decisions is null)
            return ReviewUnavailable();

        var item =
            (await pending.GetPendingCompletionsAsync(ct))
            .SingleOrDefault(x =>
                x.CompletionResultId == completionId);

        if (item is null)
            return NotFound();

        try
        {
            var command = new GameCompletionDecisionCommand(
                Guid.NewGuid(),
                completionId,
                request.Decision == "approve",
                request.Reason);

            var result = await decisions.ApplyDecisionAsync(
                command,
                reviewerId,
                clock.GetUtcNow().ToUniversalTime(),
                ct);

            return Ok(result);
        }
        catch (KeyNotFoundException)
        {
            return NotFound();
        }
        catch (ArgumentException ex)
        {
            return BadRequest(new
            {
                error = ex.Message
            });
        }
        catch (UnauthorizedAccessException)
        {
            return Forbid();
        }
        catch (InvalidOperationException ex)
        {
            return Conflict(new
            {
                error = ex.Message
            });
        }
    }
}

public sealed record GameCompletionReviewRequest(
    string Decision,
    string? Reason);