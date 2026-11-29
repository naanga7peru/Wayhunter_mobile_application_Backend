using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Wayhunter.Api.Controllers.Admin.HomeAdsAnalytics;
using Wayhunter.Api.Services.IdentitySocial;
using Wayhunter.Domain.Modules.Games.Enums;
using Wayhunter.Domain.Modules.HunterPlaces.Entities;
using Wayhunter.Domain.Modules.HunterPlaces.Enums;
using Wayhunter.Domain.Modules.HomeAdsAnalytics.Entities;
using Wayhunter.Domain.Modules.HomeAdsAnalytics.Enums;
using Wayhunter.Domain.Modules.IdentitySocial.Entities;
using Wayhunter.Infrastructure.Persistence.Configurations.HomeAdsAnalytics;
using Wayhunter.Infrastructure.Persistence.DbContexts;
using Wayhunter.Infrastructure.Persistence.Models.Games;
using Wayhunter.Infrastructure.Persistence.Models.IdentitySocial;
using Xunit;

namespace Wayhunter.IntegrationTests.Modules.HomeAdsAnalytics;

public sealed class Adm14CampaignSqlHttpFactAttribute : FactAttribute
{
    public Adm14CampaignSqlHttpFactAttribute()
    {
        if (string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("WAYHUNTER_ADM14_TEST_SQL_CONNECTION")))
            Skip = "Set WAYHUNTER_ADM14_TEST_SQL_CONNECTION to the existing disposable ADM-14 LocalDB catalog.";
    }
}

public sealed class Adm14CampaignSqlHttpE2ETests
{
    public const string DisposableCatalog = "Wayhunter_Test_ADM14_4b731c2e8f6a49d1a5c307e9b2f86410";
    private const string Issuer = "wayhunter-adm14-sql-test";
    private const string Audience = "wayhunter-mobile-test";
    private const string Secret = "test-only-32-byte-or-longer-jwt-signing-key-123";
    private const string Campaigns = "/api/admin/campaigns";

    [Adm14CampaignSqlHttpFact]
    public async Task AdminPublishesOnlyAuthorizedEligibleGameAndPlace_AndAuditsChanges()
    {
        var connection = GetConnectionString();
        // Verify catalog identity before writing any fixture data.
        await using (var sql = new SqlConnection(connection))
        {
            await sql.OpenAsync();
            await using var check = new SqlCommand("SELECT DB_NAME()", sql);
            Assert.Equal(DisposableCatalog, (string?)await check.ExecuteScalarAsync());
        }

        var now = DateTimeOffset.UtcNow;
        var admin = CreateVerifiedUser("ADM14 SQL admin", now);
        var member = CreateVerifiedUser("ADM14 SQL member", now);
        var adminSession = IdentitySession.Create(admin.UserId, now.AddMinutes(-1), now.AddHours(1));
        var memberSession = IdentitySession.Create(member.UserId, now.AddMinutes(-1), now.AddHours(1));
        var gameId = Guid.NewGuid();
        var unlinkedGameId = Guid.NewGuid();
        var ineligibleGameId = Guid.NewGuid();
        var placeId = Guid.NewGuid();
        var sponsorId = Guid.NewGuid();
        var options = new DbContextOptionsBuilder<WayhunterSharedDbContext>().UseSqlServer(connection).Options;

        await using (var db = new WayhunterSharedDbContext(options))
        {
            db.Users.AddRange(admin, member);
            db.IdentitySessions.AddRange(adminSession, memberSession);
            db.UserRoleAssignments.Add(UserRoleAssignmentRow.CreateTrusted(admin.UserId, now, null));
            db.Games.AddRange(
                Game(gameId, member.UserId, now, GameStatus.Published),
                Game(unlinkedGameId, member.UserId, now, GameStatus.Published),
                Game(ineligibleGameId, member.UserId, now, GameStatus.PendingApproval));
            db.HunterSubmissions.Add(new HunterSubmission
            {
                Id = placeId,
                UserId = member.UserId,
                UserNameSnapshot = "ADM14 test member",
                PlaceName = "ADM14 SQL eligible place",
                District = "Test district",
                Latitude = 6.9271,
                Longitude = 79.8612,
                Status = HunterSubmissionStatus.Approved,
                CreatedAtUtc = now.AddDays(-2),
                SubmittedAtUtc = now.AddDays(-1)
            });
            db.HunterReviewDecisions.Add(new HunterReviewDecision
            {
                Id = Guid.NewGuid(),
                HunterSubmissionId = placeId,
                ReviewerUserId = admin.UserId,
                ResultingStatus = HunterSubmissionStatus.Approved,
                Reason = "test-only approved content",
                ReviewedAtUtc = now.AddHours(-1)
            });
            db.Set<CampaignSponsor>().Add(new CampaignSponsor { Id = sponsorId, Name = "ADM14 test sponsor" });
            // A pre-existing link for pending content proves publication rechecks eligibility.
            db.Set<CampaignContentAuthorization>().Add(new CampaignContentAuthorization
            {
                SponsorId = sponsorId,
                Type = CampaignType.SponsoredGame,
                ContentId = ineligibleGameId,
                Reason = "test-only authorization fixture",
                VerifiedBy = admin.UserId,
                VerifiedAtUtc = now.AddMinutes(-1)
            });
            await db.SaveChangesAsync();
        }

        using var factory = new WebApplicationFactory<Program>().WithWebHostBuilder(builder =>
        {
            builder.UseSetting("ConnectionStrings:WayhunterSharedDb", connection);
            builder.UseSetting("Identity:EnableSharedAuthentication", "true");
            builder.UseSetting("Identity:AdministratorRole", "Admin");
            builder.UseSetting("Authentication:Jwt:Issuer", Issuer);
            builder.UseSetting("Authentication:Jwt:Audience", Audience);
            builder.UseSetting("Authentication:Jwt:SigningSecret", Secret);
            builder.UseSetting("Campaigns:EnableAdminManagement", "true");
            builder.UseSetting("Campaigns:MaxBudgetCoins", "50000");
            builder.ConfigureAppConfiguration((_, config) => config.AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["ConnectionStrings:WayhunterSharedDb"] = connection,
                ["Identity:EnableSharedAuthentication"] = "true",
                ["Identity:AdministratorRole"] = "Admin",
                ["Authentication:Jwt:Issuer"] = Issuer,
                ["Authentication:Jwt:Audience"] = Audience,
                ["Authentication:Jwt:SigningSecret"] = Secret,
                ["Campaigns:EnableAdminManagement"] = "true",
                ["Campaigns:MaxBudgetCoins"] = "50000"
            }));
        });

        using var adminClient = factory.CreateClient();
        using var memberClient = factory.CreateClient();
        using var anonymousClient = factory.CreateClient();
        adminClient.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", Token(factory, admin, adminSession, now));
        memberClient.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", Token(factory, member, memberSession, now));

        var windowStart = now.AddHours(-1);
        var windowEnd = now.AddDays(4);
        using var denied = await memberClient.PostAsJsonAsync(Campaigns, Request(sponsorId, gameId, windowStart, windowEnd));
        Assert.Equal(HttpStatusCode.Forbidden, denied.StatusCode);
        using var anonymous = await anonymousClient.PostAsJsonAsync(Campaigns, Request(sponsorId, gameId, windowStart, windowEnd));
        Assert.Equal(HttpStatusCode.Unauthorized, anonymous.StatusCode);

        using var gameMissingLink = await CreateCampaign(adminClient, Request(sponsorId, unlinkedGameId, windowStart, windowEnd));
        Assert.Equal(HttpStatusCode.Created, gameMissingLink.StatusCode);
        var missingLinkCampaign = await gameMissingLink.Content.ReadFromJsonAsync<CampaignResponse>();
        using var missingLinkPublish = await adminClient.PostAsync($"{Campaigns}/{missingLinkCampaign!.Id:D}/publish", null);
        Assert.Equal(HttpStatusCode.Conflict, missingLinkPublish.StatusCode);

        using var ineligibleCreate = await CreateCampaign(adminClient, Request(sponsorId, ineligibleGameId, windowStart, windowEnd));
        Assert.Equal(HttpStatusCode.Created, ineligibleCreate.StatusCode);
        var ineligibleCampaign = await ineligibleCreate.Content.ReadFromJsonAsync<CampaignResponse>();
        using var ineligiblePublish = await adminClient.PostAsync($"{Campaigns}/{ineligibleCampaign!.Id:D}/publish", null);
        Assert.Equal(HttpStatusCode.Conflict, ineligiblePublish.StatusCode);

        using var verifyGame = await adminClient.PostAsJsonAsync($"{Campaigns}/sponsors/{sponsorId:D}/content-authorizations",
            new CampaignsController.CampaignContentRequest(CampaignType.SponsoredGame, gameId, "test-only verified game link"));
        Assert.Equal(HttpStatusCode.Created, verifyGame.StatusCode);
        var gameCampaignRequest = Request(sponsorId, gameId, windowStart, windowEnd);
        using var gameCreate = await CreateCampaign(adminClient, gameCampaignRequest);
        Assert.Equal(HttpStatusCode.Created, gameCreate.StatusCode);
        var gameCampaign = await gameCreate.Content.ReadFromJsonAsync<CampaignResponse>();
        using var publishGame = await adminClient.PostAsync($"{Campaigns}/{gameCampaign!.Id:D}/publish", null);
        Assert.Equal(HttpStatusCode.OK, publishGame.StatusCode);
        var publishedGame = await publishGame.Content.ReadFromJsonAsync<CampaignResponse>();
        Assert.Equal(CampaignStatus.Published, publishedGame?.Status);
        using var unpublish = await adminClient.PostAsync($"{Campaigns}/{gameCampaign.Id:D}/unpublish", null);
        Assert.Equal(HttpStatusCode.OK, unpublish.StatusCode);
        var unpublishedGame = await unpublish.Content.ReadFromJsonAsync<CampaignResponse>();
        Assert.Equal(CampaignStatus.Paused, unpublishedGame?.Status);

        using var verifyPlace = await adminClient.PostAsJsonAsync($"{Campaigns}/sponsors/{sponsorId:D}/content-authorizations",
            new CampaignsController.CampaignContentRequest(CampaignType.SponsoredPlace, placeId, "test-only verified Hunter place link"));
        Assert.Equal(HttpStatusCode.Created, verifyPlace.StatusCode);
        using var placeCreate = await CreateCampaign(adminClient, Request(sponsorId, placeId, windowStart, windowEnd, CampaignType.SponsoredPlace));
        Assert.Equal(HttpStatusCode.Created, placeCreate.StatusCode);
        var placeCampaign = await placeCreate.Content.ReadFromJsonAsync<CampaignResponse>();
        using var publishPlace = await adminClient.PostAsync($"{Campaigns}/{placeCampaign!.Id:D}/publish", null);
        Assert.Equal(HttpStatusCode.OK, publishPlace.StatusCode);
        var publishedPlace = await publishPlace.Content.ReadFromJsonAsync<CampaignResponse>();
        Assert.Equal(CampaignStatus.Published, publishedPlace?.Status);

        await using var verify = new WayhunterSharedDbContext(options);
        Assert.Contains(await verify.Set<CampaignAdminAudit>().Where(x => x.RecordId == gameCampaign.Id).ToArrayAsync(),
            x => x.Action == "Publish" && x.Actor == admin.UserId);
        Assert.Contains(await verify.Set<CampaignAdminAudit>().Where(x => x.RecordId == gameCampaign.Id).ToArrayAsync(),
            x => x.Action == "Unpublish" && x.Actor == admin.UserId);
        Assert.Contains(await verify.Set<CampaignAdminAudit>().Where(x => x.RecordId == placeCampaign.Id).ToArrayAsync(),
            x => x.Action == "Publish" && x.Actor == admin.UserId);
        Assert.Contains(await verify.Set<CampaignContentAuthorization>().Where(x => x.SponsorId == sponsorId).ToArrayAsync(),
            x => x.Type == CampaignType.SponsoredGame && x.ContentId == gameId);
        Assert.Contains(await verify.Set<CampaignContentAuthorization>().Where(x => x.SponsorId == sponsorId).ToArrayAsync(),
            x => x.Type == CampaignType.SponsoredPlace && x.ContentId == placeId);
    }

    private static GameRow Game(Guid id, string creator, DateTimeOffset now, GameStatus status) => new()
    {
        Id = id,
        CreatorUserId = creator,
        Title = "ADM14 eligible game fixture",
        Description = "test-only game content",
        Status = status,
        SubmittedAtUtc = now.AddDays(-2),
        ApprovedAtUtc = status == GameStatus.Published ? now.AddDays(-1) : null,
        ExpiresAtUtc = status == GameStatus.Published ? now.AddDays(29) : null
    };

    private static CampaignsController.CampaignRequest Request(Guid sponsor, Guid content, DateTimeOffset start,
        DateTimeOffset end, CampaignType type = CampaignType.SponsoredGame) =>
        new(type, sponsor, content, null, 100, start, end);

    private sealed record CampaignResponse(Guid Id, CampaignStatus Status);

    private static Task<HttpResponseMessage> CreateCampaign(HttpClient admin, CampaignsController.CampaignRequest request) =>
        admin.PostAsJsonAsync(Campaigns, request);

    private static UserAccount CreateVerifiedUser(string name, DateTimeOffset now)
    {
        var account = UserAccount.RegisterPending(name, $"adm14-{Guid.NewGuid():N}@example.invalid", "test-only-password-hash", now.AddMinutes(-2));
        account.ActivateAfterVerifiedOtp(now.AddMinutes(-1));
        return account;
    }

    private static string Token(WebApplicationFactory<Program> factory, UserAccount user, IdentitySession session, DateTimeOffset now) =>
        factory.Services.GetRequiredService<SignedSessionTokenService>().Issue(user, session, now);

    private static string GetConnectionString()
    {
        var value = Environment.GetEnvironmentVariable("WAYHUNTER_ADM14_TEST_SQL_CONNECTION");
        if (string.IsNullOrWhiteSpace(value)) throw new InvalidOperationException("The ADM-14 SQL connection is missing.");
        var builder = new SqlConnectionStringBuilder(value);
        if (!string.Equals(builder.DataSource, @"(localdb)\MSSQLLocalDB", StringComparison.OrdinalIgnoreCase) ||
            !string.Equals(builder.InitialCatalog, DisposableCatalog, StringComparison.OrdinalIgnoreCase) ||
            !builder.IntegratedSecurity || !string.IsNullOrEmpty(builder.AttachDBFilename))
            throw new InvalidOperationException($"Only the disposable ADM-14 catalog {DisposableCatalog} is allowed.");
        return builder.ConnectionString;
    }
}
