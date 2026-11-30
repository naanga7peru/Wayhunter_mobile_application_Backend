using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Wayhunter.Api.Authorization;
using Wayhunter.Api.Services.IdentitySocial;
using Wayhunter.Infrastructure.Persistence.DbContexts;
using Wayhunter.Infrastructure.Persistence.Models.IdentitySocial;
using Xunit;

namespace Wayhunter.UnitTests.Modules.IdentitySocial;

public sealed class AdminDistrictActivityTests
{
    [Theory]
    [InlineData("active", "", 503)]
    [InlineData("active", "?window=current-30d", 400)]
    [InlineData("active", "?actorId=other", 400)]
    [InlineData("missing", "", 403)]
    [InlineData("revoked", "", 403)]
    [InlineData("expired", "", 403)]
    [InlineData("future", "", 403)]
    [InlineData("other-actor", "", 403)]
    [InlineData("module", "", 403)]
    [InlineData("empty-resource", "", 403)]
    public async Task DistrictScaffoldRechecksExactGrantsAndNeverReturnsCounts(
        string grantState, string query, int expectedStatus)
    {
        var now = new DateTimeOffset(2026, 11, 30, 12, 0, 0, TimeSpan.Zero);
        var actor = Guid.NewGuid().ToString("D");
        await using var db = new WayhunterSharedDbContext(
            new DbContextOptionsBuilder<WayhunterSharedDbContext>()
                .UseInMemoryDatabase(Guid.NewGuid().ToString()).Options);
        db.Add(new AdminBrowserReadGrant
        {
            UserId = actor, Permission = AdminBrowserCatalog.DashboardOverview,
            ResourceType = "module", ResourceId = Guid.Empty, GrantedAtUtc = now.AddMinutes(-1)
        });
        if (grantState != "missing")
        {
            db.Add(new AdminBrowserReadGrant
            {
                UserId = grantState == "other-actor" ? Guid.NewGuid().ToString("D") : actor,
                Permission = "trips.directory.read",
                ResourceType = grantState == "module" ? "module" : "trip",
                ResourceId = grantState == "empty-resource" ? Guid.Empty : Guid.NewGuid(),
                GrantedAtUtc = grantState == "future" ? now.AddMinutes(1) : now.AddMinutes(-1),
                ExpiresAtUtc = grantState == "expired" ? now : null,
                RevokedAtUtc = grantState == "revoked" ? now : null
            });
        }
        await db.SaveChangesAsync();

        var catalog = new AdminBrowserCatalog(db, new ConfigurationBuilder().Build());
        var http = new DefaultHttpContext();
        http.Request.QueryString = new QueryString(query);

        for (var attempt = 0; attempt < 2; attempt++)
        {
            var result = await catalog.ReadAsync(
                http, AdminBrowserRead.DashboardTripActivityByDistrict, actor, now, CancellationToken.None);
            Assert.Equal(expectedStatus, Assert.IsAssignableFrom<IStatusCodeHttpResult>(result).StatusCode);
            if (expectedStatus == 503)
            {
                var problem = Assert.IsType<Microsoft.AspNetCore.Mvc.ProblemDetails>(
                    Assert.IsAssignableFrom<IValueHttpResult>(result).Value);
                Assert.Equal("DISTRICT_ANALYTICS_UNAVAILABLE", problem.Extensions["code"]);
                Assert.Single(problem.Extensions);
            }
        }
    }
}
