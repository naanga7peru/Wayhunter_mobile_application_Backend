using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Wayhunter.Api.Services.IdentitySocial;
using Wayhunter.Application.Modules.CoinsWallet.Dtos;
using Wayhunter.Domain.Modules.IdentitySocial.Entities;
using Wayhunter.Infrastructure.Persistence.DbContexts;
using Wayhunter.Infrastructure.Persistence.Models.IdentitySocial;
using Xunit;

namespace Wayhunter.IntegrationTests.Modules.CoinsWallet;

public sealed class Adm12MerchantSqlHttpFactAttribute : FactAttribute
{
    public Adm12MerchantSqlHttpFactAttribute()
    {
        if (string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("WAYHUNTER_ADM12_TEST_SQL_CONNECTION")))
            Skip = "Set WAYHUNTER_ADM12_TEST_SQL_CONNECTION to the existing disposable ADM-12 LocalDB catalog.";
    }
}

public sealed class Adm12MerchantSqlHttpE2ETests
{
    // This catalog must already exist and have the reviewed migration applied by a separate, authorized step.
    public const string DisposableCatalog = "Wayhunter_Test_ADM12_8b2c7a1d4f9e40b6a3c5d2e7f1a90463";
    private const string SigningSecret = "test-only-32-byte-or-longer-jwt-signing-key-123";
    private const string Issuer = "wayhunter-adm12-sql-test";
    private const string Audience = "wayhunter-mobile-test";
    private const string ProtectorKey = "MDEyMzQ1Njc4OWFiY2RlZjAxMjM0NTY3ODlhYmNkZWY=";
    private const string Merchants = "/api/admin/coins-wallet/merchants";
    private const string MobileOffers = "/api/mobile/coins-wallet/vouchers/offers";

    [Adm12MerchantSqlHttpFact]
    public async Task RealAdminManagesVerifiedMerchantAndTestStock_WhileMobileSeesOnlyPublishedOffer()
    {
        var connection = GetConnectionString();
        // Open the named catalog and validate its actual identity before any fixture write.
        await using (var sql = new SqlConnection(connection))
        {
            await sql.OpenAsync();
            await using var check = new SqlCommand("SELECT DB_NAME()", sql);
            Assert.Equal(DisposableCatalog, (string?)await check.ExecuteScalarAsync());
        }

        var now = DateTimeOffset.UtcNow;
        var admin = CreateVerifiedUser("ADM12 SQL admin", now);
        var mobile = CreateVerifiedUser("ADM12 SQL mobile", now);
        var adminSession = IdentitySession.Create(admin.UserId, now.AddMinutes(-1), now.AddHours(1));
        var mobileSession = IdentitySession.Create(mobile.UserId, now.AddMinutes(-1), now.AddHours(1));
        var options = new DbContextOptionsBuilder<WayhunterSharedDbContext>().UseSqlServer(connection).Options;
        await using (var db = new WayhunterSharedDbContext(options))
        {
            db.Users.AddRange(admin, mobile);
            db.IdentitySessions.AddRange(adminSession, mobileSession);
            db.UserRoleAssignments.Add(UserRoleAssignmentRow.CreateTrusted(admin.UserId, now, null));
            await db.SaveChangesAsync();
        }

        // Match the real-identity WebApplicationFactory setup used by M6SqlVoucherHttpE2ETests.
        using var factory = new WebApplicationFactory<Program>().WithWebHostBuilder(builder =>
        {
            builder.UseSetting("ConnectionStrings:WayhunterSharedDb", connection);
            builder.UseSetting("Identity:EnableSharedAuthentication", "true");
            builder.UseSetting("Identity:AdministratorRole", "Admin");
            builder.UseSetting("Authentication:Jwt:Issuer", Issuer);
            builder.UseSetting("Authentication:Jwt:Audience", Audience);
            builder.UseSetting("Authentication:Jwt:SigningSecret", SigningSecret);
            builder.UseSetting("CoinsWallet:VoucherProtectionKey", ProtectorKey);
            builder.UseSetting("CoinsWallet:EnableSqlVoucherRuntime", "true");
            builder.UseSetting("CoinsWallet:EnableAdminMerchantManagement", "true");
            builder.ConfigureAppConfiguration((_, config) => config.AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["ConnectionStrings:WayhunterSharedDb"] = connection,
                ["Identity:EnableSharedAuthentication"] = "true",
                ["Identity:AdministratorRole"] = "Admin",
                ["Authentication:Jwt:Issuer"] = Issuer,
                ["Authentication:Jwt:Audience"] = Audience,
                ["Authentication:Jwt:SigningSecret"] = SigningSecret,
                ["CoinsWallet:VoucherProtectionKey"] = ProtectorKey,
                ["CoinsWallet:EnableSqlVoucherRuntime"] = "true",
                ["CoinsWallet:EnableAdminMerchantManagement"] = "true"
            }));
        });

        using var adminClient = factory.CreateClient();
        using var mobileClient = factory.CreateClient();
        using var anonymousClient = factory.CreateClient();
        adminClient.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", IssueToken(factory, admin, adminSession, now));
        mobileClient.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", IssueToken(factory, mobile, mobileSession, now));

        var merchantName = $"ADM12 SQL supplier {Guid.NewGuid():N}";
        using var anonymousWrite = await anonymousClient.PostAsJsonAsync(Merchants, new SaveAdminMerchantRequest(merchantName));
        Assert.Equal(HttpStatusCode.Unauthorized, anonymousWrite.StatusCode);
        using var mobileWrite = await mobileClient.PostAsJsonAsync(Merchants, new SaveAdminMerchantRequest(merchantName));
        Assert.Equal(HttpStatusCode.Forbidden, mobileWrite.StatusCode);

        using var create = await adminClient.PostAsJsonAsync(Merchants, new SaveAdminMerchantRequest(merchantName));
        Assert.Equal(HttpStatusCode.Created, create.StatusCode);
        var merchant = Assert.IsType<AdminMerchantDto>(await create.Content.ReadFromJsonAsync<AdminMerchantDto>());
        Assert.Null(merchant.VerifiedAtUtc);
        var merchantPath = $"{Merchants}/{merchant.MerchantId:D}";
        var offerCode = $"ADM12-SQL-{Guid.NewGuid():N}";
        var draft = new CreateMerchantVoucherOfferRequest(offerCode, now.AddMinutes(-1), now.AddDays(7));
        using var unverifiedMerchant = await adminClient.PostAsJsonAsync($"{merchantPath}/offers", draft);
        Assert.Equal(HttpStatusCode.Conflict, unverifiedMerchant.StatusCode);

        using var edit = await adminClient.PutAsJsonAsync(merchantPath, new SaveAdminMerchantRequest(merchantName + " verified"));
        Assert.Equal(HttpStatusCode.OK, edit.StatusCode);
        using var verifyMerchant = await adminClient.PostAsJsonAsync($"{merchantPath}/verify",
            new VerifyAdminMerchantRecordRequest("Test-only manual supplier check"));
        Assert.Equal(HttpStatusCode.OK, verifyMerchant.StatusCode);
        var verifiedMerchant = await verifyMerchant.Content.ReadFromJsonAsync<AdminMerchantDto>();
        Assert.Equal(admin.UserId, verifiedMerchant?.VerifiedByAdminUserId);

        using var createOffer = await adminClient.PostAsJsonAsync($"{merchantPath}/offers", draft);
        Assert.Equal(HttpStatusCode.Created, createOffer.StatusCode);
        var offer = Assert.IsType<AdminMerchantOfferDto>(await createOffer.Content.ReadFromJsonAsync<AdminMerchantOfferDto>());
        Assert.False(offer.IsActive);
        using var duplicate = await adminClient.PostAsJsonAsync($"{merchantPath}/offers", draft);
        Assert.Equal(HttpStatusCode.Conflict, duplicate.StatusCode);
        var verifyPath = $"{merchantPath}/offers/{offer.OfferId:D}/verify";
        var review = new VerifyAdminMerchantRecordRequest("Test-only manual stock check");
        using var noStock = await adminClient.PostAsJsonAsync(verifyPath, review);
        Assert.Equal(HttpStatusCode.Conflict, noStock.StatusCode);
        using var wrongMerchant = await adminClient.PostAsJsonAsync($"{Merchants}/{Guid.NewGuid():D}/offers/{offer.OfferId:D}/verify", review);
        Assert.Equal(HttpStatusCode.NotFound, wrongMerchant.StatusCode);
        var beforePublication = await mobileClient.GetFromJsonAsync<SampleVoucherOfferResponse[]>(MobileOffers);
        Assert.DoesNotContain(beforePublication!, x => x.OfferId == offer.OfferId);

        var stockId = Guid.NewGuid();
        var testCode = $"ADM12-TEST-ONLY-{stockId:N}";
        var privateImage = $"private/adm12-test-only/{stockId:N}";
        using var stock = await adminClient.PostAsJsonAsync("/api/admin/coins-wallet/vouchers/inventory",
            new AddSampleVoucherInventoryRequest(stockId, offer.OfferId, testCode, privateImage, now.AddDays(3)));
        Assert.Equal(HttpStatusCode.OK, stock.StatusCode);
        using var verifyOffer = await adminClient.PostAsJsonAsync(verifyPath, review);
        Assert.Equal(HttpStatusCode.OK, verifyOffer.StatusCode);
        var published = Assert.IsType<AdminMerchantOfferDto>(await verifyOffer.Content.ReadFromJsonAsync<AdminMerchantOfferDto>());
        Assert.True(published.IsActive);
        Assert.Equal(admin.UserId, published.VerifiedByAdminUserId);
        Assert.Equal(1, published.AvailableStock);
        using var replay = await adminClient.PostAsJsonAsync(verifyPath, new VerifyAdminMerchantRecordRequest("Retry"));
        Assert.Equal(HttpStatusCode.OK, replay.StatusCode);
        Assert.Equal(published, await replay.Content.ReadFromJsonAsync<AdminMerchantOfferDto>());

        using var list = await adminClient.GetAsync($"{merchantPath}/offers");
        Assert.Equal(HttpStatusCode.OK, list.StatusCode);
        Assert.True(list.Headers.CacheControl?.NoStore);
        var listJson = await list.Content.ReadAsStringAsync();
        Assert.DoesNotContain(testCode, listJson, StringComparison.Ordinal);
        Assert.DoesNotContain(privateImage, listJson, StringComparison.Ordinal);
        var page = await list.Content.ReadFromJsonAsync<AdminMerchantPage<AdminMerchantOfferDto>>();
        Assert.Contains(page!.Items, x => x.OfferId == offer.OfferId && x.AvailableStock == 1);
        var mobileOffers = await mobileClient.GetFromJsonAsync<SampleVoucherOfferResponse[]>(MobileOffers);
        Assert.Contains(mobileOffers!, x => x.OfferId == offer.OfferId && x.AvailableStock == 1);

        await using var verifyDb = new WayhunterSharedDbContext(options);
        var merchantRow = await verifyDb.AdminMerchants.SingleAsync(x => x.Id == merchant.MerchantId);
        var offerRow = await verifyDb.AdminMerchantVoucherOffers.SingleAsync(x => x.OfferId == offer.OfferId);
        Assert.NotEmpty(merchantRow.RowVersion);
        Assert.NotEmpty(offerRow.RowVersion);
        Assert.Equal(merchant.MerchantId, offerRow.MerchantId);
        Assert.Equal(1, await verifyDb.SampleVoucherInventory.CountAsync(x => x.Id == stockId && x.OfferId == offer.OfferId));
    }

    private static UserAccount CreateVerifiedUser(string name, DateTimeOffset now)
    {
        var user = UserAccount.RegisterPending(name, $"adm12-{Guid.NewGuid():N}@example.invalid", "test-only-password-hash", now.AddMinutes(-2));
        user.ActivateAfterVerifiedOtp(now.AddMinutes(-1));
        return user;
    }

    private static string IssueToken(WebApplicationFactory<Program> factory, UserAccount user, IdentitySession session, DateTimeOffset now) =>
        factory.Services.GetRequiredService<SignedSessionTokenService>().Issue(user, session, now);

    private static string GetConnectionString()
    {
        var value = Environment.GetEnvironmentVariable("WAYHUNTER_ADM12_TEST_SQL_CONNECTION");
        if (string.IsNullOrWhiteSpace(value)) throw new InvalidOperationException("The ADM-12 SQL test connection is missing.");
        var builder = new SqlConnectionStringBuilder(value);
        if (!string.Equals(builder.DataSource, @"(localdb)\MSSQLLocalDB", StringComparison.OrdinalIgnoreCase) ||
            !string.Equals(builder.InitialCatalog, DisposableCatalog, StringComparison.Ordinal) ||
            !builder.IntegratedSecurity || !string.IsNullOrEmpty(builder.AttachDBFilename))
            throw new InvalidOperationException($"Only the existing disposable LocalDB catalog {DisposableCatalog} is allowed.");
        return builder.ConnectionString;
    }
}
