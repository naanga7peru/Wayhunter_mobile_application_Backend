using Wayhunter.Api.Authorization;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Configuration;
using Wayhunter.Api.Contracts;
using Wayhunter.Api.Extensions;
using Wayhunter.Application.Modules.TripSafety.Interfaces;
using Wayhunter.Domain.Modules.TripSafety.Entities;
using Wayhunter.Domain.Modules.TripSafety.Enums;
using Microsoft.EntityFrameworkCore;
using Wayhunter.Infrastructure.Persistence.DbContexts;
using Wayhunter.Infrastructure.Persistence.Models.IdentitySocial;
using Wayhunter.Api.Services.HunterPlaces;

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
    DateTimeOffset? ExpiredAtUtc,
    bool CanModerate = false)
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
    [HttpGet("{hazardId:guid}/photo")]
    [AdminBrowserReadAttribute(AdminBrowserRead.HazardPhoto)]
    public async Task<IActionResult> Photo(Guid hazardId, [FromServices] WayhunterSharedDbContext db,
        [FromServices] CloudinaryHazardMediaProvider media, CancellationToken ct)
    {
        if (User.Identity?.AuthenticationType != "WayhunterAdminBrowser" ||
            !TrustedIdentityAccessContract.TryResolveUserId(User, out var actor)) return Unauthorized();
        var now = DateTimeOffset.UtcNow;
        if (!await db.Set<AdminBrowserReadGrant>().AsNoTracking().AnyAsync(x => x.UserId == actor &&
            x.Permission == "hazards.read" && x.ResourceType == "hazard" && x.ResourceId == hazardId &&
            x.GrantedAtUtc <= now && x.RevokedAtUtc == null && (x.ExpiresAtUtc == null || x.ExpiresAtUtc > now), ct))
            return Forbid();
        var hazard = await hazards.GetAdminByIdAsync(hazardId, ct);
        if (hazard is null) return NotFound();
        var connection = db.Database.GetDbConnection();
        await db.Database.OpenConnectionAsync(ct);
        try
        {
            await using var command = connection.CreateCommand();
            command.CommandText = "SELECT ReporterUserId, ProviderAssetId, PrivateMediaReference, SubmissionId, CaptureSessionId FROM dbo.HazardVerifiedPhotoEvidence WHERE HazardId = @id";
            var parameter = command.CreateParameter(); parameter.ParameterName = "@id"; parameter.Value = hazardId; command.Parameters.Add(parameter);
            await using var reader = await command.ExecuteReaderAsync(ct);
            if (!await reader.ReadAsync(ct)) return NotFound();
            var reporter = reader.GetString(0); var asset = reader.GetString(1); var reference = reader.GetString(2);
            var submission = reader.GetGuid(3); var capture = reader.GetGuid(4);
            if (!string.Equals(reporter, hazard.ReporterUserId, StringComparison.Ordinal) ||
                !string.Equals(reference, hazard.PhotoAssetReference, StringComparison.Ordinal)) return NotFound();
            await reader.DisposeAsync();
            try
            {
                var bytes = await media.ReadAsync(asset, reference, submission, capture, ct);
                Response.Headers.CacheControl = "private, no-store";
                return File(bytes, "image/jpeg");
            }
            catch (Exception ex) when (ex is InvalidOperationException or HttpRequestException or TaskCanceledException)
            { return StatusCode(StatusCodes.Status503ServiceUnavailable); }
        }
        finally { await db.Database.CloseConnectionAsync(); }
    }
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
