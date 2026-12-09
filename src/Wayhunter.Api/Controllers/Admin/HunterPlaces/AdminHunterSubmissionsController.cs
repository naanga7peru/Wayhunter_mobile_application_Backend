using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using System.Diagnostics;
using Wayhunter.Api.Authorization;
using Wayhunter.Api.Contracts.Responses;
using Wayhunter.Api.Services.HunterPlaces;
using Wayhunter.Application.Modules.HunterPlaces.Dtos;
using Wayhunter.Application.Modules.HunterPlaces.Services;
using Wayhunter.Infrastructure.Persistence.DbContexts;
using Wayhunter.Infrastructure.Persistence.Models.IdentitySocial;
using Wayhunter.Domain.Modules.HunterPlaces.Enums;

namespace Wayhunter.Api.Controllers.Admin.HunterPlaces;

[ApiController]
[Authorize(Policy = CoinsWalletAdministratorPolicy.Name)]
[Route("api/admin/hunter/submissions")]
public sealed class AdminHunterSubmissionsController : ControllerBase
{
    private readonly HunterSubmissionStatusService _submissions;

    public AdminHunterSubmissionsController(HunterSubmissionStatusService submissions) =>
        _submissions = submissions ?? throw new ArgumentNullException(nameof(submissions));

    [HttpGet]
    [AdminBrowserReadAttribute(AdminBrowserRead.HunterQueue)]
    [ProducesResponseType(typeof(IReadOnlyList<HunterSubmissionResponseDto>), StatusCodes.Status200OK)]
    [ProducesResponseType<ApiErrorResponse>(StatusCodes.Status401Unauthorized)]
    [ProducesResponseType<ApiErrorResponse>(StatusCodes.Status403Forbidden)]
    [ProducesResponseType<ApiErrorResponse>(StatusCodes.Status503ServiceUnavailable)]
    public async Task<IActionResult> Pending(CancellationToken cancellationToken)
    {
        try
        {
            return Ok(await _submissions.GetPendingReviewAsync(cancellationToken));
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested) { throw; }
        catch (Exception)
        {
            return StatusCode(StatusCodes.Status503ServiceUnavailable, ApiErrorResponse.Create(
                "hunter_review_queue_unavailable", "Pending submissions could not be retrieved.", HttpContext.TraceIdentifier));
        }
    }

    [HttpGet("{submissionId:guid}/evidence")]
    [AdminBrowserReadAttribute(AdminBrowserRead.HunterEvidence)]
    [ResponseCache(NoStore = true, Location = ResponseCacheLocation.None)]
    public async Task<IActionResult> Evidence(Guid submissionId, [FromServices] WayhunterSharedDbContext db,
        CancellationToken ct)
    {
        if (User.Identity?.AuthenticationType != "WayhunterAdminBrowser") return Unauthorized();
        var actor = User.FindFirst(System.Security.Claims.ClaimTypes.NameIdentifier)?.Value;
        var now = DateTimeOffset.UtcNow;
        if (string.IsNullOrWhiteSpace(actor) || !await db.Set<AdminBrowserReadGrant>().AsNoTracking().AnyAsync(x =>
            x.UserId == actor && x.Permission == "hunter.verification.read" &&
            x.ResourceType == "hunterSubmission" && x.ResourceId == submissionId &&
            x.GrantedAtUtc <= now && x.RevokedAtUtc == null &&
            (x.ExpiresAtUtc == null || x.ExpiresAtUtc > now), ct)) return Forbid();
        var submission = await db.HunterSubmissions.AsNoTracking().SingleOrDefaultAsync(x => x.Id == submissionId, ct);
        if (submission is null) return NotFound();
        var evidence = await db.HunterEvidence.AsNoTracking()
            .Where(x => x.HunterSubmissionId == submissionId && x.OwnerUserId == submission.UserId &&
                x.ProviderVerifiedAtUtc != null && x.CaptureSessionId != null &&
                x.ProviderAssetIdHash != null && x.ProviderReceiptDigest != null)
            .Select(x => new { x.EvidenceType, x.CapturedAtUtc, x.ProviderVerifiedAtUtc })
            .ToArrayAsync(ct);
        return Ok(evidence.Select(x => new { Type = x.EvidenceType == HunterEvidenceType.LivePhoto ? "photo" : "video",
            x.CapturedAtUtc, x.ProviderVerifiedAtUtc }));
    }

    [HttpGet("{submissionId:guid}/evidence/{kind}")]
    [AdminBrowserReadAttribute(AdminBrowserRead.HunterEvidence)]
    [ResponseCache(NoStore = true, Location = ResponseCacheLocation.None)]
    public async Task<IActionResult> EvidenceMedia(Guid submissionId, string kind,
        [FromServices] WayhunterSharedDbContext db,
        [FromServices] CloudinaryHunterReviewMediaProvider media,
        [FromServices] ILogger<AdminHunterSubmissionsController> logger, CancellationToken ct)
    {
        if (User.Identity?.AuthenticationType != "WayhunterAdminBrowser") return Unauthorized();
        var actor = User.FindFirst(System.Security.Claims.ClaimTypes.NameIdentifier)?.Value;
        var now = DateTimeOffset.UtcNow;
        if (string.IsNullOrWhiteSpace(actor) || !await db.Set<AdminBrowserReadGrant>().AsNoTracking().AnyAsync(x =>
            x.UserId == actor && x.Permission == "hunter.verification.read" &&
            x.ResourceType == "hunterSubmission" && x.ResourceId == submissionId &&
            x.GrantedAtUtc <= now && x.RevokedAtUtc == null &&
            (x.ExpiresAtUtc == null || x.ExpiresAtUtc > now), ct)) return Forbid();
        var type = kind == "photo" ? HunterEvidenceType.LivePhoto :
            kind == "video" ? HunterEvidenceType.Guided360Video : (HunterEvidenceType?)null;
        if (type is null) return NotFound();
        var submission = await db.HunterSubmissions.AsNoTracking().SingleOrDefaultAsync(x => x.Id == submissionId, ct);
        if (submission is null) return NotFound();
        var evidence = await db.HunterEvidence.AsNoTracking().SingleOrDefaultAsync(x =>
            x.HunterSubmissionId == submissionId && x.OwnerUserId == submission.UserId &&
            x.EvidenceType == type && x.ProviderVerifiedAtUtc != null && x.CaptureSessionId != null &&
            x.ProviderAssetIdHash != null && x.ProviderReceiptDigest != null, ct);
        if (evidence is null) return NotFound();
        var responseTimer = Stopwatch.StartNew();
        try
        {
            if (type == HunterEvidenceType.Guided360Video)
            {
                var range = Request.Headers.Range.ToString();
                var download = await media.OpenVideoAsync(evidence, range, ct);
                using var upstream = download.Response;
                Response.Headers.CacheControl = "private, no-store";
                Response.Headers["Accept-Ranges"] = "bytes";
                Response.Headers["X-Content-Type-Options"] = "nosniff";
                Response.ContentType = "video/mp4";
                Response.ContentLength = download.End - download.Start + 1;
                if (!string.IsNullOrWhiteSpace(range))
                {
                    Response.StatusCode = StatusCodes.Status206PartialContent;
                    Response.Headers["Content-Range"] = $"bytes {download.Start}-{download.End}/{download.Length}";
                }
                logger.LogInformation("Hunter private video backend headers ready: elapsedMs={ElapsedMs}", responseTimer.ElapsedMilliseconds);
                using var transferTimeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
                transferTimeout.CancelAfter(TimeSpan.FromSeconds(string.IsNullOrWhiteSpace(range) ? 90 : 30));
                try
                {
                    await using var source = await upstream.Content.ReadAsStreamAsync(transferTimeout.Token);
                    await source.CopyToAsync(Response.Body, transferTimeout.Token);
                    logger.LogInformation("Hunter private video range relayed: bytes={Bytes}, elapsedMs={ElapsedMs}",
                        Response.ContentLength, responseTimer.ElapsedMilliseconds);
                }
                catch (Exception ex) when (ex is OperationCanceledException or IOException or HttpRequestException)
                {
                    logger.LogWarning("Hunter private video transfer stopped before completion.");
                    HttpContext.Abort();
                }
                return new EmptyResult();
            }
            var result = await media.ReadAsync(evidence, ct);
            Response.Headers.CacheControl = "private, no-store";
            logger.LogInformation("Hunter private photo backend response ready: bytes={Bytes}, elapsedMs={ElapsedMs}",
                result.Bytes.Length, responseTimer.ElapsedMilliseconds);
            return File(result.Bytes, result.ContentType, enableRangeProcessing: result.ContentType == "video/mp4");
        }
        catch (ArgumentOutOfRangeException) { return StatusCode(StatusCodes.Status416RangeNotSatisfiable); }
        catch (Exception ex) when (ex is InvalidOperationException or HttpRequestException or TaskCanceledException)
        {
            logger.LogWarning("Hunter private media retrieval unavailable: stage=provider, errorType={ErrorType}", ex.GetType().Name);
            return StatusCode(StatusCodes.Status503ServiceUnavailable);
        }
    }
}
