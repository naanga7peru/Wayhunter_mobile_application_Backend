using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Wayhunter.Api.Contracts;
using Wayhunter.Domain.Modules.IdentitySocial.Entities;
using Wayhunter.Domain.Modules.IdentitySocial.Enums;
using Wayhunter.Infrastructure.Persistence.DbContexts;

namespace Wayhunter.Api.Controllers.Mobile.IdentitySocial;

[ApiController]
[Authorize]
[Route("api/mobile/identity/follows")]
[ResponseCache(NoStore = true, Location = ResponseCacheLocation.None)]
public sealed class UserFollowsController(TimeProvider clock) : ControllerBase
{
    public sealed record Person(string UserId, string DisplayName);
    public sealed record Page(IReadOnlyList<Person> Items, bool HasMore);
    public sealed record PublicPerson(string UserId, string DisplayName, string? Bio,
        string? AvatarUrl, string FollowStatus);

    [HttpGet("profiles/{targetId:guid}")]
    public Task<IActionResult> Profile(Guid targetId, CancellationToken ct) =>
        WithActorAsync(async (db, actor) =>
        {
            var target = targetId.ToString("D");
            var result = await (
                from account in VisibleAccounts(db, actor)
                where account.UserId == target
                join profile in db.UserProfiles.AsNoTracking() on account.UserId equals profile.UserId into profiles
                from profile in profiles.DefaultIfEmpty()
                let outgoing = db.UserFollowRelationships.FirstOrDefault(x =>
                    x.FollowerUserId == actor && x.FollowedUserId == target)
                select new PublicPerson(account.UserId, account.DisplayName,
                    profile == null ? null : profile.Bio,
                    profile == null ? null : profile.AvatarUrl,
                    outgoing == null ? "none" : outgoing.AcceptedAtUtc == null ? "pending" : "following"))
                .SingleOrDefaultAsync(ct);
            return result is null ? NotFound() : Ok(result);
        }, ct);

    [HttpGet("search")]
    public Task<IActionResult> Search([FromQuery] string? q, [FromQuery] int page = 1,
        CancellationToken ct = default) => WithActorAsync(async (db, actor) =>
    {
        var term = q?.Trim();
        if (term is null || term.Length is < 2 or > 100) return BadRequest();
        var available = VisibleAccounts(db, actor)
            .Where(account => account.DisplayName.Contains(term));
        return await ReadPageAsync(available, page, ct);
    }, ct);

    [HttpGet("{list}")]
    public Task<IActionResult> Read(string list, [FromQuery] int page = 1,
        CancellationToken ct = default) => WithActorAsync(async (db, actor) =>
    {
        var follows = db.UserFollowRelationships.AsNoTracking();
        IQueryable<string>? ids = list switch
        {
            "followers" => follows.Where(x => x.FollowedUserId == actor &&
                x.AcceptedAtUtc != null).Select(x => x.FollowerUserId),
            "following" => follows.Where(x => x.FollowerUserId == actor &&
                x.AcceptedAtUtc != null).Select(x => x.FollowedUserId),
            "requests" => follows.Where(x => x.FollowedUserId == actor &&
                x.AcceptedAtUtc == null).Select(x => x.FollowerUserId),
            _ => null,
        };
        if (ids is null) return NotFound();

        return await ReadPageAsync(VisibleAccounts(db, actor)
            .Where(account => ids.Contains(account.UserId)), page, ct);
    }, ct);

    private async Task<IActionResult> ReadPageAsync(IQueryable<UserAccount> accounts, int page,
        CancellationToken ct)
    {
        const int pageSize = 20;
        if (page is < 1 or > int.MaxValue / pageSize) return BadRequest();
        var people = await accounts
            .OrderBy(account => account.DisplayName).ThenBy(account => account.UserId)
            .Select(account => new Person(account.UserId, account.DisplayName))
            .Skip((page - 1) * pageSize).Take(pageSize + 1).ToArrayAsync(ct);
        return Ok(new Page(people.Take(pageSize).ToArray(), people.Length > pageSize));
    }

    [HttpPost("outgoing/{targetId:guid}")]
    public Task<IActionResult> RequestFollow(Guid targetId, CancellationToken ct) =>
        WithActorAsync(async (db, actor) =>
        {
            var target = targetId.ToString("D");
            if (targetId == Guid.Empty || actor == target) return BadRequest();
            if (!await VisibleAccounts(db, actor).AnyAsync(x => x.UserId == target, ct))
                return NotFound();

            var existing = db.UserFollowRelationships.AsNoTracking()
                .Where(x => x.FollowerUserId == actor && x.FollowedUserId == target);
            if (await existing.AnyAsync(ct)) return NoContent();

            var request = new UserFollowRelationship(actor, target, clock.GetUtcNow());
            db.UserFollowRelationships.Add(request);
            try
            {
                await db.SaveChangesAsync(ct);
            }
            catch (DbUpdateException)
            {
                db.Entry(request).State = EntityState.Detached;
                if (!await existing.AnyAsync(ct)) throw;
            }
            return NoContent();
        }, ct);

    [HttpPost("requests/{followerId:guid}/accept")]
    public Task<IActionResult> Accept(Guid followerId, CancellationToken ct) =>
        WithActorAsync(async (db, actor) =>
        {
            var incoming = Incoming(db, actor, followerId);
            var now = clock.GetUtcNow();
            var updated = await incoming.Where(x =>
                    x.AcceptedAtUtc == null && x.RequestedAtUtc <= now)
                .ExecuteUpdateAsync(set => set.SetProperty(x => x.AcceptedAtUtc, now), ct);
            if (updated == 0 && !await incoming.AnyAsync(x => x.AcceptedAtUtc != null, ct))
                return NotFound();
            return NoContent();
        }, ct);

    [HttpDelete("requests/{followerId:guid}")]
    public Task<IActionResult> Decline(Guid followerId, CancellationToken ct) =>
        WithActorAsync(async (db, actor) =>
        {
            await Incoming(db, actor, followerId).Where(x => x.AcceptedAtUtc == null)
                .ExecuteDeleteAsync(ct);
            return NoContent();
        }, ct);

    [HttpDelete("outgoing/{targetId:guid}")]
    public Task<IActionResult> Unfollow(Guid targetId, CancellationToken ct) =>
        WithActorAsync(async (db, actor) =>
        {
            var target = targetId.ToString("D");
            await db.UserFollowRelationships
                .Where(x => x.FollowerUserId == actor && x.FollowedUserId == target)
                .ExecuteDeleteAsync(ct);
            return NoContent();
        }, ct);

    private async Task<IActionResult> WithActorAsync(
        Func<WayhunterSharedDbContext, string, Task<IActionResult>> action, CancellationToken ct)
    {
        if (!TrustedIdentityAccessContract.TryResolveUserId(User, out var actor))
            return Unauthorized();
        var db = HttpContext.RequestServices.GetService<WayhunterSharedDbContext>();
        if (db is null) return StatusCode(StatusCodes.Status503ServiceUnavailable);
        var account = await db.Users.AsNoTracking().SingleOrDefaultAsync(x => x.UserId == actor, ct);
        if (!TrustedIdentityAccessContract.IsActiveAccountOwner(actor, account))
            return Forbid();
        return await action(db, actor);
    }

    private static IQueryable<UserFollowRelationship> Incoming(
        WayhunterSharedDbContext db, string actor, Guid followerId)
    {
        var follower = followerId.ToString("D");
        var visible = VisibleAccounts(db, actor);
        return db.UserFollowRelationships.Where(x => x.FollowedUserId == actor &&
            x.FollowerUserId == follower && visible.Any(account => account.UserId == x.FollowerUserId));
    }

    private static IQueryable<UserAccount> VisibleAccounts(WayhunterSharedDbContext db, string actor) =>
        db.Users.AsNoTracking().Where(account => account.UserId != actor &&
            account.Status == UserAccountStatus.Active && account.DeletionRequestedAtUtc == null &&
            account.VerifiedAtUtc != null && account.VerifiedAtUtc >= account.CreatedAtUtc &&
            !db.BlockedUserRelationships.Any(block =>
                (block.BlockerUserId == actor && block.BlockedUserId == account.UserId) ||
                (block.BlockedUserId == actor && block.BlockerUserId == account.UserId)));
}
