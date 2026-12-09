using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Wayhunter.Api.Authorization;
using Wayhunter.Api.Contracts;
using Wayhunter.Api.Extensions;
using Wayhunter.Api.Services.Games;
using Wayhunter.Domain.Modules.Games.Enums;
using Wayhunter.Infrastructure.Persistence.DbContexts;
using Wayhunter.Infrastructure.Persistence.Models.IdentitySocial;

namespace Wayhunter.Api.Controllers.Admin.Games;

[ApiController]
[Authorize(Policy = AdminSafetyServiceCollectionExtensions.Policy)]
[Route("api/admin/games/inventory")]
[ResponseCache(NoStore = true, Location = ResponseCacheLocation.None)]
public sealed class GameInventoryController(WayhunterSharedDbContext db, TimeProvider clock) : ControllerBase
{
    private const string Permission = "games.inventory.read";

    [HttpGet, AdminBrowserRead(AdminBrowserRead.GameInventory)]
    public async Task<IActionResult> List(
        [FromQuery] int page = 1, [FromQuery] int pageSize = 20,
        [FromQuery] string? search = null, [FromQuery] string? status = null,
        CancellationToken ct = default)
    {
        if (!await IsAllowedAsync(ct)) return Forbid();
        if (!IsAvailable()) return StatusCode(503);
        if (page < 1 || pageSize is < 1 or > 50 || (page - 1L) * pageSize > int.MaxValue)
            return BadRequest();

        search = search?.Trim();
        status = status?.Trim();
        if (search?.Length > 100 || status?.Length > 40) return BadRequest();
        GameStatus? filter = null;
        if (!string.IsNullOrEmpty(status))
        {
            if (!Enum.GetNames<GameStatus>().Any(name =>
                    string.Equals(name, status, StringComparison.OrdinalIgnoreCase)))
                return BadRequest();
            filter = Enum.Parse<GameStatus>(status, true);
        }

        var games = db.Games.AsNoTracking();
        if (!string.IsNullOrEmpty(search))
        {
            var term = search;
            var idMatch = Guid.TryParse(term, out var parsedId) ? parsedId : Guid.Empty;
            games = games.Where(game => game.Id == idMatch ||
                (game.Title != null && game.Title.Contains(term)) ||
                game.CreatorUserId.Contains(term) ||
                db.Users.Any(user => user.UserId == game.CreatorUserId && user.DisplayName.Contains(term)));
        }

        var statusCounts = await games.GroupBy(game => game.Status)
            .Select(group => new { Status = group.Key, Count = group.Count() })
            .ToArrayAsync(ct);
        var totalSearch = statusCounts.Sum(group => group.Count);
        if (filter is { } selected) games = games.Where(game => game.Status == selected);
        var total = await games.CountAsync(ct);
        var rows = await games.OrderBy(game => game.Title).ThenBy(game => game.Id)
            .Skip((page - 1) * pageSize).Take(pageSize)
            .Select(game => new
            {
                game.Id, game.Title, game.District, game.CreatorUserId, game.Status,
                game.SubmittedAtUtc, game.ApprovedAtUtc, game.ExpiresAtUtc,
                CreatorName = db.Users.Where(user => user.UserId == game.CreatorUserId)
                    .Select(user => user.DisplayName).FirstOrDefault(),
                StageCount = db.GameSteps.Count(step => step.GameId == game.Id),
                AttemptCount = db.GameAttempts.Count(attempt => attempt.GameId == game.Id),
                HasWinner = db.GameWinners.Any(winner => winner.GameId == game.Id)
            }).ToArrayAsync(ct);

        return Ok(new
        {
            page, pageSize, total, totalSearch,
            statusCounts = statusCounts.Select(x => new { status = x.Status.ToString(), count = x.Count }),
            items = rows.Select(row => new
            {
                row.Id, row.Title, row.District, row.CreatorUserId,
                creatorDisplayName = row.CreatorName,
                status = row.Status.ToString(), row.SubmittedAtUtc, row.ApprovedAtUtc,
                row.ExpiresAtUtc, row.StageCount, row.AttemptCount, row.HasWinner
            })
        });
    }

    [HttpGet("{gameId:guid}"), AdminBrowserRead(AdminBrowserRead.GameInventory)]
    public async Task<IActionResult> Detail(Guid gameId, CancellationToken ct)
    {
        if (!await IsAllowedAsync(ct)) return Forbid();
        if (!IsAvailable()) return StatusCode(503);
        if (gameId == Guid.Empty) return NotFound();

        var game = await db.Games.AsNoTracking().SingleOrDefaultAsync(x => x.Id == gameId, ct);
        if (game is null) return NotFound();
        var creatorName = await db.Users.AsNoTracking()
            .Where(x => x.UserId == game.CreatorUserId)
            .Select(x => x.DisplayName).FirstOrDefaultAsync(ct);
        var stages = await db.GameSteps.AsNoTracking().Where(x => x.GameId == gameId)
            .OrderBy(x => x.StepNumber).Select(x => new { x.Id, x.StepNumber }).ToArrayAsync(ct);
        var stageIds = stages.Select(x => x.Id).ToArray();
        var hints = await db.GameHints.AsNoTracking().Where(x => stageIds.Contains(x.GameStepId))
            .Select(x => new { x.GameStepId, x.TextHint, x.PhotoMediaId }).ToArrayAsync(ct);
        var pictures = await db.GameCreatorPictures.AsNoTracking()
            .Where(x => x.GameId == gameId && x.CreatorUserId == game.CreatorUserId &&
                x.VerificationStatus == 1 && x.VerifiedAtUtc != null && x.RevokedAtUtc == null)
            .Select(x => new { x.MediaId, x.StepNumber, x.ReservationId, x.PrivateMediaReference })
            .ToArrayAsync(ct);
        var attempts = await db.GameAttempts.AsNoTracking().CountAsync(x => x.GameId == gameId, ct);
        var completed = await db.GameAttemptProgress.AsNoTracking().CountAsync(x =>
            x.GameId == gameId && x.Status == GameProgressStatus.Completed, ct);
        var rejected = await db.GameAttemptProgress.AsNoTracking().CountAsync(x =>
            x.GameId == gameId && x.Status == GameProgressStatus.Rejected, ct);
        var winner = await db.GameWinners.AsNoTracking()
            .Where(x => x.GameId == gameId)
            .Select(x => new { x.PlayerUserId, x.AttemptId, x.ApprovedAtUtc,
                DisplayName = db.Users.Where(user => user.UserId == x.PlayerUserId)
                    .Select(user => user.DisplayName).FirstOrDefault() })
            .SingleOrDefaultAsync(ct);

        return Ok(new
        {
            game.Id, game.Title, game.Description, game.District, game.Latitude, game.Longitude,
            game.CreatorUserId, creatorDisplayName = creatorName,
            status = game.Status.ToString(), game.DurationMinutes, stageCount = stages.Length,
            game.SubmittedAtUtc, game.ApprovedAtUtc, game.ExpiresAtUtc,
            game.RejectionReason, game.DisabledReason, game.IsFlaggedForReview, game.FlagReason,
            attemptCount = attempts, completedAttemptCount = completed, rejectedAttemptCount = rejected,
            hasWinner = winner is not null,
            winner,
            stages = stages.Select(stage =>
            {
                var stageHints = hints.Where(hint => hint.GameStepId == stage.Id).ToArray();
                var picture = pictures.FirstOrDefault(p => p.StepNumber == stage.StepNumber &&
                    stageHints.Any(hint => string.Equals(hint.PhotoMediaId,
                        p.MediaId.ToString("D"), StringComparison.OrdinalIgnoreCase)) &&
                    string.Equals(p.PrivateMediaReference,
                        ExpectedReference(gameId, stage.StepNumber, p.ReservationId),
                        StringComparison.Ordinal));
                return new
                {
                    stage.StepNumber,
                    textClues = stageHints.Where(x => !string.IsNullOrWhiteSpace(x.TextHint))
                        .Select(x => x.TextHint).ToArray(),
                    hasVerifiedPicture = picture is not null,
                    pictureMediaId = picture?.MediaId
                };
            })
        });
    }

    [HttpGet("{gameId:guid}/stages/{stepNumber:int}/pictures/{mediaId:guid}"),
     AdminBrowserRead(AdminBrowserRead.GameInventory)]
    public async Task<IActionResult> Picture(Guid gameId, int stepNumber, Guid mediaId,
        [FromServices] CloudinaryGameProofCaptureVerifier media, CancellationToken ct)
    {
        if (!await IsAllowedAsync(ct)) return Forbid();
        if (!IsAvailable()) return StatusCode(503);
        if (gameId == Guid.Empty || mediaId == Guid.Empty || stepNumber <= 0) return NotFound();

        var match = await (
            from picture in db.GameCreatorPictures.AsNoTracking()
            join game in db.Games.AsNoTracking() on picture.GameId equals game.Id
            join step in db.GameSteps.AsNoTracking() on game.Id equals step.GameId
            join hint in db.GameHints.AsNoTracking() on step.Id equals hint.GameStepId
            where game.Id == gameId && step.StepNumber == stepNumber &&
                picture.MediaId == mediaId && picture.StepNumber == stepNumber &&
                picture.CreatorUserId == game.CreatorUserId &&
                hint.PhotoMediaId == mediaId.ToString("D") &&
                picture.VerificationStatus == 1 && picture.VerifiedAtUtc != null &&
                picture.RevokedAtUtc == null
            select new { picture.PrivateMediaReference, picture.ReservationId })
            .Take(2).ToArrayAsync(ct);
        if (match.Length != 1 || !string.Equals(match[0].PrivateMediaReference,
                ExpectedReference(gameId, stepNumber, match[0].ReservationId), StringComparison.Ordinal))
            return NotFound();
        try
        {
            return File(await media.DownloadPrivateJpegAsync(match[0].PrivateMediaReference!, ct),
                "image/jpeg");
        }
        catch (Exception ex) when (ex is InvalidOperationException or HttpRequestException or TaskCanceledException &&
            !ct.IsCancellationRequested)
        {
            return StatusCode(503);
        }
    }

    private bool IsAvailable() => db.Database.IsSqlServer() &&
        HttpContext.RequestServices.GetRequiredService<IConfiguration>()
            .GetValue<bool>("Games:EnableSqlPersistence");

    private async Task<bool> IsAllowedAsync(CancellationToken ct)
    {
        if (!TrustedIdentityAccessContract.TryResolveUserId(User, out var actor) ||
            !db.Database.IsSqlServer()) return false;
        var now = clock.GetUtcNow();
        return await db.Set<AdminBrowserReadGrant>().AsNoTracking().AnyAsync(x =>
            x.UserId == actor && x.Permission == Permission &&
            x.ResourceType == "module" && x.ResourceId == Guid.Empty &&
            x.GrantedAtUtc <= now && x.RevokedAtUtc == null &&
            (x.ExpiresAtUtc == null || x.ExpiresAtUtc > now), ct);
    }

    private static string ExpectedReference(Guid gameId, int stepNumber, Guid reservationId) =>
        $"cloudinary:authenticated:image:wayhunter/games/creator/{gameId:D}/{stepNumber}/{reservationId:D}";
}
