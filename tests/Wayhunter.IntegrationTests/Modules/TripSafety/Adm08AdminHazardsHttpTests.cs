using Microsoft.Extensions.DependencyInjection.Extensions;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Security.Claims;
using System.Text.Json;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Wayhunter.Api.Controllers.Admin.TripSafety;
using Wayhunter.Api.Controllers.Mobile.TripSafety;
using Wayhunter.Api.Extensions;
using Wayhunter.Api.Services.IdentitySocial;
using Wayhunter.Application.Modules.TravelPlanning.Interfaces;
using Wayhunter.Application.Modules.TripSafety.Interfaces;
using Wayhunter.Application.Modules.TripSafety.Services;
using Wayhunter.Domain.Modules.IdentitySocial.Entities;
using Wayhunter.Domain.Modules.TravelPlanning.Entities;
using Wayhunter.Domain.Modules.TripSafety.Entities;
using Wayhunter.Domain.Modules.TripSafety.Enums;
using Wayhunter.Infrastructure.Persistence.Repositories.TravelPlanning;
using Wayhunter.Infrastructure.Persistence.Repositories.TripSafety;
using Xunit;

namespace Wayhunter.IntegrationTests.Modules.TripSafety;

public sealed class Adm08AdminHazardsHttpTests
{
    [Theory]
    [InlineData("anonymous", HttpStatusCode.Unauthorized)]
    [InlineData("user", HttpStatusCode.Forbidden)]
    [InlineData("admin", HttpStatusCode.OK)]
    public async Task AdminHazardListUsesTrustedAdminAuthorization(string identity, HttpStatusCode expected)
    {
        await using var fixture = await Fixture.CreateAsync();
        using var client = fixture.Client(identity);
        using var response = await client.GetAsync("/api/admin/hazards");
        Assert.Equal(expected, response.StatusCode);
        if (expected == HttpStatusCode.OK)
            Assert.True(response.Headers.CacheControl?.NoStore);
    }

    [Theory]
    [InlineData("anonymous", HttpStatusCode.Unauthorized)]
    [InlineData("user", HttpStatusCode.Forbidden)]
    [InlineData("admin", HttpStatusCode.NotFound)]
    public async Task AdminHazardDetailUsesTrustedAdminAuthorization(string identity, HttpStatusCode expected)
    {
        await using var fixture = await Fixture.CreateAsync();
        using var client = fixture.Client(identity);
        using var response = await client.GetAsync($"/api/admin/hazards/{Guid.NewGuid():D}");
        Assert.Equal(expected, response.StatusCode);
    }

    [Theory]
    [InlineData("/api/admin/hazards", "false")]
    [InlineData("/api/admin/hazards/{id}", "false")]
    [InlineData("/api/admin/hazards", null)]
    [InlineData("/api/admin/hazards/{id}", null)]
    public async Task AdminHazardReadsReturn503WhenSqlPersistenceIsNotEnabled(string route, string? sqlPersistenceFlag)
    {
        await using var fixture = await Fixture.CreateAsync(sqlPersistenceFlag);
        using var client = fixture.Client("admin");
        if (route.Contains("{id}", StringComparison.Ordinal))
            route = route.Replace("{id}", Guid.NewGuid().ToString("D"), StringComparison.Ordinal);

        using var response = await client.GetAsync(route);

        Assert.Equal(HttpStatusCode.ServiceUnavailable, response.StatusCode);
    }

    [Fact]
    public async Task SqlPersistenceGateDoesNotChangeAnonymousOrNonAdminResponses()
    {
        await using var fixture = await Fixture.CreateAsync("false");
        using var anonymous = fixture.Client("anonymous");
        using var user = fixture.Client("user");
        foreach (var route in new[] { "/api/admin/hazards", $"/api/admin/hazards/{Guid.NewGuid():D}" })
        {
            using var anonymousResponse = await anonymous.GetAsync(route);
            using var userResponse = await user.GetAsync(route);
            Assert.Equal(HttpStatusCode.Unauthorized, anonymousResponse.StatusCode);
            Assert.Equal(HttpStatusCode.Forbidden, userResponse.StatusCode);
        }
    }

    [Fact]
    public async Task AdminListAndDetailArePagedAndNeverExposeEvidenceStorageReference()
    {
        await using var fixture = await Fixture.CreateAsync();
        var first = fixture.SeedHazard("private/test-evidence-one", fixture.Now.AddMinutes(-2));
        var second = fixture.SeedHazard("private/test-evidence-two", fixture.Now.AddMinutes(-1));
        fixture.SeedHazard("private/test-evidence-three", fixture.Now.AddMinutes(-3));
        using var client = fixture.Client("admin");

        using var page = await client.GetAsync("/api/admin/hazards?page=1&pageSize=2");
        Assert.Equal(HttpStatusCode.OK, page.StatusCode);
        Assert.True(page.Headers.CacheControl?.NoStore);
        using var listDoc = JsonDocument.Parse(await page.Content.ReadAsStringAsync());
        var root = listDoc.RootElement;
        Assert.Equal(3, root.GetProperty("totalCount").GetInt32());
        Assert.Equal(2, root.GetProperty("items").GetArrayLength());
        Assert.Equal(second.Id.ToString(), root.GetProperty("items")[0].GetProperty("hazardId").GetString());
        Assert.Equal(first.Id.ToString(), root.GetProperty("items")[1].GetProperty("hazardId").GetString());
        Assert.True(root.GetProperty("items")[0].GetProperty("hasPhotoEvidence").GetBoolean());
        var listJson = root.GetRawText();
        Assert.DoesNotContain("private/test-evidence", listJson, StringComparison.Ordinal);
        Assert.DoesNotContain("photoAssetReference", listJson, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("https://", listJson, StringComparison.OrdinalIgnoreCase);

        using var detail = await client.GetAsync($"/api/admin/hazards/{second.Id:D}");
        Assert.Equal(HttpStatusCode.OK, detail.StatusCode);
        Assert.True(detail.Headers.CacheControl?.NoStore);
        using var detailDoc = JsonDocument.Parse(await detail.Content.ReadAsStringAsync());
        Assert.True(detailDoc.RootElement.GetProperty("hasPhotoEvidence").GetBoolean());
        Assert.False(detailDoc.RootElement.TryGetProperty("photoAssetReference", out _));
        Assert.DoesNotContain("private/test-evidence", detailDoc.RootElement.GetRawText(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task AdminVerifyAndResolveRemainAuditableThroughExistingWorkflow()
    {
        await using var fixture = await Fixture.CreateAsync();
        var hazard = fixture.SeedHazard("private/review-evidence", fixture.Now.AddMinutes(-1));
        using var client = fixture.Client("admin");

        using var verify = await client.PostAsync($"/api/admin/hazards/{hazard.Id:D}/verify", null);
        Assert.Equal(HttpStatusCode.OK, verify.StatusCode);
        using var verified = await client.GetAsync($"/api/admin/hazards/{hazard.Id:D}");
        using var verifiedDoc = JsonDocument.Parse(await verified.Content.ReadAsStringAsync());
        Assert.Equal((int)HazardStatus.Verified, verifiedDoc.RootElement.GetProperty("status").GetInt32());
        Assert.Equal(fixture.Admin.UserId, verifiedDoc.RootElement.GetProperty("verifiedByUserId").GetString());
        Assert.True(verifiedDoc.RootElement.GetProperty("verifiedAtUtc").GetDateTimeOffset() >= hazard.ReportedAtUtc);

        using var resolve = await client.PostAsJsonAsync($"/api/admin/hazards/{hazard.Id:D}/resolve", new { reason = "Road cleared by local team." });
        Assert.Equal(HttpStatusCode.OK, resolve.StatusCode);
        using var resolved = await client.GetAsync($"/api/admin/hazards/{hazard.Id:D}");
        using var resolvedDoc = JsonDocument.Parse(await resolved.Content.ReadAsStringAsync());
        var body = resolvedDoc.RootElement;
        Assert.Equal((int)HazardStatus.Resolved, body.GetProperty("status").GetInt32());
        Assert.Equal(fixture.Admin.UserId, body.GetProperty("resolvedByUserId").GetString());
        Assert.Equal("Road cleared by local team.", body.GetProperty("resolutionReason").GetString());
        Assert.True(body.GetProperty("resolvedAtUtc").GetDateTimeOffset() >= hazard.ReportedAtUtc);
    }

    [Fact]
    public async Task ExistingMobileHazardRoutesKeepOneKilometerAndTwentyFourHourEligibility()
    {
        await using var fixture = await Fixture.CreateAsync();
        await fixture.Trips.AddAsync(fixture.Trip);
        await fixture.Members.AddTripAsync(fixture.Trip);
        using var client = fixture.Client("user");
        var capturedAt = fixture.Now.AddMinutes(-1);

        using var report = await client.PostAsJsonAsync($"/api/mobile/trips/{fixture.Trip.Id:D}/hazards",
            new CreateTripHazardRequest(9.0, 80.02, "Near route", "private/mobile-evidence", capturedAt));
        Assert.Equal(HttpStatusCode.Created, report.StatusCode);
        using var outside = await client.PostAsJsonAsync($"/api/mobile/trips/{fixture.Trip.Id:D}/hazards",
            new CreateTripHazardRequest(9.03, 80.05, "Away from route", "private/mobile-evidence-far", capturedAt));
        Assert.Equal(HttpStatusCode.Created, outside.StatusCode);

        fixture.SeedHazard("private/expired-evidence", fixture.Now.AddHours(-25), 9.0, 80.04);
        using var warnings = await client.GetAsync($"/api/mobile/trips/{fixture.Trip.Id:D}/hazards");
        Assert.Equal(HttpStatusCode.OK, warnings.StatusCode);
        using var warningsDoc = JsonDocument.Parse(await warnings.Content.ReadAsStringAsync());
        Assert.Single(warningsDoc.RootElement.EnumerateArray());
        Assert.Equal("Near route", warningsDoc.RootElement[0].GetProperty("description").GetString());
        Assert.True(warningsDoc.RootElement[0].GetProperty("hasPhotoEvidence").GetBoolean());
    }

    private sealed class Fixture : IAsyncDisposable
    {
        private readonly WebApplication _app;
        private readonly SignedSessionTokenService _tokens;
        private readonly InMemoryHazardReportRepository _hazards;
        public readonly DateTimeOffset Now = DateTimeOffset.UtcNow;
        public readonly UserAccount Admin;
        public readonly UserAccount User;
        public readonly IdentitySession AdminSession;
        public readonly IdentitySession UserSession;
        public readonly InMemoryTripPlanRepository Trips;
        public readonly InMemoryTripMembershipRevocationRepository Members;
        public readonly TripPlan Trip;

        private Fixture(WebApplication app, InMemoryHazardReportRepository hazards,
            SignedSessionTokenService tokens, UserAccount admin, UserAccount user,
            IdentitySession adminSession, IdentitySession userSession, TripPlan trip,
            InMemoryTripPlanRepository trips, InMemoryTripMembershipRevocationRepository members)
        {
            _app = app;
            _hazards = hazards;
            _tokens = tokens;
            Admin = admin;
            User = user;
            AdminSession = adminSession;
            UserSession = userSession;
            Trip = trip;
            Trips = trips;
            Members = members;
        }

        public static async Task<Fixture> CreateAsync(string? sqlPersistenceFlag = "true")
        {
            var now = DateTimeOffset.UtcNow;
            var admin = CreateAccount("Admin", now);
            var user = CreateAccount("User", now);
            var adminSession = IdentitySession.Create(admin.UserId, now.AddMinutes(-5), now.AddHours(1));
            var userSession = IdentitySession.Create(user.UserId, now.AddMinutes(-5), now.AddHours(1));
            var identities = new TestIdentityStore(admin, user, adminSession, userSession);
            var hazards = new InMemoryHazardReportRepository();
            var trips = new InMemoryTripPlanRepository();
            var members = new InMemoryTripMembershipRevocationRepository();
            var trip = new TripPlan(user.UserId, "ADM-08 mobile regression", new(2026, 11, 30), new(2026, 12, 1), 0, "Car", 2);
            trip.AddStop("Start", latitude: 9.0, longitude: 80.0);
            trip.AddStop("End", latitude: 9.0, longitude: 80.1);

            var builder = WebApplication.CreateBuilder();
            builder.WebHost.UseTestServer();
            builder.Configuration["Authentication:Jwt:Issuer"] = "adm08-tests";
            builder.Configuration["Authentication:Jwt:Audience"] = "adm08-tests";
            builder.Configuration["Authentication:Jwt:SigningSecret"] = "adm08-only-test-signing-key-with-more-than-32-bytes";
            if (sqlPersistenceFlag is not null)
                builder.Configuration["TripSafety:EnableSqlPersistence"] = sqlPersistenceFlag;
            builder.Services.AddControllers()
                .AddApplicationPart(typeof(AdminHazardsController).Assembly)
                .AddApplicationPart(typeof(TripHazardsController).Assembly);
            builder.Services.AddWayhunterSessionAuthentication(builder.Configuration);
            builder.Services.AddAdminSafetyMonitoring();
            // This host exercises the hazard controllers and the production Admin policy.
            // Group-trip monitoring uses a separate fixture with its own repositories.
            builder.Services.RemoveAll<AdminSafetyMonitoringService>();
            builder.Services.AddSingleton<IAuthenticatedSessionReader>(identities);
            builder.Services.AddSingleton<ITrustedAdministratorRoleReader>(identities);
            builder.Services.AddScoped<TrustedAdministratorRoleResolutionService>();
            builder.Services.AddSingleton<TimeProvider>(new FixedClock(now));
            builder.Services.AddSingleton<IHazardReportRepository>(hazards);
            builder.Services.AddSingleton<ITripPlanRepository>(trips);
            builder.Services.AddSingleton<ITripMembershipRevocationRepository>(members);
            builder.Services.AddSingleton<IRoutesProvider, TestRoutes>();
            builder.Services.AddScoped<TripHazardService>();

            var app = builder.Build();
            app.UseAuthentication();
            app.UseAuthorization();
            app.MapControllers();
            await app.StartAsync();
            var tokens = app.Services.GetRequiredService<SignedSessionTokenService>();
            return new Fixture(app, hazards, tokens, admin, user, adminSession, userSession, trip, trips, members);
        }

        public HazardReport SeedHazard(string reference, DateTimeOffset reportedAt, double latitude = 9.0, double longitude = 80.03)
        {
            var hazard = HazardReport.ReportWithEvidence(Guid.NewGuid(), User.UserId,
                reportedAt, reportedAt.AddMinutes(-1), latitude, longitude, "Seeded hazard", reference);
            _hazards.AddAsync(hazard).GetAwaiter().GetResult();
            return hazard;
        }

        public HttpClient Client(string identity)
        {
            var client = _app.GetTestClient();
            if (identity == "anonymous") return client;
            var account = identity == "admin" ? Admin : User;
            var session = identity == "admin" ? AdminSession : UserSession;
            client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", _tokens.Issue(account, session, Now));
            return client;
        }

        public ValueTask DisposeAsync() => _app.DisposeAsync();

        private static UserAccount CreateAccount(string name, DateTimeOffset now)
        {
            var account = UserAccount.RegisterPending(name, $"{name}-{Guid.NewGuid():N}@example.test", "test-hash", now.AddHours(-2));
            account.ActivateAfterVerifiedOtp(now.AddHours(-1));
            return account;
        }

        private sealed class FixedClock(DateTimeOffset now) : TimeProvider
        {
            public override DateTimeOffset GetUtcNow() => now;
        }

        private sealed class TestRoutes : IRoutesProvider
        {
            public Task<RouteProviderResult> CalculateRouteAsync(IReadOnlyList<RouteWaypoint> orderedStops, CancellationToken cancellationToken = default) =>
                Task.FromResult(new RouteProviderResult(true,
                    [new RouteWaypoint(9.0, 80.0), new RouteWaypoint(9.0, 80.1)], 10, 20, "test", null));
        }
    }

    private sealed class TestIdentityStore(UserAccount admin, UserAccount user,
        IdentitySession adminSession, IdentitySession userSession)
        : IAuthenticatedSessionReader, ITrustedAdministratorRoleReader
    {
        public Task<UserAccount?> FindAccountAsync(string userId, CancellationToken cancellationToken = default) =>
            Task.FromResult(new[] { admin, user }.SingleOrDefault(x => x.UserId == userId));

        public Task<IdentitySession?> FindSessionAsync(string sessionId, CancellationToken cancellationToken = default) =>
            Task.FromResult(new[] { adminSession, userSession }.SingleOrDefault(x => x.SessionId == sessionId));

        public Task<AdministratorRoleAssignment?> FindAssignmentAsync(string userId, CancellationToken cancellationToken = default) =>
            Task.FromResult<AdministratorRoleAssignment?>(userId == admin.UserId
                ? new(userId, "Admin", AdministratorRoleAssignmentStatus.Active)
                : userId == user.UserId ? new(userId, "User", AdministratorRoleAssignmentStatus.Active) : null);
    }
}
