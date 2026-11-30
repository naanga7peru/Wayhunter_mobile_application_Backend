using System.Net;
using System.Net.Http.Json;
using System.Security.Cryptography;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Wayhunter.Api.Extensions;
using Wayhunter.Application.Modules.CoinsWallet.Dtos;
using Wayhunter.Domain.Modules.IdentitySocial.Entities;
using Wayhunter.Infrastructure.Persistence.DbContexts;
using Wayhunter.Infrastructure.Persistence.Models.CoinsWallet;
using Wayhunter.Infrastructure.Persistence.Models.IdentitySocial;
using Xunit;

namespace Wayhunter.IntegrationTests.Modules.IdentitySocial;

public sealed class AdminBrowserCatalogSqlFact : FactAttribute
{
    public AdminBrowserCatalogSqlFact()
    {
        if (string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable(AdminBrowserCatalogSqlTests.ConnectionVariable)))
            Skip = "Set the isolated Admin browser catalog LocalDB connection.";
    }
}

public sealed class AdminBrowserCatalogSqlTests
{
    public const string ConnectionVariable = "WAYHUNTER_ADMIN_BROWSER_TEST_SQL_CONNECTION";
    private const string Catalog = "Wayhunter_Test_AdminBrowserCatalog";
    private const string Origin = "https://admin.example.test";
    private const string CsrfHeader = "X-Wayhunter-CSRF";
    private const string Permission = "vouchers.stock.read";
    private const string StockPath = "/api/admin/coins-wallet/vouchers/stock";

    internal static void AssertDisposableConnection(SqlConnectionStringBuilder connection)
    {
        var defaultFixture = string.Equals(connection.DataSource, @"(localdb)\MSSQLLocalDB",
            StringComparison.OrdinalIgnoreCase) && connection.InitialCatalog == Catalog;
        var privateFixture = string.Equals(connection.DataSource, @"(localdb)\WayhunterADM01Private",
            StringComparison.OrdinalIgnoreCase) && connection.InitialCatalog == "Wayhunter_Test_AdminBrowserCatalog_Admin7";
        Assert.True(connection.IntegratedSecurity && (defaultFixture || privateFixture),
            "Use an approved disposable catalog on LocalDB with integrated security.");
    }

    [AdminBrowserCatalogSqlFact]
    public async Task RequiresModuleAndExactOfferGrantsAndAuditsOnlyReturnedOffers()
    {
        var connection = new SqlConnectionStringBuilder(Environment.GetEnvironmentVariable(ConnectionVariable));
        AssertDisposableConnection(connection);
        await using (var sql = new SqlConnection(connection.ConnectionString))
        {
            await sql.OpenAsync();
            await using var check = new SqlCommand("SELECT DB_NAME()", sql);
            Assert.Equal(connection.InitialCatalog, (string?)await check.ExecuteScalarAsync());
        }

        var now = DateTimeOffset.UtcNow;
        var password = Convert.ToBase64String(RandomNumberGenerator.GetBytes(24));
        var email = $"browser-{Guid.NewGuid():N}@example.test";
        var passwordHash = new PasswordHasher<object>().HashPassword(new object(), password);
        var admin = UserAccount.RegisterPending("Browser catalog test", email, passwordHash, now.AddMinutes(-2));
        admin.ActivateAfterVerifiedOtp(now.AddMinutes(-1));
        var allowed = Guid.NewGuid();
        var denied = Guid.NewGuid();
        var options = new DbContextOptionsBuilder<WayhunterSharedDbContext>().UseSqlServer(connection.ConnectionString).Options;
        await using var db = new WayhunterSharedDbContext(options);
        db.Users.Add(admin);
        db.UserRoleAssignments.Add(UserRoleAssignmentRow.CreateTrusted(admin.UserId, now.AddMinutes(-1), null));
        db.SampleVoucherOffers.AddRange(Offer(allowed, now), Offer(denied, now));
        db.Add(Grant(admin.UserId, "voucherOffer", allowed, now));
        await db.SaveChangesAsync();

        using var factory = new WebApplicationFactory<Program>().WithWebHostBuilder(builder =>
        {
            var config = new Dictionary<string, string?>
            {
                ["ConnectionStrings:WayhunterSharedDb"] = connection.ConnectionString,
                ["Identity:EnableSharedAuthentication"] = "true",
                ["Identity:AdministratorRole"] = "Admin",
                ["Authentication:Jwt:Issuer"] = "browser-sql-test",
                ["Authentication:Jwt:Audience"] = "mobile-sql-test",
                ["Authentication:Jwt:SigningSecret"] = Convert.ToBase64String(RandomNumberGenerator.GetBytes(32)),
                ["AdminBrowserAuth:Enabled"] = "true",
                ["AdminBrowserAuth:EnableCatalogReads"] = "true",
                ["AdminBrowserAuth:AllowedOrigins:0"] = Origin,
                ["CoinsWallet:EnableSqlVoucherRuntime"] = "true",
                ["CoinsWallet:VoucherProtectionKey"] = Convert.ToBase64String(RandomNumberGenerator.GetBytes(32))
            };
            foreach (var (key, value) in config)
                builder.UseSetting(key, value);
            builder.ConfigureAppConfiguration((_, settings) => settings.AddInMemoryCollection(config));
        });
        using var client = factory.CreateClient(new WebApplicationFactoryClientOptions { BaseAddress = new Uri(Origin) });
        using var bootstrap = await client.GetAsync("/api/admin/auth/session");
        Assert.Equal(HttpStatusCode.Unauthorized, bootstrap.StatusCode);
        using var login = new HttpRequestMessage(HttpMethod.Post, "/api/admin/auth/login")
        {
            Content = JsonContent.Create(new { email, password })
        };
        login.Headers.Add("Origin", Origin);
        login.Headers.Add(CsrfHeader, Assert.Single(bootstrap.Headers.GetValues(CsrfHeader)));
        using var loggedIn = await client.SendAsync(login);
        Assert.Equal(HttpStatusCode.OK, loggedIn.StatusCode);
        Assert.Empty((await loggedIn.Content.ReadFromJsonAsync<AdminBrowserSession>())!.Permissions);

        using var noModule = await client.GetAsync(StockPath);
        Assert.Equal(HttpStatusCode.Forbidden, noModule.StatusCode);
        var moduleGrant = Grant(admin.UserId, "module", Guid.Empty, now);
        db.Add(moduleGrant);
        await db.SaveChangesAsync();

        using var session = await client.GetAsync("/api/admin/auth/session");
        Assert.Equal(HttpStatusCode.OK, session.StatusCode);
        Assert.Equal([Permission], (await session.Content.ReadFromJsonAsync<AdminBrowserSession>())!.Permissions);
        using var unknown = await client.GetAsync($"{StockPath}?offerId={denied:D}");
        Assert.Equal(HttpStatusCode.NotFound, unknown.StatusCode);
        using var list = await client.GetAsync(StockPath);
        Assert.Equal(HttpStatusCode.OK, list.StatusCode);
        var page = await list.Content.ReadFromJsonAsync<AdminVoucherStockPage>();
        Assert.Equal(1, page!.TotalCount);
        Assert.Equal(allowed, Assert.Single(page.Items).OfferId);
        using var exact = await client.GetAsync($"{StockPath}?offerId={allowed:D}");
        Assert.Equal(HttpStatusCode.OK, exact.StatusCode);

        moduleGrant.RevokedAtUtc = DateTimeOffset.UtcNow;
        await db.SaveChangesAsync();
        using var revoked = await client.GetAsync(StockPath);
        Assert.Equal(HttpStatusCode.Forbidden, revoked.StatusCode);
        var audits = await db.Set<AdminBrowserVoucherStockRead>().Where(x => x.UserId == admin.UserId).ToListAsync();
        Assert.Equal(2, audits.Count);
        Assert.All(audits, x => Assert.Equal(allowed, x.OfferId));
    }

    private static SampleVoucherOfferRow Offer(Guid id, DateTimeOffset now) => new()
    {
        Id = id, OfferCode = "BROWSER-" + id.ToString("N"), CostCoins = 10000, ReferenceValueLkr = 100,
        ValidFromUtc = now.AddHours(-1), ValidUntilUtc = now.AddDays(1), IsActive = true
    };

    private static AdminBrowserReadGrant Grant(string user, string type, Guid id, DateTimeOffset now) => new()
    {
        UserId = user, Permission = Permission, ResourceType = type, ResourceId = id, GrantedAtUtc = now.AddMinutes(-1)
    };
}
