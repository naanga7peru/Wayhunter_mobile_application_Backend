using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Wayhunter.Api.Contracts;
using Wayhunter.Api.Services.HomeAdsAnalytics;
using Wayhunter.Infrastructure.Persistence.DbContexts;
using Wayhunter.Infrastructure.Persistence.Models.IdentitySocial;

namespace Wayhunter.Api.Controllers.Mobile.IdentitySocial;

[ApiController]
[Authorize]
[Route(IdentityApiContract.MyProfileRoute + "/avatar")]
[ResponseCache(NoStore = true, Location = ResponseCacheLocation.None)]
public sealed class MyAvatarController : ControllerBase
{
    private const int MaxUploadBytes = 512 * 1024;
    private const int MaxStoredBytes = 1024 * 1024;
    public sealed record AvatarUpload(string? ContentType, string? Base64);
    public sealed record AvatarImage(string ContentType, string Base64);

    [HttpGet]
    public Task<IActionResult> Read(CancellationToken ct) => WithAccountAsync(async (db, userId) =>
    {
        var image = await db.UserAvatars.AsNoTracking()
            .Where(x => x.UserId == userId).Select(x => x.Png).SingleOrDefaultAsync(ct);
        return image is null ? NoContent() : Ok(new AvatarImage("image/png", Convert.ToBase64String(image)));
    }, ct);

    [HttpPut]
    [RequestSizeLimit(720 * 1024)]
    public Task<IActionResult> Update(AvatarUpload request, CancellationToken ct) =>
        WithAccountAsync(async (db, userId) =>
        {
            if (request.ContentType is not ("image/jpeg" or "image/png" or "image/webp") ||
                string.IsNullOrEmpty(request.Base64) ||
                request.Base64.Length > ((MaxUploadBytes + 2) / 3) * 4)
                return BadRequest();

            byte[] png;
            try
            {
                var bytes = Convert.FromBase64String(request.Base64);
                if (bytes.Length > MaxUploadBytes) return BadRequest();
                png = AdvertisementImageValidator.Validate(bytes, request.ContentType).Content;
            }
            catch (Exception ex) when (ex is FormatException or ArgumentException)
            {
                return BadRequest();
            }

            if (png.Length > MaxStoredBytes) return BadRequest();
            var owned = db.UserAvatars.Where(x => x.UserId == userId);
            if (await owned.ExecuteUpdateAsync(set => set.SetProperty(x => x.Png, png), ct) == 0)
            {
                var avatar = new UserAvatarRow { UserId = userId, Png = png };
                db.UserAvatars.Add(avatar);
                try
                {
                    await db.SaveChangesAsync(ct);
                }
                catch (DbUpdateException)
                {
                    db.Entry(avatar).State = EntityState.Detached;
                    if (await owned.ExecuteUpdateAsync(set => set.SetProperty(x => x.Png, png), ct) == 0)
                        throw;
                }
            }
            return NoContent();
        }, ct);

    private async Task<IActionResult> WithAccountAsync(
        Func<WayhunterSharedDbContext, string, Task<IActionResult>> action, CancellationToken ct)
    {
        if (!TrustedIdentityAccessContract.TryResolveUserId(User, out var userId))
            return Unauthorized();
        var db = HttpContext.RequestServices.GetService<WayhunterSharedDbContext>();
        if (db is null) return StatusCode(StatusCodes.Status503ServiceUnavailable);
        var account = await db.Users.AsNoTracking().SingleOrDefaultAsync(x => x.UserId == userId, ct);
        if (!TrustedIdentityAccessContract.IsActiveAccountOwner(userId, account))
            return Forbid();
        return await action(db, userId);
    }
}
