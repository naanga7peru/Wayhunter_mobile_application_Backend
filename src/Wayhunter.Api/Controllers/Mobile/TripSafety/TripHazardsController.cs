
using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;

using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;

using Wayhunter.Api.Contracts;
using Wayhunter.Api.Services.HunterPlaces;
using Wayhunter.Application.Modules.HunterPlaces.Dtos;
using Wayhunter.Application.Modules.HunterPlaces.Interfaces;
using Wayhunter.Application.Modules.HunterPlaces.Services;
using Wayhunter.Application.Modules.TripSafety.Services;
using Wayhunter.Application.Modules.TripSafety.Interfaces;
using Wayhunter.Domain.Modules.HunterPlaces.Enums;

namespace Wayhunter.Api.Controllers.Mobile.TripSafety;

public sealed record ResolveTripHazardRequest(
    string Reason);

[ApiController]
[Authorize]
public sealed class TripHazardsController : ControllerBase
{
    private readonly TripHazardService _service;
    private readonly IHunterEvidenceUploadService _mediaUpload;
    private readonly IHunterMediaReceiptVerifier _mediaVerifier;

    public TripHazardsController(
        TripHazardService service,
        IHunterEvidenceUploadService mediaUpload,
        IHunterMediaReceiptVerifier mediaVerifier)
    {
        _service = service ??
            throw new ArgumentNullException(nameof(service));
        _mediaUpload = mediaUpload ??
            throw new ArgumentNullException(nameof(mediaUpload));
        _mediaVerifier = mediaVerifier ??
            throw new ArgumentNullException(nameof(mediaVerifier));
    }

    private bool TryAuthenticatedUser(out string userId)
    {
        return TrustedIdentityAccessContract.TryResolveUserId(
            User,
            out userId);
    }

    private static bool IsExpected(Exception exception)
    {
        return exception is ArgumentException
            or KeyNotFoundException
            or UnauthorizedAccessException
            or InvalidOperationException;
    }

    private static IActionResult ToError(Exception exception)
    {
        return exception switch
        {
            UnauthorizedAccessException =>
                new StatusCodeResult(
                    StatusCodes.Status403Forbidden),

            KeyNotFoundException =>
                new NotFoundResult(),

            ArgumentException error =>
                new BadRequestObjectResult(new
                {
                    message = error.Message
                }),

            InvalidOperationException error =>
                new ConflictObjectResult(new
                {
                    message = error.Message
                }),

            _ => throw exception
        };
    }

    // =====================================================
    // MOBILE: REPORT
    // =====================================================

    // POST /api/mobile/trips/{tripPlanId}/hazards
    //
    // Explicit report from owner or active trip member.
    // Initial status is always Reported / Unverified.

    [HttpPost("api/mobile/trips/{tripPlanId:guid}/hazards")]
    public async Task<IActionResult> Report(
        Guid tripPlanId,
        [FromBody] CreateTripHazardRequest request,
        CancellationToken cancellationToken)
    {
        if (!TryAuthenticatedUser(out var userId))
        {
            return Unauthorized();
        }

        if (request is null)
        {
            return BadRequest(new
            {
                message = "Hazard report body is required."
            });
        }

        try
        {
            var result = await _service.ReportAsync(
                tripPlanId,
                userId,
                request,
                cancellationToken);

            return StatusCode(
                StatusCodes.Status201Created,
                result);
        }
        catch (Exception exception)
            when (IsExpected(exception))
        {
            return ToError(exception);
        }
    }

    // Camera-only, authenticated upload. The provider receipt is verified on
    // the server before its private asset reference is committed to SQL.
    // POST /api/mobile/trips/{tripPlanId}/hazards/report-with-photo
    [HttpPost("api/mobile/trips/{tripPlanId:guid}/hazards/report-with-photo")]
    [Consumes("image/jpeg")]
    [RequestSizeLimit(12L * 1024 * 1024)]
    public async Task<IActionResult> ReportWithPhoto(
        Guid tripPlanId,
        [FromQuery] double latitude,
        [FromQuery] double longitude,
        [FromQuery] string description,
        CancellationToken cancellationToken)
    {
        if (!TryAuthenticatedUser(out var userId)) return Unauthorized();
        if (!double.IsFinite(latitude) || latitude is < -90 or > 90 ||
            !double.IsFinite(longitude) || longitude is < -180 or > 180 ||
            string.IsNullOrWhiteSpace(description) || description.Trim().Length > 1000 ||
            !string.Equals(Request.ContentType?.Split(';', 2)[0].Trim(), "image/jpeg", StringComparison.OrdinalIgnoreCase) ||
            Request.ContentLength is not > 0 or > 12L * 1024 * 1024)
            return BadRequest(new { message = "A valid location, description and live JPEG photo are required." });

        string? receipt = null;
        var saved = false;
        try
        {
            await _service.EnsureReportAccessAsync(tripPlanId, userId, cancellationToken);
            await using var content = new MemoryStream((int)Request.ContentLength.Value);
            await Request.Body.CopyToAsync(content, cancellationToken);
            if (content.Length != Request.ContentLength.Value || content.Length < 5)
                return BadRequest(new { message = "The captured photo is incomplete." });
            var bytes = content.GetBuffer();
            var length = checked((int)content.Length);
            if (bytes[0] != 0xff || bytes[1] != 0xd8 || bytes[2] != 0xff ||
                bytes[length - 2] != 0xff || bytes[length - 1] != 0xd9)
                return BadRequest(new { message = "The uploaded bytes are not a complete JPEG photo." });

            content.Position = 0;
            var submissionId = Guid.NewGuid();
            var captureSessionId = Guid.NewGuid();
            receipt = await _mediaUpload.UploadAsync(content, content.Length, "image/jpeg", userId,
                submissionId, captureSessionId, HunterEvidenceType.LivePhoto, cancellationToken);
            var verified = await _mediaVerifier.VerifyAsync(receipt, userId, submissionId,
                captureSessionId, cancellationToken);
            if (verified is null || verified.EvidenceType != HunterEvidenceType.LivePhoto ||
                verified.OwnerUserId != userId || verified.SubmissionId != submissionId ||
                verified.CaptureSessionId != captureSessionId ||
                string.IsNullOrWhiteSpace(verified.PrivateMediaReference))
                return StatusCode(StatusCodes.Status503ServiceUnavailable,
                    new { message = "The private photo could not be verified." });

            var report = await _service.ReportVerifiedAsync(tripPlanId, userId, latitude, longitude,
                description.Trim(), new VerifiedHazardEvidence(verified.OwnerUserId, verified.ProviderAssetId,
                    verified.PrivateMediaReference, verified.SubmissionId, verified.CaptureSessionId,
                    verified.CapturedAtUtc), cancellationToken);
            saved = true;
            return StatusCode(StatusCodes.Status201Created, report);
        }
        catch (HunterMediaUnavailableException)
        {
            return StatusCode(StatusCodes.Status503ServiceUnavailable,
                new { message = "Private hazard photo storage is not configured." });
        }
        catch (Exception exception) when (IsExpected(exception))
        {
            return ToError(exception);
        }
        catch (HttpRequestException)
        {
            return StatusCode(StatusCodes.Status503ServiceUnavailable,
                new { message = "Private photo upload is temporarily unavailable." });
        }
        finally
        {
            if (receipt is not null && !saved)
            {
                try { await _mediaUpload.DeleteOrphanAsync(receipt, CancellationToken.None); }
                catch (Exception) { /* Keep report failure authoritative; asset remains private. */ }
            }
        }
    }

    [HttpGet("api/mobile/hazards/{hazardId:guid}/status")]
    [ResponseCache(NoStore = true, Location = ResponseCacheLocation.None)]
    public async Task<IActionResult> ReporterStatus(Guid hazardId, CancellationToken cancellationToken)
    {
        if (!TryAuthenticatedUser(out var userId)) return Unauthorized();
        var status = await _service.GetReporterStatusAsync(hazardId, userId, cancellationToken);
        return status is null ? NotFound() : Ok(status);
    }

    // =====================================================
    // MOBILE: ROUTE-SCOPED WARNING QUERY
    // =====================================================

    // GET /api/mobile/trips/{tripPlanId}/hazards
    //
    // Only active/eligible route warnings.
    // Never broadcast all worldwide hazard records.


    [HttpPost("api/mobile/trips/{tripPlanId:guid}/hazards/alternative-route")]
    [RequestSizeLimit(1024)]
    [ResponseCache(NoStore = true, Location = ResponseCacheLocation.None)]
    public async Task<IActionResult> PreviewAlternativeRoute(
        Guid tripPlanId,
        [FromServices]
        Wayhunter.Infrastructure.Integrations.Maps.InMemoryRoutePreviewDailyQuota quota,
        CancellationToken cancellationToken)
    {
        if (!TryAuthenticatedUser(out var userId))
        {
            return Unauthorized();
        }

        try
        {
            await _service.EnsureReportAccessAsync(
                tripPlanId,
                userId,
                cancellationToken);

            // Reserve quota for original and alternative route requests.
            if (!quota.TryAcquire(userId) ||
                !quota.TryAcquire(userId))
            {
                return StatusCode(
                    StatusCodes.Status429TooManyRequests,
                    new
                    {
                        code = "ROUTE_DAILY_LIMIT_REACHED"
                    });
            }

            var result = await _service.PreviewAvoidingHazardsAsync(
                tripPlanId,
                userId,
                cancellationToken);

            if (!result.IsSuccess)
            {
                if (result.FailureReason is
                    "ORIGINAL_ROUTE_UNAVAILABLE" or
                    "ALTERNATIVE_ROUTE_UNAVAILABLE")
                {
                    return StatusCode(
                        StatusCodes.Status503ServiceUnavailable,
                        new
                        {
                            code = result.FailureReason
                        });
                }

                return Conflict(new
                {
                    code = result.FailureReason ??
                        "ALTERNATIVE_ROUTE_UNAVAILABLE"
                });
            }

            Response.Headers["Cache-Control"] =
                "private, no-store";

            return Ok(new
            {
                routeGeometry = result.RouteGeometry,
                distanceKm = result.DistanceKm,
                estimatedDurationMinutes =
                    result.EstimatedDurationMinutes,
                providerName = result.ProviderName,
                encodedPolyline = result.EncodedPolyline,
                trafficAware = false
            });
        }
        catch (Exception exception)
            when (IsExpected(exception))
        {
            return ToError(exception);
        }
    }

    [HttpGet("api/mobile/trips/{tripPlanId:guid}/hazards")]
    public async Task<IActionResult> GetWarnings(
        Guid tripPlanId,
        CancellationToken cancellationToken)
    {
        if (!TryAuthenticatedUser(out var userId))
        {
            return Unauthorized();
        }

        try
        {
            var result =
                await _service.GetWarningsForTripAsync(
                    tripPlanId,
                    userId,
                    cancellationToken);

            return Ok(result);
        }
        catch (Exception exception)
            when (IsExpected(exception))
        {
            return ToError(exception);
        }
    }

    // =====================================================
    // ADMIN: VERIFY
    // =====================================================

    // POST /api/admin/hazards/{hazardId}/verify
    //
    // Role must be issued by the trusted M1
    // authentication system, not request JSON.

    [Authorize(Roles = "Admin")]
    [HttpPost("api/admin/hazards/{hazardId:guid}/verify")]
    public async Task<IActionResult> Verify(
        Guid hazardId,
        CancellationToken cancellationToken)
    {
        if (!TryAuthenticatedUser(out var userId))
        {
            return Unauthorized();
        }

        if (!User.IsInRole("Admin"))
        {
            return StatusCode(
                StatusCodes.Status403Forbidden);
        }

        try
        {
            var result = await _service.VerifyAsync(
                hazardId,
                userId,
                cancellationToken);

            return Ok(result);
        }
        catch (Exception exception)
            when (IsExpected(exception))
        {
            return ToError(exception);
        }
    }

    // =====================================================
    // ADMIN: RESOLVE
    // =====================================================

    // POST /api/admin/hazards/{hazardId}/resolve

    [Authorize(Roles = "Admin")]
    [HttpPost("api/admin/hazards/{hazardId:guid}/resolve")]
    public async Task<IActionResult> Resolve(
        Guid hazardId,
        [FromBody] ResolveTripHazardRequest request,
        CancellationToken cancellationToken)
    {
        if (!TryAuthenticatedUser(out var userId))
        {
            return Unauthorized();
        }

        if (!User.IsInRole("Admin"))
        {
            return StatusCode(
                StatusCodes.Status403Forbidden);
        }

        if (request is null)
        {
            return BadRequest(new
            {
                message = "Resolution reason is required."
            });
        }

        try
        {
            var result = await _service.ResolveAsync(
                hazardId,
                userId,
                request.Reason,
                cancellationToken);

            return Ok(result);
        }
        catch (Exception exception)
            when (IsExpected(exception))
        {
            return ToError(exception);
        }
    }
}
