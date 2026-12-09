using System.Net;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text.Json;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Wayhunter.Api.Extensions;
using Wayhunter.Domain.Modules.HomeAdsAnalytics.Entities;
using Wayhunter.Domain.Modules.HomeAdsAnalytics.Enums;
using Wayhunter.Domain.Modules.IdentitySocial.Entities;
using Wayhunter.Domain.Modules.TripSafety.Entities;
using Wayhunter.Infrastructure.Persistence.Configurations.HomeAdsAnalytics;
using Wayhunter.Infrastructure.Persistence.DbContexts;
using Wayhunter.Infrastructure.Persistence.Models.CoinsWallet;
using Wayhunter.Infrastructure.Persistence.Models.IdentitySocial;
using Xunit;

namespace Wayhunter.IntegrationTests.Modules.IdentitySocial;

public sealed class AdminBrowserCatalogReadSqlTests
{
    private const string Origin = "https://admin.example.test";
    private const string Hazards = "/api/admin/hazards";
    private const string Merchants = "/api/admin/coins-wallet/merchants";
    private const string Campaigns = "/api/admin/campaigns";

    [AdminBrowserCatalogSqlFact]
    public async Task HazardListAndDetailRequireExactGrantsAndMaskQueueFields()
    {
        await using var fixture = await Fixture.CreateAsync();
        var now = fixture.Now;
        var first = HazardReport.ReportWithEvidence(Guid.NewGuid(), fixture.Admin.UserId,
            now.AddMinutes(-3), now.AddMinutes(-4), 6.93, 79.86,
            "private first description", "private/browser-hazard-first");
        var second = HazardReport.ReportWithEvidence(Guid.NewGuid(), fixture.Admin.UserId,
            now.AddMinutes(-2), now.AddMinutes(-3), 6.94, 79.87,
            "private second description", "private/browser-hazard-second");
        var denied = HazardReport.ReportWithEvidence(Guid.NewGuid(), fixture.Admin.UserId,
            now.AddMinutes(-1), now.AddMinutes(-2), 6.95, 79.88,
            "private denied description", "private/browser-hazard-denied");
        fixture.Db.HazardReports.AddRange(first, second, denied);
        fixture.Db.AddRange(fixture.Grant("hazards.read", "hazard", first.Id),
            fixture.Grant("hazards.read", "hazard", second.Id));
        await fixture.Db.SaveChangesAsync();

        using var pageOne = await fixture.Client.GetAsync(Hazards + "?page=1&pageSize=1");
        Assert.Equal(HttpStatusCode.OK, pageOne.StatusCode);
        Assert.True(pageOne.Headers.CacheControl?.NoStore);
        using var firstPage = JsonDocument.Parse(await pageOne.Content.ReadAsStringAsync());
        Assert.Equal(2, firstPage.RootElement.GetProperty("totalCount").GetInt32());
        Assert.Equal(second.Id, Guid.Parse(firstPage.RootElement.GetProperty("items")[0]
            .GetProperty("hazardId").GetString()!));
        var listJson = firstPage.RootElement.GetRawText();
        Assert.DoesNotContain("reporterUserId", listJson, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("latitude", listJson, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("longitude", listJson, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("private", listJson, StringComparison.OrdinalIgnoreCase);
        Assert.True(firstPage.RootElement.GetProperty("items")[0].GetProperty("hasPhotoEvidence").GetBoolean());

        using var pageTwo = await fixture.Client.GetAsync(Hazards + "?page=2&pageSize=1");
        using var secondPage = JsonDocument.Parse(await pageTwo.Content.ReadAsStringAsync());
        Assert.Equal(2, secondPage.RootElement.GetProperty("totalCount").GetInt32());
        Assert.Equal(first.Id, Guid.Parse(secondPage.RootElement.GetProperty("items")[0]
            .GetProperty("hazardId").GetString()!));

        using var detail = await fixture.Client.GetAsync($"{Hazards}/{first.Id:D}");
        Assert.Equal(HttpStatusCode.OK, detail.StatusCode);
        using var detailJson = JsonDocument.Parse(await detail.Content.ReadAsStringAsync());
        Assert.Equal(first.Id, Guid.Parse(detailJson.RootElement.GetProperty("hazardId").GetString()!));
        Assert.False(detailJson.RootElement.TryGetProperty("photoAssetReference", out _));
        using var hidden = await fixture.Client.GetAsync($"{Hazards}/{denied.Id:D}");
        Assert.Equal(HttpStatusCode.NotFound, hidden.StatusCode);
    }

    [AdminBrowserCatalogSqlFact]
    public async Task MerchantListAndLinkedOffersFilterBeforePaginationAndNeedBothGrantTypes()
    {
        await using var fixture = await Fixture.CreateAsync();
        var first = fixture.Merchant("A browser merchant");
        var second = fixture.Merchant("B browser merchant");
        var denied = fixture.Merchant("C hidden merchant");
        var allowedOffer = fixture.Offer();
        var hiddenOffer = fixture.Offer();
        fixture.Db.AdminMerchants.AddRange(first, second, denied);
        fixture.Db.SampleVoucherOffers.AddRange(allowedOffer, hiddenOffer);
        fixture.Db.AdminMerchantVoucherOffers.AddRange(
            fixture.Link(first.Id, allowedOffer.Id), fixture.Link(first.Id, hiddenOffer.Id));
        fixture.Db.AddRange(fixture.Grant("merchants.read", "merchant", first.Id),
            fixture.Grant("merchants.read", "merchant", second.Id));
        await fixture.Db.SaveChangesAsync();

        using var pageOne = await fixture.Client.GetAsync(Merchants + "?page=1&pageSize=1");
        Assert.Equal(HttpStatusCode.OK, pageOne.StatusCode);
        using var firstPage = JsonDocument.Parse(await pageOne.Content.ReadAsStringAsync());
        Assert.Equal(2, firstPage.RootElement.GetProperty("totalCount").GetInt32());
        Assert.Equal(first.Id, Guid.Parse(firstPage.RootElement.GetProperty("items")[0]
            .GetProperty("merchantId").GetString()!));
        using var pageTwo = await fixture.Client.GetAsync(Merchants + "?page=2&pageSize=1");
        using var secondPage = JsonDocument.Parse(await pageTwo.Content.ReadAsStringAsync());
        Assert.Equal(second.Id, Guid.Parse(secondPage.RootElement.GetProperty("items")[0]
            .GetProperty("merchantId").GetString()!));
        Assert.Equal(2, secondPage.RootElement.GetProperty("totalCount").GetInt32());

        using var noOfferGrant = await fixture.Client.GetAsync($"{Merchants}/{first.Id:D}/offers");
        Assert.Equal(HttpStatusCode.OK, noOfferGrant.StatusCode);
        using var empty = JsonDocument.Parse(await noOfferGrant.Content.ReadAsStringAsync());
        Assert.Equal(0, empty.RootElement.GetProperty("totalCount").GetInt32());
        fixture.Db.Add(fixture.Grant("merchants.read", "merchantOffer", allowedOffer.Id));
        await fixture.Db.SaveChangesAsync();
        using var offers = await fixture.Client.GetAsync($"{Merchants}/{first.Id:D}/offers?page=1&pageSize=1");
        Assert.Equal(HttpStatusCode.OK, offers.StatusCode);
        using var offersPage = JsonDocument.Parse(await offers.Content.ReadAsStringAsync());
        Assert.Equal(1, offersPage.RootElement.GetProperty("totalCount").GetInt32());
        Assert.Equal(allowedOffer.Id, Guid.Parse(offersPage.RootElement.GetProperty("items")[0]
            .GetProperty("offerId").GetString()!));
        using var hiddenMerchant = await fixture.Client.GetAsync($"{Merchants}/{denied.Id:D}/offers");
        Assert.Equal(HttpStatusCode.NotFound, hiddenMerchant.StatusCode);
    }

    [AdminBrowserCatalogSqlFact]
    public async Task CampaignAndSponsorReadsHaveSeparateScopedPermissions()
    {
        await using var fixture = await Fixture.CreateAsync();
        var sponsorOne = new CampaignSponsor { Id = Guid.NewGuid(), Name = "A browser sponsor" };
        var sponsorTwo = new CampaignSponsor { Id = Guid.NewGuid(), Name = "B browser sponsor" };
        var deniedSponsor = new CampaignSponsor { Id = Guid.NewGuid(), Name = "C hidden sponsor" };
        var first = fixture.Campaign(sponsorOne.Id, fixture.Now.AddHours(-3));
        var second = fixture.Campaign(sponsorTwo.Id, fixture.Now.AddHours(-2));
        var denied = fixture.Campaign(deniedSponsor.Id, fixture.Now.AddHours(-1));
        fixture.Db.Set<CampaignSponsor>().AddRange(sponsorOne, sponsorTwo, deniedSponsor);
        fixture.Db.Set<Campaign>().AddRange(first, second, denied);
        fixture.Db.AddRange(fixture.Grant("campaigns.read", "campaign", first.Id),
            fixture.Grant("campaigns.read", "campaign", second.Id));
        await fixture.Db.SaveChangesAsync();

        using var pageOne = await fixture.Client.GetAsync(Campaigns + "?page=1&pageSize=1");
        Assert.Equal(HttpStatusCode.OK, pageOne.StatusCode);
        using var firstPage = JsonDocument.Parse(await pageOne.Content.ReadAsStringAsync());
        Assert.Equal(2, firstPage.RootElement.GetProperty("totalCount").GetInt32());
        Assert.Equal(first.Id, Guid.Parse(firstPage.RootElement.GetProperty("items")[0]
            .GetProperty("id").GetString()!));
        using var pageTwo = await fixture.Client.GetAsync(Campaigns + "?page=2&pageSize=1");
        using var secondPage = JsonDocument.Parse(await pageTwo.Content.ReadAsStringAsync());
        Assert.Equal(2, secondPage.RootElement.GetProperty("totalCount").GetInt32());
        Assert.Equal(second.Id, Guid.Parse(secondPage.RootElement.GetProperty("items")[0]
            .GetProperty("id").GetString()!));
        using var detail = await fixture.Client.GetAsync($"{Campaigns}/{first.Id:D}");
        Assert.Equal(HttpStatusCode.OK, detail.StatusCode);
        using var hidden = await fixture.Client.GetAsync($"{Campaigns}/{denied.Id:D}");
        Assert.Equal(HttpStatusCode.NotFound, hidden.StatusCode);
        using var noSponsors = await fixture.Client.GetAsync(Campaigns + "/sponsors");
        Assert.Equal(HttpStatusCode.Forbidden, noSponsors.StatusCode);

        fixture.Db.AddRange(fixture.Grant("sponsors.read", "sponsor", sponsorOne.Id),
            fixture.Grant("sponsors.read", "sponsor", sponsorTwo.Id));
        await fixture.Db.SaveChangesAsync();
        using var sponsors = await fixture.Client.GetAsync(Campaigns + "/sponsors");
        Assert.Equal(HttpStatusCode.OK, sponsors.StatusCode);
        using var sponsorsJson = JsonDocument.Parse(await sponsors.Content.ReadAsStringAsync());
        Assert.Equal(2, sponsorsJson.RootElement.GetArrayLength());
        Assert.Equal(sponsorOne.Id, Guid.Parse(sponsorsJson.RootElement[0].GetProperty("id").GetString()!));
        Assert.Equal(sponsorTwo.Id, Guid.Parse(sponsorsJson.RootElement[1].GetProperty("id").GetString()!));

        foreach (var grant in fixture.Db.Set<AdminBrowserReadGrant>().Local
                     .Where(x => x.Permission == "campaigns.read"))
            grant.RevokedAtUtc = fixture.Now;
        await fixture.Db.SaveChangesAsync();
        using var campaignsDenied = await fixture.Client.GetAsync(Campaigns);
        Assert.Equal(HttpStatusCode.Forbidden, campaignsDenied.StatusCode);
        using var sponsorsStillAllowed = await fixture.Client.GetAsync(Campaigns + "/sponsors");
        Assert.Equal(HttpStatusCode.OK, sponsorsStillAllowed.StatusCode);
    }

    [AdminBrowserCatalogSqlFact]
    public async Task ExtendedCatalogReadsRequireExactGrantsAndRedactBrowserFields()
    {
        await using var fixture = await Fixture.CreateAsync();
        var routes = new[]
        {
            "/api/admin/hunter/submissions", "/api/admin/advertisements",
            "/api/admin/coins-wallet/reports/operations", "/api/admin/coins-wallet/rule-versions",
            "/api/admin/coins-wallet/reports/reconciliation", "/api/admin/coins-wallet/vouchers/requests"
        };
        foreach (var route in routes)
        {
            using var denied = await fixture.Client.GetAsync(route);
            Assert.Equal(HttpStatusCode.Forbidden, denied.StatusCode);
        }

        var hunter = new Wayhunter.Domain.Modules.HunterPlaces.Entities.HunterSubmission
        {
            UserId = fixture.Admin.UserId, UserNameSnapshot = "Private fixture owner", PlaceName = "Granted fixture",
            District = "Jaffna", Latitude = 9, Longitude = 80, Description = "private fixture description",
            Status = Wayhunter.Domain.Modules.HunterPlaces.Enums.HunterSubmissionStatus.PendingReview,
            CreatedAtUtc = fixture.Now.AddMinutes(-1), SubmittedAtUtc = fixture.Now
        };
        fixture.Db.HunterSubmissions.Add(hunter);
        var grant = fixture.Grant("hunter.verification.read", "hunterSubmission", hunter.Id);
        fixture.Db.AddRange(grant, fixture.Grant("coins.reports.read", "module", Guid.Empty),
            fixture.Grant("advertisements.read", "advertisement", Guid.NewGuid()),
            fixture.Grant("redemptions.queue.read", "module", Guid.Empty),
            fixture.Grant("redemptions.request.write", "module", Guid.Empty));
        await fixture.Db.SaveChangesAsync();

        using var browserSession = await fixture.Client.GetAsync("/api/admin/auth/session");
        Assert.Equal(HttpStatusCode.OK, browserSession.StatusCode);
        using var sessionJson = JsonDocument.Parse(await browserSession.Content.ReadAsStringAsync());
        var sessionPermissions = sessionJson.RootElement.GetProperty("permissions").EnumerateArray()
            .Select(x => x.GetString()).ToArray();
        Assert.Contains("redemptions.queue.read", sessionPermissions);
        Assert.Contains("redemptions.request.write", sessionPermissions);

        using var missingCsrf = await fixture.Client.PostAsJsonAsync(
            $"/api/admin/coins-wallet/vouchers/requests/{Guid.NewGuid():D}/approve",
            new { decisionId = Guid.NewGuid(), reason = "fixture" });
        Assert.Equal(HttpStatusCode.Forbidden, missingCsrf.StatusCode);

        foreach (var route in routes)
        {
            using var allowed = await fixture.Client.GetAsync(route);
            Assert.Equal(HttpStatusCode.OK, allowed.StatusCode);
        }

        using var response = await fixture.Client.GetAsync(routes[0]);
        var json = await response.Content.ReadAsStringAsync();
        Assert.Contains(hunter.Id.ToString("D"), json);
        Assert.DoesNotContain("private fixture", json, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("latitude", json, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("userId", json, StringComparison.OrdinalIgnoreCase);
        using var outside = await fixture.Client.GetAsync(routes[1] + "/" + Guid.NewGuid());
        Assert.Equal(HttpStatusCode.NotFound, outside.StatusCode);

        grant.RevokedAtUtc = DateTimeOffset.UtcNow;
        await fixture.Db.SaveChangesAsync();
        using var revoked = await fixture.Client.GetAsync(routes[0]);
        Assert.Equal(HttpStatusCode.Forbidden, revoked.StatusCode);

        var role = await fixture.Db.UserRoleAssignments.SingleAsync(x => x.UserId == fixture.Admin.UserId);
        role.RevokeTrusted(DateTimeOffset.UtcNow, null);
        await fixture.Db.SaveChangesAsync();
        using var revokedRole = await fixture.Client.GetAsync(routes[1]);
        Assert.Equal(HttpStatusCode.Forbidden, revokedRole.StatusCode);
    }

    [AdminBrowserCatalogSqlFact]
    public async Task DirectoriesUseExactGrantsAndActorScopesAndDenyRevokedAccess()
    {
        await using var fixture = await Fixture.CreateAsync();
        const string users = "/api/admin/users";
        const string places = "/api/admin/places/published";
        const string games = "/api/admin/games/reviews/creation-queue";
        const string jobs = "/api/admin/notifications/schedules";
        const string audit = "/api/admin/settings/audit/own";
        foreach (var path in new[] { users, places, games, jobs, audit })
        {
            using var denied = await fixture.Client.GetAsync(path);
            Assert.Equal(HttpStatusCode.Forbidden, denied.StatusCode);
        }

        var userGrant = fixture.Grant("users.directory.read", "user", Guid.Parse(fixture.Admin.UserId));
        var jobId = Guid.NewGuid();
        fixture.Db.NotificationJobs.Add(new Wayhunter.Infrastructure.Persistence.Models.TripSafety.NotificationJobRow
        {
            JobId = jobId, ActorId = fixture.Admin.UserId, Kind = Wayhunter.Application.Modules.TripSafety.Notifications.NotificationJobKind.AdminMessage,
            State = Wayhunter.Application.Modules.TripSafety.Notifications.NotificationJobState.Cancelled,
            Revision = 1, DueAtUtc = fixture.Now, Template = Wayhunter.Application.Modules.TripSafety.Notifications.NotificationTemplate.SafetyUpdate,
            TemplateVersion = 1, AudienceFingerprint = new string('0', 64)
        });
        var foreignJobId = Guid.NewGuid();
        var foreignActor = UserAccount.RegisterPending("Foreign job fixture", $"{foreignJobId:N}@example.test",
            "fixture-only-no-login", fixture.Now);
        fixture.Db.Users.Add(foreignActor);
        fixture.Db.NotificationJobs.Add(new Wayhunter.Infrastructure.Persistence.Models.TripSafety.NotificationJobRow
        {
            JobId = foreignJobId, ActorId = foreignActor.UserId,
            Kind = Wayhunter.Application.Modules.TripSafety.Notifications.NotificationJobKind.AdminMessage,
            State = Wayhunter.Application.Modules.TripSafety.Notifications.NotificationJobState.Cancelled,
            Revision = 1, DueAtUtc = fixture.Now, Template = Wayhunter.Application.Modules.TripSafety.Notifications.NotificationTemplate.SafetyUpdate,
            TemplateVersion = 1, AudienceFingerprint = new string('0', 64)
        });
        fixture.Db.AddRange(userGrant, fixture.Grant("places.published.read", "place", Guid.NewGuid()),
            fixture.Grant("games.creation-queue.read", "game", Guid.NewGuid()),
            fixture.Grant("notifications.summary.read", "notificationJob", jobId),
            fixture.Grant("notifications.summary.read", "notificationJob", foreignJobId),
            fixture.Grant("settings.audit.own.read", "module", Guid.Empty));
        await fixture.Db.SaveChangesAsync();

        using var directory = await fixture.Client.GetAsync(users);
        Assert.Equal(HttpStatusCode.OK, directory.StatusCode);
        using var rows = JsonDocument.Parse(await directory.Content.ReadAsStringAsync());
        var user = Assert.Single(rows.RootElement.GetProperty("items").EnumerateArray());
        Assert.Equal(fixture.Admin.UserId, user.GetProperty("userId").GetString());
        Assert.True(user.GetProperty("isVerified").GetBoolean());
        Assert.False(user.TryGetProperty("normalizedEmail", out _));
        Assert.False(user.TryGetProperty("passwordHash", out _));

        foreach (var path in new[] { places, games, audit })
        {
            using var result = await fixture.Client.GetAsync(path);
            Assert.Equal(HttpStatusCode.OK, result.StatusCode);
        }

        using var history = await fixture.Client.GetAsync(jobs);
        Assert.Equal(HttpStatusCode.OK, history.StatusCode);
        using var historyBody = JsonDocument.Parse(await history.Content.ReadAsStringAsync());
        Assert.Equal(jobId, Assert.Single(historyBody.RootElement.EnumerateArray()).GetProperty("jobId").GetGuid());
        using var summary = await fixture.Client.GetAsync(jobs + "/" + jobId + "/summary");
        Assert.Equal(HttpStatusCode.OK, summary.StatusCode);
        using var foreign = await fixture.Client.GetAsync(jobs + "/" + foreignJobId + "/summary");
        Assert.Equal(HttpStatusCode.NotFound, foreign.StatusCode);

        userGrant.RevokedAtUtc = DateTimeOffset.UtcNow;
        await fixture.Db.SaveChangesAsync();
        using var revoked = await fixture.Client.GetAsync(users);
        Assert.Equal(HttpStatusCode.Forbidden, revoked.StatusCode);
    }

    [AuditedTripSqlFact]
    public async Task AuditedTripAndSafetyReadsFilterExactGrantsAndFailClosed()
    {
        var target = new SqlConnectionStringBuilder(
            Environment.GetEnvironmentVariable(AdminBrowserCatalogSqlTests.ConnectionVariable));
        Assert.Equal(@"(localdb)\WayhunterADM01Private", target.DataSource, ignoreCase: true);
        Assert.Equal("Wayhunter_Test_AdminBrowserCatalog_Admin7", target.InitialCatalog);

        await using var fixture = await Fixture.CreateAsync(auditedTrips: true);
        const string trips = "/api/admin/trips";
        const string sessions = "/api/admin/safety/sessions";
        string Detail(Guid trip, Guid session) => $"/api/admin/safety/trips/{trip:D}/sessions/{session:D}";

        using var signedOut = fixture.CreateSignedOutClient();
        Assert.Equal(HttpStatusCode.Unauthorized, (await signedOut.GetAsync(trips)).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await signedOut.GetAsync(sessions)).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await signedOut.GetAsync(Detail(Guid.NewGuid(), Guid.NewGuid()))).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await fixture.Client.GetAsync(trips)).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await fixture.Client.GetAsync(sessions)).StatusCode);

        var trip = new Wayhunter.Domain.Modules.TravelPlanning.Entities.TripPlan(
            fixture.Admin.UserId, "Private fixture itinerary", new(2027, 1, 1), new(2027, 1, 2), 0, "Car", 2);
        trip.AddStop("Private fixture stop", latitude: 9, longitude: 80);
        var hiddenTrip = new Wayhunter.Domain.Modules.TravelPlanning.Entities.TripPlan(
            fixture.Admin.UserId, "Hidden itinerary", new(2027, 1, 2), new(2027, 1, 3), 0, "Car", 2);
        var session = Wayhunter.Domain.Modules.TripSafety.Entities.LiveTripSession.Start(Guid.NewGuid(), trip.Id, fixture.Now);
        var hidden = Wayhunter.Domain.Modules.TripSafety.Entities.LiveTripSession.Start(Guid.NewGuid(), hiddenTrip.Id, fixture.Now);
        fixture.Db.Trips.AddRange(trip, hiddenTrip);
        await fixture.Db.SaveChangesAsync();
        fixture.Db.LiveTripSessions.AddRange(session, hidden);
        var tripGrant = fixture.Grant("trips.directory.read", "trip", trip.Id);
        var groupGrant = fixture.Grant("group-trips.safety.read", "trip", trip.Id);
        fixture.Db.AddRange(tripGrant, groupGrant,
            fixture.Grant("group-trips.safety.read", "tripSession", session.SessionId),
            fixture.Grant("group-trips.safety.read", "tripSession", hidden.SessionId));
        await fixture.Db.SaveChangesAsync();

        var reads = await Task.WhenAll(fixture.Client.GetAsync(trips + "?pageSize=1"),
            fixture.Client.GetAsync(sessions + "?pageSize=1"));
        foreach (var response in reads)
        {
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
            using var body = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
            Assert.Equal(1, body.RootElement.GetProperty("totalCount").GetInt32());
            Assert.Single(body.RootElement.GetProperty("items").EnumerateArray());
            Assert.DoesNotContain("Private fixture", body.RootElement.GetRawText(), StringComparison.Ordinal);
            Assert.DoesNotContain("latitude", body.RootElement.GetRawText(), StringComparison.OrdinalIgnoreCase);
        }

        var exactTrip = trips + "?tripId=" + trip.Id;
        var exactSession = Detail(trip.Id, session.SessionId);
        Assert.Equal(HttpStatusCode.OK, (await fixture.Client.GetAsync(exactTrip)).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await fixture.Client.GetAsync(exactSession)).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await fixture.Client.GetAsync(trips + "?tripId=" + hiddenTrip.Id)).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await fixture.Client.GetAsync(Detail(hiddenTrip.Id, hidden.SessionId))).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await fixture.Client.GetAsync(Detail(trip.Id, hidden.SessionId))).StatusCode);

        var actor = Guid.Parse(fixture.Admin.UserId);
        Assert.Equal(2, await fixture.Db.Database.SqlQuery<int>(
            $"SELECT COUNT(*) AS Value FROM dbo.AdminTripReadAudit WHERE ActorId={actor}").SingleAsync());
        Assert.Equal(2, await fixture.Db.Database.SqlQuery<int>(
            $"SELECT COUNT(*) AS Value FROM dbo.AdminSafetyReadAudit WHERE ActorId={actor}").SingleAsync());

        await fixture.Db.Database.ExecuteSqlRawAsync(FormattableString.Invariant(
            $"CREATE TRIGGER dbo.AuditedTripFixtureFailure ON dbo.AdminTripReadAudit AFTER INSERT AS IF EXISTS (SELECT 1 FROM inserted WHERE ActorId='{actor:D}') THROW 51054, 'Fixture audit failure', 1;"));
        try
        {
            using var failed = await fixture.Client.GetAsync(exactTrip);
            Assert.Equal(HttpStatusCode.ServiceUnavailable, failed.StatusCode);
            Assert.DoesNotContain(trip.Id.ToString("D"), await failed.Content.ReadAsStringAsync());
        }
        finally { await fixture.Db.Database.ExecuteSqlRawAsync("DROP TRIGGER dbo.AuditedTripFixtureFailure;"); }

        await fixture.Db.Database.ExecuteSqlRawAsync(FormattableString.Invariant(
            $"CREATE TRIGGER dbo.AuditedSafetyFixtureFailure ON dbo.AdminSafetyReadAudit AFTER INSERT AS IF EXISTS (SELECT 1 FROM inserted WHERE ActorId='{actor:D}') THROW 51054, 'Fixture audit failure', 1;"));
        try
        {
            using var failed = await fixture.Client.GetAsync(exactSession);
            Assert.Equal(HttpStatusCode.ServiceUnavailable, failed.StatusCode);
            Assert.DoesNotContain(session.SessionId.ToString("D"), await failed.Content.ReadAsStringAsync());
        }
        finally { await fixture.Db.Database.ExecuteSqlRawAsync("DROP TRIGGER dbo.AuditedSafetyFixtureFailure;"); }

        tripGrant.RevokedAtUtc = DateTimeOffset.UtcNow;
        groupGrant.RevokedAtUtc = DateTimeOffset.UtcNow;
        await fixture.Db.SaveChangesAsync();
        Assert.Equal(HttpStatusCode.Forbidden, (await fixture.Client.GetAsync(exactTrip)).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await fixture.Client.GetAsync(exactSession)).StatusCode);

        var role = await fixture.Db.UserRoleAssignments.SingleAsync(x => x.UserId == fixture.Admin.UserId);
        role.RevokeTrusted(DateTimeOffset.UtcNow, null);
        await fixture.Db.SaveChangesAsync();
        Assert.Equal(HttpStatusCode.Forbidden, (await fixture.Client.GetAsync(trips)).StatusCode);
    }

    [AdminBrowserCatalogSqlFact]
    public async Task AuditedTripReadsStayUnavailableWithoutTheFeatureSwitch()
    {
        await using var fixture = await Fixture.CreateAsync();
        Assert.Equal(HttpStatusCode.ServiceUnavailable, (await fixture.Client.GetAsync("/api/admin/trips")).StatusCode);
        Assert.Equal(HttpStatusCode.ServiceUnavailable, (await fixture.Client.GetAsync("/api/admin/safety/sessions")).StatusCode);
    }

    private sealed class AuditedTripSqlFact : FactAttribute
    {
        public AuditedTripSqlFact()
        {
            if (Environment.GetEnvironmentVariable("WAYHUNTER_AUDITED_TRIP_SQL") != "1")
                Skip = "Requires reviewed audited procedures in the isolated private LocalDB catalog.";
        }
    }

    private sealed class Fixture : IAsyncDisposable
    {
        private readonly WebApplicationFactory<Program> _factory;
        public readonly WayhunterSharedDbContext Db;
        public readonly HttpClient Client;
        public readonly UserAccount Admin;
        public readonly DateTimeOffset Now;

        private Fixture(WebApplicationFactory<Program> factory, WayhunterSharedDbContext db,
            HttpClient client, UserAccount admin, DateTimeOffset now)
        {
            _factory = factory;
            Db = db;
            Client = client;
            Admin = admin;
            Now = now;
        }

        public HttpClient CreateSignedOutClient() => _factory.CreateClient(new WebApplicationFactoryClientOptions { BaseAddress = new Uri(Origin) });

        public static async Task<Fixture> CreateAsync(bool auditedTrips = false)
        {
            var connection = new SqlConnectionStringBuilder(
                Environment.GetEnvironmentVariable(AdminBrowserCatalogSqlTests.ConnectionVariable));
            AdminBrowserCatalogSqlTests.AssertDisposableConnection(connection);
            await using (var sql = new SqlConnection(connection.ConnectionString))
            {
                await sql.OpenAsync();
                await using var check = new SqlCommand("SELECT DB_NAME()", sql);
                Assert.Equal(connection.InitialCatalog, (string?)await check.ExecuteScalarAsync());
            }

            var now = DateTimeOffset.UtcNow;
            var password = Convert.ToBase64String(RandomNumberGenerator.GetBytes(24));
            var email = $"browser-reads-{Guid.NewGuid():N}@example.test";
            var hash = new PasswordHasher<object>().HashPassword(new object(), password);
            var admin = UserAccount.RegisterPending("Browser reads test", email, hash, now.AddMinutes(-2));
            admin.ActivateAfterVerifiedOtp(now.AddMinutes(-1));
            var db = new WayhunterSharedDbContext(new DbContextOptionsBuilder<WayhunterSharedDbContext>()
                .UseSqlServer(connection.ConnectionString).Options);
            db.Users.Add(admin);
            db.UserRoleAssignments.Add(UserRoleAssignmentRow.CreateTrusted(admin.UserId, now.AddMinutes(-1), null));
            await db.SaveChangesAsync();

            var factory = new WebApplicationFactory<Program>().WithWebHostBuilder(builder =>
            {
                var config = new Dictionary<string, string?>
                {
                    ["ConnectionStrings:WayhunterSharedDb"] = connection.ConnectionString,
                    ["Identity:EnableSharedAuthentication"] = "true",
                    ["Identity:AdministratorRole"] = "Admin",
                    ["Authentication:Jwt:Issuer"] = "browser-reads-sql-test",
                    ["Authentication:Jwt:Audience"] = "mobile-sql-test",
                    ["Authentication:Jwt:SigningSecret"] = Convert.ToBase64String(RandomNumberGenerator.GetBytes(32)),
                    ["AdminBrowserAuth:Enabled"] = "true",
                    ["AdminBrowserAuth:EnableCatalogReads"] = "true",
                    ["AdminBrowserAuth:EnableVoucherWrites"] = "true",
                    ["AdminBrowserAuth:EnableAuditedTripReads"] = auditedTrips.ToString(),
                    ["AdminBrowserAuth:AllowedOrigins:0"] = Origin,
                    ["TripSafety:EnableSqlPersistence"] = "true",
                    ["CoinsWallet:EnableSqlVoucherRuntime"] = "true",
                    ["CoinsWallet:EnableAdminMerchantManagement"] = "true",
                    ["CoinsWallet:VoucherProtectionKey"] = Convert.ToBase64String(RandomNumberGenerator.GetBytes(32)),
                    ["Campaigns:EnableAdminManagement"] = "true"
                };
                foreach (var (key, value) in config)
                    builder.UseSetting(key, value);
                builder.ConfigureAppConfiguration((_, settings) => settings.AddInMemoryCollection(config));
            });
            var live = Environment.GetEnvironmentVariable("WAYHUNTER_ADMIN7_LIVE_SMOKE") == "1";
            if (live)
                Assert.Equal("Wayhunter_Test_AdminBrowserCatalog_Admin7", connection.InitialCatalog);
            var origin = live ? "https://localhost:4444" : Origin;
            var client = live
                ? new HttpClient { BaseAddress = new Uri(origin) }
                : factory.CreateClient(new WebApplicationFactoryClientOptions { BaseAddress = new Uri(origin) });

            if (live)
            {
                foreach (var route in new[]
                {
                    Hazards, Hazards + "/" + Guid.NewGuid(), Merchants, Merchants + "/" + Guid.NewGuid() + "/offers",
                    Campaigns, Campaigns + "/" + Guid.NewGuid(), Campaigns + "/sponsors"
                })
                {
                    using var signedOut = await client.GetAsync(route);
                    Assert.Equal(HttpStatusCode.Unauthorized, signedOut.StatusCode);
                }
            }
            using var bootstrap = await client.GetAsync("/api/admin/auth/session");
            Assert.Equal(HttpStatusCode.Unauthorized, bootstrap.StatusCode);
            using var login = new HttpRequestMessage(HttpMethod.Post, "/api/admin/auth/login")
            {
                Content = JsonContent.Create(new { email, password })
            };
            login.Headers.Add("Origin", origin);
            login.Headers.Add("X-Wayhunter-CSRF", Assert.Single(bootstrap.Headers.GetValues("X-Wayhunter-CSRF")));
            using var loggedIn = await client.SendAsync(login);
            Assert.Equal(HttpStatusCode.OK, loggedIn.StatusCode);
            return new Fixture(factory, db, client, admin, now);
        }

        public AdminBrowserReadGrant Grant(string permission, string type, Guid id) => new()
        {
            UserId = Admin.UserId, Permission = permission, ResourceType = type,
            ResourceId = id, GrantedAtUtc = Now.AddMinutes(-1)
        };

        public AdminMerchantRow Merchant(string name) => new()
        {
            Id = Guid.NewGuid(), Name = name + Guid.NewGuid().ToString("N"),
            CreatedByAdminUserId = Admin.UserId, UpdatedByAdminUserId = Admin.UserId,
            CreatedAtUtc = Now, UpdatedAtUtc = Now
        };

        public SampleVoucherOfferRow Offer() => new()
        {
            Id = Guid.NewGuid(), OfferCode = "BROWSER-READ-" + Guid.NewGuid().ToString("N"),
            CostCoins = 10000, ReferenceValueLkr = 100, IsActive = false,
            ValidFromUtc = Now.AddHours(-1), ValidUntilUtc = Now.AddDays(1)
        };

        public AdminMerchantVoucherOfferRow Link(Guid merchantId, Guid offerId) => new()
        {
            MerchantId = merchantId, OfferId = offerId, CreatedByAdminUserId = Admin.UserId,
            CreatedAtUtc = Now
        };

        public Campaign Campaign(Guid sponsorId, DateTimeOffset start) => new(
            Guid.NewGuid(), CampaignType.SponsoredGame, sponsorId, Guid.NewGuid(), null,
            100, start, Now.AddDays(1));

        public async ValueTask DisposeAsync()
        {
            Client.Dispose();
            _factory.Dispose();
            await Db.DisposeAsync();
        }
    }
}
