using System;
using System.Net;
using System.Threading.Tasks;
using Microsoft.AspNetCore.TestHost;
using Xunit;

namespace Wayhunter.IntegrationTests.Modules.IdentitySocial;

public sealed class AdminDashboardOverviewGateTests
{
    [Fact]
    public async Task DashboardOverviewUnavailableUntilExplicitlyEnabled()
    {
        var fixture = await AdminBrowserFixture.StartAsync();
        await using var app = fixture.App;
        using var client = app.GetTestClient();
        client.BaseAddress = new Uri(AdminBrowserAuthenticationTests.Origin);

        using var response = await client.GetAsync("/api/admin/dashboard/overview");

        Assert.Equal(HttpStatusCode.ServiceUnavailable, response.StatusCode);
        Assert.True(response.Headers.CacheControl?.NoStore);
    }

    [Fact]
    public async Task DashboardOverviewRejectsWrongHttpsOriginBeforeSqlAccess()
    {
        var fixture = await AdminBrowserFixture.StartAsync();
        await using var app = fixture.App;
        using var client = app.GetTestClient();
        client.BaseAddress = new Uri("https://wrong-host.example.test");

        using var response = await client.GetAsync("/api/admin/dashboard/overview");

        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
    }
}