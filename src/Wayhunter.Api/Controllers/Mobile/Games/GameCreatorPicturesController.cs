using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Wayhunter.Api.Contracts.Responses;
using Wayhunter.Api.Services.Games;
using Wayhunter.Api.Services.IdentitySocial;
using Wayhunter.Infrastructure.Persistence.Repositories.Games;

namespace Wayhunter.Api.Controllers.Mobile.Games;

[ApiController, Authorize, Route("api/mobile/games/drafts/{gameId:guid}/stages/{stepNumber:int}/pictures")]
public sealed class GameCreatorPicturesController(IConfiguration configuration, IWebHostEnvironment environment,
    IServiceProvider services, TrustedIdentityResolutionService identity, TimeProvider clock) : ControllerBase
{
    [HttpPost("reservations")]
    public async Task<IActionResult> Reserve(Guid gameId, int stepNumber, CancellationToken ct)
    {
        if (!Enabled()) return NotFound();
        var account = await identity.ResolveActiveAccountAsync(User, ct);
        if (account is null) return Unauthorized();
        var now = clock.GetUtcNow().ToUniversalTime();
        try
        {
            var row = await services.GetRequiredService<SqlGameCreatorPictureStore>().ReserveAsync(
                gameId, stepNumber, account.UserId, Guid.NewGuid(), now, now.AddMinutes(15), ct);
            return Ok(new { row.ReservationId, row.ExpiresAtUtc });
        }
        catch (UnauthorizedAccessException) { return NotFound(); }
        catch (ArgumentException) { return BadRequest(); }
    }

    [HttpPost("reservations/{reservationId:guid}")]
    [Consumes("multipart/form-data")]
    [RequestSizeLimit(13L * 1024 * 1024)]
    public async Task<IActionResult> Upload(Guid gameId, int stepNumber, Guid reservationId,
        IFormFile? file, CancellationToken ct)
    {
        if (!Enabled()) return NotFound();
        var account = await identity.ResolveActiveAccountAsync(User, ct);
        if (account is null) return Unauthorized();
        var store = services.GetRequiredService<SqlGameCreatorPictureStore>();
        var now = clock.GetUtcNow().ToUniversalTime();
        var prior = await store.ReadAsync(reservationId, account.UserId, ct);
        if (prior is null || prior.GameId != gameId || prior.StepNumber != stepNumber) return NotFound();
        Wayhunter.Infrastructure.Persistence.Models.Games.GameCreatorPictureRow row;
        try { row = await store.ReserveAsync(gameId, stepNumber, account.UserId, reservationId, now, now.AddMinutes(15), ct); }
        catch (UnauthorizedAccessException) { return NotFound(); }
        catch (InvalidOperationException) { return Conflict(); }
        if (row.VerificationStatus == 1) return Ok(new { row.MediaId, verified = true });
        if (row.ExpiresAtUtc <= clock.GetUtcNow()) return Conflict();
        if (file is null || file.Length is <= 0 or > 12L * 1024 * 1024 || file.ContentType != "image/jpeg") return BadRequest();
        try
        {
            await using var content = file.OpenReadStream();
            var header = new byte[3];
            if (await content.ReadAsync(header, ct) != 3 || header[0] != 0xff || header[1] != 0xd8 || header[2] != 0xff) return BadRequest();
            content.Position = 0;
            var receipt = await services.GetRequiredService<CloudinaryGameCreatorPictureProvider>()
                .UploadAsync(content, file.Length, gameId, stepNumber, reservationId, ct);
            var bound = await store.BindVerifiedAsync(reservationId, account.UserId, receipt, clock.GetUtcNow().ToUniversalTime(), ct);
            return Ok(new { bound.MediaId, verified = true });
        }
        catch (UnauthorizedAccessException) { return NotFound(); }
        catch (InvalidOperationException) { return Conflict(); }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException)
        { return StatusCode(503, ApiErrorResponse.Create("GAME_CREATOR_MEDIA_UNAVAILABLE", "Private picture upload is unavailable.", HttpContext.TraceIdentifier)); }
    }

    private bool Enabled() => environment.IsDevelopment() && configuration.GetValue<bool>("Games:EnableSqlPersistence") &&
        configuration.GetValue<bool>("Games:EnableCreatorPictureUploads");
}
