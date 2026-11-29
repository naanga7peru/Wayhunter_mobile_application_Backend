using System;
using System.Collections.Generic;
using System.Net;
using System.Security.Cryptography;
using System.Threading.Tasks;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Data.SqlClient;
using Microsoft.Extensions.Configuration;
using Xunit;

namespace Wayhunter.IntegrationTests.Modules.IdentitySocial;

public sealed class AdminDashboardOverviewSqlFailureTests
{
    [AdminDashboardSqlFact]
    public async Task UnavailableSqlCatalogReturns503WithoutExposingData()
    {
        var original = new SqlConnectionStringBuilder(
            Environment.GetEnvironmentVariable(
                AdminDashboardOverviewSqlTests.ConnectionVariable));

        Assert.True(string.Equals(
            original.DataSource,
            @"(localdb)\WayhunterADM01Private",
            StringComparison.OrdinalIgnoreCase));

        Assert.Equal(
            "Wayhunter_AdminDashboardTests",
            original.InitialCatalog);

        Assert.True(original.IntegratedSecurity);
        Assert.True(string.IsNullOrWhiteSpace(original.AttachDBFilename));

        // Deliberately nonexistent catalog. No database is modified.
        var missing = new SqlConnectionStringBuilder(original.ConnectionString)
        {
            InitialCatalog = "Wayhunter_DashboardMissing_" + Guid.NewGuid().ToString("N"),
            ConnectTimeout = 2
        };

        const string origin = "https://admin.example.test";

        using var factory = new WebApplicationFactory<Program>()
            .WithWebHostBuilder(builder =>
            {
                var settings = new Dictionary<string, string?>
                {
                    ["ConnectionStrings:WayhunterSharedDb"] = missing.ConnectionString,
                    ["Identity:EnableSharedAuthentication"] = "true",
                    ["Authentication:Jwt:Issuer"] = "dashboard-outage-test",
                    ["Authentication:Jwt:Audience"] = "dashboard-test",
                    ["Authentication:Jwt:SigningSecret"] =
                        Convert.ToBase64String(RandomNumberGenerator.GetBytes(32)),
                    ["AdminBrowserAuth:Enabled"] = "true",
                    ["AdminBrowserAuth:EnableCatalogReads"] = "true",
                    ["AdminBrowserAuth:EnableDashboardOverview"] = "true",
                    ["AdminBrowserAuth:AllowedOrigins:0"] = origin,
                    ["CoinsWallet:EnableRewardOutboxWorker"] = "false",
                    ["TripSafety:EnableHazardExpiryWorker"] = "false"
                };

                foreach (var pair in settings)
                    builder.UseSetting(pair.Key, pair.Value);

                builder.ConfigureAppConfiguration((_, config) =>
                    config.AddInMemoryCollection(settings));
            });

        using var client = factory.CreateClient(
            new WebApplicationFactoryClientOptions
            {
                BaseAddress = new Uri(origin),
                AllowAutoRedirect = false
            });

        using var response = await client.GetAsync(
            "/api/admin/dashboard/overview");

        Assert.Equal(HttpStatusCode.ServiceUnavailable, response.StatusCode);
        Assert.True(response.Headers.CacheControl?.NoStore);

        var body = await response.Content.ReadAsStringAsync();

        Assert.DoesNotContain("activeVerifiedAccounts", body);
        Assert.DoesNotContain("activeTrips", body);
    }
}
