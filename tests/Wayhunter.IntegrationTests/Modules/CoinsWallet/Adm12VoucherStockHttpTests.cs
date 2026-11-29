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
using Wayhunter.Application.Modules.CoinsWallet.Commands;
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
    private const string Merchants = "/api/admin/coins-wallet/merchants";
    private const string MobileOffers = "/api/mobile/coins-wallet/vouchers/offers";

    [Theory]
    [InlineData(false, "admin", HttpStatusCode.ServiceUnavailable)]
    [InlineData(true, "anonymous", HttpStatusCode.Unauthorized)]
    [InlineData(true, "user", HttpStatusCode.Forbidden)]
    public async Task MerchantWritesRequireAdminAndConfiguredSql(bool enabled, string actor, HttpStatusCode expected)
    {
        await using var app = await StartAsync(enabled);
        using var client = CreateClient(app, actor);
        using var response = await client.PostAsJsonAsync(Merchants, new SaveAdminMerchantRequest("Supplier"));
        Assert.Equal(expected, response.StatusCode);
    }

    [Fact]
    public async Task AdminVerifiesSupplierAndPurchasesStockManuallyBeforePublishingOffer()
    {
        await using var app = await StartAsync(true);
        using var admin = CreateClient(app, "admin");
        using var user = CreateClient(app, "user");
        var now = DateTimeOffset.UtcNow;
        var actor = app.Services.GetRequiredService<TestSessions>().Admin.Account.UserId;

        using var created = await admin.PostAsJsonAsync(Merchants, new SaveAdminMerchantRequest("Supplier"));
        Assert.Equal(HttpStatusCode.Created, created.StatusCode);
        var merchant = Assert.IsType<AdminMerchantDto>(await created.Content.ReadFromJsonAsync<AdminMerchantDto>());
        Assert.Null(merchant.VerifiedAtUtc);
        var merchantPath = $"{Merchants}/{merchant.MerchantId}";
        var offered = new CreateMerchantVoucherOfferRequest("TEST-OFFER", now.AddDays(-1), now.AddDays(7));

        using var beforeVerification = await admin.PostAsJsonAsync($"{merchantPath}/offers", offered);
        Assert.Equal(HttpStatusCode.Conflict, beforeVerification.StatusCode);
        using var edit = await admin.PutAsJsonAsync(merchantPath, new SaveAdminMerchantRequest("Verified supplier label"));
        Assert.Equal(HttpStatusCode.OK, edit.StatusCode);
        using var verified = await admin.PostAsJsonAsync($"{merchantPath}/verify",
            new VerifyAdminMerchantRecordRequest("Supplier and purchase details checked manually."));
        Assert.Equal(HttpStatusCode.OK, verified.StatusCode);
        var supplier = await verified.Content.ReadFromJsonAsync<AdminMerchantDto>();
        Assert.Equal("Verified supplier label", supplier?.Name);
        Assert.Equal(actor, supplier?.VerifiedByAdminUserId);
        Assert.NotNull(supplier?.VerifiedAtUtc);

        using var offerResponse = await admin.PostAsJsonAsync($"{merchantPath}/offers", offered);
        Assert.Equal(HttpStatusCode.Created, offerResponse.StatusCode);
        var offer = Assert.IsType<AdminMerchantOfferDto>(await offerResponse.Content.ReadFromJsonAsync<AdminMerchantOfferDto>());
        Assert.False(offer.IsActive);
        using var duplicate = await admin.PostAsJsonAsync($"{merchantPath}/offers", offered);
        Assert.Equal(HttpStatusCode.Conflict, duplicate.StatusCode);

        var offerVerify = $"{merchantPath}/offers/{offer.OfferId}/verify";
        var review = new VerifyAdminMerchantRecordRequest("Manual voucher stock checked.");
        using var emptyStock = await admin.PostAsJsonAsync(offerVerify, review);
        Assert.Equal(HttpStatusCode.Conflict, emptyStock.StatusCode);
        using var wrongMerchant = await admin.PostAsJsonAsync($"{Merchants}/{Guid.NewGuid()}/offers/{offer.OfferId}/verify", review);
        Assert.Equal(HttpStatusCode.NotFound, wrongMerchant.StatusCode);

        using var addInventory = await admin.PostAsJsonAsync("/api/admin/coins-wallet/vouchers/inventory",
            new AddSampleVoucherInventoryRequest(Guid.NewGuid(), offer.OfferId,
                "TEST-ADM12-MANUAL-CODE", "private/test-manual-voucher", now.AddDays(3)));
        Assert.Equal(HttpStatusCode.OK, addInventory.StatusCode);
        var mobileDrafts = await user.GetFromJsonAsync<SampleVoucherOfferResponse[]>(MobileOffers);
        Assert.Empty(mobileDrafts!);

        using var publish = await admin.PostAsJsonAsync(offerVerify, review);
        Assert.Equal(HttpStatusCode.OK, publish.StatusCode);
        var published = Assert.IsType<AdminMerchantOfferDto>(await publish.Content.ReadFromJsonAsync<AdminMerchantOfferDto>());
        Assert.True(published.IsActive);
        Assert.Equal(actor, published.VerifiedByAdminUserId);
        Assert.NotNull(published.VerifiedAtUtc);
        Assert.Equal(review.Reason, published.VerificationReason);
        Assert.Equal(1, published.AvailableStock);

        using var retried = await admin.PostAsJsonAsync(offerVerify, new VerifyAdminMerchantRecordRequest("Retry"));
        var replay = await retried.Content.ReadFromJsonAsync<AdminMerchantOfferDto>();
        Assert.Equal(published, replay);
        var mobilePublished = Assert.Single((await user.GetFromJsonAsync<SampleVoucherOfferResponse[]>(MobileOffers))!);
        Assert.Equal(offer.OfferId, mobilePublished.OfferId);
        Assert.Equal(1, mobilePublished.AvailableStock);
        using var list = await admin.GetAsync($"{merchantPath}/offers");
        Assert.True(list.Headers.CacheControl?.NoStore);
        var json = await list.Content.ReadAsStringAsync();
        Assert.DoesNotContain("TEST-ADM12-MANUAL-CODE", json, StringComparison.Ordinal);
        Assert.DoesNotContain("private/test-manual-voucher", json, StringComparison.Ordinal);
        var page = await list.Content.ReadFromJsonAsync<AdminMerchantPage<AdminMerchantOfferDto>>();
        Assert.NotNull(page);
        Assert.Equal(published, Assert.Single(page.Items));
    }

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
            builder.Services.AddScoped<IAdminMerchantStore, SqlAdminMerchantStore>();
            builder.Services.AddSingleton<IVoucherSecretProtector>(
                new AesVoucherSecretProtector("MDEyMzQ1Njc4OWFiY2RlZjAxMjM0NTY3ODlhYmNkZWY="));
            builder.Services.AddScoped<ISampleVoucherAdminStore, SqlSampleVoucherAdminStore>();
            builder.Services.AddScoped<ISampleVoucherRequestStore, SqlSampleVoucherRequestStore>();
            builder.Services.AddScoped<SampleVoucherRequestService>();
            builder.Services.AddScoped(sp => new SampleVoucherAdminService(
                sp.GetRequiredService<ISampleVoucherAdminStore>(), sp.GetRequiredService<TimeProvider>(), "adm12-test"));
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
