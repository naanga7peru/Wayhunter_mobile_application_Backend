using Microsoft.EntityFrameworkCore;
using Wayhunter.Api.Authorization;
using Wayhunter.Application.Modules.TripSafety.Notifications;
using Wayhunter.Domain.Modules.Games.Enums;
using Wayhunter.Domain.Modules.HunterPlaces.Enums;
using Wayhunter.Domain.Modules.IdentitySocial.Enums;
using Wayhunter.Infrastructure.Persistence.Models.IdentitySocial;
using Wayhunter.Infrastructure.Persistence.Repositories.TripSafety;

namespace Wayhunter.Api.Services.IdentitySocial;

internal sealed partial class AdminBrowserCatalog
{
    private const string UserDirectory = "users.directory.read";
    private const string PublishedPlaces = "places.published.read";
    private const string GameCreationQueue = "games.creation-queue.read";
    private const string NotificationReads = "notifications.summary.read";
    private const string OwnAuditReads = "settings.audit.own.read";

    private async Task<IResult?> ReadDirectoryAsync(
        HttpContext http, AdminBrowserRead operation, string actor, DateTimeOffset now, CancellationToken ct)
    {
        var (permission, resource) = operation switch
        {
            AdminBrowserRead.Users or AdminBrowserRead.DashboardRegistrations => (UserDirectory, "user"),
            AdminBrowserRead.Places or AdminBrowserRead.Place => (PublishedPlaces, "place"),
            AdminBrowserRead.GameQueue => (GameCreationQueue, "game"),
            AdminBrowserRead.NotificationHistory or AdminBrowserRead.NotificationSummary => (NotificationReads, "notificationJob"),
            AdminBrowserRead.OwnAudit => (OwnAuditReads, "module"),
            _ => (string.Empty, string.Empty)
        };
        if (permission.Length == 0)
            return null;

        var grants = Active(actor, now).Where(x => x.Permission == permission && x.ResourceType == resource);
        if (operation == AdminBrowserRead.OwnAudit)
        {
            if (!await grants.AnyAsync(x => x.ResourceId == Guid.Empty, ct))
                return Results.Forbid();

            return Results.Ok(await Db.Set<AdminBrowserVoucherStockRead>().AsNoTracking()
                .Where(x => x.UserId == actor).OrderByDescending(x => x.ReadAtUtc).ThenBy(x => x.Id)
                .Take(50).Select(x => new { Action = "Voucher stock read", OccurredAtUtc = x.ReadAtUtc }).ToArrayAsync(ct));
        }

        var hasGameQueueModuleGrant = operation == AdminBrowserRead.GameQueue &&
            await Active(actor, now).AnyAsync(x => x.Permission == GameCreationQueue &&
                x.ResourceType == "module" && x.ResourceId == Guid.Empty, ct);
        var allowed = grants.Where(x => x.ResourceId != Guid.Empty).Select(x => x.ResourceId);
        if (!hasGameQueueModuleGrant && !await allowed.AnyAsync(ct))
            return Results.StatusCode(StatusCodes.Status403Forbidden);

        if (operation == AdminBrowserRead.DashboardRegistrations)
            return await ReadDashboardRegistrationsAsync(http, allowed, now, ct);

        if (!TryPageValue(http, "page", 1, out var page) || !TryPageValue(http, "pageSize", 20, out var size) ||
            page < 1 || size is < 1 or > 100 || (page - 1L) * size > int.MaxValue)
            return Results.BadRequest();

        var search = http.Request.Query["search"].ToString().Trim();
        var district = http.Request.Query["district"].ToString().Trim();
        if (search.Length > 120 || district.Length > 120)
            return Results.BadRequest();

        switch (operation)
        {
            case AdminBrowserRead.Users:
            {
                var userIds = allowed.Select(x => x.ToString());
                var users = Db.Users.AsNoTracking().Where(x => userIds.Contains(x.UserId));
                var id = http.Request.Query["userId"].ToString();
                var status = http.Request.Query["status"].ToString();
                if (id.Length > 0)
                {
                    if (!Guid.TryParseExact(id, "D", out var parsed) || parsed == Guid.Empty)
                        return Results.BadRequest();
                    var target = parsed.ToString("D");
                    users = users.Where(x => x.UserId == target);
                }
                if (status.Length > 0)
                {
                    if (!Enum.TryParse<UserAccountStatus>(status, true, out var state) || !Enum.IsDefined(state))
                        return Results.BadRequest();
                    users = users.Where(x => x.Status == state);
                }

                return await DirectoryPage(users.OrderByDescending(x => x.CreatedAtUtc).ThenBy(x => x.UserId)
                    .Select(x => new { x.UserId, x.DisplayName, x.Status, x.CreatedAtUtc, IsVerified = x.VerifiedAtUtc != null }),
                    page, size, ct);
            }
            case AdminBrowserRead.Places:
            case AdminBrowserRead.Place:
            {
                var places = Db.HunterSubmissions.AsNoTracking().Where(x => allowed.Contains(x.Id) &&
                    x.Status == HunterSubmissionStatus.Approved &&
                    Db.HunterReviewDecisions.Any(r => r.HunterSubmissionId == x.Id && r.ResultingStatus == HunterSubmissionStatus.Approved));
                if (search.Length > 0)
                    places = places.Where(x => x.PlaceName.Contains(search));
                if (district.Length > 0)
                    places = places.Where(x => x.District == district);
                var rows = places.Select(x => new { PlaceId = x.Id, x.PlaceName, x.District, PublicationStatus = "Published" });
                if (operation == AdminBrowserRead.Place)
                {
                    var id = RouteId(http, "placeId");
                    var detail = await rows.SingleOrDefaultAsync(x => x.PlaceId == id, ct);
                    return detail is null ? Results.NotFound() : Results.Ok(detail);
                }
                return await DirectoryPage(rows.OrderBy(x => x.District).ThenBy(x => x.PlaceName).ThenBy(x => x.PlaceId), page, size, ct);
            }
            case AdminBrowserRead.GameQueue:
            {
                var games = from game in Db.Games.AsNoTracking()
                            join user in Db.Users.AsNoTracking() on game.CreatorUserId equals user.UserId
                            where (hasGameQueueModuleGrant || allowed.Contains(game.Id)) &&
                               game.Status == GameStatus.PendingApproval && game.SubmittedAtUtc != null
                               && (search == "" || (game.Title ?? "").Contains(search))
                            orderby game.SubmittedAtUtc, game.Id
                            select new { GameId = game.Id, game.CreatorUserId, CreatorNameSnapshot = user.DisplayName,
                                GameTitle = game.Title ?? "",
                                game.Description,
                                game.District,
                                game.Latitude,
                                game.Longitude,
                                game.SubmittedAtUtc,
                                game.Status,
                                game.IsFlaggedForReview,
                                Stages = Db.GameSteps.AsNoTracking()
                                    .Where(step => step.GameId == game.Id)
                                    .OrderBy(step => step.StepNumber)
                                    .Select(step => new
                                    {
                                        step.StepNumber,
                                        TextHint = Db.GameHints
                                            .Where(hint => hint.GameStepId == step.Id)
                                            .Select(hint => hint.TextHint)
                                            .FirstOrDefault(),
                                        PhotoMediaId = Db.GameHints
                                            .Where(hint => hint.GameStepId == step.Id)
                                            .Select(hint => hint.PhotoMediaId)
                                            .FirstOrDefault()
                                    }).ToArray() };
                return await DirectoryPage(games, page, size, ct);
            }
            case AdminBrowserRead.NotificationHistory:
            case AdminBrowserRead.NotificationSummary:
            {
                var jobs = Db.NotificationJobs.AsNoTracking().Where(x => allowed.Contains(x.JobId) &&
                    x.ActorId == actor && x.Kind == NotificationJobKind.AdminMessage);
                if (operation == AdminBrowserRead.NotificationHistory)
                    return Results.Ok(await jobs.OrderByDescending(x => x.DueAtUtc).ThenBy(x => x.JobId).Take(100)
                        .Select(x => new NotificationJobReceipt(x.JobId, x.Revision, x.State, x.DueAtUtc)).ToArrayAsync(ct));
                var id = RouteId(http, "jobId");
                if (!await jobs.AnyAsync(x => x.JobId == id, ct))
                    return Results.NotFound();
                var summary = await EfNotificationWorkflowStore.ReadAdminSummaryAsync(Db, actor, id, ct);
                return summary is null ? Results.NotFound() : Results.Ok(summary);
            }
            default:
                throw new InvalidOperationException("Unexpected browser directory operation.");
        }
    }

    private static async Task<IResult> DirectoryPage<T>(IQueryable<T> query, int page, int size, CancellationToken ct)
    {
        var rows = await query.Skip((page - 1) * size).Take(size + 1).ToArrayAsync(ct);
        return Results.Ok(new { Items = rows.Take(size), HasNext = rows.Length > size });
    }
}
