using System.Data;
using System.Threading.RateLimiting;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Wayhunter.Api.Contracts;
using Wayhunter.Api.Services.IdentitySocial;
using Wayhunter.Infrastructure.Persistence.DbContexts;

namespace Wayhunter.Api.Controllers.Mobile.IdentitySocial;

[ApiController]
[Authorize]
[Route(IdentityApiContract.MyProfileRoute + "/password")]
[ResponseCache(NoStore = true, Location = ResponseCacheLocation.None)]
public sealed class MyPasswordController(TimeProvider clock) : ControllerBase
{
    private static readonly PartitionedRateLimiter<string> PasswordAttempts =
        PartitionedRateLimiter.Create<string, int>(actor =>
            RateLimitPartition.GetFixedWindowLimiter(
                (int)((uint)StringComparer.Ordinal.GetHashCode(actor) % 4096),
                _ => new FixedWindowRateLimiterOptions
                {
                    PermitLimit = 6,
                    Window = TimeSpan.FromMinutes(1),
                    QueueLimit = 0,
                }));

    public sealed record ChangeRequest(string? CurrentPassword, string? NewPassword, string? ConfirmPassword);

    [HttpPut]
    [RequestSizeLimit(8192)]
    public async Task<IActionResult> Change(ChangeRequest request, CancellationToken ct)
    {
        if (!TrustedIdentityAccessContract.TryResolveUserId(User, out var actor))
            return Unauthorized();
        if (request.CurrentPassword is not { Length: > 0 and <= 256 } current ||
            request.NewPassword is not { Length: >= 8 and <= 256 } next ||
            next != request.ConfirmPassword || current == next)
            return BadRequest();

        var services = HttpContext.RequestServices;
        var db = services.GetService<WayhunterSharedDbContext>();
        var passwords = services.GetService<RegistrationPreparationService>();
        var login = services.GetService<LoginCredentialValidationService>();
        if (db is null || passwords is null || login is null)
            return StatusCode(StatusCodes.Status503ServiceUnavailable);

        using var attempt = PasswordAttempts.AttemptAcquire(actor);
        if (!attempt.IsAcquired) return StatusCode(StatusCodes.Status429TooManyRequests);
        var nextHash = passwords.HashPassword(next, next);
        var strategy = db.Database.CreateExecutionStrategy();
        return await strategy.ExecuteAsync<IActionResult>(async () =>
        {
            db.ChangeTracker.Clear();
            await using var transaction = await db.Database.BeginTransactionAsync(IsolationLevel.Serializable, ct);
            var account = await db.Users.SingleOrDefaultAsync(x => x.UserId == actor, ct);
            if (!TrustedIdentityAccessContract.IsActiveAccountOwner(actor, account))
                return Forbid();
            if (account!.PasswordHash == nextHash)
                return NoContent(); // The same operation committed before a transient connection failure.
            if (!login.Validate(account, current))
                return BadRequest(new { code = "current_password_incorrect" });

            var now = clock.GetUtcNow();
            account.ChangePasswordHash(nextHash);
            var sessions = await db.IdentitySessions.Where(x => x.UserId == actor && x.RevokedAtUtc == null)
                .ToListAsync(ct);
            foreach (var session in sessions) session.Revoke(now);
            var credentials = await db.IdentityPasswordResetCredentials.Where(x =>
                x.UserId == actor && x.RevokedAtUtc == null && x.ConsumedAtUtc == null).ToListAsync(ct);
            foreach (var credential in credentials) credential.RevokeAt(now);
            await db.SaveChangesAsync(ct);
            await transaction.CommitAsync(ct);
            return NoContent();
        });
    }
}
