using System;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Threading.Tasks;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Wayhunter.Api.Extensions;
using Wayhunter.Domain.Modules.IdentitySocial.Entities;
using Wayhunter.Domain.Modules.IdentitySocial.Enums;
using Wayhunter.Domain.Modules.TravelPlanning.Entities;
using Wayhunter.Domain.Modules.TravelPlanning.Enums;
using Wayhunter.Infrastructure.Persistence.DbContexts;
using Wayhunter.Infrastructure.Persistence.Models.IdentitySocial;
using Xunit;

namespace Wayhunter.IntegrationTests.Modules.IdentitySocial;

/// <summary>
/// Run only with WAYHUNTER_ADMIN_DASHBOARD_TEST_SQL_CONNECTION set to the
/// exact dedicated disposable LocalDB target. Never point this test at a
/// shared, demo, acceptance, staging, or production database.
/// </summary>
public sealed class AdminDashboardSqlFactAttribute : FactAttribute
{
    public AdminDashboardSqlFactAttribute()
    {
        if (string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable(
                AdminDashboardOverviewSqlTests.ConnectionVariable)))
        {
            Skip = "Requires explicit disposable Admin Dashboard LocalDB connection.";
        }
    }
}

public sealed class AdminDashboardOverviewSqlTests
{
    public const string ConnectionVariable = "WAYHUNTER_ADMIN_DASHBOARD_TEST_SQL_CONNECTION";
    private const string Catalog = "Wayhunter_AdminDashboardTests";
    private const string Origin = "https://admin.example.test";
    private const string Permission = "dashboard.overview.read";
    private const string Endpoint = "/api/admin/dashboard/overview";
    private const string CsrfHeader = "X-Wayhunter-CSRF";

    [AdminDashboardSqlFact]
    public async Task DashboardOverviewRequiresAdminSessionAndActiveModuleGrant()
    {
        var cs = new SqlConnectionStringBuilder(
            Environment.GetEnvironmentVariable(ConnectionVariable));

        // Strong fail-closed guards before creating any fixture or opening an API.
        Assert.True(string.Equals(cs.DataSource, @"(localdb)\WayhunterADM01Private",
            StringComparison.OrdinalIgnoreCase), "Wrong LocalDB instance.");
        Assert.True(string.Equals(cs.InitialCatalog, Catalog,
            StringComparison.OrdinalIgnoreCase), "Wrong database catalog.");
        Assert.True(cs.IntegratedSecurity, "Windows Integrated Security required.");
        Assert.True(string.IsNullOrWhiteSpace(cs.AttachDBFilename), "AttachDBFilename is forbidden.");

        await using (var sql = new SqlConnection(cs.ConnectionString))
        {
            await sql.OpenAsync();
            await using var check = new SqlCommand(@"
SELECT CASE WHEN DB_NAME() = N'Wayhunter_AdminDashboardTests'
   AND (SELECT COUNT(*) FROM dbo.__EFMigrationsHistory) = 11
   AND OBJECT_ID(N'dbo.AdminBrowserReadGrants', N'U') IS NOT NULL
   AND OBJECT_ID(N'dbo.Users', N'U') IS NOT NULL
   AND OBJECT_ID(N'dbo.Trips', N'U') IS NOT NULL
THEN 1 ELSE 0 END", sql);
            Assert.Equal(1, Convert.ToInt32(await check.ExecuteScalarAsync()));
        }

        var now = DateTimeOffset.UtcNow;
        var day = DateOnly.FromDateTime(now.UtcDateTime);
        var password = Convert.ToBase64String(RandomNumberGenerator.GetBytes(32));
        var hash = new PasswordHasher<object>().HashPassword(new object(), password);
        var admin = UserAccount.RegisterPending("Dashboard SQL test admin",
            $"admin-dashboard-{Guid.NewGuid():N}@example.test", hash, now.AddMinutes(-3));
        admin.ActivateAfterVerifiedOtp(now.AddMinutes(-2));
        var traveler = UserAccount.RegisterPending("Dashboard SQL test traveler",
            $"traveler-dashboard-{Guid.NewGuid():N}@example.test", hash, now.AddMinutes(-3));
        traveler.ActivateAfterVerifiedOtp(now.AddMinutes(-2));
        var trip = new TripPlan(traveler.UserId, "Dashboard date-window fixture", day,
            day.AddDays(1), 0m, "Walking", 1);

        var options = new DbContextOptionsBuilder<WayhunterSharedDbContext>()
            .UseSqlServer(cs.ConnectionString).Options;
        await using var db = new WayhunterSharedDbContext(options);
        try
        {
            db.Users.AddRange(admin, traveler);
            db.UserRoleAssignments.Add(UserRoleAssignmentRow.CreateTrusted(
                admin.UserId, now.AddMinutes(-1), null));
            db.Trips.Add(trip);
            await db.SaveChangesAsync();

            using var factory = new WebApplicationFactory<Program>().WithWebHostBuilder(builder =>
            {
                var config = new Dictionary<string, string?>
                {
                    ["ConnectionStrings:WayhunterSharedDb"] = cs.ConnectionString,
                    ["Identity:EnableSharedAuthentication"] = "true",
                    ["Authentication:Jwt:Issuer"] = "dashboard-disposable-sql-test",
                    ["Authentication:Jwt:Audience"] = "dashboard-mobile-sql-test",
                    ["Authentication:Jwt:SigningSecret"] = Convert.ToBase64String(RandomNumberGenerator.GetBytes(32)),
                    ["AdminBrowserAuth:Enabled"] = "true",
                    ["AdminBrowserAuth:EnableCatalogReads"] = "true",
                    ["AdminBrowserAuth:EnableDashboardOverview"] = "true",
                    ["AdminBrowserAuth:AllowedOrigins:0"] = Origin,
                    ["CoinsWallet:EnableRewardOutboxWorker"] = "false",
                    ["TripSafety:EnableHazardExpiryWorker"] = "false"
                };
                foreach (var (key, value) in config)
                    builder.UseSetting(key, value);
                builder.ConfigureAppConfiguration((_, appConfig) =>
                    appConfig.AddInMemoryCollection(config));
            });
            using var client = factory.CreateClient(new WebApplicationFactoryClientOptions
            {
                BaseAddress = new Uri(Origin),
                AllowAutoRedirect = false,
                HandleCookies = true
            });

            // Unauthenticated reads must not expose counts.
            using (var anonymous = await client.GetAsync(Endpoint))
                Assert.Equal(HttpStatusCode.Unauthorized, anonymous.StatusCode);

            using var bootstrap = await client.GetAsync("/api/admin/auth/session");
            Assert.Equal(HttpStatusCode.Unauthorized, bootstrap.StatusCode);
            using var loginRequest = new HttpRequestMessage(HttpMethod.Post, "/api/admin/auth/login")
            {
                Content = JsonContent.Create(new { email = admin.NormalizedEmail, password })
            };
            loginRequest.Headers.Add("Origin", Origin);
            loginRequest.Headers.Add(CsrfHeader, Assert.Single(bootstrap.Headers.GetValues(CsrfHeader)));
            using var login = await client.SendAsync(loginRequest);
            Assert.Equal(HttpStatusCode.OK, login.StatusCode);
            Assert.DoesNotContain(Permission,
                (await login.Content.ReadFromJsonAsync<AdminBrowserSession>())!.Permissions);

            // A valid Admin role alone is not enough.
            using (var missing = await client.GetAsync(Endpoint))
                Assert.Equal(HttpStatusCode.Forbidden, missing.StatusCode);

            var activeGrant = Grant(admin.UserId, now.AddMinutes(-1), now.AddHours(1));
            db.Set<AdminBrowserReadGrant>().Add(activeGrant);
            await db.SaveChangesAsync();

            using var session = await client.GetAsync("/api/admin/auth/session");
            Assert.Equal(HttpStatusCode.OK, session.StatusCode);
            Assert.Contains(Permission,
                (await session.Content.ReadFromJsonAsync<AdminBrowserSession>())!.Permissions);

            using (var allowed = await client.GetAsync(Endpoint))
            {
                Assert.Equal(HttpStatusCode.OK, allowed.StatusCode);
                Assert.True(allowed.Headers.CacheControl?.NoStore);
                using var body = System.Text.Json.JsonDocument.Parse(
                    await allowed.Content.ReadAsStringAsync());
                var accounts = body.RootElement.GetProperty("activeVerifiedAccounts").GetInt32();
                var trips = body.RootElement.GetProperty("activeTrips").GetInt32();
                Assert.Equal(await db.Users.AsNoTracking().CountAsync(x =>
                    x.Status == UserAccountStatus.Active && x.VerifiedAtUtc != null &&
                    x.DeletionRequestedAtUtc == null), accounts);
                Assert.Equal(await db.Trips.AsNoTracking().CountAsync(x =>
                    x.DraftStatus != TripDraftStatus.Cancelled && x.StartDate <= day &&
                    x.EndDate >= day), trips);
                Assert.True(accounts >= 2);
                Assert.True(trips >= 1);
            }

            activeGrant.RevokedAtUtc = DateTimeOffset.UtcNow;
            await db.SaveChangesAsync();
            using (var revoked = await client.GetAsync(Endpoint))
                Assert.Equal(HttpStatusCode.Forbidden, revoked.StatusCode);

            db.Set<AdminBrowserReadGrant>().Remove(activeGrant);
            await db.SaveChangesAsync();
            db.Set<AdminBrowserReadGrant>().Add(Grant(admin.UserId,
                now.AddHours(-2), now.AddMinutes(-1)));
            await db.SaveChangesAsync();
            using (var expired = await client.GetAsync(Endpoint))
                Assert.Equal(HttpStatusCode.Forbidden, expired.StatusCode);
        }
        finally
        {
            // Remove only this run's unique fixtures, in FK dependency order.
            // Any cleanup failure must surface, never silently drop the database.
            await db.IdentitySessions.Where(x => x.UserId == admin.UserId)
                .ExecuteDeleteAsync();
            await db.Set<AdminBrowserReadGrant>().Where(x => x.UserId == admin.UserId)
                .ExecuteDeleteAsync();
            await db.Trips.Where(x => x.Id == trip.Id).ExecuteDeleteAsync();
            await db.UserRoleAssignments.Where(x => x.UserId == admin.UserId)
                .ExecuteDeleteAsync();
            await db.Users.Where(x => x.UserId == traveler.UserId || x.UserId == admin.UserId)
                .ExecuteDeleteAsync();
        }
    }

    private static AdminBrowserReadGrant Grant(string actor, DateTimeOffset granted, DateTimeOffset expiry) => new()
    {
        UserId = actor,
        Permission = Permission,
        ResourceType = "module",
        ResourceId = Guid.Empty,
        GrantedAtUtc = granted,
        ExpiresAtUtc = expiry
    };
}
