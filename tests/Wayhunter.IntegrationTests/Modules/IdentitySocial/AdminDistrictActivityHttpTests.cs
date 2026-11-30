using System.Net;
using System.Security.Cryptography;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.Configuration;
using Xunit;

namespace Wayhunter.IntegrationTests.Modules.IdentitySocial;

public sealed class AdminDistrictActivityHttpTests
{
    private const string Origin = "https://admin.example.test";
    private const string Route = "/api/admin/dashboard/trip-activity-by-district";

    [Theory]
    [InlineData(false, Origin, HttpStatusCode.Unauthorized)]
    [InlineData(true, "https://other.example.test", HttpStatusCode.Forbidden)]
    [InlineData(true, Origin, HttpStatusCode.ServiceUnavailable)]
    public async Task DistrictRouteRejectsMissingSessionWrongOriginAndWrongCatalog(
        bool sendCookie, string origin, HttpStatusCode expectedStatus)
    {
        using var factory = new WebApplicationFactory<Program>().WithWebHostBuilder(builder =>
        {
            builder.UseEnvironment("Development");
            var settings = new Dictionary<string, string?>
            {
                ["ConnectionStrings:WayhunterSharedDb"] =
                    @"Server=(localdb)\WayhunterADM01Private;Database=WrongCatalog;Integrated Security=true",
                ["Identity:EnableSharedAuthentication"] = "true",
                ["Authentication:Jwt:Issuer"] = "district-test",
                ["Authentication:Jwt:Audience"] = "district-test",
                ["Authentication:Jwt:SigningSecret"] = Convert.ToBase64String(RandomNumberGenerator.GetBytes(32)),
                ["AdminBrowserAuth:Enabled"] = "true",
                ["AdminBrowserAuth:EnableCatalogReads"] = "true",
                ["AdminBrowserAuth:AllowedOrigins:0"] = Origin,
                ["AdminBrowserAuth:DashboardAnalyticsLocalDbInstance"] = "WayhunterADM01Private"
            };
            foreach (var (key, value) in settings)
                builder.UseSetting(key, value);
            builder.ConfigureAppConfiguration((_, config) => config.AddInMemoryCollection(settings));
        });
        using var client = factory.CreateClient(new WebApplicationFactoryClientOptions { BaseAddress = new Uri(Origin) });
        using var request = new HttpRequestMessage(HttpMethod.Get, Route);
        request.Headers.Add("Origin", origin);
        if (sendCookie)
            request.Headers.Add("Cookie", "__Host-wayhunter-admin=test");

        using var response = await client.SendAsync(request);
        Assert.Equal(expectedStatus, response.StatusCode);
        if (sendCookie)
            Assert.True(response.Headers.CacheControl?.NoStore);
    }
}
