using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.Metadata;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Primitives;
using Wayhunter.Api.Authorization;
using Wayhunter.Api.Services.IdentitySocial;
using Wayhunter.Infrastructure.Persistence.DbContexts;
using Wayhunter.Infrastructure.Persistence.Models.IdentitySocial;
using Xunit;

namespace Wayhunter.UnitTests.Modules.IdentitySocial;

public sealed class AdminDashboardRegistrationTests
{
    private const string Instance = "WayhunterADM01Private";
    private const string Target = @"Server=(localdb)\WayhunterADM01Private;Database=Wayhunter_Test_AdminBrowserCatalog_Admin7;Integrated Security=true;TrustServerCertificate=true";
    private static readonly DateTimeOffset Now = new(2026, 11, 30, 12, 0, 0, TimeSpan.Zero);

    [Fact]
    public void PermitsOnlyExplicitPrivateFixture()
    {
        Assert.True(AdminBrowserCatalog.IsAllowedRegistrationDatabase(Target, Instance));
        Assert.False(AdminBrowserCatalog.IsAllowedRegistrationDatabase(Target, null));
        Assert.False(AdminBrowserCatalog.IsAllowedRegistrationDatabase(Target, "MSSQLLocalDB"));
        Assert.False(AdminBrowserCatalog.IsAllowedRegistrationDatabase(
            Target.Replace(@"(localdb)\WayhunterADM01Private", "tcp:sql.example.test"), Instance));
        Assert.False(AdminBrowserCatalog.IsAllowedRegistrationDatabase(
            Target.Replace("Wayhunter_Test_AdminBrowserCatalog_Admin7", "Wayhunter_Test_Other"), Instance));
        Assert.False(AdminBrowserCatalog.IsAllowedRegistrationDatabase(Target + ";AttachDbFilename=C:\\other.mdf", Instance));
        Assert.False(AdminBrowserCatalog.IsAllowedRegistrationDatabase(Target + ";Failover Partner=sql.example.test", Instance));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task MissingOrRevokedExactGrantIsForbidden(bool revoked)
    {
        var options = new DbContextOptionsBuilder<WayhunterSharedDbContext>()
            .UseInMemoryDatabase(Guid.NewGuid().ToString()).Options;
        await using var db = new WayhunterSharedDbContext(options);
        var actor = Guid.NewGuid().ToString("D");
        if (revoked)
        {
            db.Add(new AdminBrowserReadGrant
            {
                UserId = actor, Permission = "users.directory.read", ResourceType = "user",
                ResourceId = Guid.NewGuid(), GrantedAtUtc = Now.AddDays(-3), RevokedAtUtc = Now.AddDays(-1)
            });
            await db.SaveChangesAsync();
        }

        var http = new DefaultHttpContext();
        http.Request.QueryString = new QueryString("?days=7");
        var result = await new AdminBrowserCatalog(db, new ConfigurationBuilder().Build())
            .ReadAsync(http, AdminBrowserRead.DashboardRegistrations, actor, Now, default);
        Assert.Equal(StatusCodes.Status403Forbidden, Assert.IsAssignableFrom<IStatusCodeHttpResult>(result).StatusCode);
    }

    [Theory]
    [InlineData(null, 0)]
    [InlineData("07", 0)]
    [InlineData("14", 0)]
    [InlineData("7", 7)]
    [InlineData("30", 30)]
    [InlineData("90", 90)]
    public void ValidatesExactSupportedRanges(string? value, int expected)
    {
        Assert.Equal(expected > 0, AdminBrowserCatalog.TryRegistrationDays(new StringValues(value), out var days));
        Assert.Equal(expected, days);
        Assert.False(AdminBrowserCatalog.TryRegistrationDays(new StringValues(new[] { "7", "30" }), out _));
    }

    [Fact]
    public void EmptySqlAggregateReturnsEveryDateWithZero()
    {
        var actual = AdminBrowserCatalog.CreateRegistrationSeries(Now.AddHours(-12), 7, new Dictionary<int, int>());
        Assert.Equal(Enumerable.Range(0, 7).Select(day => DateOnly.FromDateTime(Now.UtcDateTime.AddDays(day))),
            actual.Points.Select(point => point.DateUtc));
        Assert.All(actual.Points, point => Assert.Equal(0, point.Count));
    }
}
