using System.Data;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Wayhunter.Api.Authorization;
using Wayhunter.Api.Contracts;
using Wayhunter.Api.Extensions;
using Wayhunter.Domain.Modules.IdentitySocial.Enums;
using Wayhunter.Infrastructure.Persistence.DbContexts;
using Wayhunter.Infrastructure.Persistence.Models.IdentitySocial;

namespace Wayhunter.Api.Controllers.Admin;

[ApiController]
[Authorize(Policy = AdminSafetyServiceCollectionExtensions.Policy)]
[Route("api/admin/users")]
public sealed class UserModerationController(WayhunterSharedDbContext db, TimeProvider clock) : ControllerBase
{
    [HttpPost("{userId:guid}/suspend"), AdminBrowserWrite("users.moderation.write")]
    public Task<IActionResult> Suspend(Guid userId, CancellationToken ct) => ChangeAsync(userId, true, ct);

    [HttpPost("{userId:guid}/reactivate"), AdminBrowserWrite("users.moderation.write")]
    public Task<IActionResult> Reactivate(Guid userId, CancellationToken ct) => ChangeAsync(userId, false, ct);

    private async Task<IActionResult> ChangeAsync(Guid userId, bool suspend, CancellationToken ct)
    {
        if (!TrustedIdentityAccessContract.TryResolveUserId(User, out var actor) || userId == Guid.Empty)
            return Unauthorized();
        var targetId = userId.ToString("D");
        if (targetId == actor)
            return Conflict(new { error = "Administrator self-moderation is prohibited." });

        var now = clock.GetUtcNow().ToUniversalTime();
        var strategy = db.Database.CreateExecutionStrategy();
        return await strategy.ExecuteAsync<IActionResult>(async () =>
        {
        db.ChangeTracker.Clear();
        await using var transaction = await db.Database.BeginTransactionAsync(IsolationLevel.Serializable, ct);
        var grants = db.Set<AdminBrowserReadGrant>();
        var canWrite = await grants.AnyAsync(x => x.UserId == actor &&
            x.Permission == "users.moderation.write" && x.ResourceType == "module" &&
            x.ResourceId == Guid.Empty && x.GrantedAtUtc <= now && x.RevokedAtUtc == null &&
            (x.ExpiresAtUtc == null || x.ExpiresAtUtc > now), ct);
        var canReadTarget = await grants.AnyAsync(x => x.UserId == actor &&
            x.Permission == "users.directory.read" && x.ResourceType == "user" &&
            x.ResourceId == userId && x.GrantedAtUtc <= now && x.RevokedAtUtc == null &&
            (x.ExpiresAtUtc == null || x.ExpiresAtUtc > now), ct);
        if (!canWrite || !canReadTarget)
            return Forbid();

        var account = await db.Users.SingleOrDefaultAsync(x => x.UserId == targetId, ct);
        if (account is null)
            return NotFound();
        if (await db.UserRoleAssignments.AnyAsync(x => x.UserId == targetId &&
            x.Role == "Admin" && x.Status == "Active" && x.RevokedAtUtc == null, ct))
            return Conflict(new { error = "Administrator accounts cannot be moderated here." });
        if (account.Status != (suspend ? UserAccountStatus.Active : UserAccountStatus.Suspended))
            return Conflict(new { error = "Account status no longer permits this action." });

        if (suspend)
        {
            account.Suspend();
            var sessions = await db.IdentitySessions.Where(x => x.UserId == targetId &&
                x.RevokedAtUtc == null && x.CreatedAtUtc <= now && x.ExpiresAtUtc > now).ToListAsync(ct);
            foreach (var session in sessions)
                session.Revoke(now);
        }
        else
            account.Reactivate();

        db.UserModerationAudit.Add(new UserModerationAuditRow
        {
            Id = Guid.NewGuid(), ActorUserId = actor, TargetUserId = targetId,
            Action = suspend ? "Suspend" : "Reactivate", OccurredAtUtc = now
        });
        await db.SaveChangesAsync(ct);
        await transaction.CommitAsync(ct);
        return Ok(new { userId = targetId, status = account.Status });
        });
    }
}
