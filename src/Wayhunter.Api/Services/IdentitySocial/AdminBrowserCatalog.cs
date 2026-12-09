using Wayhunter.Domain.Modules.CoinsWallet.Entities;
using Wayhunter.Domain.Modules.HunterPlaces.Enums;
using Microsoft.EntityFrameworkCore;
using Wayhunter.Api.Authorization;
using Wayhunter.Api.Controllers.Admin.TripSafety;
using Wayhunter.Application.Modules.CoinsWallet.Dtos;
using Wayhunter.Domain.Modules.HomeAdsAnalytics.Entities;
using Wayhunter.Domain.Modules.TripSafety.Enums;
using Wayhunter.Infrastructure.Persistence.Configurations.HomeAdsAnalytics;
using Wayhunter.Infrastructure.Persistence.DbContexts;
using Wayhunter.Infrastructure.Persistence.Models.IdentitySocial;
using Wayhunter.Infrastructure.Persistence.Repositories.CoinsWallet;

namespace Wayhunter.Api.Services.IdentitySocial;

internal sealed partial class AdminBrowserCatalog(WayhunterSharedDbContext db, IConfiguration configuration)
{
    private WayhunterSharedDbContext Db => db;

    internal const string Hazards = "hazards.read";
    internal const string Merchants = "merchants.read";
    internal const string Stock = "vouchers.stock.read";
    internal const string Campaigns = "campaigns.read";
    internal const string Sponsors = "sponsors.read";
    internal const string HunterQueue = "hunter.verification.read";
    internal const string Ads = "advertisements.read";
    internal const string CoinReports = "coins.reports.read";
    internal const string Redemptions = "redemptions.queue.read";
    internal const string DashboardOverview = "dashboard.overview.read";

    private IQueryable<AdminBrowserReadGrant> Active(string actor, DateTimeOffset now) =>
        db.Set<AdminBrowserReadGrant>().Where(x => x.UserId == actor && x.GrantedAtUtc <= now &&
            x.RevokedAtUtc == null && (x.ExpiresAtUtc == null || x.ExpiresAtUtc > now));

    internal Task<string[]> PermissionsAsync(string actor, DateTimeOffset now, CancellationToken ct) =>
        Active(actor, now).Where(x =>
                x.Permission == Hazards && x.ResourceType == "hazard" && x.ResourceId != Guid.Empty ||
                x.Permission == Merchants && x.ResourceType == "merchant" && x.ResourceId != Guid.Empty ||
                x.Permission == Stock && x.ResourceType == "module" && x.ResourceId == Guid.Empty &&
                    Active(actor, now).Any(offer => offer.Permission == Stock && offer.ResourceType == "voucherOffer" &&
                        offer.ResourceId != Guid.Empty) ||
                x.Permission == Campaigns && x.ResourceType == "campaign" && x.ResourceId != Guid.Empty ||
                x.Permission == Sponsors && x.ResourceType == "sponsor" && x.ResourceId != Guid.Empty ||
                x.Permission == HunterQueue && x.ResourceType == "hunterSubmission" && x.ResourceId != Guid.Empty ||
                x.Permission == Ads &&
                    (x.ResourceType == "advertisement" && x.ResourceId != Guid.Empty ||
                     x.ResourceType == "module" && x.ResourceId == Guid.Empty) ||
                x.Permission == Redemptions && x.ResourceType == "voucherRequest" && x.ResourceId != Guid.Empty ||
                x.Permission == Redemptions && x.ResourceType == "module" && x.ResourceId == Guid.Empty ||
                x.Permission == "redemptions.request.write" && x.ResourceType == "module" && x.ResourceId == Guid.Empty ||
                x.Permission == CoinReports && x.ResourceType == "module" && x.ResourceId == Guid.Empty ||
                x.Permission == UserDirectory && x.ResourceType == "user" && x.ResourceId != Guid.Empty ||
                x.Permission == PublishedPlaces && x.ResourceType == "place" && x.ResourceId != Guid.Empty ||
                x.Permission == GameCreationQueue &&
                    (x.ResourceType == "module" && x.ResourceId == Guid.Empty ||
                     x.ResourceType == "game" && x.ResourceId != Guid.Empty) ||
                x.Permission == "games.stage-proofs.read" && x.ResourceType == "module" && x.ResourceId == Guid.Empty ||
                x.Permission == "games.completions.read" && x.ResourceType == "module" && x.ResourceId == Guid.Empty ||
                x.Permission == "games.leaderboard.read" && x.ResourceType == "module" && x.ResourceId == Guid.Empty ||
                x.Permission == "games.inventory.read" && x.ResourceType == "module" && x.ResourceId == Guid.Empty ||
                x.Permission == NotificationReads && x.ResourceType == "notificationJob" && x.ResourceId != Guid.Empty ||
                x.Permission == OwnAuditReads && x.ResourceType == "module" && x.ResourceId == Guid.Empty ||
                x.Permission == TripDirectory && x.ResourceType == "trip" && x.ResourceId != Guid.Empty ||
                x.Permission == GroupSafety && x.ResourceType == "tripSession" && x.ResourceId != Guid.Empty &&
                    Active(actor, now).Any(g => g.Permission == GroupSafety && g.ResourceType == "trip" && g.ResourceId != Guid.Empty) ||
                x.Permission == DashboardOverview && x.ResourceType == "module" && x.ResourceId == Guid.Empty)
            .Select(x => x.Permission).Distinct().ToArrayAsync(ct);

    internal async Task<IResult> ReadAsync(
        HttpContext http, AdminBrowserRead operation, string actor, DateTimeOffset now, CancellationToken ct)
    {
        if (operation == AdminBrowserRead.DashboardPlannedTrips)
            return await ReadPlannedTripCountsAsync(http, actor, ct);

        var tripRead = await ReadAuditedTripsAsync(http, operation, actor, ct);
        if (tripRead is not null)
            return tripRead;

        var directory = await ReadDirectoryAsync(http, operation, actor, now, ct);
        if (directory is not null)
            return directory;

        string permission = operation switch
        {
            AdminBrowserRead.Hazards or AdminBrowserRead.Hazard => Hazards,
            AdminBrowserRead.Merchants or AdminBrowserRead.MerchantOffers => Merchants,
            AdminBrowserRead.VoucherStock => Stock,
            AdminBrowserRead.Campaigns or AdminBrowserRead.Campaign => Campaigns,
            AdminBrowserRead.Sponsors => Sponsors,
            AdminBrowserRead.HunterQueue => HunterQueue,
            AdminBrowserRead.Advertisements or AdminBrowserRead.Advertisement => Ads,
            AdminBrowserRead.CoinOperations or AdminBrowserRead.CoinRules or AdminBrowserRead.CoinReconciliation => CoinReports,
            AdminBrowserRead.RedemptionQueue => Redemptions,
            _ => throw new ArgumentOutOfRangeException(nameof(operation))
        };
        string resourceType = permission switch
        {
            Hazards => "hazard",
            Merchants => "merchant",
            Stock => "voucherOffer",
            Campaigns => "campaign",
            HunterQueue => "hunterSubmission",
            Ads => "advertisement",
            Redemptions => "voucherRequest",
            CoinReports => "module",
            _ => "sponsor"
        };
        var grants = Active(actor, now);
        if (permission == CoinReports)
        {
            if (!await grants.AnyAsync(x => x.Permission == CoinReports && x.ResourceType == "module" &&
                    x.ResourceId == Guid.Empty, ct))
                return Results.StatusCode(StatusCodes.Status403Forbidden);
            if (!RuntimeEnabled(CoinReports))
                return Results.StatusCode(StatusCodes.Status503ServiceUnavailable);

            var store = new SqlCoinAdministrationStore(db);
            if (operation == AdminBrowserRead.CoinOperations)
                return Results.Ok(await store.GetOperationsReportAsync(ct));
            if (operation == AdminBrowserRead.CoinRules)
                return Results.Ok((await store.GetRuleVersionsAsync(ct)).Select(x => new
                {
                    x.RuleVersionId, x.VersionCode, x.VoucherCostCoins, x.VoucherReferenceLkr,
                    x.EffectiveFromUtc, x.EffectiveUntilUtc, x.CreatedAtUtc
                }).ToArray());

            var report = await store.GetReconciliationReportAsync(now, ct);
            return Results.Ok(new
            {
                report.GeneratedAtUtc,
                Exceptions = report.Exceptions.Select(x => new { x.Code }).ToArray()
            });
        }

        var allowed = grants.Where(x => x.Permission == permission && x.ResourceType == resourceType)
            .Select(x => x.ResourceId).Where(id => id != Guid.Empty);
        var allAdvertisements = permission == Ads && await grants.AnyAsync(x =>
            x.Permission == Ads &&
            x.ResourceType == "module" &&
            x.ResourceId == Guid.Empty, ct);

        var allPendingRedemptions = permission == Redemptions && await grants.AnyAsync(x =>
            x.Permission == Redemptions && x.ResourceType == "module" && x.ResourceId == Guid.Empty, ct);
        if (permission == Stock && !await grants.AnyAsync(x => x.Permission == Stock &&
                x.ResourceType == "module" && x.ResourceId == Guid.Empty, ct) ||
            !allPendingRedemptions && !allAdvertisements && !await allowed.AnyAsync(ct))
            return Results.StatusCode(StatusCodes.Status403Forbidden);

        if (!RuntimeEnabled(permission))
            return Results.StatusCode(StatusCodes.Status503ServiceUnavailable);

        var page = 1;
        var size = 20;
        if (operation is AdminBrowserRead.Hazards or AdminBrowserRead.Merchants or
                AdminBrowserRead.MerchantOffers or AdminBrowserRead.VoucherStock or AdminBrowserRead.Campaigns or AdminBrowserRead.RedemptionQueue)
        {
            if (!TryPageValue(http, "page", 1, out page) || !TryPageValue(http, "pageSize", 20, out size) ||
                page < 1 || size is < 1 or > 100 || (long)(page - 1) * size > int.MaxValue)
                return Results.BadRequest();
        }

        switch (operation)
        {
            case AdminBrowserRead.HunterQueue:
            {
                var hunterReviewWritesEnabled = configuration.GetValue<bool>("AdminBrowserAuth:EnableHunterReviewWrites");
                return Results.Ok(await db.HunterSubmissions.AsNoTracking()
                    .Where(x => x.Status == HunterSubmissionStatus.PendingReview && allowed.Contains(x.Id))
                    .OrderBy(x => x.SubmittedAtUtc).ThenBy(x => x.Id)
                    .Select(x => new { SubmissionId = x.Id, x.PlaceName, x.District, x.Description,
                        x.Latitude, x.Longitude, x.GpsAccuracyMeters, x.LocationCapturedAtUtc,
                        x.UserNameSnapshot, x.Status, x.CreatedAtUtc, x.SubmittedAtUtc,
                        CanApprove = hunterReviewWritesEnabled && x.UserId != actor && grants.Any(g =>
                            g.Permission == "hunter.verification.write" && g.ResourceType == "hunterSubmission" && g.ResourceId == x.Id),
                        CanReject = hunterReviewWritesEnabled && x.UserId != actor && grants.Any(g =>
                            g.Permission == "hunter.verification.write" && g.ResourceType == "hunterSubmission" && g.ResourceId == x.Id),
                        HasVerifiedEvidence = db.HunterEvidence.Any(e => e.HunterSubmissionId == x.Id &&
                            e.OwnerUserId == x.UserId && e.ProviderVerifiedAtUtc != null) })
                    .ToArrayAsync(ct));
            }
            case AdminBrowserRead.Advertisements:
            case AdminBrowserRead.Advertisement:
            {
                var ads = db.Advertisements.AsNoTracking().Where(x => allAdvertisements || allowed.Contains(x.Id))
                    .Select(x => new { x.Id, x.Title, x.ImageUrl, x.DestinationUrl, x.StartAtUtc, x.EndAtUtc,
                        x.IsEnabled, x.Placement, x.Status });
                if (operation == AdminBrowserRead.Advertisements)
                    return Results.Ok(await ads.OrderBy(x => x.StartAtUtc).ThenBy(x => x.Id).ToArrayAsync(ct));
                var id = RouteId(http, "advertisementId");
                var row = await ads.SingleOrDefaultAsync(x => x.Id == id, ct);
                return row is null ? Results.NotFound() : Results.Ok(row);
            }
            case AdminBrowserRead.RedemptionQueue:
            {
                var inventory = db.SampleVoucherInventory.AvailableAt(now);
                var requests = db.SampleVoucherRedemptionRequests.AsNoTracking()
                    .Where(x => x.Status == SampleVoucherRequestStatusDraft.Pending &&
                        (allPendingRedemptions || allowed.Contains(x.Id)));
                return await Page(requests.OrderBy(x => x.RequestedAtUtc).ThenBy(x => x.Id)
                    .Select(x => new { RequestId = x.Id, x.OfferId, x.CostCoins, x.RequestedAtUtc,
                        AvailableStock = inventory.Count(i => i.OfferId == x.OfferId) }), page, size, ct);
            }
            case AdminBrowserRead.Hazards:
            {
                var records = db.HazardReports.AsNoTracking().Where(x => allowed.Contains(x.Id));
                if (http.Request.Query.TryGetValue("status", out var raw))
                {
                    if (raw.Count != 1 || !Enum.TryParse<HazardStatus>(raw[0], true, out var status) || !Enum.IsDefined(status))
                        return Results.BadRequest();
                    records = records.Where(x => x.Status == status);
                }
                return await Page(records.OrderByDescending(x => x.ReportedAtUtc).ThenBy(x => x.Id)
                    .Select(x => new
                    {
                        HazardId = x.Id, x.Status, x.ReportedAtUtc, x.PhotoCapturedAtUtc, x.ExpiresAtUtc,
                        Description = (string?)null, HasPhotoEvidence = !string.IsNullOrWhiteSpace(x.PhotoAssetReference)
                    }), page, size, ct);
            }
            case AdminBrowserRead.Hazard:
            {
                var id = RouteId(http, "hazardId");
                var row = await db.HazardReports.AsNoTracking().SingleOrDefaultAsync(
                    x => x.Id == id && allowed.Contains(x.Id), ct);
                if (row is null) return Results.NotFound();
                var canModerate = configuration.GetValue<bool>("AdminBrowserAuth:EnableHazardModerationWrites") &&
                    !string.Equals(row.ReporterUserId, actor, StringComparison.OrdinalIgnoreCase) &&
                    await grants.AnyAsync(x => x.Permission == "hazards.moderation.write" &&
                        x.ResourceType == "hazard" && x.ResourceId == id, ct);
                return Results.Ok(AdminHazardDto.FromDomain(row) with { CanModerate = canModerate });
            }
            case AdminBrowserRead.Merchants:
                return await Page(db.AdminMerchants.AsNoTracking().Where(x => allowed.Contains(x.Id))
                    .OrderBy(x => x.Name).ThenBy(x => x.Id)
                    .Select(x => new AdminMerchantDto(x.Id, x.Name, x.CreatedByAdminUserId, x.CreatedAtUtc,
                        x.UpdatedByAdminUserId, x.UpdatedAtUtc, x.VerifiedByAdminUserId, x.VerifiedAtUtc,
                        x.VerificationReason)), page, size, ct);
            case AdminBrowserRead.MerchantOffers:
            {
                var id = RouteId(http, "merchantId");
                if (!await db.AdminMerchants.AnyAsync(x => x.Id == id && allowed.Contains(x.Id), ct))
                    return Results.NotFound();
                var offerGrants = grants.Where(x => x.Permission == Merchants && x.ResourceType == "merchantOffer")
                    .Select(x => x.ResourceId);
                var inventory = db.SampleVoucherInventory.AvailableAt(now);
                return await Page(db.AdminMerchantVoucherOffers.AsNoTracking()
                    .Where(x => x.MerchantId == id && offerGrants.Contains(x.OfferId))
                    .OrderBy(x => x.Offer.OfferCode).ThenBy(x => x.OfferId)
                    .Select(x => new AdminMerchantOfferDto(
                        x.MerchantId, x.OfferId, x.Offer.OfferCode, x.Offer.ValidFromUtc, x.Offer.ValidUntilUtc,
                        x.Offer.IsActive, inventory.Count(item => item.OfferId == x.OfferId),
                        x.CreatedByAdminUserId, x.CreatedAtUtc, x.VerifiedByAdminUserId, x.VerifiedAtUtc,
                        x.VerificationReason)), page, size, ct);
            }
            case AdminBrowserRead.VoucherStock:
                return await ReadStock(http, actor, allowed, page, size, now, ct);
            case AdminBrowserRead.Campaigns:
                return await Page(db.Set<Campaign>().AsNoTracking().Where(x => allowed.Contains(x.Id))
                    .OrderBy(x => x.StartAtUtc).ThenBy(x => x.Id), page, size, ct);
            case AdminBrowserRead.Campaign:
            {
                var id = RouteId(http, "id");
                var row = await db.Set<Campaign>().AsNoTracking().SingleOrDefaultAsync(
                    x => x.Id == id && allowed.Contains(x.Id), ct);
                return row is null ? Results.NotFound() : Results.Ok(row);
            }
            case AdminBrowserRead.Sponsors:
                return Results.Ok(await db.Set<CampaignSponsor>().AsNoTracking().Where(x => allowed.Contains(x.Id))
                    .OrderBy(x => x.Name).ThenBy(x => x.Id).ToArrayAsync(ct));
            default:
                throw new ArgumentOutOfRangeException(nameof(operation));
        }
    }

    private async Task<IResult> ReadStock(HttpContext http, string actor, IQueryable<Guid> allowed,
        int page, int size, DateTimeOffset now, CancellationToken ct)
    {
        var offers = db.SampleVoucherOffers.AsNoTracking().Where(x => allowed.Contains(x.Id));
        if (http.Request.Query.TryGetValue("offerId", out var raw))
        {
            if (raw.Count != 1 || !Guid.TryParse(raw[0], out var id) || id == Guid.Empty)
                return Results.BadRequest();
            if (!await offers.AnyAsync(x => x.Id == id, ct))
                return Results.NotFound();
            offers = offers.Where(x => x.Id == id);
        }

        var total = await offers.CountAsync(ct);
        var inventory = db.SampleVoucherInventory.AvailableAt(now);
        var items = await offers.OrderBy(x => x.OfferCode).ThenBy(x => x.Id)
            .Skip((page - 1) * size).Take(size)
            .Select(x => new AdminVoucherStockItem(x.Id, x.OfferCode, x.CostCoins, x.ReferenceValueLkr,
                x.IsActive, x.ValidFromUtc, x.ValidUntilUtc, inventory.Count(item => item.OfferId == x.Id)))
            .ToArrayAsync(ct);
        db.AddRange(items.Select(x => new AdminBrowserVoucherStockRead
        {
            Id = Guid.NewGuid(), UserId = actor, OfferId = x.OfferId, ReadAtUtc = now
        }));
        await db.SaveChangesAsync(ct);
        return Results.Ok(new AdminVoucherStockPage(items, page, size, total));
    }

    private bool RuntimeEnabled(string permission) => permission switch
    {
        HunterQueue or Ads => true,
        CoinReports or Redemptions => configuration.GetValue<bool>("CoinsWallet:EnableSqlVoucherRuntime"),
        Hazards => configuration.GetValue<bool>("TripSafety:EnableSqlPersistence"),
        Merchants => configuration.GetValue<bool>("CoinsWallet:EnableAdminMerchantManagement") &&
                     configuration.GetValue<bool>("CoinsWallet:EnableSqlVoucherRuntime"),
        Stock => configuration.GetValue<bool>("CoinsWallet:EnableSqlVoucherRuntime"),
        _ => configuration.GetValue<bool>("Campaigns:EnableAdminManagement")
    };

    private static async Task<IResult> Page<T>(IQueryable<T> query, int page, int pageSize, CancellationToken ct)
    {
        var totalCount = await query.CountAsync(ct);
        var items = await query.Skip((page - 1) * pageSize).Take(pageSize).ToArrayAsync(ct);
        return Results.Ok(new { items, page, pageSize, totalCount });
    }

    private static bool TryPageValue(HttpContext http, string key, int fallback, out int value)
    {
        value = fallback;
        return !http.Request.Query.TryGetValue(key, out var raw) ||
            raw.Count == 1 && int.TryParse(raw[0], out value);
    }

    private static Guid RouteId(HttpContext http, string key) =>
        Guid.TryParse(http.Request.RouteValues[key]?.ToString(), out var id) ? id : Guid.Empty;
}
