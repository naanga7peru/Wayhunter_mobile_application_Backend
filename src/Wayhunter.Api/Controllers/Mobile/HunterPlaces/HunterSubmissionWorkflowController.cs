using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Wayhunter.Api.Authorization;
using Wayhunter.Api.Contracts;
using Wayhunter.Api.Contracts.Responses;
using Wayhunter.Api.Services.IdentitySocial;
using Wayhunter.Application.Modules.HunterPlaces.Dtos;
using Wayhunter.Application.Modules.HunterPlaces.Interfaces;
using Wayhunter.Application.Modules.HunterPlaces.Services;
using Wayhunter.Domain.Modules.HunterPlaces.Enums;
using Wayhunter.Domain.Modules.IdentitySocial.Enums;
using Wayhunter.Infrastructure.Persistence.DbContexts;
using Wayhunter.Infrastructure.Persistence.Models.IdentitySocial;

namespace Wayhunter.Api.Controllers.Mobile.HunterPlaces;

public sealed record HunterReviewActionRequest(string? Reason);

[ApiController]
[Authorize]
[Route("api/mobile/hunter/submissions")]
public sealed class HunterSubmissionWorkflowController : ControllerBase
{
    private readonly ITrustedIdentityAccountReader _accounts;
    private readonly HunterEvidenceService _evidence;
    private readonly HunterSubmissionStatusService _status;
    private readonly HunterSubmissionStatusTransitionService _transitions;
    private readonly ILogger<HunterSubmissionWorkflowController> _logger;

    public HunterSubmissionWorkflowController(ITrustedIdentityAccountReader accounts,
        HunterEvidenceService evidence,
        HunterSubmissionStatusService status, HunterSubmissionStatusTransitionService transitions,
        ILogger<HunterSubmissionWorkflowController> logger)
    { _accounts = accounts; _evidence = evidence; _status = status; _transitions = transitions; _logger = logger; }

    [HttpPost("{submissionId:guid}/evidence")]
    public async Task<IActionResult> BindEvidence(Guid submissionId,
        [FromBody] HunterEvidenceBindRequestDto request, CancellationToken cancellationToken)
    {
        if (!TrustedIdentityAccessContract.TryResolveUserId(User, out var userId)) return Unauthorized();
        try
        {
            var account = await _accounts.FindByUserIdAsync(userId, cancellationToken);
            if (!TrustedIdentityAccessContract.IsActiveAccountOwner(userId, account)) return Unauthorized();
            var result = await _evidence.BindAsync(userId, submissionId, request, cancellationToken);
            return result.Replayed ? Ok(new { result.EvidenceId, replayed = true }) : StatusCode(StatusCodes.Status201Created, new { result.EvidenceId });
        }
        catch (HunterMediaUnavailableException)
        { return StatusCode(503, ApiErrorResponse.Create("hunter_media_unavailable", "Trusted private media verification is not configured.", HttpContext.TraceIdentifier)); }
        catch (HunterEvidenceConflictException ex)
        { return Conflict(ApiErrorResponse.Create("hunter_evidence_conflict", ex.Message, HttpContext.TraceIdentifier)); }
        catch (ArgumentException ex)
        { return BadRequest(ApiErrorResponse.Create("hunter_evidence_invalid", ex.Message, HttpContext.TraceIdentifier)); }
        catch (UnauthorizedAccessException) { return Unauthorized(); }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested) { throw; }
        catch (Exception)
        { return StatusCode(503, ApiErrorResponse.Create("hunter_evidence_unavailable", "Evidence could not be verified and bound.", HttpContext.TraceIdentifier)); }
    }

    [HttpPost("{submissionId:guid}/submit")]
    public async Task<IActionResult> Submit(Guid submissionId, CancellationToken cancellationToken)
    {
        if (!TrustedIdentityAccessContract.TryResolveUserId(User, out var userId)) return Unauthorized();
        try
        {
            var account = await _accounts.FindByUserIdAsync(userId, cancellationToken);
            if (!TrustedIdentityAccessContract.IsActiveAccountOwner(userId, account)) return Unauthorized();
            var own = await _status.GetMySubmissionAsync(userId, submissionId, cancellationToken);
            if (own is null) return NotFound(ApiErrorResponse.Create("hunter_submission_not_found", "Submission was not found.", HttpContext.TraceIdentifier));
            if (own.Status == HunterSubmissionStatus.PendingReview) return Ok(own);
            if (own.Status != HunterSubmissionStatus.Draft) return Conflict(ApiErrorResponse.Create("hunter_submission_not_eligible", "Submission is not a Draft.", HttpContext.TraceIdentifier));
            if (!await _transitions.SubmitDraftAsync(submissionId, cancellationToken))
                return Conflict(ApiErrorResponse.Create("hunter_submission_conflict", "Submission changed before it could be submitted.", HttpContext.TraceIdentifier));
            return Ok(await _status.GetMySubmissionAsync(userId, submissionId, cancellationToken));
        }
        catch (HunterEvidenceIncompleteException ex)
        { return Conflict(ApiErrorResponse.Create("hunter_evidence_incomplete", ex.Message, HttpContext.TraceIdentifier)); }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested) { throw; }
        catch (Exception ex)
        {
            _logger.LogError(ex,
                "Hunter submission {SubmissionId} could not be queued. TraceId={TraceId}",
                submissionId, HttpContext.TraceIdentifier);
            return StatusCode(503, ApiErrorResponse.Create("hunter_submission_unavailable", "Submission could not be completed.", HttpContext.TraceIdentifier));
        }
    }
}

[ApiController]
[Authorize(Policy = CoinsWalletAdministratorPolicy.Name)]
[Route("api/admin/hunter/submissions")]
public sealed class AdminHunterReviewController : ControllerBase
{
    private readonly IHunterReviewService _review;
    private readonly WayhunterSharedDbContext _db;
    public AdminHunterReviewController(IHunterReviewService review, WayhunterSharedDbContext db)
    { _review = review; _db = db; }

    [HttpPost("{submissionId:guid}/approve")]
    [AdminBrowserWrite("hunter.verification.write")]
    public Task<IActionResult> Approve(Guid submissionId, [FromBody] HunterReviewActionRequest? request,
        CancellationToken cancellationToken) => Review(submissionId, HunterSubmissionStatus.Approved, request, cancellationToken);

    [HttpPost("{submissionId:guid}/reject")]
    [AdminBrowserWrite("hunter.verification.write")]
    public Task<IActionResult> Reject(Guid submissionId, [FromBody] HunterReviewActionRequest request,
        CancellationToken cancellationToken) => Review(submissionId, HunterSubmissionStatus.Rejected, request, cancellationToken);

    private async Task<IActionResult> Review(Guid id, HunterSubmissionStatus status,
        HunterReviewActionRequest? body, CancellationToken token)
    {
        if (id == Guid.Empty) return BadRequest(ApiErrorResponse.Create("hunter_submission_invalid", "Submission ID is required.", HttpContext.TraceIdentifier));
        if (!TrustedIdentityAccessContract.TryResolveUserId(User, out var reviewer)) return Unauthorized();
        try
        {
            var now = DateTimeOffset.UtcNow;
            if (!await _db.Users.AsNoTracking().AnyAsync(x => x.UserId == reviewer &&
                    x.Status == UserAccountStatus.Active && x.DeletionRequestedAtUtc == null, token) ||
                !await _db.UserRoleAssignments.AsNoTracking().AnyAsync(x => x.UserId == reviewer &&
                    x.Role == "Admin" && x.Status == "Active" && x.RevokedAtUtc == null, token) ||
                !await _db.Set<AdminBrowserReadGrant>().AsNoTracking().AnyAsync(x =>
                    x.UserId == reviewer && x.Permission == "hunter.verification.write" &&
                    x.ResourceType == "hunterSubmission" && x.ResourceId == id &&
                    x.GrantedAtUtc <= now && x.RevokedAtUtc == null &&
                    (x.ExpiresAtUtc == null || x.ExpiresAtUtc > now), token)) return Forbid();
            var owner = await _db.HunterSubmissions.AsNoTracking()
                .Where(x => x.Id == id).Select(x => x.UserId).SingleOrDefaultAsync(token);
            if (owner is null) return NotFound();
            if (string.Equals(owner, reviewer, StringComparison.OrdinalIgnoreCase)) return Forbid();
            var result = await _review.ReviewAsync(reviewer,
                new HunterReviewRequestDto { HunterSubmissionId = id, ResultingStatus = status, Reason = body?.Reason }, token);
            return Ok(result);
        }
        catch (ArgumentException ex) { return BadRequest(ApiErrorResponse.Create("hunter_review_invalid", ex.Message, HttpContext.TraceIdentifier)); }
        catch (UnauthorizedAccessException) { return Unauthorized(); }
        catch (InvalidOperationException ex) { return Conflict(ApiErrorResponse.Create("hunter_review_conflict", ex.Message, HttpContext.TraceIdentifier)); }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { throw; }
        catch (Exception) { return StatusCode(503, ApiErrorResponse.Create("hunter_review_unavailable", "Review could not be persisted.", HttpContext.TraceIdentifier)); }
    }
}
