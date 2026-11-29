using Wayhunter.Api.Authorization;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Configuration;
using Wayhunter.Api.Contracts;
using Wayhunter.Api.Extensions;
using Wayhunter.Application.Modules.TripSafety.Interfaces;
using Wayhunter.Domain.Modules.TripSafety.Entities;
using Wayhunter.Domain.Modules.TripSafety.Enums;

namespace Wayhunter.Api.Controllers.Admin.TripSafety;

public sealed record AdminHazardDto(
    Guid HazardId,
    string ReporterUserId,
    HazardStatus Status,
    DateTimeOffset ReportedAtUtc,
    DateTimeOffset PhotoCapturedAtUtc,
    DateTimeOffset ExpiresAtUtc,
    double? Latitude,
    double? Longitude,
    string? Description,
    bool HasPhotoEvidence,
    DateTimeOffset? VerifiedAtUtc,
    string? VerifiedByUserId,
    DateTimeOffset? ResolvedAtUtc,
    string? ResolvedByUserId,
    string? ResolutionReason,
    DateTimeOffset? ExpiredAtUtc)
{
    public static AdminHazardDto FromDomain(HazardReport hazard) => new(
        hazard.Id,
        hazard.ReporterUserId,
        hazard.Status,
        hazard.ReportedAtUtc,
        hazard.PhotoCapturedAtUtc,
        hazard.ExpiresAtUtc,
        hazard.Latitude,
        hazard.Longitude,
        hazard.Description,
        !string.IsNullOrWhiteSpace(hazard.PhotoAssetReference),
        hazard.VerifiedAtUtc,
        hazard.VerifiedByUserId,
        hazard.ResolvedAtUtc,
        hazard.ResolvedByUserId,
        hazard.ResolutionReason,
        hazard.ExpiredAtUtc);
}

public sealed record AdminHazardPageDto(
    IReadOnlyList<AdminHazardDto> Items,
    int Page,
    int PageSize,
    int TotalCount);

[ApiController]
[Authorize(Policy = AdminSafetyServiceCollectionExtensions.Policy)]
[ResponseCache(NoStore = true, Location = ResponseCacheLocation.None)]
[Route("api/admin/hazards")]
public sealed class AdminHazardsController(
    IHazardReportRepository hazards,
    IConfiguration configuration) : ControllerBase
{
    [HttpGet]
    [AdminBrowserReadAttribute(AdminBrowserRead.Hazards)]
    public async Task<IActionResult> List(
        [FromQuery] int page = 1,
        [FromQuery] int pageSize = 20,
        [FromQuery] HazardStatus? status = null,
        CancellationToken cancellationToken = default)
    {
        if (!TrustedIdentityAccessContract.TryResolveUserId(User, out _))
            return Unauthorized();
        if (!configuration.GetValue<bool>("TripSafety:EnableSqlPersistence"))
            return StatusCode(StatusCodes.Status503ServiceUnavailable);
        if (page < 1 || pageSize is < 1 or > 100 || (long)(page - 1) * pageSize > int.MaxValue ||
            status.HasValue && !Enum.IsDefined(status.Value))
            return BadRequest(new { message = "Page must be positive and pageSize must be between 1 and 100." });

        var result = await hazards.GetAdminPageAsync(
            (page - 1) * pageSize, pageSize, status, cancellationToken);
        return Ok(new AdminHazardPageDto(
            result.Items.Select(AdminHazardDto.FromDomain).ToArray(),
            page,
            pageSize,
            result.TotalCount));
    }

    [HttpGet("{hazardId:guid}")]
    [AdminBrowserReadAttribute(AdminBrowserRead.Hazard)]
    public async Task<IActionResult> Read(
        Guid hazardId,
        CancellationToken cancellationToken)
    {
        if (!TrustedIdentityAccessContract.TryResolveUserId(User, out _))
            return Unauthorized();
        if (!configuration.GetValue<bool>("TripSafety:EnableSqlPersistence"))
            return StatusCode(StatusCodes.Status503ServiceUnavailable);
        if (hazardId == Guid.Empty)
            return NotFound();

        var hazard = await hazards.GetAdminByIdAsync(hazardId, cancellationToken);
        return hazard is null ? NotFound() : Ok(AdminHazardDto.FromDomain(hazard));
    }
}
