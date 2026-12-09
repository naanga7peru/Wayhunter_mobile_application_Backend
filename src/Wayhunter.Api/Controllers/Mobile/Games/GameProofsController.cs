using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Wayhunter.Api.Contracts.Responses;
using Wayhunter.Api.Services.Games;
using Wayhunter.Api.Services.IdentitySocial;
using Wayhunter.Application.Modules.Games.Dtos;
using Wayhunter.Application.Modules.Games.Interfaces;
using Wayhunter.Infrastructure.Persistence.DbContexts;
using Wayhunter.Infrastructure.Persistence.Models.Games;

namespace Wayhunter.Api.Controllers.Mobile.Games;

[ApiController, Authorize, Route("api/mobile/games/{gameId:guid}/attempts/{attemptId:guid}/proof")]
public sealed class GameProofsController(TrustedIdentityResolutionService identity, WayhunterSharedDbContext db,
    CloudinaryGameProofCaptureVerifier media, ISubmitGameStageProofStore submissions, TimeProvider clock)
    : ControllerBase
{
    [HttpPost("capture-sessions")]
    public async Task<IActionResult> CreateCaptureSession(Guid gameId, Guid attemptId, CancellationToken ct)
    {
        var account = await identity.ResolveActiveAccountAsync(User, ct);
        if (account is null) return Error(401, "AUTHENTICATION_REQUIRED", "A valid active account is required.");
        var stage = await db.GameAttemptProgress.AsNoTracking().SingleOrDefaultAsync(x => x.GameId == gameId &&
            x.AttemptId == attemptId && x.PlayerUserId == account.UserId, ct);
        var attempt = await db.GameAttempts.AsNoTracking().SingleOrDefaultAsync(x => x.Id == attemptId && x.GameId == gameId, ct);
        var now = clock.GetUtcNow().ToUniversalTime();
        if (stage is null || attempt is null || attempt.PlayerUserId != account.UserId)
            return Error(404, "GAME_ATTEMPT_NOT_FOUND", "The active Game attempt was not found.");
        if (stage.Status != Wayhunter.Domain.Modules.Games.Enums.GameProgressStatus.InProgress ||
            stage.CurrentStepNumber < 1 || attempt.DeadlineUtc is not DateTimeOffset deadline || deadline <= now)
            return Error(409, "GAME_STAGE_NOT_READY", "This stage is not ready to accept proof.");
        if (!media.IsConfigured) return Error(503, "GAME_MEDIA_UNAVAILABLE", "Private Game proof storage is not configured.");

        var sessionId = Guid.NewGuid().ToString("D");
        db.GameProofSubmissionOperations.Add(new GameProofSubmissionOperationRow
        {
            SubmissionOperationId = Guid.NewGuid(), AuthenticatedPlayerUserId = account.UserId,
            GameId = gameId, AttemptId = attemptId, StepNumber = stage.CurrentStepNumber,
            CaptureSessionId = sessionId, MediaProviderNamespace = "cloudinary-game-private",
            CanonicalMediaId = $"pending:{sessionId}", State = GameProofSubmissionOperationState.Pending,
            CreatedAtUtc = now, UpdatedAtUtc = now
        });
        await db.SaveChangesAsync(ct);
        return Ok(new { captureSessionId = sessionId, gameId, attemptId, stepNumber = stage.CurrentStepNumber,
            expiresAtUtc = now.AddMinutes(15) });
    }

    [HttpPost("capture-sessions/{captureSessionId}/submit")]
    [RequestSizeLimit(12 * 1024 * 1024)]
    public async Task<IActionResult> Submit(Guid gameId, Guid attemptId, string captureSessionId,
        [FromForm] GameProofPhotoUpload upload, CancellationToken ct)
    {
        var photo = upload.Photo;
        var account = await identity.ResolveActiveAccountAsync(User, ct);
        if (account is null) return Error(401, "AUTHENTICATION_REQUIRED", "A valid active account is required.");
        if (photo is null || photo.Length is <= 0 or > 12L * 1024 * 1024 ||
            !string.Equals(photo.ContentType, "image/jpeg", StringComparison.OrdinalIgnoreCase))
            return Error(400, "GAME_PROOF_PHOTO_INVALID", "Capture a JPEG live-camera photo up to 12 MB.");
        var operation = await db.GameProofSubmissionOperations.SingleOrDefaultAsync(x =>
            x.CaptureSessionId == captureSessionId && x.GameId == gameId && x.AttemptId == attemptId &&
            x.AuthenticatedPlayerUserId == account.UserId, ct);
        if (operation?.State == GameProofSubmissionOperationState.Completed && operation.EvidenceId is Guid existing)
            return Ok(new { gameId, attemptId, evidenceId = existing, stepNumber = operation.StepNumber, status = "PendingAdminReview" });
        if (operation is null)
            return Error(409, "GAME_CAPTURE_SESSION_INVALID", "The one-use capture session is missing or already used.");
        try
        {
            await using var stream = photo.OpenReadStream();
            var header = new byte[3];
            if (await stream.ReadAsync(header, ct) != 3 || header[0] != 0xFF || header[1] != 0xD8 || header[2] != 0xFF)
                return Error(400, "GAME_PROOF_PHOTO_INVALID", "Only a captured JPEG photo is accepted.");
            stream.Position = 0;
            (string MediaId, string AssetId) uploaded;
            if (operation.State == GameProofSubmissionOperationState.Pending)
            {
                uploaded = await media.UploadAsync(stream, photo.Length, account.UserId, gameId, attemptId, captureSessionId, ct);
            }
            else if (operation.State == GameProofSubmissionOperationState.VerificationInFlight &&
                     operation.ProviderReceiptId is not null &&
                     operation.MediaProviderNamespace == "cloudinary-game-private" &&
                     operation.CanonicalMediaId.StartsWith("cloudinary:authenticated:image:", StringComparison.Ordinal))
            {
                // The previous request may have uploaded the private image and
                // then lost its SQL commit/response. Reuse that exact provider
                // receipt on retry instead of uploading a duplicate asset.
                uploaded = (operation.CanonicalMediaId, operation.ProviderReceiptId);
            }
            else
            {
                return Error(409, "GAME_CAPTURE_SESSION_INVALID", "The one-use capture session is missing or already used.");
            }
            var evidence = await submissions.SubmitCurrentStageProofAsync(new SubmitGameStageProofCommand(
                gameId, attemptId, operation.StepNumber, uploaded.MediaId, captureSessionId), account.UserId, clock.GetUtcNow().ToUniversalTime(), ct);
            return Ok(new { gameId, attemptId, evidenceId = evidence.Id, stepNumber = evidence.StepNumber,
                submittedAtUtc = evidence.SubmittedAtUtc, status = "PendingAdminReview" });
        }
        catch (UnauthorizedAccessException) { return Error(403, "GAME_PROOF_CAPTURE_REJECTED", "The proof capture could not be verified."); }
        catch (KeyNotFoundException) { return Error(404, "GAME_ATTEMPT_NOT_FOUND", "The Game attempt was not found."); }
        catch (InvalidOperationException ex) { return Error(409, "GAME_PROOF_NOT_ACCEPTED", ex.Message); }
        catch (HttpRequestException) { return Error(503, "GAME_MEDIA_UNAVAILABLE", "Private Game media upload failed. Try again."); }
        catch (DbUpdateException) { return Error(503, "GAME_PROOF_STORAGE_UNAVAILABLE", "Game proof could not be saved."); }
    }

    private ObjectResult Error(int status, string code, string message) => new(
        ApiErrorResponse.Create(code, message, HttpContext.TraceIdentifier)) { StatusCode = status };
}

public sealed class GameProofPhotoUpload
{
    [FromForm(Name = "photo")]
    public IFormFile? Photo { get; set; }
}
