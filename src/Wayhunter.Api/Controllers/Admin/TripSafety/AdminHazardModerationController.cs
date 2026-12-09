using System.Data;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Wayhunter.Api.Authorization;
using Wayhunter.Api.Contracts;
using Wayhunter.Api.Extensions;
using Wayhunter.Infrastructure.Persistence.DbContexts;
using Wayhunter.Infrastructure.Persistence.Models.IdentitySocial;

namespace Wayhunter.Api.Controllers.Admin.TripSafety;

public sealed record BrowserHazardResolveRequest(string? Reason);

[ApiController]
[Authorize(Policy = AdminSafetyServiceCollectionExtensions.Policy)]
[ResponseCache(NoStore = true, Location = ResponseCacheLocation.None)]
[Route("api/admin/hazards")]
public sealed class AdminHazardModerationController(
    WayhunterSharedDbContext db,
    TimeProvider clock,
    IConfiguration configuration,
    IWebHostEnvironment environment) : ControllerBase
{
    [HttpPost("{hazardId:guid}/moderation/verify")]
    [AdminBrowserWrite("hazards.moderation.write")]
    public Task<IActionResult> Verify(
        Guid hazardId,
        CancellationToken ct)
        => ChangeAsync(hazardId, true, null, ct);

    [HttpPost("{hazardId:guid}/moderation/resolve")]
    [AdminBrowserWrite("hazards.moderation.write")]
    public Task<IActionResult> Resolve(
        Guid hazardId,
        [FromBody] BrowserHazardResolveRequest request,
        CancellationToken ct)
        => ChangeAsync(hazardId, false, request?.Reason, ct);

    private async Task<IActionResult> ChangeAsync(
        Guid hazardId,
        bool verify,
        string? reason,
        CancellationToken ct)
    {
        if (!environment.IsDevelopment() ||
            !configuration.GetValue<bool>(
                "AdminBrowserAuth:EnableHazardModerationWrites") ||
            !configuration.GetValue<bool>(
                "TripSafety:EnableSqlPersistence") ||
            !db.Database.IsSqlServer())
            return StatusCode(503);

        var connection = db.Database.GetDbConnection();

        if (!string.Equals(
                connection.DataSource,
                @"(localdb)\MSSQLLocalDB",
                StringComparison.OrdinalIgnoreCase) ||
            !string.Equals(
                connection.Database,
                "Wayhunter_E2E_FlutterBackend",
                StringComparison.OrdinalIgnoreCase))
            return StatusCode(503);

        if (User.Identity?.AuthenticationType !=
                "WayhunterAdminBrowser" ||
            !User.IsInRole("Admin") ||
            !TrustedIdentityAccessContract.TryResolveUserId(
                User, out var actor))
            return StatusCode(403);

        if (hazardId == Guid.Empty)
            return BadRequest();

        if (!verify &&
            (string.IsNullOrWhiteSpace(reason) ||
             reason.Trim().Length > 500))
            return BadRequest(new
            {
                message = "Enter a valid resolution reason."
            });

        var strategy = db.Database.CreateExecutionStrategy();
        var auditId = Guid.NewGuid();

        try
        {
            return await strategy.ExecuteAsync<IActionResult>(
                async () =>
            {
                db.ChangeTracker.Clear();

                await using var transaction =
                    await db.Database.BeginTransactionAsync(
                        IsolationLevel.Serializable, ct);

                var now = clock.GetUtcNow().ToUniversalTime();

                var grants = db.Set<AdminBrowserReadGrant>()
                    .Where(x =>
                        x.UserId == actor &&
                        x.ResourceType == "hazard" &&
                        x.ResourceId == hazardId &&
                        x.GrantedAtUtc <= now &&
                        x.RevokedAtUtc == null &&
                        (x.ExpiresAtUtc == null ||
                         x.ExpiresAtUtc > now));

                var canRead = await grants.AnyAsync(
                    x => x.Permission == "hazards.read", ct);

                var canWrite = await grants.AnyAsync(
                    x => x.Permission ==
                        "hazards.moderation.write", ct);

                if (!canRead || !canWrite)
                    return StatusCode(403);

                var activeAdmin = await db.Users.AnyAsync(
                    x => x.UserId == actor &&
                    x.Status ==
                        Wayhunter.Domain.Modules.IdentitySocial.Enums
                            .UserAccountStatus.Active &&
                    x.DeletionRequestedAtUtc == null, ct);

                var activeRole =
                    await db.UserRoleAssignments.AnyAsync(
                        x => x.UserId == actor &&
                        x.Role == "Admin" &&
                        x.Status == "Active" &&
                        x.RevokedAtUtc == null, ct);

                if (!activeAdmin || !activeRole)
                    return StatusCode(403);

                var hazard = await db.HazardReports
                    .AsTracking()
                    .SingleOrDefaultAsync(
                        x => x.Id == hazardId, ct);

                if (hazard is null)
                    return NotFound();

                if (string.Equals(hazard.ReporterUserId, actor, StringComparison.OrdinalIgnoreCase))
                    return StatusCode(403);

                var action = verify ? "Verify" : "Resolve";

                var previousStatus = hazard.Status.ToString();

                // Preserve domain validation and lifecycle rules.
                if (verify)
                    hazard.Verify(actor, now);
                else
                    hazard.Resolve(actor, reason!, now);

                var newStatus = hazard.Status.ToString();

                await db.SaveChangesAsync(ct);

                await db.Database.ExecuteSqlInterpolatedAsync(
                    $"""
                    INSERT INTO dbo.AdminHazardModerationAudit
                    (
                        Id, HazardId, ActorUserId, Action,
                        PreviousStatus, NewStatus, OccurredAtUtc
                    )
                    VALUES
                    (
                        {auditId}, {hazardId}, {actor}, {action},
                        {previousStatus}, {newStatus}, {now}
                    )
                    """, ct);

                await transaction.CommitAsync(ct);

                return Ok(AdminHazardDto.FromDomain(hazard));
            });
        }
        catch (DbUpdateConcurrencyException)
        {
            return Conflict(new
            {
                message = "Hazard was changed by another request."
            });
        }
        catch (ArgumentException ex)
        {
            return BadRequest(new { message = ex.Message });
        }
        catch (InvalidOperationException ex)
        {
            return Conflict(new { message = ex.Message });
        }
    }
}
