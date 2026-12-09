using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Wayhunter.Api.Contracts;
using Wayhunter.Api.Contracts.Responses;
using Wayhunter.Api.Services.IdentitySocial;
using Wayhunter.Api.Services.HunterPlaces;
using Wayhunter.Application.Modules.HunterPlaces.Commands;
using Wayhunter.Application.Modules.HunterPlaces.Dtos;
using Wayhunter.Application.Modules.HunterPlaces.Interfaces;
using Wayhunter.Application.Modules.HunterPlaces.Services;
using Wayhunter.Domain.Modules.HunterPlaces.Enums;

namespace Wayhunter.Api.Controllers.Mobile.HunterPlaces;

[ApiController]
[Authorize]
[Route("api/mobile/hunter/submissions")]
public sealed class HunterSubmissionsController : ControllerBase
{
    private readonly HunterSubmissionStatusService _status;
    private readonly ITrustedIdentityAccountReader _accounts;
    private readonly IHunterCaptureSubmissionAccessReader _captureAccess;
    private readonly HunterStartAuthorizedCaptureSessionHandler _startCapture;
    private readonly IHunterEvidenceUploadService _mediaUpload;
    private readonly HunterEvidenceService _evidence;
    private readonly ILogger<HunterSubmissionsController>? _logger;

    public HunterSubmissionsController(
        HunterSubmissionStatusService status,
        ITrustedIdentityAccountReader accounts,
        IHunterCaptureSubmissionAccessReader captureAccess,
        HunterStartAuthorizedCaptureSessionHandler startCapture,
        IHunterEvidenceUploadService mediaUpload,
        HunterEvidenceService evidence,
        ILogger<HunterSubmissionsController>? logger = null)
    {
        _status = status ?? throw new ArgumentNullException(nameof(status));
        _accounts = accounts ?? throw new ArgumentNullException(nameof(accounts));
        _captureAccess = captureAccess ?? throw new ArgumentNullException(nameof(captureAccess));
        _startCapture = startCapture ?? throw new ArgumentNullException(nameof(startCapture));
        _mediaUpload = mediaUpload ?? throw new ArgumentNullException(nameof(mediaUpload));
        _evidence = evidence ?? throw new ArgumentNullException(nameof(evidence));
        _logger = logger;
    }

    [HttpPost("{submissionId:guid}/capture-sessions/{captureSessionId:guid}/evidence/{evidenceType}")]
    [Consumes("multipart/form-data")]
    [RequestSizeLimit(84L * 1024 * 1024)]
    [ProducesResponseType(StatusCodes.Status201Created)]
    [ProducesResponseType<ApiErrorResponse>(StatusCodes.Status400BadRequest)]
    [ProducesResponseType<ApiErrorResponse>(StatusCodes.Status401Unauthorized)]
    [ProducesResponseType<ApiErrorResponse>(StatusCodes.Status404NotFound)]
    [ProducesResponseType<ApiErrorResponse>(StatusCodes.Status409Conflict)]
    [ProducesResponseType<ApiErrorResponse>(StatusCodes.Status503ServiceUnavailable)]
    public async Task<IActionResult> UploadCaptureEvidence(Guid submissionId, Guid captureSessionId,
        string evidenceType, IFormFile? file, CancellationToken cancellationToken)
    {
        if (!TrustedIdentityAccessContract.TryResolveUserId(User, out var userId)) return Unauthorized();
        if (!Enum.TryParse<HunterEvidenceType>(evidenceType, true, out var kind) || !Enum.IsDefined(kind) ||
            file is null || file.Length <= 0)
            return Error(StatusCodes.Status400BadRequest, "hunter_evidence_invalid", "A supported captured media file is required.");
        var video = kind == HunterEvidenceType.Guided360Video;
        var mime = video ? "video/mp4" : "image/jpeg";
        var maxBytes = video ? 80L * 1024 * 1024 : 12L * 1024 * 1024;
        if (file.Length > maxBytes || !string.Equals(file.ContentType, mime, StringComparison.OrdinalIgnoreCase))
            return Error(StatusCodes.Status400BadRequest, "hunter_evidence_invalid", "The media type or file size is not supported.");

        string? receipt = null;
        var bound = false;
        var stage = "access";
        var started = System.Diagnostics.Stopwatch.StartNew();
        try
        {
            var account = await _accounts.FindByUserIdAsync(userId, cancellationToken);
            if (!TrustedIdentityAccessContract.IsActiveAccountOwner(userId, account)) return Unauthorized();
            var submission = await _captureAccess.FindBySubmissionIdAsync(submissionId, cancellationToken);
            if (submission is null || submission.OwnerUserId != userId) return SubmissionNotFound();
            if (submission.Status != HunterSubmissionStatus.Draft)
            {
                _logger?.LogWarning("Hunter evidence rejected: reason=submission_not_draft submission={SubmissionId} session={SessionId} type={EvidenceType} status={Status} trace={TraceId}",
                    submissionId, captureSessionId, kind, submission.Status, HttpContext.TraceIdentifier);
                return Error(StatusCodes.Status409Conflict, "hunter_submission_not_eligible", "Only a draft can receive evidence.");
            }

            await using var stream = file.OpenReadStream();
            var header = new byte[12];
            var read = await stream.ReadAsync(header, cancellationToken);
            var validSignature = video
                ? read >= 8 && header.AsSpan(4, 4).SequenceEqual("ftyp"u8)
                : read >= 3 && header[0] == 0xff && header[1] == 0xd8 && header[2] == 0xff;
            if (!validSignature) return Error(StatusCodes.Status400BadRequest, "hunter_evidence_invalid", "The uploaded bytes do not match the expected capture format.");
            stream.Position = 0;
            stage = "cloudinary_upload";
            receipt = await _mediaUpload.UploadAsync(stream, file.Length, mime, userId,
                submissionId, captureSessionId, kind, cancellationToken);
            _logger?.LogInformation("Hunter evidence stage {Stage} completed in {ElapsedMs} ms", stage, started.ElapsedMilliseconds);
            stage = "receipt_verification_and_sql_bind";
            started.Restart();
            var result = await _evidence.BindAsync(userId, submissionId,
                new HunterEvidenceBindRequestDto { CaptureSessionId = captureSessionId, EvidenceType = kind, ProviderReceipt = receipt },
                cancellationToken);
            _logger?.LogInformation("Hunter evidence stage {Stage} completed in {ElapsedMs} ms", stage, started.ElapsedMilliseconds);
            bound = true;
            return result.Replayed
                ? Ok(new { evidenceId = result.EvidenceId, replayed = true })
                : StatusCode(StatusCodes.Status201Created, new { evidenceId = result.EvidenceId });
        }
        catch (HunterMediaUnavailableException)
        {
            _logger?.LogWarning("Hunter evidence unavailable at {Stage} after {ElapsedMs} ms", stage, started.ElapsedMilliseconds);
            return Error(StatusCodes.Status503ServiceUnavailable, "hunter_media_unavailable", "Trusted private media verification is not configured.");
        }
        catch (HunterEvidenceConflictException ex)
        {
            _logger?.LogWarning("Hunter evidence conflict: reason={Reason} submission={SubmissionId} session={SessionId} type={EvidenceType} trace={TraceId}",
                ex.Reason ?? "unspecified", submissionId, captureSessionId, kind, HttpContext.TraceIdentifier);
            return Error(StatusCodes.Status409Conflict, "hunter_evidence_conflict", ex.Message);
        }
        catch (ArgumentException ex)
        { return Error(StatusCodes.Status400BadRequest, "hunter_evidence_invalid", ex.Message); }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested) { throw; }
        catch (Exception ex)
        {
            _logger?.LogError("Hunter evidence failed at {Stage} after {ElapsedMs} ms ({FailureType})",
                stage, started.ElapsedMilliseconds, ex.GetType().Name);
            return Error(StatusCodes.Status503ServiceUnavailable, "hunter_media_unavailable", "The private media upload or database verification failed.");
        }
        finally
        {
            if (receipt is not null && !bound)
            {
                try { await _mediaUpload.DeleteOrphanAsync(receipt, CancellationToken.None); }
                catch (Exception) { /* Orphan remains authenticated/private; never fail the API response during cleanup. */ }
            }
        }
    }

    [HttpPost("{submissionId:guid}/capture-sessions")]
    [ProducesResponseType<HunterStartCaptureSessionResponseDto>(StatusCodes.Status201Created)]
    [ProducesResponseType<ApiErrorResponse>(StatusCodes.Status401Unauthorized)]
    [ProducesResponseType<ApiErrorResponse>(StatusCodes.Status404NotFound)]
    [ProducesResponseType<ApiErrorResponse>(StatusCodes.Status409Conflict)]
    [ProducesResponseType<ApiErrorResponse>(StatusCodes.Status503ServiceUnavailable)]
    public async Task<IActionResult> StartCaptureSession(
        Guid submissionId,
        CancellationToken cancellationToken)
    {
        if (!TrustedIdentityAccessContract.TryResolveUserId(User, out var userId))
        {
            return Error(StatusCodes.Status401Unauthorized,
                "authentication_required", "Authentication is required.");
        }

        try
        {
            var account = await _accounts.FindByUserIdAsync(userId, cancellationToken);
            if (!TrustedIdentityAccessContract.IsActiveAccountOwner(userId, account))
            {
                return Error(StatusCodes.Status401Unauthorized,
                    "authentication_required", "Authentication is required.");
            }

            var submission = await _captureAccess.FindBySubmissionIdAsync(
                submissionId, cancellationToken);
            if (submission is null ||
                !Guid.TryParseExact(submission.OwnerUserId, "D", out var ownerId) ||
                !Guid.TryParseExact(userId, "D", out var actorId) ||
                ownerId != actorId)
            {
                return SubmissionNotFound();
            }

            if (submission.Status != HunterSubmissionStatus.Draft)
            {
                _logger?.LogWarning("Hunter capture session rejected: reason=submission_not_draft submission={SubmissionId} status={Status} trace={TraceId}",
                    submissionId, submission.Status, HttpContext.TraceIdentifier);
                return Error(StatusCodes.Status409Conflict,
                    "hunter_submission_not_eligible",
                    "The submission cannot start a capture session in its current state.");
            }

            var result = await _startCapture.HandleAsync(
                userId,
                new HunterStartCaptureSessionRequestDto
                {
                    HunterSubmissionId = submissionId
                },
                cancellationToken);
            return StatusCode(StatusCodes.Status201Created, result);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (UnauthorizedAccessException)
        {
            // Recheck after a concurrent lifecycle/ownership change. Missing and
            // foreign submissions remain indistinguishable; a now-ineligible
            // owned submission is reported as a conflict.
            try
            {
                var currentAccount = await _accounts.FindByUserIdAsync(
                    userId, cancellationToken);
                if (!TrustedIdentityAccessContract.IsActiveAccountOwner(
                        userId, currentAccount))
                {
                    return Error(StatusCodes.Status401Unauthorized,
                        "authentication_required", "Authentication is required.");
                }

                var latest = await _captureAccess.FindBySubmissionIdAsync(
                    submissionId, cancellationToken);
                if (latest is not null &&
                    Guid.TryParseExact(latest.OwnerUserId, "D", out var latestOwner) &&
                    Guid.TryParseExact(userId, "D", out var latestActor) &&
                    latestOwner == latestActor)
                {
                    return latest.Status == HunterSubmissionStatus.Draft
                        ? Error(StatusCodes.Status401Unauthorized,
                            "authentication_required", "Authentication is required.")
                        : Error(StatusCodes.Status409Conflict,
                            "hunter_submission_not_eligible",
                            "The submission cannot start a capture session in its current state.");
                }
                return SubmissionNotFound();
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                throw;
            }
            catch (Exception)
            {
                return CaptureUnavailable();
            }
        }
        catch (Exception)
        {
            return CaptureUnavailable();
        }
    }

    [HttpGet("{submissionId:guid}")]
    [ProducesResponseType<HunterSubmissionStatusResponse>(StatusCodes.Status200OK)]
    [ProducesResponseType<ApiErrorResponse>(StatusCodes.Status401Unauthorized)]
    [ProducesResponseType(StatusCodes.Status403Forbidden)]
    [ProducesResponseType<ApiErrorResponse>(StatusCodes.Status404NotFound)]
    [ProducesResponseType<ApiErrorResponse>(StatusCodes.Status503ServiceUnavailable)]
    public async Task<IActionResult> GetSubmission(
        Guid submissionId,
        CancellationToken cancellationToken)
    {
        if (!TrustedIdentityAccessContract.TryResolveUserId(
                User, out var userId))
        {
            return Error(
                StatusCodes.Status401Unauthorized,
                "authentication_required",
                "Authentication is required.");
        }

        try
        {
            var account = await _accounts.FindByUserIdAsync(
                userId, cancellationToken);

            if (!TrustedIdentityAccessContract.IsActiveAccountOwner(
                    userId, account))
            {
                return Error(
                    StatusCodes.Status403Forbidden,
                    "access_denied",
                    "The authenticated account is not allowed to access this resource.");
            }

            var submission = await _status.GetMySubmissionAsync(
                userId, submissionId, cancellationToken);

            // Missing and foreign submissions intentionally share the same
            // empty 404 response so ownership is not disclosed.
            return submission is null
                ? Error(
                    StatusCodes.Status404NotFound,
                    "hunter_submission_not_found",
                    "The requested submission was not found.")
                : Ok(new HunterSubmissionStatusResponse(
                    submission.PlaceName,
                    submission.District,
                    submission.Status,
                    submission.CreatedAtUtc,
                    submission.SubmittedAtUtc,
                    submission.Description,
                    submission.Latitude,
                    submission.Longitude,
                    submission.GpsAccuracyMeters,
                    submission.LocationCapturedAtUtc,
                    submission.ReviewReason,
                    submission.HasVerifiedVideo,
                    submission.HasVerifiedPhoto));
        }
        catch (OperationCanceledException)
            when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception)
        {
            return Error(
                StatusCodes.Status503ServiceUnavailable,
                "hunter_submission_unavailable",
                "The submission could not be retrieved.");
        }
    }

    [HttpGet]
    [ProducesResponseType(typeof(IReadOnlyList<HunterSubmissionResponseDto>), StatusCodes.Status200OK)]
    [ProducesResponseType<ApiErrorResponse>(StatusCodes.Status401Unauthorized)]
    [ProducesResponseType<ApiErrorResponse>(StatusCodes.Status503ServiceUnavailable)]
    public async Task<IActionResult> GetMySubmissions(CancellationToken cancellationToken)
    {
        if (!TrustedIdentityAccessContract.TryResolveUserId(User, out var userId))
            return Error(StatusCodes.Status401Unauthorized, "authentication_required", "Authentication is required.");
        try
        {
            var account = await _accounts.FindByUserIdAsync(userId, cancellationToken);
            if (!TrustedIdentityAccessContract.IsActiveAccountOwner(userId, account))
                return Error(StatusCodes.Status401Unauthorized, "authentication_required", "Authentication is required.");
            return Ok(await _status.GetMySubmissionsAsync(userId, cancellationToken: cancellationToken));
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested) { throw; }
        catch (Exception)
        {
            return Error(StatusCodes.Status503ServiceUnavailable, "hunter_submissions_unavailable", "Submissions could not be retrieved.");
        }
    }

    private ObjectResult Error(int status, string code, string message) =>
        StatusCode(status, ApiErrorResponse.Create(
            code, message, HttpContext.TraceIdentifier));

    private ObjectResult SubmissionNotFound() => Error(
        StatusCodes.Status404NotFound,
        "hunter_submission_not_found",
        "The requested submission was not found.");

    private ObjectResult CaptureUnavailable() => Error(
        StatusCodes.Status503ServiceUnavailable,
        "hunter_capture_unavailable",
        "A capture session could not be created.");
}
