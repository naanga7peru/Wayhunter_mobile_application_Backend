using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Wayhunter.Api.Contracts.Responses;
using Wayhunter.Api.Services.IdentitySocial;
using Wayhunter.Application.Modules.Games.Interfaces;
using Wayhunter.Application.Modules.Games.Services;

namespace Wayhunter.Api.Controllers.Mobile.Games;

[ApiController]
[Authorize]
[Route("api/mobile/games/{gameId:guid}/attempts")]
public sealed class GameAttemptsController : ControllerBase
{
    private readonly TrustedIdentityResolutionService _identity;
    private readonly StartGameAttemptService _start;

    public GameAttemptsController(TrustedIdentityResolutionService identity, StartGameAttemptService start)
    {
        _identity = identity ?? throw new ArgumentNullException(nameof(identity));
        _start = start ?? throw new ArgumentNullException(nameof(start));
    }

    [HttpGet("{attemptId:guid}/current-stage")]
    [ResponseCache(NoStore = true, Location = ResponseCacheLocation.None)]
    public async Task<IActionResult> CurrentStage(
        Guid gameId,
        Guid attemptId,
        [FromServices] ICurrentGameStageQueryStore stages,
        [FromServices] TimeProvider clock,
        CancellationToken cancellationToken)
    {
        var account = await _identity.ResolveActiveAccountAsync(User, cancellationToken);
        if (account is null)
            return Error(StatusCodes.Status401Unauthorized, "AUTHENTICATION_REQUIRED", "A valid active account is required.");
        if (gameId == Guid.Empty || attemptId == Guid.Empty)
            return Error(StatusCodes.Status404NotFound, "GAME_STAGE_NOT_FOUND", "No current stage is available.");

        try
        {
            var stage = await stages.GetCurrentStageAsync(gameId, attemptId, account.UserId,
                clock.GetUtcNow(), cancellationToken);
            return Ok(new
            {
                stage.AttemptId,
                stage.GameId,
                stage.CurrentStepNumber,
                stage.TotalSteps,
                stage.ProgressStatus,
                stage.DeadlineUtc,
                TextHints = stage.Hints.Where(hint => !string.IsNullOrWhiteSpace(hint.TextHint))
                    .Select(hint => hint.TextHint).ToArray(),
                HasPhotoHint = stage.Hints.Any(hint => !string.IsNullOrWhiteSpace(hint.PhotoMediaId))
            });
        }
        catch (KeyNotFoundException)
        {
            return Error(StatusCodes.Status404NotFound, "GAME_STAGE_NOT_FOUND", "No current stage is available.");
        }
        catch (GameAttemptPersistenceUnavailableException)
        {
            return Error(StatusCodes.Status503ServiceUnavailable, "GAME_STAGES_UNAVAILABLE", "Current Game stages are temporarily unavailable.");
        }
    }

    [HttpGet("{attemptId:guid}/current-stage/{stepNumber:int}/picture")]
    [ResponseCache(NoStore = true, Location = ResponseCacheLocation.None)]
    public async Task<IActionResult> CurrentStagePicture(
        Guid gameId,
        Guid attemptId,
        int stepNumber,
        [FromServices] Wayhunter.Infrastructure.Persistence.Repositories.Games.SqlGamesReadRepository repository,
        [FromServices] Wayhunter.Api.Services.Games.CloudinaryGameProofCaptureVerifier media,
        [FromServices] TimeProvider clock,
        CancellationToken cancellationToken)
    {
        var account = await _identity.ResolveActiveAccountAsync(
            User, cancellationToken);

        if (account is null)
            return Error(StatusCodes.Status401Unauthorized,
                "AUTHENTICATION_REQUIRED",
                "A valid active account is required.");

        if (gameId == Guid.Empty ||
            attemptId == Guid.Empty ||
            stepNumber <= 0)
            return NotFound();

        try
        {
            var now = clock.GetUtcNow();

            var reference = await repository.GetPlayerCluePictureReferenceAsync(
                gameId,
                attemptId,
                account.UserId,
                stepNumber,
                now,
                cancellationToken);

            if (reference is null)
                return Error(StatusCodes.Status404NotFound,
                    "GAME_CLUE_NOT_FOUND",
                    "No current stage picture is available.");

            var picture = await media.DownloadPrivateJpegAsync(reference, cancellationToken);
            return File(picture, "image/jpeg");
        }
        catch (InvalidOperationException)
        {
            return Error(StatusCodes.Status503ServiceUnavailable,
                "GAME_CLUE_UNAVAILABLE",
                "The private clue picture is temporarily unavailable.");
        }
        catch (HttpRequestException)
        {
            return Error(StatusCodes.Status503ServiceUnavailable,
                "GAME_CLUE_UNAVAILABLE",
                "The private clue picture is temporarily unavailable.");
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            return Error(StatusCodes.Status503ServiceUnavailable,
                "GAME_CLUE_UNAVAILABLE",
                "The private clue picture is temporarily unavailable.");
        }
        catch (GameAttemptPersistenceUnavailableException)
        {
            return Error(StatusCodes.Status503ServiceUnavailable,
                "GAME_CLUE_UNAVAILABLE",
                "The private clue picture is temporarily unavailable.");
        }
    }

    [HttpPost]
    [ProducesResponseType<GameAttemptResponse>(StatusCodes.Status201Created)]
    [ProducesResponseType<GameAttemptResponse>(StatusCodes.Status200OK)]
    [ProducesResponseType<ApiErrorResponse>(StatusCodes.Status401Unauthorized)]
    [ProducesResponseType<ApiErrorResponse>(StatusCodes.Status404NotFound)]
    [ProducesResponseType<ApiErrorResponse>(StatusCodes.Status409Conflict)]
    [ProducesResponseType<ApiErrorResponse>(StatusCodes.Status503ServiceUnavailable)]
    public async Task<IActionResult> StartOrResume(Guid gameId, CancellationToken cancellationToken)
    {
        var account = await _identity.ResolveActiveAccountAsync(User, cancellationToken);
        if (account is null)
            return Error(StatusCodes.Status401Unauthorized, "AUTHENTICATION_REQUIRED", "A valid active account is required.");

        try
        {
            var result = await _start.ExecuteAsync(gameId, account.UserId, cancellationToken);
            var response = new GameAttemptResponse(result.AttemptId, result.GameId, result.StartedAtUtc,
                result.DeadlineUtc, result.CurrentStepNumber, result.ResumedExistingAttempt);
            return result.ResumedExistingAttempt ? Ok(response) : StatusCode(StatusCodes.Status201Created, response);
        }
        catch (KeyNotFoundException)
        {
            return Error(StatusCodes.Status404NotFound, "GAME_NOT_FOUND", "The requested Game was not found.");
        }
        catch (GameAttemptPersistenceUnavailableException)
        {
            return Error(StatusCodes.Status503ServiceUnavailable, "GAME_ATTEMPTS_UNAVAILABLE", "Game attempts are temporarily unavailable.");
        }
        catch (InvalidOperationException)
        {
            return Error(StatusCodes.Status409Conflict, "GAME_ATTEMPT_CONFLICT", "The Game is not eligible or its attempt cannot be resumed.");
        }
    }

    private ObjectResult Error(int statusCode, string code, string message) =>
        new(ApiErrorResponse.Create(code, message, HttpContext.TraceIdentifier)) { StatusCode = statusCode };
}
