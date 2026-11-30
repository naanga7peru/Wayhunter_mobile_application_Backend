using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Wayhunter.Api.Authorization;

namespace Wayhunter.Api.Controllers.Admin;

[ApiController]
[Authorize]
[ResponseCache(NoStore = true, Location = ResponseCacheLocation.None)]
[Route("api/admin")]
public sealed class AdminScopedDirectoryController : ControllerBase
{
    // These routes are served only by the trusted browser read middleware.
    [HttpGet("users")]
    [AdminBrowserReadAttribute(AdminBrowserRead.Users)]
    public IActionResult Users() => Forbid();

    [HttpGet("places/published")]
    [AdminBrowserReadAttribute(AdminBrowserRead.Places)]
    public IActionResult Places() => Forbid();

    [HttpGet("places/published/{placeId:guid}")]
    [AdminBrowserReadAttribute(AdminBrowserRead.Place)]
    public IActionResult Place() => Forbid();

    [HttpGet("games/reviews/creation-queue")]
    [AdminBrowserReadAttribute(AdminBrowserRead.GameQueue)]
    public IActionResult GameQueue() => Forbid();

    [HttpGet("trips")]
    [AdminBrowserReadAttribute(AdminBrowserRead.Trips)]
    public IActionResult Trips() => Forbid();

    [HttpGet("safety/sessions")]
    [AdminBrowserReadAttribute(AdminBrowserRead.SafetySessions)]
    public IActionResult SafetySessions() => Forbid();

    [HttpGet("dashboard/planned-trips")]
    [AdminBrowserReadAttribute(AdminBrowserRead.DashboardPlannedTrips)]
    public IActionResult DashboardPlannedTrips() => Forbid();

    [HttpGet("dashboard/trip-activity-by-district")]
    [AdminBrowserReadAttribute(AdminBrowserRead.DashboardTripActivityByDistrict)]
    public IActionResult DashboardTripActivityByDistrict() => Forbid();

    [HttpGet("dashboard/registrations")]
    [AdminBrowserReadAttribute(AdminBrowserRead.DashboardRegistrations)]
    public IActionResult DashboardRegistrations() => Forbid();

    [HttpGet("settings/audit/own")]
    [AdminBrowserReadAttribute(AdminBrowserRead.OwnAudit)]
    public IActionResult OwnAudit() => Forbid();
}
