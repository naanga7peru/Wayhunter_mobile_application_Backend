using Microsoft.Extensions.Logging;
using System.Security.Cryptography;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.TestHost;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Wayhunter.Api.Authorization;
using Wayhunter.Api.Controllers.Mobile.IdentitySocial;
using Wayhunter.Api.Extensions;
using Wayhunter.Api.Services.IdentitySocial;
using Wayhunter.Domain.Modules.IdentitySocial.Entities;
using Wayhunter.Infrastructure.Persistence.DbContexts;
using Wayhunter.Infrastructure.Persistence.Models.IdentitySocial;
using Xunit;

namespace Wayhunter.IntegrationTests.Modules.IdentitySocial;

public sealed class AdminBrowserAuthenticationTests
{
    internal const string Origin = "https://admin.example.test";
    private const string SessionCookie = "__Host-wayhunter-admin";
    private const string CsrfCookie = "__Host-wayhunter-admin-csrf";
    private const string CsrfHeader = "X-Wayhunter-CSRF";

    [Fact]
    public async Task PersistsAndRevokesAdminSessionWithoutExposingBearer()
    {
        var fixture = await AdminBrowserFixture.StartAsync();
        await using var app = fixture.App;
        using var client = app.GetTestClient();
        client.BaseAddress = new Uri(Origin);
        var (csrfCookie, csrf) = await Bootstrap(client);

        using var login = await Post(client, "login", AdminBrowserFixture.AdminEmail, fixture.Password, csrfCookie, csrf);
        Assert.Equal(HttpStatusCode.OK, login.StatusCode);
        var json = await login.Content.ReadFromJsonAsync<AdminBrowserSession>();
        Assert.Equal(AdminBrowserFixture.AdminId, json!.UserId);
        Assert.Empty(json.Permissions);
        Assert.DoesNotContain("accessToken", await login.Content.ReadAsStringAsync(), StringComparison.OrdinalIgnoreCase);

        var cookieHeader = Assert.Single(login.Headers.GetValues("Set-Cookie"));
        Assert.Contains("secure", cookieHeader, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("httponly", cookieHeader, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("samesite=strict", cookieHeader, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("domain=", cookieHeader, StringComparison.OrdinalIgnoreCase);
        var browserCookie = cookieHeader.Split(';')[0];

        using var verified = await Session(client, csrfCookie + "; " + browserCookie);
        Assert.Equal(HttpStatusCode.OK, verified.StatusCode);
        Assert.True(verified.Headers.CacheControl?.NoStore);
        using var forged = await Session(client, SessionCookie + "=invalid");
        Assert.Equal(HttpStatusCode.Unauthorized, forged.StatusCode);
        var signatureStart = browserCookie.LastIndexOf('.') + 1;
        var tampered = browserCookie[..signatureStart] + (browserCookie[signatureStart] == 'A' ? 'B' : 'A') +
            browserCookie[(signatureStart + 1)..];
        using var changed = await Session(client, tampered);
        Assert.Equal(HttpStatusCode.Unauthorized, changed.StatusCode);

        using var mobile = new HttpRequestMessage(HttpMethod.Get, "/api/mobile/identity/me");
        mobile.Headers.Authorization = new AuthenticationHeaderValue("Bearer", browserCookie.Split('=', 2)[1]);
        using var mobileDenied = await client.SendAsync(mobile);
        Assert.Equal(HttpStatusCode.Unauthorized, mobileDenied.StatusCode);

        using var invalidLogout = await Post(client, "logout", null, null, csrfCookie + "; " + browserCookie, "wrong");
        Assert.Equal(HttpStatusCode.Forbidden, invalidLogout.StatusCode);
        using var logout = await Post(client, "logout", null, null, csrfCookie + "; " + browserCookie, csrf);
        Assert.Equal(HttpStatusCode.NoContent, logout.StatusCode);
        Assert.Contains("expires=", Assert.Single(logout.Headers.GetValues("Set-Cookie")), StringComparison.OrdinalIgnoreCase);
        using var replay = await Post(client, "logout", null, null, csrfCookie + "; " + browserCookie, csrf);
        Assert.Equal(HttpStatusCode.Unauthorized, replay.StatusCode);
        using var afterLogout = await Session(client, browserCookie);
        Assert.Equal(HttpStatusCode.Unauthorized, afterLogout.StatusCode);

        await using var scope = app.Services.CreateAsyncScope();
        var row = await scope.ServiceProvider.GetRequiredService<WayhunterSharedDbContext>().IdentitySessions.SingleAsync();
        Assert.Equal(AdminBrowserFixture.AdminId, row.UserId);
        Assert.NotNull(row.RevokedAtUtc);
    }

    [Theory]
    [InlineData("/api/admin/hazards")]
    [InlineData("/api/admin/hazards/11111111-1111-1111-1111-111111111111")]
    [InlineData("/api/admin/coins-wallet/merchants")]
    [InlineData("/api/admin/coins-wallet/merchants/11111111-1111-1111-1111-111111111111/offers")]
    [InlineData("/api/admin/coins-wallet/vouchers/stock?offerId=11111111-1111-1111-1111-111111111111")]
    [InlineData("/api/admin/campaigns")]
    [InlineData("/api/admin/campaigns/11111111-1111-1111-1111-111111111111")]
    [InlineData("/api/admin/campaigns/sponsors")]
    public async Task BrowserSessionWithoutModuleGrantsCannotReadAdminCatalog(string path)
    {
        var fixture = await AdminBrowserFixture.StartAsync();
        await using var app = fixture.App;
        using var client = app.GetTestClient();
        client.BaseAddress = new Uri(Origin);
        var (csrfCookie, csrf) = await Bootstrap(client);

        using var login = await Post(client, "login", AdminBrowserFixture.AdminEmail, fixture.Password, csrfCookie, csrf);
        Assert.Equal(HttpStatusCode.OK, login.StatusCode);
        var browserCookie = Assert.Single(login.Headers.GetValues("Set-Cookie")).Split(';')[0];
        using var session = await Session(client, csrfCookie + "; " + browserCookie);
        Assert.Equal(HttpStatusCode.OK, session.StatusCode);

        using var request = new HttpRequestMessage(HttpMethod.Get, path);
        request.Headers.Add("Cookie", browserCookie);
        using var response = await client.SendAsync(request);
        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
    }

    [Fact]
    public async Task EnabledCatalogRequiresSqlAndPreservesCookieWriteDenial()
    {
        var fixture = await AdminBrowserFixture.StartAsync(catalogEnabled: true);
        await using var app = fixture.App;
        using var client = app.GetTestClient();
        client.BaseAddress = new Uri(Origin);
        var (csrfCookie, csrf) = await Bootstrap(client);
        using var login = await Post(client, "login", AdminBrowserFixture.AdminEmail, fixture.Password, csrfCookie, csrf);
        Assert.Equal(HttpStatusCode.OK, login.StatusCode);
        var browserCookie = Assert.Single(login.Headers.GetValues("Set-Cookie")).Split(';')[0];

        using var read = new HttpRequestMessage(HttpMethod.Get, "/api/admin/campaigns");
        read.Headers.Add("Cookie", browserCookie);
        using var unavailable = await client.SendAsync(read);
        Assert.Equal(HttpStatusCode.ServiceUnavailable, unavailable.StatusCode);

        using var write = new HttpRequestMessage(HttpMethod.Post, "/api/admin/campaigns");
        write.Headers.Add("Cookie", browserCookie);
        using var denied = await client.SendAsync(write);
        Assert.Equal(HttpStatusCode.Unauthorized, denied.StatusCode);
    }

    [Fact]
    public async Task RejectsWrongPasswordsMissingAndRevokedAssignmentsAndMobileTokens()
    {
        var fixture = await AdminBrowserFixture.StartAsync();
        await using var app = fixture.App;
        using var client = app.GetTestClient();
        client.BaseAddress = new Uri(Origin);
        var (csrfCookie, csrf) = await Bootstrap(client);
        foreach (var (email, password) in new[]
        {
            (AdminBrowserFixture.AdminEmail, "bad-password"),
            (AdminBrowserFixture.TravelerEmail, fixture.Password),
            ("revoked@example.test", fixture.Password),
            ("missing-role@example.test", fixture.Password),
            ("unknown@example.test", fixture.Password)
        })
        {
            using var rejected = await Post(client, "login", email, password, csrfCookie, csrf);
            Assert.Equal(HttpStatusCode.Unauthorized, rejected.StatusCode);
            Assert.False(rejected.Headers.Contains("Set-Cookie"));
        }
        using var forged = new HttpRequestMessage(HttpMethod.Post, "/api/admin/auth/login")
        {
            Content = JsonContent.Create(new { email = AdminBrowserFixture.TravelerEmail, password = fixture.Password, role = "Admin" })
        };
        forged.Headers.Add("Origin", Origin);
        forged.Headers.Add("Cookie", csrfCookie);
        forged.Headers.Add(CsrfHeader, csrf);
        using var forgedResult = await client.SendAsync(forged);
        Assert.Equal(HttpStatusCode.Unauthorized, forgedResult.StatusCode);

        await using var scope = app.Services.CreateAsyncScope();
        Assert.Empty(await scope.ServiceProvider.GetRequiredService<WayhunterSharedDbContext>().IdentitySessions.ToListAsync());
        using var mobileLogin = await client.PostAsJsonAsync("/api/mobile/identity/login",
            new { email = AdminBrowserFixture.AdminEmail, password = fixture.Password });
        Assert.Equal(HttpStatusCode.OK, mobileLogin.StatusCode);
        var mobileSession = await mobileLogin.Content.ReadFromJsonAsync<IdentitySignInResult>();
        using var browserDenied = await Session(client, SessionCookie + "=" + mobileSession!.AccessToken);
        Assert.Equal(HttpStatusCode.Unauthorized, browserDenied.StatusCode);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task RechecksPersistedExpiryAndRole(bool revokeRole)
    {
        var fixture = await AdminBrowserFixture.StartAsync();
        await using var app = fixture.App;
        using var client = app.GetTestClient();
        client.BaseAddress = new Uri(Origin);
        var (csrfCookie, csrf) = await Bootstrap(client);
        using var login = await Post(client, "login", AdminBrowserFixture.AdminEmail, fixture.Password, csrfCookie, csrf);
        var browserCookie = Assert.Single(login.Headers.GetValues("Set-Cookie")).Split(';')[0];
        if (revokeRole)
        {
            await using var scope = app.Services.CreateAsyncScope();
            var db = scope.ServiceProvider.GetRequiredService<WayhunterSharedDbContext>();
            var assignment = await db.UserRoleAssignments.SingleAsync(row => row.UserId == AdminBrowserFixture.AdminId);
            assignment.RevokeTrusted(fixture.Clock.GetUtcNow(), null);
            await db.SaveChangesAsync();
        }
        else
        {
            fixture.Clock.Advance(TimeSpan.FromHours(2));
        }

        using var denied = await Session(client, browserCookie);
        var expected = revokeRole ? HttpStatusCode.Forbidden : HttpStatusCode.Unauthorized;
        Assert.Equal(expected, denied.StatusCode);
    }

    [Fact]
    public async Task RejectsCsrfUntrustedOriginAndThrottlesRepeatedAttempts()
    {
        var fixture = await AdminBrowserFixture.StartAsync();
        await using var app = fixture.App;
        using var client = app.GetTestClient();
        client.BaseAddress = new Uri(Origin);
        var (cookie, csrf) = await Bootstrap(client);
        using var missing = await Post(client, "login", AdminBrowserFixture.AdminEmail, fixture.Password, cookie, null);
        using var wrong = await Post(client, "login", AdminBrowserFixture.AdminEmail, fixture.Password, cookie, "wrong");
        using var wrongOrigin = await Post(client, "login", AdminBrowserFixture.AdminEmail, fixture.Password, cookie, csrf, "https://elsewhere.test");
        Assert.Equal(HttpStatusCode.Forbidden, missing.StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, wrong.StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, wrongOrigin.StatusCode);

        for (var i = 0; i < 6; i++)
        {
            using var rejected = await Post(client, "login", AdminBrowserFixture.AdminEmail, "bad-password", cookie, csrf);
            Assert.Equal(HttpStatusCode.Unauthorized, rejected.StatusCode);
        }
        using var throttled = await Post(client, "login", AdminBrowserFixture.AdminEmail, fixture.Password, cookie, csrf);
        Assert.Equal(HttpStatusCode.TooManyRequests, throttled.StatusCode);
        Assert.NotNull(throttled.Headers.RetryAfter);
    }

    [Theory]
    [InlineData(false, HttpStatusCode.NotFound)]
    [InlineData(true, HttpStatusCode.ServiceUnavailable)]
    public async Task FailsClosedWhenDisabledOrDatabaseUnavailable(bool enabled, HttpStatusCode expected)
    {
        var fixture = await AdminBrowserFixture.StartAsync(enabled: enabled, unavailable: enabled);
        await using var app = fixture.App;
        using var client = app.GetTestClient();
        client.BaseAddress = new Uri(Origin);
        if (!enabled)
        {
            using var missing = await Session(client, null);
            Assert.Equal(expected, missing.StatusCode);
            return;
        }
        var (cookie, csrf) = await Bootstrap(client);
        using var outage = await Post(client, "login", AdminBrowserFixture.AdminEmail, fixture.Password, cookie, csrf);
        Assert.Equal(expected, outage.StatusCode);
        Assert.False(outage.Headers.Contains("Set-Cookie"));
    }

    private static async Task<(string Cookie, string Token)> Bootstrap(HttpClient client)
    {
        using var response = await Session(client, null);
        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
        var cookie = Assert.Single(response.Headers.GetValues("Set-Cookie")).Split(';')[0];
        Assert.StartsWith(CsrfCookie + "=", cookie);
        return (cookie, Assert.Single(response.Headers.GetValues(CsrfHeader)));
    }

    private static async Task<HttpResponseMessage> Session(HttpClient client, string? cookie)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, "/api/admin/auth/session");
        if (cookie is not null) request.Headers.Add("Cookie", cookie);
        return await client.SendAsync(request);
    }

    private static async Task<HttpResponseMessage> Post(HttpClient client, string action, string? email,
        string? password, string cookie, string? csrf, string origin = Origin)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, "/api/admin/auth/" + action);
        request.Headers.Add("Origin", origin);
        request.Headers.Add("Cookie", cookie);
        if (csrf is not null) request.Headers.Add(CsrfHeader, csrf);
        if (email is not null) request.Content = JsonContent.Create(new { email, password });
        return await client.SendAsync(request);
    }
}

public static class AdminBrowserFixture
{
    public const string AdminEmail = "admin@example.test";
    public const string TravelerEmail = "traveler@example.test";
    public const string AdminId = "1182b30f-f26c-4c13-aba2-40930c1a8030";

    public static async Task<(WebApplication App, string Password, FixtureClock Clock)> StartAsync(
        bool enabled = true, bool unavailable = false, bool catalogEnabled = false)
    {
        var builder = WebApplication.CreateBuilder(new WebApplicationOptions { EnvironmentName = "Testing" });
        builder.Logging.ClearProviders();
        builder.WebHost.UseTestServer();
        const string origin = AdminBrowserAuthenticationTests.Origin;
        var password = Convert.ToBase64String(RandomNumberGenerator.GetBytes(24));
        var clock = new FixtureClock(DateTimeOffset.UtcNow);
        var databaseName = Guid.NewGuid().ToString("N");
        builder.Configuration["AdminBrowserAuth:Enabled"] = enabled.ToString();
        builder.Configuration["AdminBrowserAuth:EnableCatalogReads"] = catalogEnabled.ToString();
        builder.Configuration["AdminBrowserAuth:AllowedOrigins:0"] = origin;
        builder.Configuration["Identity:EnableSharedAuthentication"] = "true";
        builder.Configuration["Identity:SessionLifetimeMinutes"] = "60";
        builder.Configuration["Authentication:Jwt:Issuer"] = "admin-browser-fixture";
        builder.Configuration["Authentication:Jwt:Audience"] = "fixture-mobile";
        builder.Configuration["Authentication:Jwt:SigningSecret"] = Convert.ToBase64String(RandomNumberGenerator.GetBytes(32));
        builder.Services.AddDataProtection().UseEphemeralDataProtectionProvider();
        builder.Services.AddDbContext<WayhunterSharedDbContext>(options => options.UseInMemoryDatabase(databaseName));
        builder.Services.AddSingleton<TimeProvider>(clock);
        builder.Services.AddWayhunterIdentityPersistence(builder.Configuration);
        builder.Services.AddWayhunterSessionAuthentication(builder.Configuration);
        builder.Services.AddScoped<ITrustedAdministratorRoleReader, SqlTrustedAdministratorRoleReader>();
        builder.Services.RemoveAll<IIdentitySessionRevocationStore>();
        builder.Services.AddScoped<IIdentitySessionRevocationStore, InMemoryRevocationStore>();
        if (unavailable)
        {
            builder.Services.RemoveAll<ILoginAccountReader>();
            builder.Services.AddScoped<ILoginAccountReader, UnavailableAccountReader>();
        }
        builder.Services.AddAdminSafetyMonitoring();
        builder.Services.AddAdvertisementAdministratorPolicy(builder.Configuration);
        builder.Services.AddCoinsWalletAdministratorPolicy(builder.Configuration);
        builder.Services.AddControllers().AddApplicationPart(typeof(IdentityAuthenticationController).Assembly);
        builder.AddAdminBrowserAuthentication();

        var app = builder.Build();
        await using (var scope = app.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<WayhunterSharedDbContext>();
            var hasher = scope.ServiceProvider.GetRequiredService<IPasswordHasher<object>>();
            var now = clock.GetUtcNow();
            var hash = hasher.HashPassword(new object(), password);
            UserAccount Create(string id, string email)
            {
                var account = UserAccount.RegisterPendingWithId(id, "Test fixture", email, hash, now.AddMinutes(-2));
                account.ActivateAfterVerifiedOtp(now.AddMinutes(-1));
                return account;
            }
            var admin = Create(AdminId, AdminEmail);
            var traveler = Create("2182b30f-f26c-4c13-aba2-40930c1a8030", TravelerEmail);
            var revoked = Create("3182b30f-f26c-4c13-aba2-40930c1a8030", "revoked@example.test");
            var missingRole = Create("4182b30f-f26c-4c13-aba2-40930c1a8030", "missing-role@example.test");
            db.Users.AddRange(admin, traveler, revoked, missingRole);
            var revokedAssignment = UserRoleAssignmentRow.CreateTrusted(revoked.UserId, now.AddMinutes(-1), null);
            revokedAssignment.RevokeTrusted(now, null);
            db.UserRoleAssignments.AddRange(UserRoleAssignmentRow.CreateTrusted(admin.UserId, now, null), revokedAssignment);
            await db.SaveChangesAsync();
        }

        app.UseAuthentication();
        app.UseAdminBrowserReads();
        app.UseAuthorization();
        app.MapControllers();
        app.MapAdminBrowserAuthentication();
        await app.StartAsync();
        return (app, password, clock);
    }

    public sealed class FixtureClock(DateTimeOffset utcNow) : TimeProvider
    {
        private DateTimeOffset _utcNow = utcNow;
        public override DateTimeOffset GetUtcNow() => _utcNow;
        public void Advance(TimeSpan duration) => _utcNow = _utcNow.Add(duration);
    }

    private sealed class UnavailableAccountReader : ILoginAccountReader
    {
        public Task<UserAccount?> FindByNormalizedEmailAsync(string email, CancellationToken cancellationToken) =>
            throw new TimeoutException();
    }

    private sealed class InMemoryRevocationStore(WayhunterSharedDbContext db) : IIdentitySessionRevocationStore
    {
        public Task<IdentitySession?> FindAsync(string sessionId, CancellationToken cancellationToken = default) =>
            db.IdentitySessions.SingleOrDefaultAsync(session => session.SessionId == sessionId, cancellationToken);

        public async Task<SessionRevocationWriteResult> TryRevokeAsync(string userId, string sessionId,
            DateTimeOffset now, CancellationToken cancellationToken = default)
        {
            var session = await FindAsync(sessionId, cancellationToken);
            if (session?.UserId != userId) return SessionRevocationWriteResult.NotFound;
            if (session.RevokedAtUtc is not null) return SessionRevocationWriteResult.AlreadyRevoked;
            session.Revoke(now);
            await db.SaveChangesAsync(cancellationToken);
            return SessionRevocationWriteResult.Revoked;
        }
    }
}
