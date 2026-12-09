using System.Security.Claims;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Wayhunter.Api.Authorization;
using Wayhunter.Api.Controllers.Admin.Games;
using Wayhunter.Infrastructure.Persistence.DbContexts;
using Xunit;

namespace Wayhunter.UnitTests.Modules.Games;

public sealed class GameInventoryControllerTests
{
    [Fact]
    public async Task UnauthenticatedAndUnscopedRequestsFailClosed()
    {
        await using var db = new WayhunterSharedDbContext(
            new DbContextOptionsBuilder<WayhunterSharedDbContext>()
                .UseInMemoryDatabase(Guid.NewGuid().ToString("N")).Options);
        var controller = new GameInventoryController(db, TimeProvider.System)
        {
            ControllerContext = new ControllerContext { HttpContext = new DefaultHttpContext() }
        };

        Assert.IsType<ForbidResult>(await controller.List(ct: default));
        Assert.IsType<ForbidResult>(await controller.Detail(Guid.NewGuid(), default));

        controller.HttpContext.User = new ClaimsPrincipal(new ClaimsIdentity(
            [new Claim(ClaimTypes.NameIdentifier, Guid.NewGuid().ToString("D")),
             new Claim(ClaimTypes.Role, "Admin")], "WayhunterAdminBrowser"));
        Assert.IsType<ForbidResult>(await controller.List(ct: default));
    }

    [Fact]
    public void AllInventoryRoutesRequireAdminAndDedicatedBrowserRead()
    {
        Assert.Contains(typeof(GameInventoryController).GetCustomAttributes(false),
            attribute => attribute is AuthorizeAttribute);
        foreach (var action in new[] { nameof(GameInventoryController.List),
                     nameof(GameInventoryController.Detail), nameof(GameInventoryController.Picture) })
        {
            var method = typeof(GameInventoryController).GetMethod(action)!;
            var read = Assert.IsType<AdminBrowserReadAttribute>(
                method.GetCustomAttributes(typeof(AdminBrowserReadAttribute), true).Single());
            Assert.Equal(AdminBrowserRead.GameInventory, read.Operation);
        }
    }
}
