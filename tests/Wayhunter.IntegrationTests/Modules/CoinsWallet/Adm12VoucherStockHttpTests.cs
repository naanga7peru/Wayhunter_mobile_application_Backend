using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.TestHost;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Wayhunter.Api.Authorization;
using Wayhunter.Api.Controllers.Admin.CoinsWallet;
using Wayhunter.Api.Extensions;
using Wayhunter.Api.Services.IdentitySocial;
using Wayhunter.Application.Modules.CoinsWallet.Dtos;
using Wayhunter.Application.Modules.CoinsWallet.Interfaces;
using Wayhunter.Domain.Modules.IdentitySocial.Entities;
using Wayhunter.Infrastructure.Persistence.DbContexts;
using Wayhunter.Infrastructure.Persistence.Models.CoinsWallet;
using Wayhunter.Infrastructure.Persistence.Repositories.CoinsWallet;
using Xunit;

namespace Wayhunter.IntegrationTests.Modules.CoinsWallet;

public sealed class Adm12VoucherStockHttpTests
{
    private const string Route = "/api/admin/coins-wallet/vouchers/stock";

    [Theory]
    [InlineData(false, "anonymous", HttpStatusCode.Unauthorized)]
    [InlineData(false, "user", HttpStatusCode.Forbidden)]
    [InlineData(false, "admin", HttpStatusCode.ServiceUnavailable)]
    [InlineData(true, "anonymous", HttpStatusCode.Unauthorized)]
    [InlineData(true, "user", HttpStatusCode.Forbidden)]
    [InlineData(true, "admin", HttpStatusCode.OK)]
    public async Task StockRequiresTrustedAdminAndConfiguredReader(
        bool enabled, string actor, HttpStatusCode expected)
    {
        await using var app = await StartAsync(enabled);
        using var client = CreateClient(app, actor);
        using var response = await client.GetAsync(Route);
        Assert.Equal(expected, response.StatusCode);
        if (expected == HttpStatusCode.ServiceUnavailable)
        {
            var body = await response.Content.ReadAsStringAsync();
            Assert.Contains("voucher_stock_unavailable", body, StringComparison.Ordinal);
        }
    }

    [Theory]
    [InlineData("page=0")]
    [InlineData("pageSize=101")]
    [InlineData("page=2147483647&pageSize=100")]
    public async Task AdminStockRejectsInvalidPagination(string query)
    {
        await using var app = await StartAsync(true);
        using var client = CreateClient(app, "admin");
        using var response = await client.GetAsync($"{Route}?{query}");
        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
    }

    [Fact]
    public async Task StockListsZeroStockOffersAndExcludesAssignedAndExpiredItems()
    {
        await using var app = await StartAsync(true);
        var now = app.Services.GetRequiredService<TimeProvider>().GetUtcNow();
        var offerId = Guid.NewGuid();
        var emptyOfferId = Guid.NewGuid();
        await using (var scope = app.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<WayhunterSharedDbContext>();
            db.SampleVoucherOffers.AddRange(
                new SampleVoucherOfferRow { Id = offerId, OfferCode = "A", IsActive = true },
                new SampleVoucherOfferRow { Id = emptyOfferId, OfferCode = "B" });
            db.SampleVoucherInventory.AddRange(
                Item(now.AddDays(1)), Item(now.AddDays(1), Guid.NewGuid()), Item(now.AddMinutes(-1)));
            await db.SaveChangesAsync();
        }

        using var client = CreateClient(app, "admin");
        using var first = await client.GetAsync($"{Route}?pageSize=1");
        Assert.Equal(HttpStatusCode.OK, first.StatusCode);
        Assert.True(first.Headers.CacheControl?.NoStore);
        var json = await first.Content.ReadAsStringAsync();
        Assert.DoesNotContain("private-stock-evidence", json, StringComparison.Ordinal);
        Assert.DoesNotContain("fixture-code-hash", json, StringComparison.Ordinal);
        Assert.DoesNotContain("fixture-encrypted-code", json, StringComparison.Ordinal);
        var page = await first.Content.ReadFromJsonAsync<AdminVoucherStockPage>();
        Assert.NotNull(page);
        Assert.Equal(2, page.TotalCount);
        var offer = Assert.Single(page.Items);
        Assert.Equal(offerId, offer.OfferId);
        Assert.Equal(1, offer.AvailableStock);

        using var second = await client.GetAsync($"{Route}?page=2&pageSize=1");
        second.EnsureSuccessStatusCode();
        var secondPage = await second.Content.ReadFromJsonAsync<AdminVoucherStockPage>();
        Assert.NotNull(secondPage);
        var emptyOffer = Assert.Single(secondPage.Items);
        Assert.Equal(emptyOfferId, emptyOffer.OfferId);
        Assert.False(emptyOffer.IsActive);
        Assert.Equal(0, emptyOffer.AvailableStock);

        SampleVoucherInventoryRow Item(DateTimeOffset expires, Guid? assigned = null) => new()
        {
            Id = Guid.NewGuid(),
            OfferId = offerId,
            ExpiresAtUtc = expires,
            AssignedRequestId = assigned,
            SampleImageReference = "private-stock-evidence",
            CodeHash = "fixture-code-hash",
            EncryptedCodeReference = "fixture-encrypted-code",
        };
    }

    private static async Task<WebApplication> StartAsync(bool enabled)
    {
        var builder = WebApplication.CreateBuilder();
        builder.WebHost.UseTestServer();
        builder.Configuration["Authentication:Jwt:Issuer"] = "adm12-tests";
        builder.Configuration["Authentication:Jwt:Audience"] = "adm12-tests";
        builder.Configuration["Authentication:Jwt:SigningSecret"] = "adm12-test-only-signing-key-with-more-than-32-bytes";
        builder.Configuration["Identity:AdministratorRole"] = "Admin";
        builder.Services.AddControllers().AddApplicationPart(typeof(AdminVoucherStockController).Assembly);
        builder.Services.AddCoinsWalletAdministratorPolicy(builder.Configuration);
        builder.Services.AddWayhunterSessionAuthentication(builder.Configuration);
        builder.Services.AddSingleton(TimeProvider.System);
        builder.Services.AddSingleton<TestSessions>();
        builder.Services.AddSingleton<IAuthenticatedSessionReader>(sp => sp.GetRequiredService<TestSessions>());
        builder.Services.AddSingleton<ITrustedAdministratorRoleReader>(sp => sp.GetRequiredService<TestSessions>());
        builder.Services.AddScoped<TrustedAdministratorRoleResolutionService>();
        if (enabled)
        {
            var database = Guid.NewGuid().ToString("N");
            builder.Services.AddDbContext<WayhunterSharedDbContext>(options => options.UseInMemoryDatabase(database));
            builder.Services.AddScoped<IAdminVoucherStockReader, SqlAdminVoucherStockReader>();
        }

        var app = builder.Build();
        app.UseAuthentication();
        app.UseAuthorization();
        app.MapControllers();
        await app.StartAsync();
        return app;
    }

    private static HttpClient CreateClient(WebApplication app, string actor)
    {
        var client = app.GetTestClient();
        if (actor == "anonymous")
            return client;

        var accounts = app.Services.GetRequiredService<TestSessions>();
        var (account, session) = actor == "admin" ? accounts.Admin : accounts.User;
        var token = app.Services.GetRequiredService<SignedSessionTokenService>()
            .Issue(account, session, DateTimeOffset.UtcNow);
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", token);
        return client;
    }

    private sealed class TestSessions : IAuthenticatedSessionReader, ITrustedAdministratorRoleReader
    {
        public (UserAccount Account, IdentitySession Session) Admin { get; } = Create("admin");
        public (UserAccount Account, IdentitySession Session) User { get; } = Create("user");

        private static (UserAccount, IdentitySession) Create(string role)
        {
            var now = DateTimeOffset.UtcNow;
            var account = UserAccount.RegisterPending(
                role, $"{role}@adm12.example.test", "test-only-hash", now.AddMinutes(-10));
            account.ActivateAfterVerifiedOtp(now.AddMinutes(-5));
            return (account, IdentitySession.Create(account.UserId, now.AddMinutes(-1), now.AddHours(1)));
        }

        public Task<UserAccount?> FindAccountAsync(string userId, CancellationToken cancellationToken = default) =>
            Task.FromResult(new[] { Admin.Account, User.Account }.SingleOrDefault(account => account.UserId == userId));

        public Task<IdentitySession?> FindSessionAsync(string sessionId, CancellationToken cancellationToken = default) =>
            Task.FromResult(new[] { Admin.Session, User.Session }.SingleOrDefault(session => session.SessionId == sessionId));

        public Task<AdministratorRoleAssignment?> FindAssignmentAsync(
            string userId, CancellationToken cancellationToken = default) =>
            Task.FromResult<AdministratorRoleAssignment?>(userId == Admin.Account.UserId
                ? new(userId, "Admin", AdministratorRoleAssignmentStatus.Active)
                : null);
    }
}
